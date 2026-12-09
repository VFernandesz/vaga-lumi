using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Application.Interests;

/// <summary>
/// The pipeline as a board: five columns, every one of them, in the order they are drawn.
/// </summary>
/// <remarks>
/// <para>
/// Every stage is a column even when it is empty, which is why this carries columns rather than a
/// flat list for a screen to group. "Nenhuma oferta" is information, and a board whose columns
/// appear and disappear as processes move is a board nobody learns the shape of.
/// </para>
/// <para>
/// Bounded, for the reason security rule 5 gives every list here. The ceiling is high enough that
/// no real pipeline reaches it — a person tracking five hundred live applications has a problem
/// this screen will not solve — and <see cref="Total"/> is counted before it, so a board that was
/// cut says so instead of quietly being a different board.
/// </para>
/// </remarks>
public sealed record PipelineBoard
{
    /// <summary>
    /// The most cards one board carries, across every column.
    /// </summary>
    /// <remarks>
    /// One number for the whole board rather than one per column, because the cut is made by the
    /// query that reads the rows and a per-column ceiling would mean five queries or a window
    /// function to save work nobody is doing.
    /// </remarks>
    public const int MaxCards = 500;

    /// <summary>The five stages, always, in <see cref="PipelineStages.Board"/> order.</summary>
    public IReadOnlyList<PipelineColumn> Columns { get; init; } = [];

    /// <summary>How many jobs are in the pipeline, counted before <see cref="MaxCards"/>.</summary>
    public required int Total { get; init; }

    /// <summary>How many the board is showing.</summary>
    public int Shown => Columns.Sum(column => column.Cards.Count);

    /// <summary>Whether there are more than the board is showing.</summary>
    public bool Truncated => Shown < Total;

    /// <summary>An empty board: nothing followed yet, with the five columns still there.</summary>
    public static PipelineBoard Empty { get; } = new()
    {
        Columns = [.. PipelineStages.Board.Select(stage => new PipelineColumn(stage, []))],
        Total = 0,
    };
}

/// <summary>One stage and the cards in it.</summary>
/// <param name="Stage">The stage this column is.</param>
/// <param name="Cards">
/// Its cards. Live stages read oldest first and <see cref="PipelineStage.Closed"/> newest first,
/// for the reason <see cref="PipelineStage"/>'s own remarks hint at: a live column is a queue, and
/// the thing that has been waiting longest is the one worth a nudge, while the closed column is a
/// log, where the useful end is the recent one.
/// </param>
public sealed record PipelineColumn(PipelineStage Stage, IReadOnlyList<PipelineCard> Cards);

/// <summary>
/// One job on the board.
/// </summary>
/// <remarks>
/// A card, so no advert and no history: both are a click away on the job's own page, and a board
/// that carried twenty adverts would move megabytes to draw twenty titles — the same reason
/// <see cref="Jobs.JobListing"/> has none.
/// </remarks>
public sealed record PipelineCard
{
    public required string Slug { get; init; }

    public required string Title { get; init; }

    public string? CompanyName { get; init; }

    /// <summary>
    /// Whether the advert is still up.
    /// </summary>
    /// <remarks>
    /// Shown on the card because a closed advert mid-process is worth knowing and is not the end
    /// of anything: the provider puts it the same way — the process does not finish because the
    /// advert did — and the stage is the only thing that says a process is over.
    /// </remarks>
    public JobStatus JobStatus { get; init; }

    public required PipelineStage Stage { get; init; }

    /// <summary>When this stage began. Null only for a row written before this column existed.</summary>
    public DateTimeOffset? StageSince { get; init; }

    public PipelineOutcome? Outcome { get; init; }

    /// <summary>When the job entered the pipeline.</summary>
    public DateTimeOffset? TrackedAt { get; init; }

    /// <summary>When anything about this process last changed, a note included.</summary>
    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>The match score, or <see langword="null"/> for a job nobody has scored.</summary>
    public int? Score { get; init; }

    /// <summary>
    /// Whether the job is also hidden from the catalogue list.
    /// </summary>
    /// <remarks>
    /// The two decisions are independent, and a closed process whose job was hidden is the common
    /// pair. Sent so the board can say so: a card that looks like every other one while the job is
    /// gone from the list is the kind of difference that makes somebody doubt both screens.
    /// </remarks>
    public bool Hidden { get; init; }
}

/// <summary>
/// One row of a process's history, as a screen reads it.
/// </summary>
/// <remarks>
/// No id, because nothing yet addresses a single event: the history is append-only in this
/// change, and editing a note is the provider's <c>/historico/{evento}</c> shape, which will
/// bring an id with it when it arrives.
/// </remarks>
/// <param name="Kind">A move, or what kind of thing was said.</param>
/// <param name="FromStage">The stage left, or <see langword="null"/> on entering the pipeline.</param>
/// <param name="ToStage">The stage reached, or <see langword="null"/> on leaving it.</param>
/// <param name="Outcome">The ending this move recorded, if it ended anything.</param>
/// <param name="Note">What was written, or <see langword="null"/>. Plain text, never Markdown.</param>
/// <param name="OccurredAt">When it happened, which may be before it was written down.</param>
public sealed record PipelineEventView(
    JobInterestEventKind Kind,
    PipelineStage? FromStage,
    PipelineStage? ToStage,
    PipelineOutcome? Outcome,
    string? Note,
    DateTimeOffset OccurredAt)
{
    /// <summary>Projects a stored row, the way <see cref="JobInterestState.Of"/> does.</summary>
    public static PipelineEventView Of(JobInterestEvent row)
    {
        ArgumentNullException.ThrowIfNull(row);

        return new PipelineEventView(
            row.Kind,
            row.FromStage,
            row.ToStage,
            row.Outcome,
            row.Note,
            row.OccurredAt);
    }
}
