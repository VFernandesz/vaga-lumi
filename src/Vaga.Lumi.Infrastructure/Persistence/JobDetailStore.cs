using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Jobs;
using Vaga.Lumi.Domain.Catalog;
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
            select new Row { Job = job, Match = match })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return row is null ? null : Describe(row.Job, row.Match);
    }

    private static JobDetail Describe(Job job, JobMatch? match) => new()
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
    };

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

    /// <summary>A job and this reader's score for it, which may be absent.</summary>
    private sealed class Row
    {
        public required Job Job { get; init; }

        public JobMatch? Match { get; init; }
    }
}
