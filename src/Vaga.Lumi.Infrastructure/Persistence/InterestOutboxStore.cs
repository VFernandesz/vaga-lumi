using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Interests;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// The current user's decisions that still have to reach the provider.
/// </summary>
internal sealed class InterestOutboxStore : IInterestOutbox
{
    private readonly AppDbContext _context;
    private readonly TimeProvider _time;

    public InterestOutboxStore(AppDbContext context, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(time);

        _context = context;
        _time = time;
    }

    /// <summary>
    /// Reads the batch that is due, joined to the slug the provider knows each job by.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Tracked, unlike every other read in this file's neighbours. The caller applies the domain's
    /// own methods to these rows and asks for one save, which keeps the rule about what a failure
    /// means in the entity instead of spread over an update statement — and keeps the whole pass
    /// to a single round trip at the end.
    /// </para>
    /// <para>
    /// Filtered by the context, not by a parameter: the global query filter puts the owner on the
    /// interest side of the join. <c>Jobs</c> carries no filter because it has no owner — the same
    /// slug is the same job for everybody — which is exactly how <see cref="JobListStore"/> and
    /// <see cref="JobDetailStore"/> read the pair.
    /// </para>
    /// <para>
    /// An inner join, deliberately, where those two use a left one. There is no interest without
    /// its job: the foreign key cascades, so a job leaving the catalogue takes the decision with
    /// it, and a row that somehow had no job would have no slug to deliver anyway.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<DueInterestDelivery>> ListDueAsync(
        int limit,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        var now = _time.GetUtcNow();

        var rows = await (
            from interest in _context.JobInterests
            join job in _context.Jobs on interest.JobId equals job.Id
            where interest.DeliveryDueAt != null && interest.DeliveryDueAt <= now
            // Oldest first, so a backlog drains in the order it formed. The id breaks ties, which
            // happens whenever two decisions were made in the same pass: without it the order is
            // whatever the plan produces, and a batch limit would keep returning a different
            // arbitrary half.
            orderby interest.DeliveryDueAt, interest.Id
            select new { Interest = interest, job.Slug })
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return [.. rows.Select(row => new DueInterestDelivery(row.Interest, row.Slug))];
    }

    public Task SaveAsync(CancellationToken cancellationToken) =>
        _context.SaveChangesAsync(cancellationToken);
}
