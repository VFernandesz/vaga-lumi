using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Tailoring;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// Who has a generation waiting. The one cross-user read in the tailoring path.
/// </summary>
/// <remarks>
/// It ignores the query filter on purpose and returns only user ids — no document, no job, nothing
/// personal — so that everything after it runs in a scope declared as that one person, with the
/// filter back on.
/// </remarks>
internal sealed class TailoringTargets : ITailoringTargets
{
    private readonly AppDbContext _context;

    public TailoringTargets(AppDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _context = context;
    }

    public async Task<IReadOnlyList<Guid>> ListUserIdsWithPendingAsync(
        CancellationToken cancellationToken)
    {
        // Ordered, for the reason CatalogSyncTargets gives: a pass that stops early resumes on the
        // same account rather than on whichever one a DISTINCT happened to hash first.
        var ids = await _context.TailoredResumes
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(tailored => tailored.Status == TailoringStatus.Pending)
            .Select(tailored => tailored.UserId)
            .Distinct()
            .OrderBy(id => id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return ids;
    }
}
