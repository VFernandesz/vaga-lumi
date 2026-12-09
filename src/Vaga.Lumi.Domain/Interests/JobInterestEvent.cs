namespace Vaga.Lumi.Domain.Interests;

/// <summary>
/// One thing that happened in one process: a stage change, or a note about it.
/// </summary>
/// <remarks>
/// <para>
/// The history <see cref="JobInterest"/> could not keep on itself. A stage is a single value and
/// says only where a process stands now; the questions worth asking of a job search — how long an
/// application sat before anybody replied, which stage the processes die at, what was said in the
/// screening call — are questions about the changes, not about the current value. So the changes
/// are rows.
/// </para>
/// <para>
/// Append-only here. The provider lets a note be edited and deleted
/// (<c>/eu/vagas/{slug}/historico/{evento}</c>) and this will too, eventually; for now a mistake
/// is corrected by another note, which is the behaviour that cannot lose anything. What is
/// deliberate rather than deferred is that the history survives leaving the pipeline. The
/// provider does not document what its <c>DELETE /eu/vagas/{slug}</c> does with the process
/// history, and an undocumented answer is not one to build on: this side keeps its own, so an
/// accidental "tirar da lista" costs a click rather than the record of three interviews.
/// </para>
/// <para>
/// Owned by the user and not only by the interest. Both are true, and the column is there because
/// of the global query filter (security rule 3): a child whose owner could only be reached through
/// its parent would be a row the filter cannot see, which is the shape of every one of these
/// mistakes.
/// </para>
/// </remarks>
public sealed class JobInterestEvent : IUserOwned
{
    private JobInterestEvent()
    {
        // EF Core materialises entities through this constructor. Nothing else should.
    }

    /// <summary>The longest a note may be, which is the provider's limit.</summary>
    public const int NoteMaxLength = 2_000;

    /// <summary>
    /// The earliest an event may be said to have happened.
    /// </summary>
    /// <remarks>
    /// The provider's floor. It exists to catch a typo rather than to judge a career: a date
    /// typed as <c>0202-10-21</c> would otherwise sort a note a thousand years below everything
    /// and never be seen again.
    /// </remarks>
    public static readonly DateTimeOffset Earliest = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// How far ahead an event may be dated. The provider's two years.
    /// </summary>
    /// <remarks>
    /// Forward dates are allowed on purpose — a scheduled interview is the obvious one — and
    /// bounded for the same reason the floor is.
    /// </remarks>
    public static readonly TimeSpan FurthestAhead = TimeSpan.FromDays(730);

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    /// <summary>The interest this belongs to, which is one person's decisions about one job.</summary>
    public Guid JobInterestId { get; private set; }

    public JobInterestEventKind Kind { get; private set; }

    /// <summary>
    /// The stage left behind, or <see langword="null"/> when the job was not in the pipeline.
    /// </summary>
    /// <remarks>
    /// Only ever set on a <see cref="JobInterestEventKind.StageChange"/>. Both stages are nullable
    /// because entering the pipeline has no "from" and leaving it has no "to", and recording those
    /// two as stage changes rather than as separate kinds keeps the history a single sequence of
    /// "where this was".
    /// </remarks>
    public PipelineStage? FromStage { get; private set; }

    /// <inheritdoc cref="FromStage"/>
    public PipelineStage? ToStage { get; private set; }

    /// <summary>
    /// How the process ended, when this change ended it.
    /// </summary>
    /// <remarks>
    /// Kept on the event as well as on the row because the row only remembers the current answer.
    /// A process closed as <c>NoReply</c>, reopened and closed again as <c>NotSelected</c> has two
    /// endings worth telling apart.
    /// </remarks>
    public PipelineOutcome? Outcome { get; private set; }

    /// <summary>What was said, up to <see cref="NoteMaxLength"/> characters, or nothing.</summary>
    /// <remarks>
    /// Written by the owner of the row about their own process, so it is not the untrusted content
    /// security rule 7 is about — but it is text headed for a screen, so it reaches it as text and
    /// never as Markdown or HTML.
    /// </remarks>
    public string? Note { get; private set; }

    /// <summary>
    /// When it happened, which is not always when it was typed.
    /// </summary>
    /// <remarks>
    /// The history sorts by this. Remembering an interview two days later should put it where it
    /// happened, or the sequence of a process becomes the sequence in which somebody got round to
    /// recording it.
    /// </remarks>
    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>When the row was written.</summary>
    public DateTimeOffset RecordedAt { get; private set; }

    /// <summary>Whether this row is a move between stages rather than something said.</summary>
    public bool IsStageChange => Kind == JobInterestEventKind.StageChange;

    /// <summary>
    /// Records a move between stages.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Internal, like <see cref="Said"/>: an event exists because something happened to a
    /// <see cref="JobInterest"/>, and the only code that knows that is the interest itself. A
    /// factory anything could call would be a way to write history that never took place.
    /// </para>
    /// <para>
    /// <paramref name="from"/> and <paramref name="to"/> may be the same stage. That is a closed
    /// process whose <paramref name="outcome"/> was corrected — "sem resposta" turning out to have
    /// been "não passei" — which moved nothing and is still worth a row.
    /// <see cref="JobInterest.MoveTo"/> is what decides there was a change at all; it returns
    /// before reaching here when there was not.
    /// </para>
    /// </remarks>
    internal static JobInterestEvent Moved(
        JobInterest interest,
        PipelineStage? from,
        PipelineStage? to,
        PipelineOutcome? outcome,
        string? note,
        DateTimeOffset occurredAt,
        DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(interest);

        var moved = New(interest, JobInterestEventKind.StageChange, note, occurredAt, at);

        moved.FromStage = from;
        moved.ToStage = to;
        moved.Outcome = outcome;

        return moved;
    }

    /// <summary>
    /// Records something said about the process, without moving it.
    /// </summary>
    /// <param name="interest">The process it is about.</param>
    /// <param name="kind">What kind of thing happened. Never a stage change.</param>
    /// <param name="note">What happened. Required: a note with nothing in it records nothing.</param>
    /// <param name="occurredAt">When it happened.</param>
    /// <param name="at">Now.</param>
    internal static JobInterestEvent Said(
        JobInterest interest,
        JobInterestEventKind kind,
        string note,
        DateTimeOffset occurredAt,
        DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(interest);
        ArgumentException.ThrowIfNullOrWhiteSpace(note);

        if (kind == JobInterestEventKind.StageChange)
        {
            throw new ArgumentOutOfRangeException(
                nameof(kind), kind, "A stage change is recorded by moving the stage.");
        }

        return New(interest, kind, note, occurredAt, at);
    }

    private static JobInterestEvent New(
        JobInterest interest,
        JobInterestEventKind kind,
        string? note,
        DateTimeOffset occurredAt,
        DateTimeOffset at)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kind.");
        }

        if (occurredAt < Earliest || occurredAt > at + FurthestAhead)
        {
            throw new ArgumentOutOfRangeException(
                nameof(occurredAt),
                occurredAt,
                $"An event must have happened after {Earliest:yyyy-MM-dd} and no more than "
                    + $"{FurthestAhead.TotalDays:F0} days from now.");
        }

        var trimmed = note?.Trim();

        if (trimmed?.Length > NoteMaxLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(note),
                trimmed.Length,
                $"A note cannot be longer than {NoteMaxLength} characters.");
        }

        return new JobInterestEvent
        {
            // Ordered by time of writing, which makes the primary key the tie-breaker the
            // history's sort needs: two events on the same day, one typed after the other, read
            // back in the order they were typed.
            Id = Guid.CreateVersion7(at),
            UserId = interest.UserId,
            JobInterestId = interest.Id,
            Kind = kind,
            Note = string.IsNullOrEmpty(trimmed) ? null : trimmed,
            OccurredAt = occurredAt,
            RecordedAt = at,
        };
    }
}

/// <summary>
/// What kind of thing a history row records.
/// </summary>
/// <remarks>
/// <see cref="StageChange"/> is this application's; the other five are the provider's <c>tipo</c>
/// vocabulary for a note (<c>nota</c>, <c>entrevista</c>, <c>take_home</c>, <c>follow_up</c>,
/// <c>oferta</c>), kept name for name so a note written here can be forwarded without a lookup
/// table.
/// </remarks>
public enum JobInterestEventKind
{
    /// <summary>The process moved — into the pipeline, between stages, or out of it.</summary>
    StageChange = 1,

    /// <summary>Something worth remembering. The provider's <c>nota</c>, and the default.</summary>
    Note = 2,

    /// <summary>A conversation with somebody. <c>entrevista</c>.</summary>
    Interview = 3,

    /// <summary>An exercise to do at home. <c>take_home</c>.</summary>
    TakeHome = 4,

    /// <summary>A nudge, sent or received. <c>follow_up</c>.</summary>
    FollowUp = 5,

    /// <summary>Something about the offer itself. <c>oferta</c>.</summary>
    Offer = 6,
}
