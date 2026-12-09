using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// Finds whose decisions are waiting to go out.
/// </summary>
/// <remarks>
/// <para>
/// The second query in the application that skips the global query filter, and it is written to
/// the same rule as <see cref="CatalogSyncTargets"/>: a background pass has no signed-in user, so
/// the filter would scope it to nobody and the worker would find nothing to deliver, for ever.
/// </para>
/// <para>
/// What makes the exception safe is how little it reads. The projection is
/// <see cref="JobInterest.UserId"/> alone — not a job id, not a slug, nothing that says which jobs
/// somebody is hiding — and the ids it returns are used only to open one scope per user, where the
/// filter applies again to everything that follows. The filter is skipped to decide who to become,
/// never to read across users.
/// </para>
/// <para>
/// Internal and in the persistence layer. Nothing a request can reach has a reason to ask it.
/// </para>
/// </remarks>
internal sealed class InterestOutboxTargets : IInterestOutboxTargets
{
    private readonly AppDbContext _context;
    private readonly TimeProvider _time;

    public InterestOutboxTargets(AppDbContext context, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(time);

        _context = context;
        _time = time;
    }

    public async Task<IReadOnlyList<Guid>> ListUserIdsWithDueDeliveriesAsync(
        CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();

        // Ordered explicitly so the sequence is a contract rather than a side effect of the plan,
        // for the reason CatalogSyncTargets gives: a pass that stops early — a provider that is
        // down, a host shutting down — should resume on the same account rather than on whichever
        // one a DISTINCT happened to hash first.
        var ids = await _context.JobInterests
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(interest => interest.DeliveryDueAt != null && interest.DeliveryDueAt <= now)
            .Select(interest => interest.UserId)
            .Distinct()
            .OrderBy(id => id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return ids;
    }
}
