using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Application.Interests;

/// <summary>
/// A move asked for: where the process goes, and what to write in its history about it.
/// </summary>
/// <remarks>
/// <para>
/// A command rather than the three arguments it holds, because two of the three are optional and
/// a call with four positional parameters is a call somebody will eventually make with the note
/// and the date the wrong way round.
/// </para>
/// <para>
/// <see cref="Stage"/> is nullable and null means something: take the job off the board. It is
/// not "leave the stage alone" — that would make a move with nothing in it ambiguous, and the
/// route that wants to add a note without moving anything is a different route.
/// </para>
/// </remarks>
public sealed record PipelineMove
{
    /// <summary>The stage to move to, or <see langword="null"/> to leave the pipeline.</summary>
    public required PipelineStage? Stage { get; init; }

    /// <summary>
    /// How it ended, which only <see cref="PipelineStage.Closed"/> accepts.
    /// </summary>
    /// <remarks>
    /// Null at <c>Closed</c> is a process that ended without a reason given, which is a real
    /// answer and the one a reader who just wants it off the board gives.
    /// </remarks>
    public PipelineOutcome? Outcome { get; init; }

    /// <summary>What to write about the move, or nothing.</summary>
    public string? Note { get; init; }

    /// <summary>
    /// When the move happened, or <see langword="null"/> for now.
    /// </summary>
    /// <remarks>
    /// Null rather than the caller's clock, so the one clock that decides is the server's. A
    /// client sending "now" would be sending its own idea of now, which is how a history ends up
    /// with an interview eleven hours before the application.
    /// </remarks>
    public DateTimeOffset? OccurredAt { get; init; }
}

/// <summary>
/// Something to write in a process's history without moving it.
/// </summary>
/// <remarks>
/// The provider's "nota solta", and the same five kinds. A note is the half of a pipeline that
/// makes it worth keeping: the stage says where a process is, and only the notes say why.
/// </remarks>
public sealed record PipelineNote
{
    /// <summary>What kind of thing happened. <see cref="JobInterestEventKind.Note"/> by default.</summary>
    public JobInterestEventKind Kind { get; init; } = JobInterestEventKind.Note;

    /// <summary>What happened. Required — a note with nothing in it records nothing.</summary>
    public required string Text { get; init; }

    /// <inheritdoc cref="PipelineMove.OccurredAt"/>
    public DateTimeOffset? OccurredAt { get; init; }
}

/// <summary>
/// What became of a write to one process.
/// </summary>
/// <remarks>
/// Three answers rather than an exception each, because two of the three are ordinary and the
/// edge decides an HTTP status: <see cref="NoSuchJob"/> is a 404 and
/// <see cref="NotInThePipeline"/> is a 409 — the job exists, and what was asked of it does not
/// make sense yet.
/// </remarks>
public enum PipelineWriteOutcome
{
    /// <summary>Written, or already true. Either way the state is what was asked for.</summary>
    Done = 1,

    /// <summary>The catalogue has no job with that slug.</summary>
    NoSuchJob = 2,

    /// <summary>The job is not on the board, so it has no history to add to.</summary>
    NotInThePipeline = 3,
}

/// <summary>
/// The result of adding a note.
/// </summary>
/// <param name="Outcome">Whether it was written, and why not if it was not.</param>
/// <param name="Event">
/// What was written, or <see langword="null"/> when nothing was. Returned so the screen can draw
/// the new row without reading the history again.
/// </param>
public readonly record struct PipelineNoteWritten(
    PipelineWriteOutcome Outcome,
    PipelineEventView? Event)
{
    /// <summary>A refusal, with nothing written.</summary>
    public static PipelineNoteWritten Refused(PipelineWriteOutcome outcome)
    {
        if (outcome == PipelineWriteOutcome.Done)
        {
            throw new ArgumentOutOfRangeException(
                nameof(outcome), outcome, "A refusal is not a write that succeeded.");
        }

        return new PipelineNoteWritten(outcome, null);
    }
}
