using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Interests;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Persistence;
using Vaga.Lumi.IntegrationTests.Persistence;

namespace Vaga.Lumi.IntegrationTests.Interests;

/// <summary>
/// The queue the delivery worker reads: what is due, in what order, for whom, and under which
/// name the provider knows it.
/// </summary>
/// <remarks>
/// Against a real PostgreSQL because every claim here is about the query rather than about the
/// entity: the partial index it relies on, the join that supplies the slug, and the owner filter
/// that makes one account's backlog invisible to another's pass. The entity's own rules are unit
/// tested without a database.
/// </remarks>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class InterestOutboxStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private readonly DbContextOptions<AppDbContext> _options;

    public InterestOutboxStoreTests(PostgresFixture postgres)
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
        // A tailored resume holds its job by a restrictive key, so it goes first.
        await context.TailoredResumes
            .IgnoreQueryFilters()
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        await context.Jobs.ExecuteDeleteAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_HiddenJob_IsDueWithItsSlug()
    {
        var reader = await SeedUserAsync();
        await HideAsync(reader, "dotnet-dev");

        var due = await ListDueAsync(reader);

        var row = Assert.Single(due);
        Assert.Equal("dotnet-dev", row.Slug);
        Assert.True(row.Interest.Hidden);
        Assert.True(row.Interest.DeliveryPending);
    }

    /// <summary>
    /// A followed job is due with its slug too, and the row the worker gets back says which half
    /// is behind. Both halves share one queue and one attempt counter, so a test that only ever
    /// queued a hide would never have exercised the other one.
    /// </summary>
    [Fact]
    public async Task A_FollowedJob_IsDueWithItsSlug()
    {
        var reader = await SeedUserAsync();
        await ApplyAsync(reader, "go-dev", JobInterestAction.Track);

        var due = await ListDueAsync(reader);

        var row = Assert.Single(due);
        Assert.Equal("go-dev", row.Slug);
        Assert.Equal(PipelineStage.Saved, row.Interest.Stage);
        Assert.True(row.Interest.StagePending);
        Assert.False(row.Interest.HiddenPending);
    }

    [Fact]
    public async Task A_DeliveredDecision_IsNotDueAgain()
    {
        var reader = await SeedUserAsync();
        await HideAsync(reader, "settled");

        await MutateAsync(reader, "settled", interest =>
            interest.RecordHiddenDelivered(hiddenAsSent: true, Now));

        Assert.Empty(await ListDueAsync(reader));
    }

    /// <summary>
    /// A decision waiting out a backoff is not due, or the backoff would be decoration.
    /// </summary>
    [Fact]
    public async Task A_DecisionWaitingOutAFailure_IsNotDueYet()
    {
        var reader = await SeedUserAsync();
        await HideAsync(reader, "later");

        await MutateAsync(reader, "later", interest => interest.RecordDeliveryFailure(
            JobInterestDeliveryFailure.Unavailable,
            Now,
            TimeSpan.FromMinutes(10)));

        Assert.Empty(await ListDueAsync(reader));
        Assert.Single(await ListDueAsync(reader, at: Now.AddMinutes(11)));
    }

    /// <summary>
    /// A decision given up on has no due time, so it must never come back round. The failure
    /// reaches a screen instead.
    /// </summary>
    [Fact]
    public async Task A_DecisionGivenUpOn_IsNeverDueAgain()
    {
        var reader = await SeedUserAsync();
        await HideAsync(reader, "gone");

        await MutateAsync(reader, "gone", interest => interest.RecordDeliveryFailure(
            JobInterestDeliveryFailure.JobUnknown,
            Now,
            retryIn: null));

        Assert.Empty(await ListDueAsync(reader, at: Now.AddYears(1)));
    }

    [Fact]
    public async Task The_OldestDecisionGoesFirst()
    {
        var reader = await SeedUserAsync();
        await HideAsync(reader, "second", at: Now.AddMinutes(2));
        await HideAsync(reader, "first", at: Now.AddMinutes(1));
        await HideAsync(reader, "third", at: Now.AddMinutes(3));

        var due = await ListDueAsync(reader, at: Now.AddHours(1));

        Assert.Equal(["first", "second", "third"], due.Select(row => row.Slug));
    }

    [Fact]
    public async Task The_BatchStopsAtTheLimit()
    {
        var reader = await SeedUserAsync();
        await HideAsync(reader, "a", at: Now.AddMinutes(1));
        await HideAsync(reader, "b", at: Now.AddMinutes(2));
        await HideAsync(reader, "c", at: Now.AddMinutes(3));

        var due = await ListDueAsync(reader, limit: 2, at: Now.AddHours(1));

        Assert.Equal(["a", "b"], due.Select(row => row.Slug));
    }

    /// <summary>
    /// The one that would let a worker deliver one person's decisions under another person's
    /// token. The filter is the context's, so a pass opened for the wrong account finds nothing
    /// rather than somebody else's backlog.
    /// </summary>
    [Fact]
    public async Task One_ReadersBacklog_IsInvisibleToAnother()
    {
        var mine = await SeedUserAsync();
        var theirs = await SeedUserAsync();

        await HideAsync(mine, "shared-job");

        Assert.Empty(await ListDueAsync(theirs));
        Assert.Single(await ListDueAsync(mine));
    }

    /// <summary>
    /// The cross-user question the worker asks before it opens any scope. It is the one query here
    /// that skips the owner filter, so it is also the one worth proving reads nothing but ids.
    /// </summary>
    [Fact]
    public async Task The_TargetsAre_EveryoneWithSomethingDue()
    {
        var waiting = await SeedUserAsync();
        var settled = await SeedUserAsync();
        var idle = await SeedUserAsync();

        await HideAsync(waiting, "one");
        await HideAsync(settled, "two");
        await MutateAsync(settled, "two", interest =>
            interest.RecordHiddenDelivered(hiddenAsSent: true, Now));

        using var context = CreateContext(null);
        var targets = await new InterestOutboxTargets(context, new FakeTimeProvider(Now))
            .ListUserIdsWithDueDeliveriesAsync(TestContext.Current.CancellationToken);

        Assert.Contains(waiting, targets);
        Assert.DoesNotContain(settled, targets);
        Assert.DoesNotContain(idle, targets);
    }

    /// <summary>
    /// The rows come back tracked, because the dispatcher applies the domain's own methods to them
    /// and asks for one save. A projection to a detached copy would lose every one of those
    /// changes silently.
    /// </summary>
    [Fact]
    public async Task What_TheDispatcherWrites_IsSaved()
    {
        var reader = await SeedUserAsync();
        await HideAsync(reader, "tracked-row");

        using (var context = CreateContext(reader))
        {
            var store = new InterestOutboxStore(context, new FakeTimeProvider(Now));
            var due = await store.ListDueAsync(10, TestContext.Current.CancellationToken);

            due[0].Interest.RecordHiddenDelivered(hiddenAsSent: true, Now.AddSeconds(1));

            await store.SaveAsync(TestContext.Current.CancellationToken);
        }

        Assert.Empty(await ListDueAsync(reader));
    }

    [Fact]
    public async Task A_LimitOfNothing_IsRefused()
    {
        using var context = CreateContext(Guid.NewGuid());
        var store = new InterestOutboxStore(context, new FakeTimeProvider(Now));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => store.ListDueAsync(0, TestContext.Current.CancellationToken));
    }

    private async Task<IReadOnlyList<Application.Interests.DueInterestDelivery>> ListDueAsync(
        Guid reader,
        int limit = 10,
        DateTimeOffset? at = null)
    {
        using var context = CreateContext(reader);

        return await new InterestOutboxStore(context, new FakeTimeProvider(at ?? Now))
            .ListDueAsync(limit, TestContext.Current.CancellationToken);
    }

    /// <summary>Hides a job through the store the API uses, so the queue is filled the real way.</summary>
    private Task HideAsync(Guid reader, string slug, DateTimeOffset? at = null) =>
        ApplyAsync(reader, slug, JobInterestAction.Hide, at);

    private async Task ApplyAsync(
        Guid reader,
        string slug,
        JobInterestAction action,
        DateTimeOffset? at = null)
    {
        await SeedJobAsync(slug);

        using var context = CreateContext(reader);

        await new JobInterestStore(context, new FakeTimeProvider(at ?? Now))
            .ApplyAsync(slug, action, TestContext.Current.CancellationToken);
    }

    /// <summary>Applies a delivery outcome to a stored row, the way a pass would.</summary>
    private async Task MutateAsync(Guid reader, string slug, Action<JobInterest> change)
    {
        using var context = CreateContext(reader);

        var interest = await context.JobInterests
            .Where(row => context.Jobs.Any(job => job.Id == row.JobId && job.Slug == slug))
            .SingleAsync(TestContext.Current.CancellationToken);

        change(interest);

        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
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

    private async Task SeedJobAsync(string slug)
    {
        using var context = CreateContext(null);

        if (await context.Jobs.AnyAsync(
            job => job.Slug == slug,
            TestContext.Current.CancellationToken))
        {
            return;
        }

        context.Jobs.Add(Job.FromCatalog(
            new CatalogJob { Slug = slug, Title = $"Job {slug}" },
            Now));

        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}
