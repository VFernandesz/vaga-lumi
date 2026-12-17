using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Tailoring;
using Vaga.Lumi.Domain.Tailoring;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// One person's pending generations, for the worker. Scoped to that person by the query filter,
/// under the identity the runner declares for the scope.
/// </summary>
internal sealed class TailoringBacklog : ITailoringBacklog
{
    private readonly AppDbContext _context;
    private readonly IMarkdownSanitizer _sanitizer;

    public TailoringBacklog(AppDbContext context, IMarkdownSanitizer sanitizer)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(sanitizer);

        _context = context;
        _sanitizer = sanitizer;
    }

    public async Task<IReadOnlyList<PendingTailoring>> ListPendingAsync(
        int limit,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        // Tracked: each row is completed or failed and saved by the dispatcher. The job's skills
        // are read now rather than at request time, which is the same moment for any backlog
        // measured in seconds, and the row keeps what it was tailored against once it is done.
        var rows = await (
            from tailored in _context.TailoredResumes
            join job in _context.Jobs on tailored.JobId equals job.Id
            where tailored.Status == TailoringStatus.Pending
            // Oldest first, the id breaking ties, for the reason the interest outbox gives: a
            // batch limit over an unstable order keeps returning a different arbitrary half.
            orderby tailored.RequestedAt, tailored.Id
            // A rules row never reads the advert: it is neither loaded nor converted for one.
            select new
            {
                Tailored = tailored,
                job.SkillKeys,
                job.Title,
                Advert = tailored.Method == TailoringMethod.Rules ? null : job.DescriptionMarkdown,
            })
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return [.. rows.Select(row => new PendingTailoring(
            row.Tailored,
            row.SkillKeys,
            row.Title,
            AdvertText.From(row.Advert, _sanitizer)))];
    }

    public Task SaveAsync(CancellationToken cancellationToken) =>
        _context.SaveChangesAsync(cancellationToken);
}
