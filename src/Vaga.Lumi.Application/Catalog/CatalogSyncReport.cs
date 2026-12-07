using Vaga.Lumi.Domain.Catalog;

namespace Vaga.Lumi.Application.Catalog;

/// <summary>
/// What a sync round did, handed back to whoever started it.
/// </summary>
/// <remarks>
/// The same figures the round wrote to its <see cref="SyncRun"/> row, returned rather than looked
/// up again. The caller is the one with a logger — this layer has no package to log through, and a
/// use case that returns its outcome is easier to test than one that reports it as a side effect.
/// </remarks>
public sealed record CatalogSyncReport
{
    public required Guid RunId { get; init; }

    public required SyncRunStatus Status { get; init; }

    public SyncRunCounts Counts { get; init; }

    /// <summary>
    /// Why the round failed: an outcome name or an exception type name, never a message. Null on a
    /// round that succeeded.
    /// </summary>
    public string? Error { get; init; }

    /// <summary>
    /// How long to wait before trying again, when the provider or the local call budget said so.
    /// Advisory: the scheduler decides whether to honour it or wait for the next slot.
    /// </summary>
    public TimeSpan? RetryAfter { get; init; }

    public bool IsSuccess => Status == SyncRunStatus.Succeeded;
}
