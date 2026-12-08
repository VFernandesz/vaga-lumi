using Vaga.Lumi.Application.Matching;

namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// What one batch of scores changed.
/// </summary>
/// <param name="Created">Jobs scored for the first time.</param>
/// <param name="Updated">Jobs whose score moved.</param>
/// <param name="Unchanged">
/// Jobs whose score came out identical. Counted rather than ignored, because this is the number
/// that says the recalculation is idempotent — a second pass over an unchanged catalogue should
/// report everything here and nothing above.
/// </param>
public readonly record struct JobMatchCounts(int Created, int Updated, int Unchanged)
{
    public int Total => Created + Updated + Unchanged;
}

/// <summary>
/// The current user's stored scores.
/// </summary>
/// <remarks>
/// Scoped to the signed-in user by the persistence layer, never by a parameter — like
/// <see cref="IProfileStore"/>, and for the same reason: a port that took a user id would make
/// every caller a place where the wrong one could be passed. The background recalculation opens a
/// scope per user instead.
/// </remarks>
public interface IJobMatchStore
{
    /// <summary>
    /// Inserts or updates the current user's score for each job in the batch.
    /// </summary>
    /// <param name="scores">The jobs and what they scored.</param>
    /// <param name="computedAt">
    /// What to record on the rows this call actually changes. A row whose score came out the same
    /// keeps the timestamp it had, so it goes on meaning "when this score last moved".
    /// </param>
    /// <param name="cancellationToken">Cancellation.</param>
    public Task<JobMatchCounts> UpsertAsync(
        IReadOnlyList<ScoredJob> scores,
        DateTimeOffset computedAt,
        CancellationToken cancellationToken);
}
