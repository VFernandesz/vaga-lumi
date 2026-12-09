using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Application.Jobs;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Interests;
using Vaga.Lumi.Domain.Matching;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// The catalogue as one reader sees it.
/// </summary>
internal sealed class JobListStore : IJobListStore
{
    private readonly AppDbContext _context;

    public JobListStore(AppDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _context = context;
    }

    /// <summary>
    /// One page of jobs with the current user's scores.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A left join, so a job with no score still appears — which is every job for somebody with no
    /// profile, and any job that arrived since the last recalculation. An inner join would have
    /// made the score a filter, and the score is not allowed to hide a job.
    /// </para>
    /// <para>
    /// The scoping is the context's: <c>JobMatches</c> carries the global query filter, and because
    /// the join reads it as a set, the filter lands inside the join rather than after it. That
    /// distinction is the difference between "my scores beside every job" and "only the jobs
    /// somebody has scored", and it is what the two-user test in
    /// <c>JobListStoreTests</c> exists to hold down.
    /// </para>
    /// <para>
    /// Untracked. These rows are projected into a read model and never saved, and tracking a page
    /// of jobs would keep every advert's Markdown alive for the length of the request.
    /// </para>
    /// </remarks>
    public async Task<JobListPage> ListAsync(JobListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var rows = Filter(query);

        // Before paging, and against the same filters: the count is what lets a screen draw the
        // last page rather than discover it by asking for one that is empty.
        var total = await rows.CountAsync(cancellationToken).ConfigureAwait(false);

        var items = await Order(rows)
            .Skip(query.Skip)
            .Take(query.PageSize)
            .Select(row => new JobListing
            {
                Slug = row.Job.Slug,
                Title = row.Job.Title,
                CompanyName = row.Job.CompanyName,
                Location = row.Job.Location,
                Seniority = row.Job.Seniority,
                HiringModels = row.Job.HiringModels,
                Status = row.Job.Status,
                PublishedAt = row.Job.PublishedAt,
                Match = row.Match == null
                    ? null
                    : new MatchSummary(
                        row.Match.Value,
                        row.Match.SkillsUnknown,
                        row.Match.Matched.Select(skill => skill.Name).ToList(),
                        row.Match.Missing.Select(skill => skill.Name).ToList()),
                Interest = row.Interest == null
                    ? JobInterestState.None(row.Job.Slug)
                    : new JobInterestState(
                        row.Job.Slug,
                        row.Interest.Stage,
                        row.Interest.StageSince,
                        row.Interest.Outcome,
                        row.Interest.TrackedAt,
                        row.Interest.Hidden,
                        row.Interest.HiddenAt,
                        // Computed by the database, because that is where this projection runs.
                        // Both are comparisons between columns, which translate; the enum they
                        // feed is derived in C# on the way out.
                        row.Interest.Hidden != row.Interest.HiddenDelivered,
                        row.Interest.Hidden != row.Interest.HiddenDelivered
                            && row.Interest.DeliveryDueAt == null,
                        row.Interest.DeliveryFailure),
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new JobListPage
        {
            Items = items,
            Total = total,
            Page = query.Page,
            PageSize = query.PageSize,
        };
    }

    /// <summary>
    /// Every job, each with this reader's score or none, narrowed by the filters.
    /// </summary>
    private IQueryable<Row> Filter(JobListQuery query)
    {
        var rows =
            from job in _context.Jobs.AsNoTracking()
            join match in _context.JobMatches on job.Id equals match.JobId into scored
            from match in scored.DefaultIfEmpty()
            join interest in _context.JobInterests on job.Id equals interest.JobId into decided
            from interest in decided.DefaultIfEmpty()
            select new Row { Job = job, Match = match, Interest = interest };

        if (!query.IncludeHidden)
        {
            // The only filter here that drops a job the reader did not name on this request. They
            // named it when they hid it, and `?ocultas=1` undoes that for a visit. A job with no
            // row at all is not hidden, which is why this tests the flag and not the join.
            rows = rows.Where(row => row.Interest == null || !row.Interest.Hidden);
        }

        if (query.Status is { } status)
        {
            rows = rows.Where(row => row.Job.Status == status);
        }

        if (query.Stage is { } stage)
        {
            // A filter on the reader's own row, so a job with no row fails it: a job nobody is
            // following is not "at stage Saved", it is not in the pipeline at all.
            rows = rows.Where(row => row.Interest != null && row.Interest.Stage == stage);
        }

        if (query.Seniority is { } seniority)
        {
            rows = rows.Where(row => row.Job.Seniority == seniority);
        }

        if (query.HiringModel is { } model)
        {
            // Among the contracts offered, not the only one: a job open to PJ or CLT suits a reader
            // who will take PJ, which is the same reading the score gives it.
            rows = rows.Where(row => row.Job.HiringModels.Contains(model));
        }

        if (query.Skill is { } skill)
        {
            // Against the canonical keys and never the provider's tags. This is the containment
            // test the GIN index on SkillKeys exists for.
            rows = rows.Where(row => row.Job.SkillKeys.Contains(skill));
        }

        if (query.MinimumScore is { } floor)
        {
            // An unscored job fails every floor, zero included: there is no number to compare.
            rows = rows.Where(row => row.Match != null && row.Match.Value >= floor);
        }

        return rows;
    }

    /// <summary>A score below every real one, so an unscored job sorts last without a null.</summary>
    private const int NoScore = -1;

    /// <summary>A date before every real one, so an undated job sorts last without a null.</summary>
    private static readonly DateTimeOffset NoDate = DateTimeOffset.MinValue;

    /// <summary>
    /// Best first, with a total order underneath it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Three keys, each earning its place. The score is what the reader asked for, the publication
    /// date breaks its ties usefully — newest of the equally good — and the id breaks what is left,
    /// because without a unique final key two tied rows may land either side of a page boundary and
    /// the reader sees one of them twice while another never appears.
    /// </para>
    /// <para>
    /// Not one of the three sorts a null, and that is deliberate. PostgreSQL puts nulls first under
    /// <c>DESC</c>, so an unscored or undated job would lead the list — the opposite of the intent.
    /// Pushing them back with an <c>x == null</c> key in front of each <c>x</c> works and is what
    /// this did first; coalescing to a sentinel below every real value says the same thing in one
    /// key instead of two, and says it without the order depending on where a provider puts a null.
    /// <c>List_Breaks_ATieOnTheNewestFirst</c> is the test that holds it down either way.
    /// </para>
    /// </remarks>
    private static IQueryable<Row> Order(IQueryable<Row> rows) => rows
        .OrderByDescending(row => row.Match == null ? NoScore : row.Match.Value)
        .ThenByDescending(row => row.Job.PublishedAt ?? NoDate)
        .ThenBy(row => row.Job.Id);

    /// <summary>
    /// A job with this reader's score and decision beside it, either of which may be absent.
    /// </summary>
    /// <remarks>
    /// Two left joins against filtered sets. Both filters land inside their join because the join
    /// reads each set as a set — the distinction <c>ListAsync</c>'s remarks spell out for the
    /// score, and the one that keeps another reader's hidden job from disappearing from this
    /// reader's list.
    /// </remarks>
    private sealed class Row
    {
        public required Job Job { get; init; }

        public JobMatch? Match { get; init; }

        public JobInterest? Interest { get; init; }
    }
}
