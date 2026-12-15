using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Jobs;
using Vaga.Lumi.Application.Matching;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Interests;
using Vaga.Lumi.Domain.Matching;
using Vaga.Lumi.Domain.Skills;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Persistence;
using Vaga.Lumi.IntegrationTests.Persistence;

namespace Vaga.Lumi.IntegrationTests.Jobs;

/// <summary>
/// One job against a real PostgreSQL: the lookup by slug, the score beside it, and the advert
/// coming back exactly as the provider wrote it.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class JobDetailStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private readonly DbContextOptions<AppDbContext> _options;

    public JobDetailStoreTests(PostgresFixture postgres)
    {
        ArgumentNullException.ThrowIfNull(postgres);

        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(postgres.ConnectionString)
            .Options;
    }

    public async ValueTask InitializeAsync()
    {
        using var context = CreateContext(null);

        await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
        await context.JobMatches
            .IgnoreQueryFilters()
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        await context.JobInterests
            .IgnoreQueryFilters()
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        // A tailored resume holds its job by a restrictive key, so it goes first.
        await context.TailoredResumes
            .IgnoreQueryFilters()
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        await context.Jobs.ExecuteDeleteAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Find_Answers_TheWholeJob()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("backend-dev");

        var job = await FindAsync(reader, "backend-dev");

        Assert.NotNull(job);
        Assert.Equal("backend-dev", job.Slug);
        Assert.Equal("Job backend-dev", job.Title);
        Assert.Equal("Acme", job.CompanyName);
        Assert.Equal("acme", job.CompanySlug);
        Assert.Equal("Remoto — Brasil", job.Location);
        Assert.Equal(JobHiringInBrazil.Yes, job.HiringInBrazil);
        Assert.True(job.IsRemote);
        Assert.Equal(JobWorkMode.Remote, job.WorkMode);
        Assert.True(job.RemoteVerified);
        Assert.Equal(JobSeniority.Mid, job.Seniority);
        Assert.Equal([JobHiringModel.Pj], job.HiringModels);
        Assert.Equal(JobStatus.Open, job.Status);
        Assert.Equal(Now.AddDays(-2), job.PublishedAt);
        Assert.Null(job.ClosedAt);
        Assert.Equal("https://example.test/jobs/backend-dev", job.SourceUrl);
        Assert.Equal("https://example.test/apply", job.ApplyUrl);
    }

    [Fact]
    public async Task Find_Answers_NothingForASlugNobodyHas()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("backend-dev");

        Assert.Null(await FindAsync(reader, "frontend-dev"));
    }

    /// <summary>
    /// The advert is handed on exactly as it was stored, raw HTML included. That is not an
    /// oversight: sanitising happens on the way out, in <c>JobReader</c>, so a fix to the
    /// sanitiser reaches adverts already in the table. A store that cleaned it here would make
    /// that impossible and would quietly become the only sanitiser anybody relies on.
    /// </summary>
    [Fact]
    public async Task Find_Answers_TheAdvertUntouched()
    {
        var reader = await SeedUserAsync();
        const string Advert = "# Vaga\n\n<script>alert(1)</script>\n\nTexto.";
        await SeedJobAsync("backend-dev", description: Advert);

        var job = await FindAsync(reader, "backend-dev");

        Assert.Equal(Advert, job?.DescriptionMarkdown);
    }

    /// <summary>
    /// The job's skills, in the scorer's order and with the scorer's importance: core first, then
    /// merely listed, then bonus, and a key repeated across the lists counted once as the
    /// strongest it appeared as.
    /// </summary>
    [Fact]
    public async Task Find_Lists_TheSkillsTheScoreWasComputedFrom()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync(
            "backend-dev",
            core: [".NET Core"],
            skills: ["PostgreSQL", "dotnet"],
            bonus: ["Kubernetes"]);

        var job = await FindAsync(reader, "backend-dev");

        Assert.NotNull(job);
        Assert.Equal(
            [
                new JobSkill(".NET", SkillImportance.Core),
                new JobSkill("PostgreSQL", SkillImportance.Listed),
                new JobSkill("Kubernetes", SkillImportance.Bonus),
            ],
            job.Skills);
    }

    [Fact]
    public async Task Find_Answers_AJobNobodyHasScored()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("backend-dev");

        var job = await FindAsync(reader, "backend-dev");

        Assert.NotNull(job);
        Assert.Null(job.Match);
    }

    [Fact]
    public async Task Find_Answers_TheWholeReasonForTheScore()
    {
        var reader = await SeedUserAsync();
        var id = await SeedJobAsync("backend-dev");
        await ScoreAsync(reader, id, 73);

        // IsType rather than NotNull: it hands back a non-null value, so what follows
        // dereferences something that cannot be null rather than something an analyser has to
        // take an assertion's word for.
        var match = Assert.IsType<MatchDetail>((await FindAsync(reader, "backend-dev"))?.Match);

        Assert.Equal(73, match.Value);
        Assert.Equal(70, match.SkillsScore);
        Assert.Equal(10, match.SeniorityAdjustment);
        Assert.Equal(-7, match.HiringModelAdjustment);
        Assert.False(match.SkillsUnknown);
        Assert.Equal(JobScorer.Version, match.AlgorithmVersion);
        Assert.Equal(Now, match.ComputedAt);
        Assert.Equal([new JobSkill(".NET", SkillImportance.Core)], match.Matched);
        Assert.Equal([new JobSkill("Kubernetes", SkillImportance.Bonus)], match.Missing);
    }

    /// <summary>
    /// Security rule 3 on this read path: the shared job carries Bob's score for Bob, and Alice's
    /// for Alice. The failure to catch here is the join reading somebody else's row, which the
    /// global query filter is what prevents.
    /// </summary>
    [Fact]
    public async Task Find_Answers_OnlyTheReadersOwnScore()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        var id = await SeedJobAsync("backend-dev");

        await ScoreAsync(alice, id, 90);
        await ScoreAsync(bob, id, 20);

        Assert.Equal(90, (await FindAsync(alice, "backend-dev"))?.Match?.Value);
        Assert.Equal(20, (await FindAsync(bob, "backend-dev"))?.Match?.Value);
    }

    /// <summary>
    /// A job only somebody else has scored is still this reader's job, unscored. An inner join
    /// would answer "no such job", which is the wrong answer to a slug that exists.
    /// </summary>
    [Fact]
    public async Task Find_Keeps_AJobOnlySomebodyElseHasScored()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        var id = await SeedJobAsync("backend-dev");

        await ScoreAsync(alice, id, 90);

        var job = await FindAsync(bob, "backend-dev");

        Assert.NotNull(job);
        Assert.Null(job.Match);
    }

    [Fact]
    public async Task Find_Answers_AClosedJob()
    {
        // Closing a job does not unpublish its page: a link from a pipeline card has to keep
        // working after the advert is taken down.
        var reader = await SeedUserAsync();
        await SeedJobAsync("backend-dev", closedAt: Now.AddDays(-1));

        var job = await FindAsync(reader, "backend-dev");

        Assert.Equal(JobStatus.Closed, job?.Status);
        Assert.Equal(Now.AddDays(-1), job?.ClosedAt);
    }

    [Fact]
    public async Task Find_Answers_TheReadersOwnDecision()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("backend-dev");
        await DecideAsync(reader, "backend-dev", JobInterestAction.Track);

        var job = await FindAsync(reader, "backend-dev");

        Assert.True(job?.Interest.Tracked);
        Assert.Equal(Now, job?.Interest.TrackedAt);
        Assert.False(job?.Interest.Hidden);
    }

    /// <summary>
    /// A job nobody has decided anything about has no row, and the page gets two falses rather than
    /// a null to handle.
    /// </summary>
    [Fact]
    public async Task Find_Answers_NoDecision_AsNoDecision()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("backend-dev");

        var job = await FindAsync(reader, "backend-dev");

        Assert.Equal("backend-dev", job?.Interest.Slug);
        Assert.False(job?.Interest.Tracked);
        Assert.False(job?.Interest.Hidden);
    }

    /// <summary>
    /// Security rule 3 on the second join. Alice hiding the job does not hide it from Bob, and the
    /// page Bob opens says he has decided nothing — not that she has.
    /// </summary>
    [Fact]
    public async Task Find_Answers_OnlyTheReadersOwnDecision()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        await SeedJobAsync("backend-dev");

        await DecideAsync(alice, "backend-dev", JobInterestAction.Hide);

        var asBob = await FindAsync(bob, "backend-dev");

        Assert.NotNull(asBob);
        Assert.False(asBob.Interest.Hidden);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Find_Refuses_ASlugThatIsNotOne(string slug)
    {
        var reader = await SeedUserAsync();

        using var context = CreateContext(reader);

        await Assert.ThrowsAsync<ArgumentException>(
            () => new JobDetailStore(context).FindAsync(slug, TestContext.Current.CancellationToken));
    }

    private async Task<JobDetail?> FindAsync(Guid reader, string slug)
    {
        using var context = CreateContext(reader);

        return await new JobDetailStore(context)
            .FindAsync(slug, TestContext.Current.CancellationToken);
    }

    private async Task DecideAsync(Guid user, string slug, JobInterestAction action)
    {
        using var context = CreateContext(user);

        var applied = await new JobInterestStore(context, new FakeTimeProvider(Now))
            .ApplyAsync(slug, action, TestContext.Current.CancellationToken);

        Assert.NotNull(applied);
    }

    private async Task ScoreAsync(Guid user, Guid job, int value)
    {
        using var context = CreateContext(user);

        await new JobMatchStore(context).UpsertAsync(
            [new ScoredJob(job, Score(value))],
            Now,
            TestContext.Current.CancellationToken);
    }

    private static MatchScore Score(int value) => new()
    {
        AlgorithmVersion = JobScorer.Version,
        Value = value,
        SkillsScore = 70,
        SeniorityAdjustment = 10,
        HiringModelAdjustment = -7,
        SkillsUnknown = false,
        Matched = [Skill("dotnet", SkillImportance.Core)],
        Missing = [Skill("kubernetes", SkillImportance.Bonus)],
    };

    private static ScoredSkill Skill(string key, SkillImportance importance)
    {
        var skillKey = SkillKey.From(key);

        return new ScoredSkill(skillKey, SkillVocabulary.DisplayFor(skillKey) ?? key, importance);
    }

    private AppDbContext CreateContext(Guid? currentUserId) =>
        new(_options, new TestCurrentUser { Id = currentUserId });

    private async Task<Guid> SeedUserAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = User.Register($"reader-{suffix}@example.com", $"gh-{suffix}", Now);

        using var context = CreateContext(null);
        context.Users.Add(user);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return user.Id;
    }

    private async Task<Guid> SeedJobAsync(
        string slug,
        IReadOnlyList<string>? core = null,
        IReadOnlyList<string>? skills = null,
        IReadOnlyList<string>? bonus = null,
        string? description = null,
        DateTimeOffset? closedAt = null)
    {
        var job = Job.FromCatalog(
            new CatalogJob
            {
                Slug = slug,
                Title = $"Job {slug}",
                CompanyName = "Acme",
                CompanySlug = "acme",
                Location = "Remoto — Brasil",
                HiringInBrazil = JobHiringInBrazil.Yes,
                IsRemote = true,
                WorkMode = JobWorkMode.Remote,
                RemoteVerified = true,
                Seniority = JobSeniority.Mid,
                CoreSkills = core ?? [],
                Skills = skills ?? [],
                BonusSkills = bonus ?? [],
                HiringModels = [JobHiringModel.Pj],
                PublishedAt = Now.AddDays(-2),
                ClosedAt = closedAt,
                SourceUrl = $"https://example.test/jobs/{slug}",
                ApplyUrl = "https://example.test/apply",
                DescriptionMarkdown = description,
            },
            Now);

        using var context = CreateContext(null);
        context.Jobs.Add(job);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return job.Id;
    }
}
