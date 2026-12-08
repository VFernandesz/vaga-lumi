using Vaga.Lumi.Domain.Catalog;

namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// What one page of upserts changed.
/// </summary>
/// <param name="Created">Jobs inserted.</param>
/// <param name="Updated">
/// Jobs whose catalogue data changed. Seeing a job again is not a change: a round touches every job
/// it reads, so counting that would report the whole catalogue as updated every time.
/// </param>
public readonly record struct JobUpsertCounts(int Created, int Updated);

/// <summary>
/// The local copy of the provider's catalogue.
/// </summary>
public interface IJobCatalogStore
{
    /// <summary>
    /// Inserts or updates each job, matching on <see cref="Job.Slug"/>.
    /// </summary>
    /// <param name="jobs">The page, as the catalogue reported it.</param>
    /// <param name="seenAt">
    /// The round's start time, written to every row this call touches. The round's start rather
    /// than the moment of the write, so that "everything not seen in this round" stays an exact
    /// comparison instead of a race against a clock ticking mid-round.
    /// </param>
    /// <param name="cancellationToken">Cancellation.</param>
    public Task<JobUpsertCounts> UpsertAsync(
        IReadOnlyList<CatalogJob> jobs,
        DateTimeOffset seenAt,
        CancellationToken cancellationToken);

    /// <summary>
    /// Closes every open job that the current round did not see.
    /// </summary>
    /// <param name="seenAt">The round's start time, the same value passed to <see cref="UpsertAsync"/>.</param>
    /// <param name="closedAt">What to record as the closing time.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>How many jobs were closed.</returns>
    /// <remarks>
    /// This is the destructive half of a sync, and the caller must only reach it after reading the
    /// whole catalogue: an incomplete round that called this would close every job it had not got to
    /// yet. Nothing is deleted either way — a closed job keeps its applications and its history.
    /// </remarks>
    public Task<int> CloseJobsNotSeenAsync(
        DateTimeOffset seenAt,
        DateTimeOffset closedAt,
        CancellationToken cancellationToken);

    /// <summary>
    /// Reads the next batch of jobs, ordered by id.
    /// </summary>
    /// <param name="after">
    /// The id the previous batch ended on, or <see langword="null"/> to start. Keyset paging rather
    /// than an offset: a recalculation has to see every job exactly once, and <c>SKIP</c> shifts
    /// under a sync round inserting rows while it reads.
    /// </param>
    /// <param name="take">How many at most. The caller's batch size.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>
    /// The batch, which is shorter than <paramref name="take"/> only at the end of the table.
    /// </returns>
    /// <remarks>
    /// Every job, open or closed. A closed job keeps its score because somebody may have applied to
    /// it and the pipeline still shows it; skipping them would leave rows whose score belongs to an
    /// older rule with nothing to ever bring them forward.
    /// </remarks>
    public Task<IReadOnlyList<Job>> ListBatchAsync(
        Guid? after,
        int take,
        CancellationToken cancellationToken);
}
