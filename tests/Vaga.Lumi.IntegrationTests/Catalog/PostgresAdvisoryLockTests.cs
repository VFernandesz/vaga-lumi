using Microsoft.Extensions.Logging.Abstractions;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.IntegrationTests.Catalog;

/// <summary>
/// The lock that keeps two instances from syncing the same catalogue at once.
/// </summary>
/// <remarks>
/// Against a real PostgreSQL, because there is nothing to test otherwise: the whole mechanism is
/// <c>pg_try_advisory_lock</c> and the session semantics around it. A fake would only confirm that
/// the test's own idea of a lock works.
/// </remarks>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresAdvisoryLockTests
{
    private readonly PostgresAdvisoryLock _lock;

    public PostgresAdvisoryLockTests(PostgresFixture postgres)
    {
        ArgumentNullException.ThrowIfNull(postgres);

        _lock = new PostgresAdvisoryLock(
            postgres.ConnectionString,
            NullLogger<PostgresAdvisoryLock>.Instance);
    }

    [Fact]
    public async Task Lock_IsGranted_WhenNobodyHoldsIt()
    {
        await using var held = await _lock.TryAcquireAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(held);
    }

    /// <summary>
    /// The point of the whole class. Two holders, one lock: the second is refused rather than
    /// queued, so the instance that lost the race skips its slot instead of running the same round
    /// immediately afterwards.
    /// </summary>
    [Fact]
    public async Task Lock_Refuses_ASecondHolder()
    {
        await using var first = await _lock.TryAcquireAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(first);

        var second = await _lock.TryAcquireAsync(TestContext.Current.CancellationToken);

        Assert.Null(second);
    }

    /// <summary>
    /// And it is released. Without this the second round of the day would be refused by the first,
    /// which is a deadlock that only shows up twelve hours after deployment.
    /// </summary>
    [Fact]
    public async Task Lock_IsReleased_WhenTheHandleIsDisposed()
    {
        var first = await _lock.TryAcquireAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(first);

        await first.DisposeAsync();

        await using var second = await _lock.TryAcquireAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(second);
    }

    /// <summary>
    /// The refusal costs nothing lasting: a round that could not take the lock has not left a
    /// session behind holding anything, so the next attempt is unaffected by how many were refused.
    /// </summary>
    [Fact]
    public async Task Lock_Leaves_NothingBehind_WhenItIsRefused()
    {
        await using (var first = await _lock.TryAcquireAsync(TestContext.Current.CancellationToken))
        {
            Assert.NotNull(first);

            for (var attempt = 0; attempt < 3; attempt++)
            {
                Assert.Null(await _lock.TryAcquireAsync(TestContext.Current.CancellationToken));
            }
        }

        await using var after = await _lock.TryAcquireAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(after);
    }
}
