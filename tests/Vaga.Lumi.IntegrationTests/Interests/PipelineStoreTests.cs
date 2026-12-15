using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Application.Matching;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Interests;
using Vaga.Lumi.Domain.Matching;
using Vaga.Lumi.Domain.Skills;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Persistence;
using Vaga.Lumi.IntegrationTests.Persistence;

namespace Vaga.Lumi.IntegrationTests.Interests;

/// <summary>
/// The board against a real PostgreSQL: what a card carries, and whose rows it can reach.
/// </summary>
/// <remarks>
/// The HTTP tests cover the shape a screen sees. What is only testable here is the join itself —
/// the score that may be missing, the catalogue status that travels with the card, and the owner
/// filter landing inside the query rather than after it.
/// </remarks>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PipelineStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private readonly DbContextOptions<AppDbContext> _options;

    public PipelineStoreTests(PostgresFixture postgres)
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

        await context.JobInterestEvents
            .IgnoreQueryFilters()
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        await context.JobInterests
            .IgnoreQueryFilters()
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        await context.JobMatches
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
    public async Task An_EmptyBoard_StillHasItsColumns()
    {
        var reader = await SeedUserAsync();

        var board = await BoardAsync(reader);

        Assert.Equal(0, board.Total);
        Assert.False(board.Truncated);
        Assert.Equal(PipelineStages.Board, board.Columns.Select(column => column.Stage));
        Assert.All(board.Columns, column => Assert.Empty(column.Cards));
    }

    [Fact]
    public async Task A_CardCarries_WhatTheJobAndTheScoreSay()
    {
        var reader = await SeedUserAsync();
        var job = await SeedJobAsync("dotnet-dev", company: "Acme");
        await ScoreAsync(reader, job, 73);
        await MoveAsync(reader, "dotnet-dev", PipelineStage.Applied, at: Now.AddDays(-3));

        var card = Assert.Single(ColumnOf(await BoardAsync(reader), PipelineStage.Applied));

        Assert.Equal("dotnet-dev", card.Slug);
        Assert.Equal("Job dotnet-dev", card.Title);
        Assert.Equal("Acme", card.CompanyName);
        Assert.Equal(JobStatus.Open, card.JobStatus);
        Assert.Equal(PipelineStage.Applied, card.Stage);
        Assert.Equal(Now.AddDays(-3), card.StageSince);
        Assert.Equal(Now.AddDays(-3), card.TrackedAt);
        Assert.Equal(73, card.Score);
        Assert.False(card.Hidden);
    }

    /// <summary>
    /// A job in the pipeline may well have arrived since the last recalculation, so the score is a
    /// left join. An inner one would make the board lose processes rather than numbers.
    /// </summary>
    [Fact]
    public async Task An_UnscoredJob_IsStillOnTheBoard()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("new-arrival");
        await MoveAsync(reader, "new-arrival", PipelineStage.Saved);

        var card = Assert.Single(ColumnOf(await BoardAsync(reader), PipelineStage.Saved));

        Assert.Null(card.Score);
    }

    /// <summary>
    /// A closed advert mid-process is worth knowing and is not the end of anything: the stage is
    /// the only thing that says a process is over.
    /// </summary>
    [Fact]
    public async Task A_ClosedAdvert_KeepsItsProcess()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("gone", closedAt: Now);
        await MoveAsync(reader, "gone", PipelineStage.InProcess);

        var card = Assert.Single(ColumnOf(await BoardAsync(reader), PipelineStage.InProcess));

        Assert.Equal(JobStatus.Closed, card.JobStatus);
        Assert.Equal(PipelineStage.InProcess, card.Stage);
    }

    /// <summary>
    /// The two decisions are independent, and a closed process whose job was hidden is the common
    /// pair. The card says so, because one that looked like every other while the job was gone
    /// from the list is the kind of difference that makes somebody doubt both screens.
    /// </summary>
    [Fact]
    public async Task A_HiddenJob_SaysSoOnItsCard()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("rejected");
        await MoveAsync(reader, "rejected", PipelineStage.Closed);
        await ApplyAsync(reader, "rejected", JobInterestAction.Hide);

        var card = Assert.Single(ColumnOf(await BoardAsync(reader), PipelineStage.Closed));

        Assert.True(card.Hidden);
    }

    /// <summary>
    /// A job hidden and never followed is not on the board at all. Hiding is not a stage, and the
    /// partial index this query rides on only holds the rows that have one.
    /// </summary>
    [Fact]
    public async Task A_JobOnlyHidden_IsNotOnTheBoard()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("ignored");
        await ApplyAsync(reader, "ignored", JobInterestAction.Hide);

        Assert.Equal(0, (await BoardAsync(reader)).Total);
    }

    [Fact]
    public async Task The_BoardCannotReach_AnotherReadersProcesses()
    {
        var mine = await SeedUserAsync();
        var theirs = await SeedUserAsync();
        await SeedJobAsync("shared");

        await MoveAsync(theirs, "shared", PipelineStage.Offer);
        await MoveAsync(mine, "shared", PipelineStage.Saved);

        var board = await BoardAsync(mine);

        Assert.Equal(1, board.Total);
        Assert.Empty(ColumnOf(board, PipelineStage.Offer));
        Assert.Single(ColumnOf(board, PipelineStage.Saved));
    }

    private static IReadOnlyList<PipelineCard> ColumnOf(PipelineBoard board, PipelineStage stage) =>
        board.Columns.Single(column => column.Stage == stage).Cards;

    private async Task<PipelineBoard> BoardAsync(Guid reader)
    {
        using var context = CreateContext(reader);

        return await new PipelineStore(context)
            .ReadBoardAsync(TestContext.Current.CancellationToken);
    }

    private async Task MoveAsync(
        Guid reader,
        string slug,
        PipelineStage stage,
        DateTimeOffset? at = null)
    {
        using var context = CreateContext(reader);

        await new JobInterestStore(context, new FakeTimeProvider(at ?? Now))
            .MoveAsync(
                slug,
                new PipelineMove { Stage = stage },
                TestContext.Current.CancellationToken);
    }

    private async Task ApplyAsync(Guid reader, string slug, JobInterestAction action)
    {
        using var context = CreateContext(reader);

        await new JobInterestStore(context, new FakeTimeProvider(Now))
            .ApplyAsync(slug, action, TestContext.Current.CancellationToken);
    }

    private async Task ScoreAsync(Guid reader, Guid job, int value)
    {
        using var context = CreateContext(reader);

        var key = SkillKey.From("dotnet");

        await new JobMatchStore(context).UpsertAsync(
            [
                new ScoredJob(job, new MatchScore
                {
                    AlgorithmVersion = JobScorer.Version,
                    Value = value,
                    SkillsScore = value,
                    SeniorityAdjustment = 0,
                    HiringModelAdjustment = 0,
                    SkillsUnknown = false,
                    Matched =
                    [
                        new ScoredSkill(key, SkillVocabulary.DisplayFor(key)!, SkillImportance.Core),
                    ],
                }),
            ],
            Now,
            TestContext.Current.CancellationToken);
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
        string? company = null,
        DateTimeOffset? closedAt = null)
    {
        var job = Job.FromCatalog(
            new CatalogJob
            {
                Slug = slug,
                Title = $"Job {slug}",
                CompanyName = company,
                ClosedAt = closedAt,
            },
            Now);

        using var context = CreateContext(null);
        context.Jobs.Add(job);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return job.Id;
    }
}
