using Vaga.Lumi.Application.Matching;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Matching;
using Vaga.Lumi.Domain.Profiles;
using Vaga.Lumi.UnitTests.Catalog;

namespace Vaga.Lumi.UnitTests.Matching;

/// <summary>
/// The recalculation: which jobs it reads, what it hands the store, and what it refuses to do.
/// </summary>
public sealed class JobMatcherTests
{
    private static readonly Guid Owner = Guid.CreateVersion7();

    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// A person with no profile gets no rows. Scoring against nothing is well defined and would
    /// store a table of zeroes, which says nothing an absent row does not say more cheaply.
    /// </summary>
    [Fact]
    public async Task Recalculate_Writes_NothingWithoutAProfile()
    {
        var catalogue = new FakeJobCatalogue(Jobs(3));
        var matches = new RecordingJobMatchStore();

        var report = await Recalculate(null, catalogue, matches);

        Assert.False(report.HasProfile);
        Assert.Equal(0, report.JobsScored);
        Assert.Empty(matches.Scores);

        // And it did not even read the catalogue: the profile is checked first on purpose.
        Assert.Empty(catalogue.Cursors);
    }

    [Fact]
    public async Task Recalculate_Scores_EveryJobOnce()
    {
        var jobs = Jobs(5);
        var matches = new RecordingJobMatchStore();

        var report = await Recalculate(Profile(), new FakeJobCatalogue(jobs), matches);

        Assert.True(report.HasProfile);
        Assert.Equal(5, report.JobsScored);
        Assert.Equal(5, report.Created);
        Assert.Equal(
            jobs.Select(job => job.Id).OrderBy(id => id),
            matches.Scores.Select(score => score.JobId));
    }

    /// <summary>
    /// The walk pages by keyset, so a catalogue larger than one batch is read to the end and no job
    /// is scored twice.
    /// </summary>
    [Fact]
    public async Task Recalculate_Walks_ACatalogueLargerThanOneBatch()
    {
        var jobs = Jobs(JobMatcher.BatchSize + 7);
        var catalogue = new FakeJobCatalogue(jobs);
        var matches = new RecordingJobMatchStore();

        var report = await Recalculate(Profile(), catalogue, matches);

        Assert.Equal(jobs.Count, report.JobsScored);
        Assert.Equal([JobMatcher.BatchSize, 7], matches.BatchSizes);
        Assert.Equal(jobs.Count, matches.Scores.Select(score => score.JobId).Distinct().Count());

        // The first batch starts at the beginning, the second after the last id of the first.
        Assert.Equal(2, catalogue.Cursors.Count);
        Assert.Null(catalogue.Cursors[0]);
        Assert.Equal(matches.Scores[JobMatcher.BatchSize - 1].JobId, catalogue.Cursors[1]);
    }

    /// <summary>
    /// A catalogue that is an exact multiple of the batch size needs the extra read: a full batch
    /// does not say whether anything follows it.
    /// </summary>
    [Fact]
    public async Task Recalculate_Asks_OnceMoreAfterAFullLastBatch()
    {
        var catalogue = new FakeJobCatalogue(Jobs(JobMatcher.BatchSize));
        var matches = new RecordingJobMatchStore();

        var report = await Recalculate(Profile(), catalogue, matches);

        Assert.Equal(JobMatcher.BatchSize, report.JobsScored);
        Assert.Equal(2, catalogue.Cursors.Count);
        Assert.Single(matches.BatchSizes);
    }

    [Fact]
    public async Task Recalculate_Reads_TheProfileOnceForTheWholeWalk()
    {
        var profiles = new FakeProfileStore(Profile());
        var catalogue = new FakeJobCatalogue(Jobs(JobMatcher.BatchSize + 1));

        await new JobMatcher(
            profiles,
            catalogue,
            new RecordingJobMatchStore(),
            new AdvancingTimeProvider(Now, TimeSpan.FromSeconds(1)))
            .RecalculateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, profiles.Reads);
    }

    /// <summary>
    /// One timestamp for the whole recalculation, even though the clock moves. Per batch, two rows
    /// scored in the same pass would carry different times and "when did this pass run" would stop
    /// being a question the data can answer.
    /// </summary>
    [Fact]
    public async Task Recalculate_Stamps_EveryBatchWithOneTime()
    {
        var matches = new RecordingJobMatchStore();

        await new JobMatcher(
            new FakeProfileStore(Profile()),
            new FakeJobCatalogue(Jobs(JobMatcher.BatchSize + 1)),
            matches,
            new AdvancingTimeProvider(Now, TimeSpan.FromMinutes(5)))
            .RecalculateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, matches.ComputedAtPerCall.Count);
        Assert.Single(matches.ComputedAtPerCall.Distinct());
        Assert.Equal(Now, matches.ComputedAtPerCall[0]);
    }

    /// <summary>
    /// The score handed to the store is the scorer's, not a second opinion. If these ever disagree
    /// there are two scoring rules in the solution, which is the one thing the version cannot save.
    /// </summary>
    [Fact]
    public async Task Recalculate_Hands_TheStoreTheScorersAnswer()
    {
        var job = Job("a-job", ["C#"]);
        var profile = Profile(ProfileSkill.Create("csharp", 5));
        var matches = new RecordingJobMatchStore();

        await Recalculate(profile, new FakeJobCatalogue([job]), matches);

        var scored = Assert.Single(matches.Scores);
        Assert.Equal(JobScorer.Score(job, profile), scored.Score);
        Assert.Equal(100, scored.Score.SkillsScore);
    }

    [Fact]
    public async Task Recalculate_Reports_AnEmptyCatalogue()
    {
        var report = await Recalculate(
            Profile(),
            new FakeJobCatalogue([]),
            new RecordingJobMatchStore());

        Assert.True(report.HasProfile);
        Assert.Equal(0, report.JobsScored);
        Assert.Equal(0, report.Written);
    }

    private static Task<MatchRecalculationReport> Recalculate(
        Profile? profile,
        FakeJobCatalogue catalogue,
        RecordingJobMatchStore matches) =>
        new JobMatcher(
            new FakeProfileStore(profile),
            catalogue,
            matches,
            new AdvancingTimeProvider(Now, TimeSpan.Zero))
            .RecalculateAsync(TestContext.Current.CancellationToken);

    private static Profile Profile(params ProfileSkill[] skills)
    {
        var profile = Domain.Profiles.Profile.Create(Owner, Now);

        profile.Replace(new ProfileDraft { Skills = skills }, Now);

        return profile;
    }

    private static List<Job> Jobs(int count) =>
        [.. Enumerable.Range(0, count).Select(index => Job($"job-{index}", ["C#"]))];

    private static Job Job(string slug, IReadOnlyList<string> skills) => Domain.Catalog.Job.FromCatalog(
        new CatalogJob
        {
            Slug = slug,
            Title = "A job",
            Skills = skills,
        },
        Now);
}
