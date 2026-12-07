namespace Vaga.Lumi.Domain.Catalog;

/// <summary>
/// How a sync round ended, or that it has not.
/// </summary>
public enum SyncRunStatus
{
    /// <summary>
    /// Started and not finished. A row left in this state is a round whose process died, which is
    /// the one failure mode a record written only at the end could never show.
    /// </summary>
    Running = 1,

    Succeeded = 2,

    Failed = 3,
}

/// <summary>
/// What a sync round did, for observability.
/// </summary>
/// <remarks>
/// <para>
/// Not <see cref="IUserOwned"/>, for the same reason <see cref="Job"/> is not: it records what
/// happened to a shared catalogue. `docs/PLAN.md` gives it no `UserId` either. If more than one
/// account ever syncs, this gains one.
/// </para>
/// <para>
/// <see cref="Error"/> holds a short, chosen label — an outcome name or an exception type name —
/// never a message from the provider or an exception's text. A sync round reads third-party content
/// by the megabyte, and an error column is exactly the sort of place where a stray fragment of it
/// would end up stored and then rendered.
/// </para>
/// </remarks>
public sealed class SyncRun
{
    public const int ErrorMaxLength = 128;

    private SyncRun()
    {
    }

    public Guid Id { get; private set; }

    public DateTimeOffset StartedAt { get; private set; }

    public DateTimeOffset? FinishedAt { get; private set; }

    public SyncRunStatus Status { get; private set; }

    /// <summary>Jobs this round inserted.</summary>
    public int Created { get; private set; }

    /// <summary>Jobs this round changed, not counting the fact that it saw them.</summary>
    public int Updated { get; private set; }

    /// <summary>Open jobs this round closed because the catalogue no longer lists them.</summary>
    public int Closed { get; private set; }

    /// <summary>Pages read from the provider. Zero on a round that failed on its first call.</summary>
    public int PagesRead { get; private set; }

    /// <summary>
    /// Catalogue entries the mapper refused. Non-zero is worth looking at: it is the first sign the
    /// provider's contract changed.
    /// </summary>
    public int Rejected { get; private set; }

    public string? Error { get; private set; }

    public static SyncRun Start(DateTimeOffset at) => new()
    {
        Id = Guid.CreateVersion7(),
        StartedAt = at,
        Status = SyncRunStatus.Running,
    };

    public void Succeed(SyncRunCounts counts, DateTimeOffset at)
    {
        Record(counts);

        Status = SyncRunStatus.Succeeded;
        FinishedAt = at;
        Error = null;
    }

    /// <summary>
    /// Ends the round as failed, keeping whatever it managed to do first.
    /// </summary>
    /// <param name="error">
    /// A short label, not a message. See the remarks on this type.
    /// </param>
    /// <param name="counts">What the round achieved before it failed.</param>
    /// <param name="at">When it ended.</param>
    public void Fail(string error, SyncRunCounts counts, DateTimeOffset at)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);

        Record(counts);

        Status = SyncRunStatus.Failed;
        FinishedAt = at;

        // Truncated rather than refused. A round that already failed must still be recorded, and an
        // over-long label is a caller's mistake that should not cost the only trace of what happened.
        Error = error.Length <= ErrorMaxLength ? error : error[..ErrorMaxLength];
    }

    private void Record(SyncRunCounts counts)
    {
        if (Status != SyncRunStatus.Running)
        {
            throw new InvalidOperationException("A sync round can only be finished once.");
        }

        Created = counts.Created;
        Updated = counts.Updated;
        Closed = counts.Closed;
        PagesRead = counts.PagesRead;
        Rejected = counts.Rejected;
    }
}

/// <summary>
/// What a round did, as plain numbers.
/// </summary>
public readonly record struct SyncRunCounts(
    int Created,
    int Updated,
    int Closed,
    int PagesRead,
    int Rejected);
