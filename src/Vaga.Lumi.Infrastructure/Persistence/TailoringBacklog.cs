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

    public TailoringBacklog(AppDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _context = context;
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
            select new { Tailored = tailored, job.SkillKeys, job.Title, job.DescriptionMarkdown })
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return [.. rows.Select(row => new PendingTailoring(row.Tailored, row.SkillKeys, row.Title, AdvertText(row.DescriptionMarkdown)))];
    }

    /// <summary>
    /// The advert as plain text for a prompt: markup is noise to a model and tokens on a bill. Cut
    /// here rather than in the prompt so that an advert of 200,000 characters is not carried around
    /// in full to have most of it thrown away.
    /// </summary>
    private static string? AdvertText(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return null;
        }

        var text = Markdig.Markdown.ToPlainText(markdown).Trim();

        return text.Length > TailoringPrompt.AdvertMaxLength ? text[..TailoringPrompt.AdvertMaxLength] : text;
    }

    public Task SaveAsync(CancellationToken cancellationToken) =>
        _context.SaveChangesAsync(cancellationToken);
}
