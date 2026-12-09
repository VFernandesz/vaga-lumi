using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Api.Contracts;

/// <summary>
/// A move asked for: where the process goes, and what to record about it.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Stage"/> is required and is a word, not a number — the five stages this API answers
/// with. There is no "take it off the board" value here: that is
/// <c>DELETE /jobs/{slug}/tracking</c>, which already exists and is the undo of the button that
/// put it on. A nullable stage in this body would have made "leave the pipeline" and "do not
/// change the stage" the same request.
/// </para>
/// <para>
/// Every field is optional except the stage, and each one that arrives is validated: a note's
/// length, an outcome's word, a date's range. Nothing is silently dropped, for the reason
/// <see cref="JobListRequest"/> gives about the query string — except that here the stakes are a
/// record of somebody's job search rather than a filter.
/// </para>
/// </remarks>
public sealed record MoveStageRequest
{
    /// <summary>The stage to move to. Required.</summary>
    public string? Stage { get; init; }

    /// <summary>
    /// How the process ended, which only <c>Closed</c> accepts.
    /// </summary>
    /// <remarks>
    /// Refused elsewhere rather than ignored: a client that sent "nao passei" with
    /// <c>InProcess</c> has either a bug or a misunderstanding, and storing nothing while
    /// answering 200 would hide both.
    /// </remarks>
    public string? Outcome { get; init; }

    /// <summary>What to write in the history about the move. Plain text.</summary>
    public string? Note { get; init; }

    /// <summary>
    /// When the move happened, if it was not now.
    /// </summary>
    /// <remarks>
    /// Absent means now, decided by the server's clock. A client's "now" is its own idea of now,
    /// which is how a history ends up with an interview before the application that led to it.
    /// </remarks>
    public DateTimeOffset? OccurredAt { get; init; }
}

/// <summary>
/// Something to write in a process's history without moving it.
/// </summary>
/// <remarks>
/// The provider's "nota solta". <see cref="Kind"/> is one of the five note kinds; a stage change
/// is not among them, because a stage change is a move and moves go through the other route.
/// </remarks>
public sealed record AddEventRequest
{
    /// <summary><c>Note</c>, <c>Interview</c>, <c>TakeHome</c>, <c>FollowUp</c> or <c>Offer</c>.</summary>
    public string? Kind { get; init; }

    /// <summary>What happened. Required.</summary>
    public string? Note { get; init; }

    /// <inheritdoc cref="MoveStageRequest.OccurredAt"/>
    public DateTimeOffset? OccurredAt { get; init; }
}

/// <summary>The board: five columns, always, in the order they are drawn.</summary>
/// <param name="Columns">One per stage, empty ones included.</param>
/// <param name="Total">How many jobs are in the pipeline.</param>
/// <param name="Shown">How many this answer carries.</param>
/// <param name="Truncated">
/// Whether there are more than <paramref name="Shown"/>. Sent rather than left for the client to
/// work out, so a board that was cut can say so instead of looking like a complete one.
/// </param>
public sealed record PipelineResponse(
    IReadOnlyList<PipelineColumnResponse> Columns,
    int Total,
    int Shown,
    bool Truncated);

/// <summary>One stage and its cards.</summary>
public sealed record PipelineColumnResponse(
    string Stage,
    int Count,
    IReadOnlyList<PipelineCardResponse> Cards);

/// <summary>
/// One job on the board.
/// </summary>
/// <remarks>
/// No advert and no history: the job's own page carries both, and a board of twenty cards would
/// otherwise move megabytes to draw twenty titles.
/// </remarks>
public sealed record PipelineCardResponse(
    string Slug,
    string Title,
    string? CompanyName,
    string JobStatus,
    string Stage,
    DateTimeOffset? StageSince,
    string? Outcome,
    DateTimeOffset? TrackedAt,
    DateTimeOffset UpdatedAt,
    int? Score,
    bool Hidden);

/// <summary>
/// One row of a process's history.
/// </summary>
/// <remarks>
/// No id. Nothing addresses a single event yet — the history is append-only here — and an id on
/// the wire that no route accepts would be a promise this API does not keep.
/// </remarks>
/// <param name="Kind">
/// <c>StageChange</c>, or one of the note kinds. The one field a screen needs to decide whether
/// the row is "Aplicada → Em processo" or something somebody wrote.
/// </param>
/// <param name="FromStage">The stage left, or <see langword="null"/> on entering the pipeline.</param>
/// <param name="ToStage">The stage reached, or <see langword="null"/> on leaving it.</param>
/// <param name="Outcome">The ending this row recorded, if it ended anything.</param>
/// <param name="Note">What was written. Plain text — never Markdown, and never HTML.</param>
/// <param name="OccurredAt">When it happened, which may be before it was written down.</param>
public sealed record PipelineEventResponse(
    string Kind,
    string? FromStage,
    string? ToStage,
    string? Outcome,
    string? Note,
    DateTimeOffset OccurredAt);

/// <summary>
/// Reads the pipeline's words, and turns a validated request into the application's command.
/// </summary>
/// <remarks>
/// The throws mirror <see cref="JobWire"/>'s: every value has been through the validator, so
/// reaching one means the validator and this have drifted apart — a bug, for which a 500 is the
/// right answer and better than a note silently recorded as the wrong kind.
/// </remarks>
internal static class PipelineWire
{
    public static bool TryReadOutcome(string? value, out PipelineOutcome outcome) =>
        EnumWords.TryRead(value, out outcome);

    /// <summary>
    /// Whether the text is one of the kinds a note may be.
    /// </summary>
    /// <remarks>
    /// <see cref="JobInterestEventKind.StageChange"/> is excluded here rather than in the
    /// validator's message, so there is one place that decides what "a note's kind" means.
    /// </remarks>
    public static bool TryReadNoteKind(string? value, out JobInterestEventKind kind) =>
        EnumWords.TryRead(value, out kind) && kind != JobInterestEventKind.StageChange;

    /// <summary>The kinds a note may be, for a refusal that says what would have worked.</summary>
    public static string NoteKinds { get; } = string.Join(
        ", ",
        EnumWords.NamesOf<JobInterestEventKind>()
            .Where(name => name != nameof(JobInterestEventKind.StageChange))
            .Select(name => name.ToLowerInvariant()));

    /// <summary>The stages, for the same purpose.</summary>
    public static string Stages { get; } = EnumWords.List<PipelineStage>();

    /// <summary>The outcomes, for the same purpose.</summary>
    public static string Outcomes { get; } = EnumWords.List<PipelineOutcome>();

    /// <summary>
    /// Whether an event may be said to have happened then.
    /// </summary>
    /// <remarks>
    /// The domain's own window, which is the provider's: back to 2000 and two years ahead.
    /// Forward dates are the point — a scheduled interview is an event that has not happened —
    /// and the bounds are there to catch a typed year, not to judge a career.
    /// </remarks>
    public static bool Happened(DateTimeOffset when, DateTimeOffset now) =>
        when >= JobInterestEvent.Earliest && when <= now + JobInterestEvent.FurthestAhead;

    /// <summary>What a date outside the window is refused with.</summary>
    public static string OutsideTheWindow { get; } =
        $"A date is between {JobInterestEvent.Earliest:yyyy-MM-dd} and "
        + $"{JobInterestEvent.FurthestAhead.TotalDays:F0} days from now.";

    /// <summary>Whether a word, if one came, is an outcome.</summary>
    public static bool IsOutcomeWord(string? value) =>
        string.IsNullOrWhiteSpace(value) || TryReadOutcome(value, out _);

    /// <summary>Whether the outcome is allowed beside the stage that came with it.</summary>
    public static bool OutcomeFitsStage(MoveStageRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return string.IsNullOrWhiteSpace(request.Outcome)
            || (JobWire.TryReadStage(request.Stage, out var stage)
                && stage == PipelineStage.Closed);
    }

    public static PipelineMove ToMove(MoveStageRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new PipelineMove
        {
            Stage = JobWire.TryReadStage(request.Stage, out var stage)
                ? stage
                : throw new InvalidOperationException($"'{request.Stage}' is not a stage."),
            Outcome = string.IsNullOrWhiteSpace(request.Outcome)
                ? null
                : TryReadOutcome(request.Outcome, out var outcome)
                    ? outcome
                    : throw new InvalidOperationException(
                        $"'{request.Outcome}' is not an outcome."),
            Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note,
            OccurredAt = request.OccurredAt,
        };
    }

    public static PipelineNote ToNote(AddEventRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new PipelineNote
        {
            Kind = string.IsNullOrWhiteSpace(request.Kind)
                ? JobInterestEventKind.Note
                : TryReadNoteKind(request.Kind, out var kind)
                    ? kind
                    : throw new InvalidOperationException($"'{request.Kind}' is not a kind."),
            Text = request.Note
                ?? throw new InvalidOperationException("A note cannot be empty."),
            OccurredAt = request.OccurredAt,
        };
    }
}
