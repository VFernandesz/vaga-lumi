using Vaga.Lumi.Domain.Catalog;

namespace Vaga.Lumi.Domain.Interests;

/// <summary>
/// What one person has decided about one job: that they are following it, that they do not want to
/// see it again, or both at different times.
/// </summary>
/// <remarks>
/// <para>
/// Personal, like <c>JobMatch</c> and for the same reason. The provider already has a notion of a
/// hidden job — <see cref="CatalogJob.Hidden"/> arrives with every sync round — but it belongs to
/// whichever account's token paid for that round, and the <see cref="Job"/> row it describes is
/// shared by everybody here. A flag on the job would hide one person's rejects from everyone.
/// </para>
/// <para>
/// Two independent facts rather than one state, because they answer different questions: following
/// is "I want to come back to this", hiding is "stop showing me this". A job can be followed and
/// then hidden — a process that ended badly is the obvious case — and collapsing them into a single
/// enum would make that unrepresentable.
/// </para>
/// <para>
/// The row survives being emptied. Untracking and unhiding leave <see cref="Tracked"/> and
/// <see cref="Hidden"/> false rather than deleting it, which keeps this the one place anything
/// personal about a job can hang: the pipeline card in phase 4, and the delivery state of the call
/// that tells the provider. Deleting and recreating would cost a round trip to save a row.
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

    /// <summary>Whether this person is following the job.</summary>
    public bool Tracked { get; private set; }

    /// <summary>When following started, or <see langword="null"/> while it is not followed.</summary>
    public DateTimeOffset? TrackedAt { get; private set; }

    /// <summary>Whether the job is hidden from this person's list.</summary>
    public bool Hidden { get; private set; }

    /// <inheritdoc cref="TrackedAt"/>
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

    /// <summary>A row that has nothing left to say.</summary>
    public bool IsEmpty => !Tracked && !Hidden;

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
    /// Only hiding is delivered. Following is kept here and nowhere else on purpose: the
    /// provider's equivalent is a job in "Minhas vagas" <em>with a stage</em>, and its
    /// <c>DELETE</c> takes the process history with it — so forwarding an unfollow would destroy,
    /// in somebody's real account, the record of a process this application cannot yet even show.
    /// Phase 4 owns the stage, and the call that writes it belongs there with it.
    /// </para>
    /// </remarks>
    public bool HiddenDelivered { get; private set; }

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

    /// <summary>Whether the provider still has to be told something.</summary>
    public bool DeliveryPending => Hidden != HiddenDelivered;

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
    /// Whether anything changed. Every action is idempotent, which is what lets the route be a
    /// <c>PUT</c> or a <c>DELETE</c> and the answer the same either way — and what will let the
    /// call that forwards this to the provider be retried without a second thought.
    /// </returns>
    public bool Apply(JobInterestAction action, DateTimeOffset at) => action switch
    {
        JobInterestAction.Track => SetTracked(true, at),
        JobInterestAction.Untrack => SetTracked(false, at),
        JobInterestAction.Hide => SetHidden(true, at),
        JobInterestAction.Unhide => SetHidden(false, at),
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown action."),
    };

    private bool SetTracked(bool tracked, DateTimeOffset at)
    {
        if (Tracked == tracked)
        {
            return false;
        }

        Tracked = tracked;
        TrackedAt = tracked ? at : null;
        UpdatedAt = at;

        return true;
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
    /// clears a failure that is no longer about anything.
    /// </remarks>
    private void ScheduleDelivery(DateTimeOffset at)
    {
        DeliveryAttempts = 0;
        DeliveryFailure = null;
        DeliveryDueAt = DeliveryPending ? at : null;
    }

    /// <summary>
    /// Records that the provider accepted a value.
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
    public void RecordDelivered(bool hiddenAsSent, DateTimeOffset at)
    {
        HiddenDelivered = hiddenAsSent;
        DeliveredAt = at;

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
/// The four things a person can decide about a job.
/// </summary>
/// <remarks>
/// Paired on purpose: every action has an undo with the same shape, so nothing here is a one-way
/// door. Hiding a job must be reversible or the list becomes a place where things disappear.
/// </remarks>
public enum JobInterestAction
{
    Track = 1,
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
}
