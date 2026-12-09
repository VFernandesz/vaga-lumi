using Vaga.Lumi.Domain.Catalog;

namespace Vaga.Lumi.Domain.Interests;

/// <summary>
/// What one person has decided about one job: where it stands in their pipeline, that they do not
/// want to see it again, or both at different times.
/// </summary>
/// <remarks>
/// <para>
/// Personal, like <c>JobMatch</c> and for the same reason. The provider already has a notion of a
/// hidden job — <see cref="CatalogJob.Hidden"/> arrives with every sync round — but it belongs to
/// whichever account's token paid for that round, and the <see cref="Job"/> row it describes is
/// shared by everybody here. A flag on the job would hide one person's rejects from everyone.
/// </para>
/// <para>
/// Two independent facts rather than one state, because they answer different questions: the
/// stage is "where this process is", hiding is "stop showing me this". A job can be in the
/// pipeline and hidden at once — a process that ended badly is the obvious case — and collapsing
/// them into a single value would make that unrepresentable.
/// </para>
/// <para>
/// There is no separate "following" flag. <see cref="Stage"/> being set <em>is</em> following,
/// which is the provider's own model: a job is in "Minhas vagas" with a stage, or it is not in the
/// list. A boolean beside the stage would have allowed a followed job with nowhere to be and a
/// stage nobody follows, and the first thing anything reading it would have to do is decide which
/// of the two to believe.
/// </para>
/// <para>
/// The row survives being emptied. Leaving the pipeline and unhiding leave <see cref="Stage"/>
/// null and <see cref="Hidden"/> false rather than deleting it, which keeps this the one place
/// anything personal about a job hangs: the pipeline card, its history
/// (<see cref="JobInterestEvent"/>), and the delivery state of the call that tells the provider.
/// Deleting and recreating would cost a round trip to save a row.
/// </para>
/// </remarks>
public sealed class JobInterest : IUserOwned
{
    private JobInterest()
    {
        // EF Core materialises entities through this constructor. Nothing else should.
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public Guid JobId { get; private set; }

    /// <summary>
    /// Where the process stands, or <see langword="null"/> when the job is not in the pipeline.
    /// </summary>
    public PipelineStage? Stage { get; private set; }

    /// <summary>
    /// When the current stage began, or <see langword="null"/> outside the pipeline.
    /// </summary>
    /// <remarks>
    /// The event's date and not the clock's, so back-dating an application to the Tuesday it was
    /// sent makes "aplicada há 3 dias" true. It is what the board sorts a column by: the oldest
    /// thing in a stage is the one that has been waiting, and the one worth a nudge.
    /// </remarks>
    public DateTimeOffset? StageSince { get; private set; }

    /// <summary>
    /// How the process ended, set only at <see cref="PipelineStage.Closed"/>.
    /// </summary>
    /// <remarks>
    /// Cleared by moving out of <see cref="PipelineStage.Closed"/>, the way the provider does it:
    /// a process that reopened has no ending yet, and a stale one would be read as the ending of
    /// whatever happens next.
    /// </remarks>
    public PipelineOutcome? Outcome { get; private set; }

    /// <summary>
    /// When the job entered the pipeline, or <see langword="null"/> while it is not in it.
    /// </summary>
    /// <remarks>
    /// Not the same as <see cref="StageSince"/>, and kept beside it because the two answer
    /// different questions: this one is how long the job has been on the board at all, which does
    /// not reset when it moves between columns. Leaving the pipeline clears it — a job saved again
    /// next month is on the board from next month, not from the first time it caught somebody's
    /// eye.
    /// </remarks>
    public DateTimeOffset? TrackedAt { get; private set; }

    /// <summary>Whether the job is hidden from this person's list.</summary>
    public bool Hidden { get; private set; }

    /// <summary>When it was hidden, or <see langword="null"/> while it is not.</summary>
    public DateTimeOffset? HiddenAt { get; private set; }

    /// <summary>When this person first decided anything about this job.</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// When either flag last changed — not when it was last asked for.
    /// </summary>
    /// <remarks>
    /// The same reading <c>JobMatch.ComputedAt</c> has. Repeating an action that changes nothing
    /// leaves this alone, so it keeps meaning "when this decision was made" rather than "when a
    /// button was last pressed".
    /// </remarks>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>
    /// Whether the job is in this person's pipeline at all.
    /// </summary>
    /// <remarks>
    /// Derived rather than stored, which is the whole of what the two fields this replaced bought.
    /// The word stays because the screens and the API say it: the button is "Salvar", the question
    /// it answers is "am I following this job", and the answer is "it has a stage".
    /// </remarks>
    public bool Tracked => Stage is not null;

    /// <summary>A row that has nothing left to say.</summary>
    public bool IsEmpty => Stage is null && !Hidden;

    /// <summary>
    /// What the provider was last told about hiding, as far as this instance knows.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The outbox is a reconciliation, not a log of events: what has to go out is the difference
    /// between <see cref="Hidden"/> and this, so hiding and unhiding before the worker wakes up is
    /// one row that needs nothing sent rather than two calls that cancel out at the far end.
    /// </para>
    /// <para>
    /// Starts false, which is a claim about the provider and a true one: a job nobody has hidden
    /// here is a job this instance has never written about, and the provider's own default for an
    /// untouched job is not hidden. It is deliberately not nullable — "never told" and "told it is
    /// not hidden" lead to the same call, so distinguishing them would only add a state.
    /// </para>
    /// <para>
    /// Set by delivering <see cref="PipelineStage.Closed"/> as well as by delivering a hide, and
    /// that is not a special case: <c>etapa=encerrada</c> hides the job at the provider as a side
    /// effect, so after such a delivery the provider really does hold it hidden and this field has
    /// to say so. What happens next is the reconciliation doing its ordinary job — if nobody hid
    /// the job here, <see cref="Hidden"/> and this now differ and the next pass unhides it at the
    /// far end.
    /// </para>
    /// </remarks>
    public bool HiddenDelivered { get; private set; }

    /// <summary>
    /// The stage the provider was last told, as far as this instance knows.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Null is "not in the provider's list", which is both the provider's own shape and the
    /// truthful starting value: a row this instance has never delivered a stage for is a row the
    /// provider has not been told about. Rows that existed before the stage was ever forwarded
    /// start null for exactly that reason, and are delivered on the first pass after the upgrade.
    /// </para>
    /// <para>
    /// The same reconciliation <see cref="HiddenDelivered"/> gets, for the same reason: what goes
    /// out is the difference between the decision and this, so a job moved from Saved to Applied
    /// to Closed while the worker slept is one call carrying the last of the three.
    /// </para>
    /// </remarks>
    public PipelineStage? StageDelivered { get; private set; }

    /// <summary>
    /// The outcome the provider was last told, which only <c>Closed</c> ever carries.
    /// </summary>
    /// <remarks>
    /// Kept beside the stage rather than folded into it because correcting an ending without
    /// moving a column is a real edit — "sem resposta" to "não passei" — and a reconciliation that
    /// only compared stages would never send it.
    /// </remarks>
    public PipelineOutcome? OutcomeDelivered { get; private set; }

    /// <summary>When the provider last agreed, or <see langword="null"/> if it never has.</summary>
    public DateTimeOffset? DeliveredAt { get; private set; }

    /// <summary>
    /// When the next attempt is due, or <see langword="null"/> when none is scheduled.
    /// </summary>
    /// <remarks>
    /// One nullable column carries the whole queue, which is why the worker's query is an index
    /// range scan and not a predicate over two booleans. Null means one of two things, told apart
    /// by <see cref="DeliveryPending"/>: nothing to send, or something to send that this instance
    /// has stopped trying to send.
    /// </remarks>
    public DateTimeOffset? DeliveryDueAt { get; private set; }

    /// <summary>
    /// Consecutive failed attempts at the decision that is currently outstanding.
    /// </summary>
    /// <remarks>
    /// Reset by a new decision and by a success, so it counts attempts at one thing rather than
    /// the row's whole history. A rate limit and a missing credential leave it alone — see
    /// <see cref="DeferDelivery"/>.
    /// </remarks>
    public int DeliveryAttempts { get; private set; }

    /// <summary>Why the last attempt did not land, or <see langword="null"/> when none failed.</summary>
    public JobInterestDeliveryFailure? DeliveryFailure { get; private set; }

    /// <summary>
    /// Whether the stage the provider holds is behind the stage decided here.
    /// </summary>
    /// <remarks>
    /// The outcome counts as part of the stage, because at the provider it is: both travel in one
    /// <c>PUT</c>, and an ending corrected without a column moving still has to go out.
    /// </remarks>
    public bool StagePending => Stage != StageDelivered || Outcome != OutcomeDelivered;

    /// <summary>Whether the hiding the provider holds is behind the one decided here.</summary>
    public bool HiddenPending => Hidden != HiddenDelivered;

    /// <summary>Whether the provider still has to be told something.</summary>
    /// <remarks>
    /// Either half, and the delivery brings the whole row in line rather than one field of it —
    /// which is why there is one queue and one attempt counter for both. Splitting them into two
    /// queues would let the stage and the hiding be sent in whichever order the index happened to
    /// return, and the order matters: see <see cref="RecordStageDelivered"/>.
    /// </remarks>
    public bool DeliveryPending => StagePending || HiddenPending;

    /// <summary>
    /// Whether this instance has stopped trying to deliver a decision it never delivered.
    /// </summary>
    /// <remarks>
    /// The one state a screen has to be able to show. Everything else resolves itself: a pending
    /// delivery lands or backs off, but a given-up one stays wrong until somebody is told, and a
    /// hide button that silently failed to reach the provider is exactly the lie this feature
    /// exists to avoid.
    /// </remarks>
    public bool DeliveryGaveUp => DeliveryPending && DeliveryDueAt is null;

    /// <summary>
    /// A fresh row, deciding nothing yet.
    /// </summary>
    /// <remarks>
    /// Created by the store before an action is applied, so the two steps stay separate: this one
    /// knows who and which job, the action knows what. Returned empty on purpose — a row that said
    /// "tracked" the moment it existed would make <see cref="Apply"/> unable to report whether it
    /// changed anything.
    /// </remarks>
    public static JobInterest For(Guid userId, Guid jobId, DateTimeOffset at)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(userId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(jobId, Guid.Empty);

        return new JobInterest
        {
            Id = Guid.CreateVersion7(at),
            UserId = userId,
            JobId = jobId,
            CreatedAt = at,
            UpdatedAt = at,
        };
    }

    /// <summary>
    /// Applies one decision.
    /// </summary>
    /// <returns>
    /// Whether anything changed, and the history row to write if it did. Every action is
    /// idempotent, which is what lets the route be a <c>PUT</c> or a <c>DELETE</c> and the answer
    /// the same either way — and what lets the call that forwards this to the provider be retried
    /// without a second thought.
    /// </returns>
    public JobInterestChange Apply(JobInterestAction action, DateTimeOffset at) => action switch
    {
        JobInterestAction.Track => Save(at),
        JobInterestAction.Untrack => Leave(at),
        JobInterestAction.Hide => new JobInterestChange(SetHidden(true, at)),
        JobInterestAction.Unhide => new JobInterestChange(SetHidden(false, at)),
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown action."),
    };

    /// <summary>
    /// Puts the job on the board, at <see cref="PipelineStage.Saved"/>.
    /// </summary>
    /// <remarks>
    /// A job already on the board is left where it is, which is the one thing this must get right:
    /// "Salvar" pressed twice, or pressed on a job that reached an interview three weeks ago, must
    /// not send a live process back to the first column. That is why it is not
    /// <c>MoveTo(Saved)</c> — that call is a move, and this one is an arrival.
    /// </remarks>
    private JobInterestChange Save(DateTimeOffset at) =>
        Stage is null ? MoveTo(PipelineStage.Saved, null, null, at, at) : default;

    /// <summary>
    /// Takes the job off the board.
    /// </summary>
    /// <remarks>
    /// The history stays, and the provider is told the job left the list — a <c>DELETE</c> there,
    /// which is documented as idempotent and as leaving the hiding alone. Whether it keeps the
    /// process history is not documented either way, which is reason enough for this side to keep
    /// its own: the only thing standing between a misclick and the record of four interviews
    /// should not be how carefully somebody aimed, nor what a third party does with a row.
    /// </remarks>
    private JobInterestChange Leave(DateTimeOffset at) =>
        Stage is null ? default : MoveTo(null, null, null, at, at);

    /// <summary>
    /// Moves the process, and says what to record about the move.
    /// </summary>
    /// <param name="stage">
    /// Where it goes, or <see langword="null"/> to take it off the board.
    /// </param>
    /// <param name="outcome">
    /// How it ended, which only <see cref="PipelineStage.Closed"/> may carry. Moving out of
    /// <c>Closed</c> clears whatever was there.
    /// </param>
    /// <param name="note">What to say about the move, or nothing.</param>
    /// <param name="occurredAt">When the move happened, which may be in the past.</param>
    /// <param name="at">Now.</param>
    /// <returns>
    /// The change, empty when the asked-for state is the state it was already in. An outcome
    /// correction at <c>Closed</c> counts as a change: "sem resposta" and "não passei" are
    /// different endings, and overwriting one with the other silently would lose the only thing
    /// the row had left to say.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// An outcome outside <see cref="PipelineStage.Closed"/>. The API refuses it first, with the
    /// field named; reaching this means something inside the application built the move wrongly.
    /// </exception>
    public JobInterestChange MoveTo(
        PipelineStage? stage,
        PipelineOutcome? outcome,
        string? note,
        DateTimeOffset occurredAt,
        DateTimeOffset at)
    {
        if (stage is { } target && !Enum.IsDefined(target))
        {
            throw new ArgumentOutOfRangeException(nameof(stage), stage, "Unknown stage.");
        }

        if (outcome is { } ending)
        {
            if (!Enum.IsDefined(ending))
            {
                throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown outcome.");
            }

            if (stage != PipelineStage.Closed)
            {
                throw new ArgumentException(
                    "Only a closed process has an outcome.", nameof(outcome));
            }
        }

        // Nothing to take off the board, and so nothing a note could be about either. Without
        // this, "stop following" on a job nobody follows would write a row to say so.
        if (stage is null && Stage is null)
        {
            return default;
        }

        // Past the guard above, an outcome implies Closed, so the request's outcome is also what
        // the row will hold. Re-deriving it here read as a second rule and was a copy of the
        // first: no test could tell the two apart, which is what a sabotage pass is for.
        if (Stage == stage && Outcome == outcome && string.IsNullOrWhiteSpace(note))
        {
            return default;
        }

        var moved = Stage != stage || Outcome != outcome;
        var from = Stage;

        // Only a move touches where the process is and how long it has been there. A note left on
        // a stage that did not change must not restart its clock, or every phone call written
        // down would make an application look freshly sent.
        if (moved)
        {
            Stage = stage;
            Outcome = outcome;
            StageSince = stage is null ? null : occurredAt;
            TrackedAt = stage is null ? null : TrackedAt ?? occurredAt;
        }

        UpdatedAt = at;

        // Only a move is worth a call. A note changes nothing the provider is told here — the
        // history stays local in this change — so writing one must not queue a delivery, let
        // alone reset the attempt counter of one already failing.
        if (moved)
        {
            ScheduleDelivery(at);
        }

        // A note on a stage that did not move is a note, not a move — the same reading the
        // provider gives it, and the one that keeps the history from filling with "Aplicada →
        // Aplicada" rows every time somebody writes down a phone call.
        return new JobInterestChange(
            Changed: true,
            Event: moved
                ? JobInterestEvent.Moved(this, from, stage, outcome, note, occurredAt, at)
                : JobInterestEvent.Said(this, JobInterestEventKind.Note, note!, occurredAt, at));
    }

    /// <summary>
    /// Records something that happened, without moving the process.
    /// </summary>
    /// <remarks>
    /// Only for a job on the board. A note about a job nobody is following would be a row with
    /// nowhere to be read — the history is drawn beside a card — so the caller checks
    /// <see cref="Tracked"/> and answers 409 rather than letting this throw.
    /// </remarks>
    public JobInterestEvent AddNote(
        JobInterestEventKind kind,
        string note,
        DateTimeOffset occurredAt,
        DateTimeOffset at)
    {
        if (Stage is null)
        {
            throw new InvalidOperationException(
                "A job that is not in the pipeline has no history to add to.");
        }

        var said = JobInterestEvent.Said(this, kind, note, occurredAt, at);

        // Activity on the process, so the board's "last touched" moves even though no column did.
        UpdatedAt = at;

        return said;
    }

    private bool SetHidden(bool hidden, DateTimeOffset at)
    {
        if (Hidden == hidden)
        {
            return false;
        }

        Hidden = hidden;
        HiddenAt = hidden ? at : null;
        UpdatedAt = at;

        ScheduleDelivery(at);

        return true;
    }

    /// <summary>
    /// Queues the new decision, or cancels a queued one that has become unnecessary.
    /// </summary>
    /// <remarks>
    /// The second half is the interesting one. Hiding and then unhiding before the worker runs
    /// brings <see cref="Hidden"/> back to what the provider already has, and the honest response
    /// is to drop the delivery rather than send a pair of calls that cancel out — which also
    /// clears a failure that is no longer about anything. The stage behaves the same way: saved,
    /// applied and then taken off the board again is a row with nothing to say.
    /// </remarks>
    private void ScheduleDelivery(DateTimeOffset at)
    {
        DeliveryAttempts = 0;
        DeliveryFailure = null;
        DeliveryDueAt = DeliveryPending ? at : null;
    }

    /// <summary>
    /// Records that the provider accepted a hiding.
    /// </summary>
    /// <param name="hiddenAsSent">
    /// What was actually sent, not what the row says now. The two differ when somebody pressed the
    /// button again while the call was in flight, and taking the current value would record a
    /// delivery that never happened.
    /// </param>
    /// <param name="at">When the provider agreed.</param>
    /// <remarks>
    /// Re-queues itself when the decision moved on during the call, so the race ends in another
    /// round trip rather than in a provider left one decision behind.
    /// </remarks>
    public void RecordHiddenDelivered(bool hiddenAsSent, DateTimeOffset at)
    {
        HiddenDelivered = hiddenAsSent;
        DeliveredAt = at;

        ScheduleDelivery(at);
    }

    /// <summary>
    /// Records that the provider accepted a stage.
    /// </summary>
    /// <param name="stageAsSent">The stage that was sent, which <see langword="null"/> means was a removal.</param>
    /// <param name="outcomeAsSent">The outcome that went with it.</param>
    /// <param name="at">When the provider agreed.</param>
    /// <remarks>
    /// <para>
    /// Both values as sent rather than as the row now reads them, for the reason
    /// <see cref="RecordHiddenDelivered"/> gives: the row can move while the call is in flight,
    /// and recording where it ended up would claim a delivery of something never sent.
    /// </para>
    /// <para>
    /// Delivering <see cref="PipelineStage.Closed"/> also records the hiding, because the provider
    /// hides the job as a documented side effect of that stage — <c>etapa=encerrada</c> takes it
    /// out of the catalogue there, and putting the stage back does not bring it back. Not
    /// recording it would leave this instance believing the provider holds a job unhidden that it
    /// holds hidden, and nothing would ever correct the difference because nothing would know of
    /// it.
    /// </para>
    /// <para>
    /// What follows is the reconciliation, not a special case. If nobody hid the job here,
    /// <see cref="HiddenPending"/> is now true and the next pass unhides it at the provider —
    /// which is the right answer, because hiding is a decision this person makes and closing a
    /// process is not a way of making it. If they did hide it here, the two agree and nothing goes
    /// out.
    /// </para>
    /// <para>
    /// Which is also why a pass sends the stage before the hiding and never the other way round.
    /// Unhiding first and then closing would re-hide the job at the provider and leave the pass
    /// reporting success over a row it had just put back out of line.
    /// </para>
    /// </remarks>
    public void RecordStageDelivered(
        PipelineStage? stageAsSent,
        PipelineOutcome? outcomeAsSent,
        DateTimeOffset at)
    {
        StageDelivered = stageAsSent;
        OutcomeDelivered = outcomeAsSent;
        DeliveredAt = at;

        if (stageAsSent == PipelineStage.Closed)
        {
            HiddenDelivered = true;
        }

        ScheduleDelivery(at);
    }

    /// <summary>
    /// Records an attempt that failed in a way this row is answerable for.
    /// </summary>
    /// <param name="failure">What went wrong.</param>
    /// <param name="at">When it went wrong.</param>
    /// <param name="retryIn">
    /// How long to wait before trying again, or <see langword="null"/> to stop trying. Null is for
    /// the failures repeating cannot fix — a slug the provider does not know, a request it
    /// refuses — and for an attempt budget that has run out.
    /// </param>
    public void RecordDeliveryFailure(
        JobInterestDeliveryFailure failure,
        DateTimeOffset at,
        TimeSpan? retryIn)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(retryIn ?? TimeSpan.Zero, TimeSpan.Zero);

        DeliveryAttempts++;
        DeliveryFailure = failure;
        DeliveryDueAt = retryIn is { } delay ? at + delay : null;
    }

    /// <summary>
    /// Puts the delivery off without counting it against the attempt budget.
    /// </summary>
    /// <param name="reason">What is in the way.</param>
    /// <param name="at">When the attempt was abandoned.</param>
    /// <param name="retryIn">How long to wait.</param>
    /// <remarks>
    /// For the failures that are about the account rather than the decision: a spent rate limit, a
    /// token the user has to replace, an account without catalogue access. Counting those towards
    /// giving up would discard a perfectly good decision because of a busy minute or a token that
    /// was swapped an hour later, and every row in the batch would burn its budget at the same
    /// time, for the same reason, on a problem none of them caused.
    /// </remarks>
    public void DeferDelivery(
        JobInterestDeliveryFailure reason,
        DateTimeOffset at,
        TimeSpan retryIn)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(retryIn, TimeSpan.Zero);

        DeliveryFailure = reason;
        DeliveryDueAt = at + retryIn;
    }
}

/// <summary>
/// What one call to <see cref="JobInterest"/> did.
/// </summary>
/// <param name="Changed">
/// <see langword="false"/> when the call asked for what was already true, which a double click
/// and a retried delivery both produce. The route answers the same either way — that is what
/// makes it idempotent — but nothing downstream should treat a no-op as a fresh decision.
/// </param>
/// <param name="Event">
/// The history row to write, or <see langword="null"/> when there is nothing to record. Returned
/// rather than hung on a collection so the caller inserts it explicitly: a child added to a
/// navigation property that was never loaded is the kind of write that works until the day
/// something reads the collection first.
/// </param>
public readonly record struct JobInterestChange(bool Changed, JobInterestEvent? Event = null);

/// <summary>
/// The four things a person can decide about a job.
/// </summary>
/// <remarks>
/// Paired on purpose: every action has an undo with the same shape, so nothing here is a one-way
/// door. Hiding a job must be reversible or the list becomes a place where things disappear.
/// </remarks>
public enum JobInterestAction
{
    /// <summary>Put it on the board at <see cref="PipelineStage.Saved"/>, if it is not on it.</summary>
    Track = 1,

    /// <summary>Take it off the board, keeping the history.</summary>
    Untrack = 2,

    Hide = 3,
    Unhide = 4,
}

/// <summary>
/// Why telling the provider about a hidden job did not work.
/// </summary>
/// <remarks>
/// Stored on the row, as text like every other enum here, so a row read months later says
/// <c>JobUnknown</c> rather than <c>5</c>. The split mirrors the one the catalogue client already
/// makes, for the same reason: only <see cref="TokenRejected"/> is ever about the token, and the
/// two that cannot be fixed by trying again are kept apart from the rest.
/// </remarks>
public enum JobInterestDeliveryFailure
{
    /// <summary>401: the token is gone, revoked or malformed. The user has to supply a new one.</summary>
    TokenRejected = 1,

    /// <summary>403: the token works, the account has no catalogue access. A new token will not help.</summary>
    AccountWithoutAccess = 2,

    /// <summary>The minute's budget is spent, here or at the provider. Says nothing about the decision.</summary>
    RateLimited = 3,

    /// <summary>Unreachable, timed out, 5xx, or the circuit is open.</summary>
    Unavailable = 4,

    /// <summary>
    /// 404: the provider does not know this slug. Permanent — the job has left the catalogue, and
    /// a job it has never heard of cannot be hidden from a list it is not on.
    /// </summary>
    JobUnknown = 5,

    /// <summary>
    /// The provider refused the request itself, or answered something this client cannot read.
    /// A bug here rather than a condition out there, which is why it is not retried.
    /// </summary>
    Refused = 6,

    /// <summary>No usable credential is stored, so nothing was asked of anybody.</summary>
    NoCredential = 7,

    /// <summary>
    /// 409 on the stage route: the account's list at the provider is full.
    /// </summary>
    /// <remarks>
    /// About the account and not the decision, so it is deferred rather than given up on — the
    /// person pruning their Rebase list fixes it, and discarding a perfectly good stage because
    /// the far end was full would be the application forgetting something it was told. It is the
    /// one deferred reason a screen should name, because waiting it out is not enough on its own.
    /// </remarks>
    ListFull = 8,
}
