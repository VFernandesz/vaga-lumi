using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Interests;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Persistence;
using Vaga.Lumi.IntegrationTests.Persistence;

namespace Vaga.Lumi.IntegrationTests.Interests;

/// <summary>
/// Following and hiding against a real PostgreSQL: one row per reader per job, idempotent on both
/// sides, and unreachable from another reader's session.
/// </summary>
/// <remarks>
/// The unit tests on <see cref="JobInterest"/> cover the decisions themselves. What is only
/// testable here is everything around them: the unique index that makes "find or create" safe, the
/// owner filter that makes <c>WHERE JobId = x</c> mean "my row", and the fact that an action
/// nothing came of writes nothing at all.
/// </remarks>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class JobInterestStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private readonly DbContextOptions<AppDbContext> _options;

    public JobInterestStoreTests(PostgresFixture postgres)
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

        // The catalogue is shared, so the counts below can only be asserted against a table this
        // class controls. The interests go with it, since they point at the jobs.
        await context.JobInterests
            .IgnoreQueryFilters()
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        await context.Jobs.ExecuteDeleteAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Track_Records_TheDecisionAndSaysItChanged()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");

        // IsType rather than NotNull: it returns the value, so the assertions below read a
        // non-nullable struct. NotNull narrows for the compiler but not for CodeQL.
        var applied = Assert.IsType<JobInterestApplied>(
            await ApplyAsync(reader, "a", JobInterestAction.Track));

        Assert.True(applied.Changed);
        Assert.Equal("a", applied.State.Slug);
        Assert.True(applied.State.Tracked);
        Assert.Equal(Now, applied.State.TrackedAt);
        Assert.False(applied.State.Hidden);
        Assert.Null(applied.State.HiddenAt);
    }

    [Fact]
    public async Task Hide_Records_TheDecisionAndSaysItChanged()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");

        var applied = Assert.IsType<JobInterestApplied>(
            await ApplyAsync(reader, "a", JobInterestAction.Hide));

        Assert.True(applied.Changed);
        Assert.True(applied.State.Hidden);
        Assert.Equal(Now, applied.State.HiddenAt);
        Assert.False(applied.State.Tracked);
    }

    /// <summary>
    /// What makes the routes idempotent, which is what lets a <c>PUT</c> be retried: the second
    /// call answers the same state and reports that nothing changed.
    /// </summary>
    [Fact]
    public async Task Repeating_ADecision_ChangesNothingAndAnswersTheSame()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");

        var first = await ApplyAsync(reader, "a", JobInterestAction.Hide);
        var second = await ApplyAsync(reader, "a", JobInterestAction.Hide);

        Assert.True(first?.Changed);
        Assert.False(second?.Changed);
        Assert.Equal(first?.State, second?.State);

        // And one row, not two: the unique index is what the second call relied on finding.
        Assert.Single(await RowsAsync(reader));
    }

    /// <summary>
    /// A no-op must not move <c>UpdatedAt</c>, or the column stops meaning "when this was decided"
    /// and starts meaning "when a button was last pressed".
    /// </summary>
    [Fact]
    public async Task Repeating_ADecision_Leaves_TheTimestampAlone()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");

        await ApplyAsync(reader, "a", JobInterestAction.Track);
        await ApplyAsync(reader, "a", JobInterestAction.Track, at: Now.AddDays(1));

        var row = Assert.Single(await RowsAsync(reader));

        Assert.Equal(Now, row.UpdatedAt);
        Assert.Equal(Now, row.TrackedAt);
    }

    /// <summary>
    /// Undoing something never done writes nothing. Otherwise a client walking the catalogue to
    /// clear flags it never set would leave an empty row behind for every job in it.
    /// </summary>
    [Fact]
    public async Task Undoing_WhatWasNeverDone_Writes_NoRow()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");

        var applied = Assert.IsType<JobInterestApplied>(
            await ApplyAsync(reader, "a", JobInterestAction.Unhide));

        Assert.False(applied.Changed);
        Assert.False(applied.State.Hidden);
        Assert.Empty(await RowsAsync(reader));
    }

    /// <summary>
    /// The row survives being emptied, because it is where everything else personal about a job
    /// will hang — the pipeline card, and the delivery state of the call that tells the provider.
    /// </summary>
    [Fact]
    public async Task An_UndoneDecision_Keeps_TheRow()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");

        await ApplyAsync(reader, "a", JobInterestAction.Hide);
        await ApplyAsync(reader, "a", JobInterestAction.Unhide, at: Now.AddHours(1));

        var row = Assert.Single(await RowsAsync(reader));

        Assert.False(row.Hidden);
        Assert.Null(row.HiddenAt);
        Assert.True(row.IsEmpty);
        Assert.Equal(Now.AddHours(1), row.UpdatedAt);
        Assert.Equal(Now, row.CreatedAt);
    }

    /// <summary>
    /// Two independent facts in one row, and a second action on the same job finds the first rather
    /// than colliding with the unique index.
    /// </summary>
    [Fact]
    public async Task Following_And_Hiding_ShareOneRowWithoutDisturbingEachOther()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");

        await ApplyAsync(reader, "a", JobInterestAction.Track);
        var applied = await ApplyAsync(reader, "a", JobInterestAction.Hide, at: Now.AddHours(2));

        Assert.True(applied?.State.Tracked);
        Assert.Equal(Now, applied?.State.TrackedAt);
        Assert.True(applied?.State.Hidden);
        Assert.Equal(Now.AddHours(2), applied?.State.HiddenAt);

        Assert.Single(await RowsAsync(reader));
    }

    /// <summary>
    /// Security rule 3 on the write path. Two readers decide opposite things about the same shared
    /// job and neither touches the other's row — the job is the provider's, the decision is not.
    /// </summary>
    [Fact]
    public async Task OneReadersDecision_Is_UnreachableFromAnothersSession()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        await SeedJobAsync("shared");

        await ApplyAsync(alice, "shared", JobInterestAction.Hide);

        // Bob undoing what he never did must not find Alice's row, which would both answer with
        // her state and clear it.
        var asBob = await ApplyAsync(bob, "shared", JobInterestAction.Unhide);

        Assert.False(asBob?.Changed);
        Assert.False(asBob?.State.Hidden);
        Assert.Empty(await RowsAsync(bob));

        var hers = Assert.Single(await RowsAsync(alice));
        Assert.True(hers.Hidden);
    }

    /// <summary>
    /// Both readers can decide about the same job, which is what the unique index is on
    /// <c>(UserId, JobId)</c> rather than on the job alone.
    /// </summary>
    [Fact]
    public async Task TwoReaders_Can_Decide_AboutTheSameJob()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        await SeedJobAsync("shared");

        await ApplyAsync(alice, "shared", JobInterestAction.Hide);
        await ApplyAsync(bob, "shared", JobInterestAction.Track);

        Assert.True(Assert.Single(await RowsAsync(alice)).Hidden);
        Assert.True(Assert.Single(await RowsAsync(bob)).Tracked);
    }

    /// <summary>
    /// A well-formed slug the catalogue does not have is a 404 and not a row: a sync round that
    /// dropped a job must not make hiding it silently succeed.
    /// </summary>
    [Fact]
    public async Task A_SlugNobodyHas_Answers_Nothing()
    {
        var reader = await SeedUserAsync();
        await SeedJobAsync("a");

        var applied = await ApplyAsync(reader, "b", JobInterestAction.Hide);

        Assert.Null(applied);
        Assert.Empty(await RowsAsync(reader));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_MissingSlug_Is_Refused(string? slug)
    {
        var reader = await SeedUserAsync();

        using var context = CreateContext(reader);
        var store = new JobInterestStore(context, new FakeTimeProvider(Now));

        await Assert.ThrowsAnyAsync<ArgumentException>(
            () => store.ApplyAsync(slug!, JobInterestAction.Hide, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// A row can only be inserted for a signed-in reader. The guard is the store's, because by the
    /// time the context's write check runs there is already an owner on the row to check.
    /// </summary>
    [Fact]
    public async Task An_AnonymousCaller_Cannot_Decide()
    {
        await SeedJobAsync("a");

        using var context = CreateContext(null);
        var store = new JobInterestStore(context, new FakeTimeProvider(Now));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.ApplyAsync("a", JobInterestAction.Track, TestContext.Current.CancellationToken));
    }

    private async Task<JobInterestApplied?> ApplyAsync(
        Guid reader,
        string slug,
        JobInterestAction action,
        DateTimeOffset? at = null)
    {
        using var context = CreateContext(reader);

        return await new JobInterestStore(context, new FakeTimeProvider(at ?? Now))
            .ApplyAsync(slug, action, TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// This reader's rows, read through the owner filter — so a test that expected none and found
    /// one is also a test of the filter.
    /// </summary>
    private async Task<List<JobInterest>> RowsAsync(Guid reader)
    {
        using var context = CreateContext(reader);

        return await context.JobInterests
            .AsNoTracking()
            .ToListAsync(TestContext.Current.CancellationToken);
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

    private async Task<Guid> SeedJobAsync(string slug)
    {
        var job = Job.FromCatalog(
            new CatalogJob { Slug = slug, Title = $"Job {slug}" },
            Now);

        using var context = CreateContext(null);
        context.Jobs.Add(job);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return job.Id;
    }
}
