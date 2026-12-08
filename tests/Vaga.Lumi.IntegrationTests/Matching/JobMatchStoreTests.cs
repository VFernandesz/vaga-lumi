using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Matching;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Matching;
using Vaga.Lumi.Domain.Skills;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.IntegrationTests.Matching;

/// <summary>
/// The stored score against a real PostgreSQL: the upsert, the two <c>jsonb</c> explanations, the
/// one-row-per-job index, and the scoping that keeps one person's scores out of another's reach.
/// </summary>
/// <remarks>
/// A real database rather than an in-memory provider, because the parts worth checking are the
/// database's own: the unique index, the value converter inside the JSON column, and a filter that
/// has to hold while two users have a score for the same shared job.
/// </remarks>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class JobMatchStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset FirstPass =
        new(2026, 12, 8, 9, 15, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset SecondPass = FirstPass.AddHours(12);

    private readonly DbContextOptions<AppDbContext> _options;

    public JobMatchStoreTests(PostgresFixture postgres)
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
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Upsert_Stores_TheScoreAndItsExplanation()
    {
        var user = await SeedUserAsync();
        var job = await SeedJobAsync();

        await UpsertAsync(user, [new ScoredJob(job, Score(73))], FirstPass);

        using var context = CreateContext(user);
        var match = await context.JobMatches.SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(job, match.JobId);
        Assert.Equal(73, match.Value);
        Assert.Equal(JobScorer.Version, match.AlgorithmVersion);
        Assert.Equal(FirstPass, match.ComputedAt);
        Assert.Equal(["dotnet"], match.Matched.Select(skill => skill.Key.Value));
        Assert.Equal(["kubernetes"], match.Missing.Select(skill => skill.Key.Value));
        Assert.Equal(SkillImportance.Core, match.Matched[0].Importance);
    }

    /// <summary>
    /// The skills live in two <c>jsonb</c> columns, with the canonical key stored as its string
    /// rather than as a nested object.
    /// </summary>
    [Fact]
    public async Task Upsert_Writes_TheSkillsAsJson()
    {
        var user = await SeedUserAsync();
        var job = await SeedJobAsync();

        await UpsertAsync(user, [new ScoredJob(job, Score(73))], FirstPass);

        using var context = CreateContext(user);

        var json = await context.Database
            .SqlQuery<string>(
                $"""SELECT "Matched"::text AS "Value" FROM "JobMatches" WHERE "JobId" = {job}""")
            .SingleAsync(TestContext.Current.CancellationToken);

        Assert.Contains("\"Key\": \"dotnet\"", json, StringComparison.Ordinal);
        Assert.Contains("\"Importance\": \"Core\"", json, StringComparison.Ordinal);
    }

    /// <summary>
    /// The property the recalculation rests on: a second pass over an unchanged catalogue and an
    /// unchanged profile writes nothing and leaves the timestamps where they were.
    /// </summary>
    [Fact]
    public async Task Upsert_Changes_NothingOnASecondIdenticalPass()
    {
        var user = await SeedUserAsync();
        var job = await SeedJobAsync();

        var first = await UpsertAsync(user, [new ScoredJob(job, Score(73))], FirstPass);
        var second = await UpsertAsync(user, [new ScoredJob(job, Score(73))], SecondPass);

        Assert.Equal(new JobMatchCounts(1, 0, 0), first);
        Assert.Equal(new JobMatchCounts(0, 0, 1), second);

        using var context = CreateContext(user);
        var match = await context.JobMatches.SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(FirstPass, match.ComputedAt);
    }

    [Fact]
    public async Task Upsert_Updates_AScoreThatMoved()
    {
        var user = await SeedUserAsync();
        var job = await SeedJobAsync();

        await UpsertAsync(user, [new ScoredJob(job, Score(73))], FirstPass);
        var counts = await UpsertAsync(user, [new ScoredJob(job, Score(40))], SecondPass);

        Assert.Equal(new JobMatchCounts(0, 1, 0), counts);

        using var context = CreateContext(user);
        var match = await context.JobMatches.SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(40, match.Value);
        Assert.Equal(SecondPass, match.ComputedAt);
    }

    /// <summary>
    /// Two users scoring the same shared job is the ordinary case, not a conflict: the unique index
    /// is on the pair, so each gets their own row.
    /// </summary>
    [Fact]
    public async Task Upsert_Keeps_OneRowPerUserPerJob()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        var job = await SeedJobAsync();

        await UpsertAsync(alice, [new ScoredJob(job, Score(73))], FirstPass);
        await UpsertAsync(bob, [new ScoredJob(job, Score(12))], FirstPass);

        using var context = CreateContext(null);

        var values = await context.JobMatches
            .IgnoreQueryFilters()
            .Where(match => match.JobId == job)
            .OrderBy(match => match.Value)
            .Select(match => match.Value)
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal([12, 73], values);
    }

    /// <summary>
    /// The read side of security rule 3. One person's scores are a reading of their profile, which
    /// is personal whatever the catalogue they were computed from.
    /// </summary>
    [Fact]
    public async Task AUser_CannotReadAnotherUsersScores()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        var job = await SeedJobAsync();

        await UpsertAsync(alice, [new ScoredJob(job, Score(73))], FirstPass);

        using var asBob = CreateContext(bob);
        Assert.Empty(await asBob.JobMatches.ToListAsync(TestContext.Current.CancellationToken));

        // And the row really is there, so the assertion above is the filter and not an empty table.
        using var asAlice = CreateContext(alice);
        Assert.NotEmpty(await asAlice.JobMatches.ToListAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// The write side. A score stamped with somebody else's id would hide one person's reading of a
    /// job inside another's list, which is worse than losing it: it is a wrong answer rather than a
    /// missing one.
    /// </summary>
    [Fact]
    public async Task AUser_CannotWriteAScoreForAnotherUser()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        var job = await SeedJobAsync();

        using var asBob = CreateContext(bob);
        asBob.JobMatches.Add(JobMatch.For(alice, job, Score(73), FirstPass));

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => asBob.SaveChangesAsync(TestContext.Current.CancellationToken));

        Assert.Contains("belongs to another user", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A user who already has a score cannot have it overwritten through another user's scope: the
    /// upsert's own read is filtered, so Bob's pass does not find Alice's row and tries to insert
    /// his own — which the unique index on the pair allows, because it is per user.
    /// </summary>
    [Fact]
    public async Task Upsert_Leaves_AnotherUsersScoreAlone()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        var job = await SeedJobAsync();

        await UpsertAsync(alice, [new ScoredJob(job, Score(73))], FirstPass);
        var counts = await UpsertAsync(bob, [new ScoredJob(job, Score(12))], SecondPass);

        Assert.Equal(new JobMatchCounts(1, 0, 0), counts);

        using var context = CreateContext(alice);
        var match = await context.JobMatches.SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(73, match.Value);
        Assert.Equal(FirstPass, match.ComputedAt);
    }

    /// <summary>
    /// With no authenticated user there is nobody to own the row, and the store says so rather than
    /// writing one the filter would then hide from everybody.
    /// </summary>
    [Fact]
    public async Task Upsert_Refuses_ToWriteWithoutAUser()
    {
        var job = await SeedJobAsync();

        using var context = CreateContext(null);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => new JobMatchStore(context).UpsertAsync(
                [new ScoredJob(job, Score(73))],
                FirstPass,
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Upsert_Accepts_AnEmptyBatch()
    {
        var user = await SeedUserAsync();

        var counts = await UpsertAsync(user, [], FirstPass);

        Assert.Equal(default, counts);
    }

    private async Task<JobMatchCounts> UpsertAsync(
        Guid user,
        IReadOnlyList<ScoredJob> scores,
        DateTimeOffset computedAt)
    {
        using var context = CreateContext(user);

        return await new JobMatchStore(context)
            .UpsertAsync(scores, computedAt, TestContext.Current.CancellationToken);
    }

    private static MatchScore Score(int value) => new()
    {
        AlgorithmVersion = JobScorer.Version,
        Value = value,
        SkillsScore = value,
        SeniorityAdjustment = 0,
        HiringModelAdjustment = 0,
        SkillsUnknown = false,
        Matched = [Skill("dotnet")],
        Missing = [Skill("kubernetes")],
    };

    private static ScoredSkill Skill(string key)
    {
        var skillKey = SkillKey.From(key);

        return new ScoredSkill(
            skillKey,
            SkillVocabulary.DisplayFor(skillKey) ?? key,
            SkillImportance.Core);
    }

    private AppDbContext CreateContext(Guid? currentUserId) =>
        new(_options, new TestCurrentUser { Id = currentUserId });

    private async Task<Guid> SeedUserAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = User.Register($"scores-{suffix}@example.com", $"gh-{suffix}", FirstPass);

        using var context = CreateContext(null);
        context.Users.Add(user);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return user.Id;
    }

    /// <summary>
    /// A real catalogue row, because a match has a foreign key to one. The slug is unique per test
    /// so these can share the container with the catalogue's own tests.
    /// </summary>
    private async Task<Guid> SeedJobAsync()
    {
        var job = Job.FromCatalog(
            new CatalogJob
            {
                Slug = $"scored-{Guid.NewGuid():N}",
                Title = "A job",
                Skills = ["C#"],
            },
            FirstPass);

        using var context = CreateContext(null);
        context.Jobs.Add(job);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return job.Id;
    }
}
