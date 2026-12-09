using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// One reader's pipeline, as a board.
/// </summary>
internal sealed class PipelineStore : IPipelineStore
{
    private readonly AppDbContext _context;

    public PipelineStore(AppDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _context = context;
    }

    /// <summary>
    /// Every job this reader is following, grouped into the five columns.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Starts from the interests and not from the catalogue, which is the opposite of the job
    /// list: there the question is "every job, with my decision beside it", and here it is "my
    /// decisions, with the job beside them". That is why the join to <c>Jobs</c> is an inner one —
    /// an interest without a job cannot exist, the foreign key cascades — while the score stays a
    /// left join, because a job in the pipeline may well have arrived since the last
    /// recalculation.
    /// </para>
    /// <para>
    /// Two round trips: the count, then the cards. The count is taken before the ceiling so the
    /// board can say it was cut, which matters because the cut is the only thing that would make
    /// a column's length a lie.
    /// </para>
    /// </remarks>
    public async Task<PipelineBoard> ReadBoardAsync(CancellationToken cancellationToken)
    {
        var rows =
            from interest in _context.JobInterests.AsNoTracking()
            where interest.Stage != null
            join job in _context.Jobs on interest.JobId equals job.Id
            join match in _context.JobMatches on job.Id equals match.JobId into scored
            from match in scored.DefaultIfEmpty()
            select new { Interest = interest, Job = job, Match = match };

        var total = await rows.CountAsync(cancellationToken).ConfigureAwait(false);

        if (total == 0)
        {
            return PipelineBoard.Empty;
        }

        // Most recently touched first, so a board that hits the ceiling keeps the processes
        // somebody is actually working on. The order the columns are read in is decided below;
        // this one only decides what survives the cut.
        var cards = await rows
            .OrderByDescending(row => row.Interest.UpdatedAt)
            .ThenBy(row => row.Interest.Id)
            .Take(PipelineBoard.MaxCards)
            .Select(row => new Card(
                row.Job.Slug,
                row.Job.Title,
                row.Job.CompanyName,
                row.Job.Status,
                row.Interest.Stage,
                row.Interest.StageSince,
                row.Interest.Outcome,
                row.Interest.TrackedAt,
                row.Interest.UpdatedAt,
                row.Match == null ? null : row.Match.Value,
                row.Interest.Hidden))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new PipelineBoard
        {
            Columns = [.. PipelineStages.Board.Select(stage => Column(stage, cards))],
            Total = total,
        };
    }

    /// <summary>
    /// One column, in the order that stage is worth reading in.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A live column is a queue: the application that has been sitting unanswered for three weeks
    /// is the one worth a follow-up, so it goes on top. The closed column is a log, where the
    /// recent end is the one anybody looks at. The provider's own list is newest-first throughout;
    /// this disagrees on the four live stages on purpose, because a board is read to decide what
    /// to do next and a list is read to see what happened.
    /// </para>
    /// <para>
    /// Grouped here rather than by the database. The rows are already in memory and bounded by
    /// <see cref="PipelineBoard.MaxCards"/>, so five passes over at most five hundred cards costs
    /// nothing — and the alternative is five queries, or a window function, to save it.
    /// </para>
    /// </remarks>
    private static PipelineColumn Column(PipelineStage stage, List<Card> cards)
    {
        var mine = cards.Where(card => card.Stage == stage);

        var ordered = PipelineStages.IsLive(stage)
            ? mine.OrderBy(card => card.Waiting).ThenBy(card => card.Slug, StringComparer.Ordinal)
            : mine.OrderByDescending(card => card.Waiting)
                .ThenBy(card => card.Slug, StringComparer.Ordinal);

        return new PipelineColumn(stage, [.. ordered.Select(Describe)]);
    }

    private static PipelineCard Describe(Card card) => new()
    {
        Slug = card.Slug,
        Title = card.Title,
        CompanyName = card.CompanyName,
        JobStatus = card.JobStatus,

        // Not null: the query asked for the rows that have one. The database cannot say so, which
        // is the whole reason this projection is a type of its own rather than the card.
        Stage = card.Stage
            ?? throw new InvalidOperationException("A card with no stage is not on the board."),
        StageSince = card.StageSince,
        Outcome = card.Outcome,
        TrackedAt = card.TrackedAt,
        UpdatedAt = card.UpdatedAt,
        Score = card.Score,
        Hidden = card.Hidden,
    };

    /// <summary>
    /// What the database can say about a card, which is a stage it cannot promise is there.
    /// </summary>
    /// <param name="Stage">
    /// Nullable because the column is, even though the <c>where</c> has already excluded the
    /// nulls. Projecting <c>Stage!.Value</c> instead would be asking the query translator to
    /// believe a filter, which is a different thing from the compiler believing it.
    /// </param>
    private sealed record Card(
        string Slug,
        string Title,
        string? CompanyName,
        JobStatus JobStatus,
        PipelineStage? Stage,
        DateTimeOffset? StageSince,
        PipelineOutcome? Outcome,
        DateTimeOffset? TrackedAt,
        DateTimeOffset UpdatedAt,
        int? Score,
        bool Hidden)
    {
        /// <summary>
        /// How long this card has been where it is, as a date to sort by.
        /// </summary>
        /// <remarks>
        /// Falls back to <see cref="UpdatedAt"/>, which only matters for a row written before the
        /// stage existed — the migration gives those a <c>StageSince</c>, so this is a belt
        /// rather than a branch anybody should reach.
        /// </remarks>
        public DateTimeOffset Waiting => StageSince ?? UpdatedAt;
    }
}
