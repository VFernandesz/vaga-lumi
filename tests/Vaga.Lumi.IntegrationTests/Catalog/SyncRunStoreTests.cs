using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.IntegrationTests.Catalog;

/// <summary>
/// The record of a round, written twice: once when it starts and once when it ends.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class SyncRunStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start =
        new(2026, 12, 7, 9, 15, 0, TimeSpan.Zero);

    private readonly DbContextOptions<AppDbContext> _options;

    public SyncRunStoreTests(PostgresFixture postgres)
    {
        ArgumentNullException.ThrowIfNull(postgres);

        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(postgres.ConnectionString)
            .Options;
    }

    public async ValueTask InitializeAsync()
    {
        using var context = CreateContext();

        await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
        await context.SyncRuns.ExecuteDeleteAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>
    /// The write at the start is what makes a crashed round visible: a row left running is the one
    /// failure a record kept only until the end could never show.
    /// </summary>
    [Fact]
    public async Task Save_Writes_TheRound_AsSoonAsItStarts()
    {
        var run = SyncRun.Start(Start);

        using var context = CreateContext();
        await new SyncRunStore(context).SaveAsync(run, TestContext.Current.CancellationToken);

        using var reader = CreateContext();
        var stored = await reader.SyncRuns
            .AsNoTracking()
            .SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(run.Id, stored.Id);
        Assert.Equal(SyncRunStatus.Running, stored.Status);
        Assert.Null(stored.FinishedAt);
    }

    /// <summary>
    /// The second save updates the same row rather than inserting another. Two rows per round would
    /// make the table unreadable exactly when it is being read to explain a failure.
    /// </summary>
    [Fact]
    public async Task Save_Updates_TheSameRow_WhenTheRoundFinishes()
    {
        var run = SyncRun.Start(Start);

        using var context = CreateContext();
        var store = new SyncRunStore(context);

        await store.SaveAsync(run, TestContext.Current.CancellationToken);

        run.Succeed(new SyncRunCounts(10, 2, 1, 3, 0), Start.AddMinutes(4));

        await store.SaveAsync(run, TestContext.Current.CancellationToken);

        using var reader = CreateContext();
        var stored = await reader.SyncRuns
            .AsNoTracking()
            .SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SyncRunStatus.Succeeded, stored.Status);
        Assert.Equal(10, stored.Created);
        Assert.Equal(2, stored.Updated);
        Assert.Equal(1, stored.Closed);
        Assert.Equal(3, stored.PagesRead);
        Assert.Equal(Start.AddMinutes(4), stored.FinishedAt);
    }

    /// <summary>
    /// A fresh context has never seen the instance, so the store has to decide insert-or-update
    /// from the change tracker without turning the insert into a no-op.
    /// </summary>
    [Fact]
    public async Task Save_Inserts_ARoundItHasNeverSeen_EvenAcrossContexts()
    {
        var first = SyncRun.Start(Start);
        var second = SyncRun.Start(Start.AddHours(12));

        using (var context = CreateContext())
        {
            await new SyncRunStore(context).SaveAsync(first, TestContext.Current.CancellationToken);
        }

        using (var context = CreateContext())
        {
            await new SyncRunStore(context).SaveAsync(second, TestContext.Current.CancellationToken);
        }

        using var reader = CreateContext();
        Assert.Equal(2, await reader.SyncRuns.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Save_Records_TheReason_ForAFailedRound()
    {
        var run = SyncRun.Start(Start);
        run.Fail("RateLimited", new SyncRunCounts(50, 0, 0, 1, 2), Start.AddMinutes(1));

        using var context = CreateContext();
        await new SyncRunStore(context).SaveAsync(run, TestContext.Current.CancellationToken);

        using var reader = CreateContext();
        var stored = await reader.SyncRuns
            .AsNoTracking()
            .SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SyncRunStatus.Failed, stored.Status);
        Assert.Equal("RateLimited", stored.Error);
        Assert.Equal(2, stored.Rejected);
    }

    [Fact]
    public async Task Save_Rejects_ANullRound()
    {
        using var context = CreateContext();

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => new SyncRunStore(context).SaveAsync(null!, TestContext.Current.CancellationToken));
    }

    private AppDbContext CreateContext() => new(_options, new TestCurrentUser { Id = null });
}
