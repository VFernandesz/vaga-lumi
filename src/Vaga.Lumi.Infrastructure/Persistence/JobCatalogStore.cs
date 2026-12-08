using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Catalog;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// The local catalogue, written by the sync.
/// </summary>
internal sealed class JobCatalogStore : IJobCatalogStore
{
    private readonly AppDbContext _context;

    public JobCatalogStore(AppDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
    }

    /// <summary>
    /// Inserts or updates a page of jobs, matching on the slug.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One query for the whole page rather than one per job: fifty round trips against a database
    /// in another container is most of what a sync round would spend its time on.
    /// </para>
    /// <para>
    /// The read is tracked, unlike most reads in this codebase. That is the point here — the rows
    /// are about to be changed and saved, so the change tracker is doing the work it exists for.
    /// </para>
    /// </remarks>
    public async Task<JobUpsertCounts> UpsertAsync(
        IReadOnlyList<CatalogJob> jobs,
        DateTimeOffset seenAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jobs);

        if (jobs.Count == 0)
        {
            return default;
        }

        var incoming = Deduplicate(jobs);
        var slugs = incoming.Select(job => job.Slug).ToArray();

        var existing = await _context.Jobs
            .Where(job => slugs.Contains(job.Slug))
            .ToDictionaryAsync(job => job.Slug, StringComparer.Ordinal, cancellationToken)
            .ConfigureAwait(false);

        var created = 0;
        var updated = 0;

        foreach (var source in incoming)
        {
            if (existing.TryGetValue(source.Slug, out var job))
            {
                if (job.Refresh(source, seenAt))
                {
                    updated++;
                }

                continue;
            }

            _context.Jobs.Add(Job.FromCatalog(source, seenAt));
            created++;
        }

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new JobUpsertCounts(created, updated);
    }

    /// <summary>
    /// Closes every open job the current round did not see.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A single statement rather than loading the rows. A catalogue sweep that lost a thousand jobs
    /// would otherwise materialise a thousand entities to set two columns on each.
    /// </para>
    /// <para>
    /// That bypasses the change tracker, and with it the ownership check in
    /// <see cref="AppDbContext.SaveChangesAsync(CancellationToken)"/>. Safe here, and only here,
    /// because <see cref="Job"/> is not personal: there is no owner to check, no global query filter
    /// to be skipped, and nothing user-scoped this statement could reach past. It would not be safe
    /// against a table that had one.
    /// </para>
    /// <para>
    /// Strictly less than <paramref name="seenAt"/>: every job the round saw was written with
    /// exactly that value, so the comparison excludes them without needing a second list.
    /// </para>
    /// </remarks>
    public Task<int> CloseJobsNotSeenAsync(
        DateTimeOffset seenAt,
        DateTimeOffset closedAt,
        CancellationToken cancellationToken) =>
        _context.Jobs
            .Where(job => job.Status == JobStatus.Open && job.LastSeenAt < seenAt)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(job => job.Status, JobStatus.Closed)
                    .SetProperty(job => job.ClosedAt, closedAt),
                cancellationToken);

    /// <summary>
    /// Reads the next batch of jobs, ordered by id.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Untracked, and the only read in this class that is. The caller scores these and throws them
    /// away; tracking them would keep every advert's Markdown alive in the change tracker for the
    /// length of a recalculation, and offer to save rows nothing intends to change.
    /// </para>
    /// <para>
    /// Keyset paging on the primary key, so the walk is index-ordered and stable while a sync round
    /// inserts underneath it. The ids are version 7, so the order is also the order the rows were
    /// first seen in — not relied upon, but it makes a batch legible in a log.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<Job>> ListBatchAsync(
        Guid? after,
        int take,
        CancellationToken cancellationToken)
    {
        if (take <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(take), take, "A batch needs a size.");
        }

        var jobs = await _context.Jobs
            .AsNoTracking()
            .Where(job => after == null || job.Id > after)
            .OrderBy(job => job.Id)
            .Take(take)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return jobs;
    }

    /// <summary>
    /// Keeps the last entry for each slug.
    /// </summary>
    /// <remarks>
    /// The provider should not send the same slug twice on one page, and in practice does not. If
    /// it ever did, the loop above would look the slug up before either copy was saved, miss it
    /// both times, and insert two rows — which the unique index would reject, failing the whole
    /// page over a duplicate the sync could simply have collapsed.
    /// </remarks>
    private static List<CatalogJob> Deduplicate(IReadOnlyList<CatalogJob> jobs)
    {
        var bySlug = new Dictionary<string, CatalogJob>(jobs.Count, StringComparer.Ordinal);

        foreach (var job in jobs)
        {
            bySlug[job.Slug] = job;
        }

        return [.. bySlug.Values];
    }
}
