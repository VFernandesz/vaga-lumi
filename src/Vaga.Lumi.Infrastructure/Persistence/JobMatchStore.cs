using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Matching;
using Vaga.Lumi.Domain.Matching;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// Persists the current user's scores.
/// </summary>
internal sealed class JobMatchStore : IJobMatchStore
{
    private readonly AppDbContext _context;

    public JobMatchStore(AppDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _context = context;
    }

    /// <summary>
    /// Inserts or updates a batch of scores, matching on the job.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One query for the batch rather than one per job, as in <see cref="JobCatalogStore"/>: a
    /// round trip per job to a database in another container is what a recalculation would spend
    /// nearly all of its time on.
    /// </para>
    /// <para>
    /// The read is tracked, which is the point here — the rows are about to be compared, changed
    /// and saved. It is also scoped: no <c>Where</c> on the owner, because the global query filter
    /// has already applied one, and the ownership check in
    /// <see cref="AppDbContext.SaveChangesAsync(CancellationToken)"/> covers the write.
    /// </para>
    /// </remarks>
    public async Task<JobMatchCounts> UpsertAsync(
        IReadOnlyList<ScoredJob> scores,
        DateTimeOffset computedAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scores);

        if (scores.Count == 0)
        {
            return default;
        }

        var owner = CurrentOwner();
        var jobIds = scores.Select(score => score.JobId).Distinct().ToArray();

        var existing = await _context.JobMatches
            .Where(match => jobIds.Contains(match.JobId))
            .ToDictionaryAsync(match => match.JobId, cancellationToken)
            .ConfigureAwait(false);

        var created = 0;
        var updated = 0;
        var unchanged = 0;

        foreach (var scored in scores)
        {
            if (existing.TryGetValue(scored.JobId, out var match))
            {
                if (match.Update(scored.Score, computedAt))
                {
                    updated++;
                }
                else
                {
                    unchanged++;
                }

                continue;
            }

            _context.JobMatches.Add(JobMatch.For(owner, scored.JobId, scored.Score, computedAt));
            created++;
        }

        if (created + updated > 0)
        {
            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return new JobMatchCounts(created, updated, unchanged);
    }

    /// <summary>
    /// The user the scores belong to.
    /// </summary>
    /// <remarks>
    /// Needed on insert, and read before anything is written so a recalculation without an identity
    /// fails on its first batch rather than after reading the whole catalogue. An existing row
    /// already carries its owner, and the context refuses to save one belonging to anybody else.
    /// </remarks>
    private Guid CurrentOwner() =>
        _context.CurrentUserId
        ?? throw new InvalidOperationException(
            "Job matches cannot be read or written without an authenticated user.");
}
