using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Application.Jobs;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Interests;
using Vaga.Lumi.Domain.Matching;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// One job as one reader sees it.
/// </summary>
internal sealed class JobDetailStore : IJobDetailStore
{
    private readonly AppDbContext _context;

    public JobDetailStore(AppDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _context = context;
    }

    /// <summary>
    /// The job with this slug, with the current user's score beside it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The same left join the list uses, and for the same reason: a job nobody has scored is still
    /// a job, and an inner join would turn "you have no profile yet" into "no such job". The score
    /// side carries the global query filter, so it is this reader's row or none.
    /// </para>
    /// <para>
    /// <c>SingleOrDefault</c> rather than <c>FirstOrDefault</c>, because two rows here would mean a
    /// broken uniqueness guarantee — the unique index on <c>Slug</c>, or the one on
    /// <c>(UserId, JobId)</c> — and a page that quietly picked one of them would hide it.
    /// </para>
    /// </remarks>
    public async Task<JobDetail?> FindAsync(string slug, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);

        var row = await (
            from job in _context.Jobs.AsNoTracking()
            where job.Slug == slug
            join match in _context.JobMatches on job.Id equals match.JobId into scored
            from match in scored.DefaultIfEmpty()
            join interest in _context.JobInterests on job.Id equals interest.JobId into decided
            from interest in decided.DefaultIfEmpty()
            select new Row { Job = job, Match = match, Interest = interest })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (row is null)
        {
            return null;
        }

        var history = row.Interest is null
            ? []
            : await ReadHistoryAsync(row.Interest.Id, cancellationToken).ConfigureAwait(false);

        return Describe(row.Job, row.Match, row.Interest, history);
    }

    /// <summary>
    /// The newest rows of one process's history.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A second query rather than a join, because the first one returns a single row and joining a
    /// history onto it would repeat the advert — which may be two hundred kilobytes — once per
    /// event. It runs only when there is an interest row to have a history, so a page about a job
    /// nobody has touched costs nothing.
    /// </para>
    /// <para>
    /// Not filtered by owner here, and it does not need to be: the interest row it is keyed on
    /// came back through the global filter, and the events carry the same filter themselves.
    /// Both halves are tested in <c>JobDetailStoreTests</c>.
    /// </para>
    /// </remarks>
    private async Task<IReadOnlyList<PipelineEventView>> ReadHistoryAsync(
        Guid interestId,
        CancellationToken cancellationToken) =>
        await _context.JobInterestEvents
            .AsNoTracking()
            .Where(row => row.JobInterestId == interestId)
            .OrderByDescending(row => row.OccurredAt)
            .ThenByDescending(row => row.Id)
            .Take(JobDetail.MaxEvents)
            .Select(row => new PipelineEventView(
                row.Kind,
                row.FromStage,
                row.ToStage,
                row.Outcome,
                row.Note,
                row.OccurredAt))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    private static JobDetail Describe(
        Job job,
        JobMatch? match,
        JobInterest? interest,
        IReadOnlyList<PipelineEventView> history)
    {
        return new JobDetail
        {
            Slug = job.Slug,
            Title = job.Title,
            CompanyName = job.CompanyName,
            CompanySlug = job.CompanySlug,
            Location = job.Location,
            HiringInBrazil = job.HiringInBrazil,
            IsRemote = job.IsRemote,
            WorkMode = job.WorkMode,
            RemoteVerified = job.RemoteVerified,
            Seniority = job.Seniority,

            // The scorer's own reading of the three tag lists, so the requirements a reader sees are
            // the ones the number was computed from rather than a second opinion about them.
            Skills = [.. JobScorer.RequirementsOf(job).Select(Describe)],
            HiringModels = job.HiringModels,
            Status = job.Status,
            PublishedAt = job.PublishedAt,
            ClosedAt = job.ClosedAt,
            SourceUrl = job.SourceUrl,
            ApplyUrl = job.ApplyUrl,

            // Untrusted, and deliberately handed on as it was stored: JobReader sanitises.
            DescriptionMarkdown = job.DescriptionMarkdown,
            Match = match is null ? null : Describe(match),

            // A hidden job is still readable by its URL. Hiding takes it out of the list, which is
            // where it got in the way; a link in a message or an open tab has to keep working, and the
            // page is where unhiding it is offered.
            Interest = interest is null
                ? JobInterestState.None(job.Slug)
                : JobInterestState.Of(job.Slug, interest),
            Events = history,
        };
    }

    private static MatchDetail Describe(JobMatch match) => new()
    {
        Value = match.Value,
        SkillsScore = match.SkillsScore,
        SeniorityAdjustment = match.SeniorityAdjustment,
        HiringModelAdjustment = match.HiringModelAdjustment,
        SkillsUnknown = match.SkillsUnknown,
        AlgorithmVersion = match.AlgorithmVersion,
        ComputedAt = match.ComputedAt,
        Matched = [.. match.Score.Matched.Select(Describe)],
        Missing = [.. match.Score.Missing.Select(Describe)],
    };

    private static JobSkill Describe(ScoredSkill skill) => new(skill.Name, skill.Importance);

    /// <summary>
    /// A job with this reader's score and decision beside it, either of which may be absent.
    /// </summary>
    private sealed class Row
    {
        public required Job Job { get; init; }

        public JobMatch? Match { get; init; }

        public JobInterest? Interest { get; init; }
    }
}
