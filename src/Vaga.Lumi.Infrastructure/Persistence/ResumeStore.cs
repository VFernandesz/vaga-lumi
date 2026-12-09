using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Resumes;
using Vaga.Lumi.Domain.Resumes;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// The current user's base résumé, read and appended to.
/// </summary>
/// <remarks>
/// Scoped by the context's global query filter, never by a parameter. The writes read the current
/// version through the same filtered set, so a version number is only ever computed from rows the
/// signed-in user owns.
/// </remarks>
internal sealed class ResumeStore : IResumeStore
{
    private readonly AppDbContext _context;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _time;

    public ResumeStore(AppDbContext context, ICurrentUser currentUser, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(time);

        _context = context;
        _currentUser = currentUser;
        _time = time;
    }

    public Task<ResumeVersion?> GetCurrentAsync(CancellationToken cancellationToken) =>
        Newest().AsNoTracking().FirstOrDefaultAsync(cancellationToken);

    public Task<ResumeVersion?> GetAsync(int version, CancellationToken cancellationToken) =>
        version < ResumeVersion.FirstVersion
            // Not a query. A number below the first version cannot name a row, and asking the
            // database to prove it is a round trip for an answer the type already gives.
            ? Task.FromResult<ResumeVersion?>(null)
            : _context.ResumeVersions
                .AsNoTracking()
                .FirstOrDefaultAsync(resume => resume.Version == version, cancellationToken);

    public async Task<ResumeHistory> ListAsync(
        ResumeHistoryQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var rows = _context.ResumeVersions.AsNoTracking();

        var total = await rows.CountAsync(cancellationToken).ConfigureAwait(false);

        if (total == 0)
        {
            return ResumeHistory.Empty(query);
        }

        // The newest version is the highest number, which is also the newest row — but the order
        // is on the number rather than on the timestamp, because the number is what the screen
        // shows and what the next page has to continue from. Two rows cannot share one.
        var page = await rows
            .OrderByDescending(resume => resume.Version)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(resume => new
            {
                resume.Version,
                resume.Document.Header.FullName,
                resume.Document.Header.Headline,
                ExperienceCount = resume.Document.Experience.Count,
                SkillCount = resume.Document.Skills.Count,
                resume.CreatedAt,
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var current = await rows
            .MaxAsync(resume => resume.Version, cancellationToken)
            .ConfigureAwait(false);

        return new ResumeHistory(
            [
                .. page.Select(row => new ResumeSummary(
                    row.Version,
                    row.FullName,
                    row.Headline,
                    row.ExperienceCount,
                    row.SkillCount,
                    row.Version == current,
                    row.CreatedAt)),
            ],
            total,
            query.Page,
            query.PageSize);
    }

    public async Task<ResumeSaved> SaveAsync(
        ResumeDocument document,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);

        // Tracked, unlike the reads: when the document is unchanged this instance is what gets
        // returned, and returning a no-tracking copy would be fine — but the next version is built
        // from it, and Next() reading a detached row is one fewer thing to reason about than a
        // detached row being saved by accident.
        var current = await Newest().FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        if (current is not null && current.Document.Equals(document))
        {
            // The same résumé is not a new version. A screen that submitted without editing, or a
            // double-clicked save, must not fill the history with identical rows — and the next
            // change generates a PDF per version, where one per button press would be a bill.
            return new ResumeSaved(current, Changed: false);
        }

        var now = _time.GetUtcNow();

        var next = current is null
            ? ResumeVersion.First(Owner(), document, now)
            : current.Next(document, now);

        _context.ResumeVersions.Add(next);

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new ResumeSaved(next, Changed: true);
    }

    /// <summary>The user's versions, newest first.</summary>
    private IQueryable<ResumeVersion> Newest() =>
        _context.ResumeVersions.OrderByDescending(resume => resume.Version);

    /// <summary>
    /// Who the new row belongs to.
    /// </summary>
    /// <remarks>
    /// Only needed for the very first version: every later one takes its owner from the version it
    /// follows, which cannot be another user's because it was read through the owner filter.
    /// </remarks>
    private Guid Owner() =>
        _currentUser.Id
        ?? throw new InvalidOperationException("A résumé cannot be saved without a signed-in user.");
}
