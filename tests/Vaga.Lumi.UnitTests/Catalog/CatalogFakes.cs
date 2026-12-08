using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Rebase;
using Vaga.Lumi.Domain.Catalog;

namespace Vaga.Lumi.UnitTests.Catalog;

/// <summary>
/// A catalogue that answers from a script, recording which pages were asked for.
/// </summary>
internal sealed class FakeCatalogSource : ICatalogSource
{
    private readonly Func<int, RebaseCatalogResult> _respond;

    public FakeCatalogSource(Func<int, RebaseCatalogResult> respond) => _respond = respond;

    public List<int> RequestedPages { get; } = [];

    public Task<RebaseCatalogResult> GetJobsAsync(
        RebaseJobQuery query,
        CancellationToken cancellationToken)
    {
        RequestedPages.Add(query.Page);

        return Task.FromResult(_respond(query.Page));
    }
}

/// <summary>
/// A catalogue store that counts what it was asked to do.
/// </summary>
/// <remarks>
/// Every job is reported as created, which keeps the arithmetic in the tests obvious: the
/// insert-versus-update decision belongs to the real store and is tested against a real database,
/// not here.
/// </remarks>
internal sealed class FakeJobCatalogStore : IJobCatalogStore
{
    public List<CatalogJob> Upserted { get; } = [];

    /// <summary>The <c>seenAt</c> each upsert was given, to prove every page shares one value.</summary>
    public List<DateTimeOffset> SeenAtPerCall { get; } = [];

    public int CloseCalls { get; private set; }

    public DateTimeOffset? ClosedForSeenAt { get; private set; }

    /// <summary>What <see cref="CloseJobsNotSeenAsync"/> should report having closed.</summary>
    public int ClosesToReport { get; set; }

    public Task<JobUpsertCounts> UpsertAsync(
        IReadOnlyList<CatalogJob> jobs,
        DateTimeOffset seenAt,
        CancellationToken cancellationToken)
    {
        Upserted.AddRange(jobs);
        SeenAtPerCall.Add(seenAt);

        return Task.FromResult(new JobUpsertCounts(jobs.Count, 0));
    }

    public Task<int> CloseJobsNotSeenAsync(
        DateTimeOffset seenAt,
        DateTimeOffset closedAt,
        CancellationToken cancellationToken)
    {
        CloseCalls++;
        ClosedForSeenAt = seenAt;

        return Task.FromResult(ClosesToReport);
    }

    /// <summary>
    /// Not part of a sync round. A sync writes the catalogue; reading it back in batches is what
    /// the recalculation does, and <c>FakeJobCatalogue</c> in the matching tests stands in for it
    /// there.
    /// </summary>
    public Task<IReadOnlyList<Job>> ListBatchAsync(
        Guid? after,
        int take,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException("A sync round does not read the catalogue back.");
}

/// <summary>
/// Records every state a run was saved in, so a test can see the round was written before it ran
/// and not only after.
/// </summary>
internal sealed class RecordingSyncRunStore : ISyncRunStore
{
    public List<SyncRunStatus> SavedStatuses { get; } = [];

    public SyncRun? Last { get; private set; }

    public Task SaveAsync(SyncRun run, CancellationToken cancellationToken)
    {
        SavedStatuses.Add(run.Status);
        Last = run;

        return Task.CompletedTask;
    }
}

/// <summary>
/// A clock that moves on every reading.
/// </summary>
/// <remarks>
/// Deliberately not frozen. A round reads the clock several times, and a frozen clock would make
/// "every page was written with the round's start time" true by accident.
/// </remarks>
internal sealed class AdvancingTimeProvider : TimeProvider
{
    private readonly TimeSpan _step;
    private DateTimeOffset _now;

    public AdvancingTimeProvider(DateTimeOffset start, TimeSpan step)
    {
        _now = start;
        _step = step;
    }

    public override DateTimeOffset GetUtcNow()
    {
        var now = _now;
        _now = _now.Add(_step);

        return now;
    }
}
