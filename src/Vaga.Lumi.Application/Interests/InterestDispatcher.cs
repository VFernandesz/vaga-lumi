using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Application.Interests;

/// <summary>
/// Sends the current user's outstanding pipeline and hide decisions to the provider.
/// </summary>
/// <remarks>
/// <para>
/// Runs for one user, the one the scope was opened for — the credential, the rows and the global
/// query filter all read the identity from it.
/// </para>
/// <para>
/// It reconciles rather than replays. What goes out is the difference between what the person
/// decided and what the provider was last told, so a job hidden, unhidden and hidden again while
/// the worker slept is one call, and a job moved from Saved to Applied to Closed is one call
/// carrying the last of the three. A call that lands twice is the same call. Nothing here needs a
/// request id or a deduplication table, because every write is idempotent and the thing being sent
/// is a state rather than an event — which is also why the history is not sent from here: a note
/// <em>is</em> an event, and delivering one needs bookkeeping this does not have.
/// </para>
/// <para>
/// There is one ordering rule, and it is the provider's fault rather than a choice: within a row
/// the stage goes before the hiding, because closing a process hides the job at the far end. See
/// <see cref="BringInLineAsync"/>.
/// </para>
/// </remarks>
public sealed class InterestDispatcher
{
    private readonly IInterestOutbox _outbox;
    private readonly IInterestPublisher _publisher;
    private readonly InterestDeliveryPolicy _policy;
    private readonly TimeProvider _time;

    public InterestDispatcher(
        IInterestOutbox outbox,
        IInterestPublisher publisher,
        InterestDeliveryPolicy policy,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(time);

        _outbox = outbox;
        _publisher = publisher;
        _policy = policy;
        _time = time;
    }

    /// <summary>
    /// Delivers as much of this user's outbox as one pass is allowed to.
    /// </summary>
    /// <remarks>
    /// Saves once, at the end, including when the pass stopped early. A delivery that landed and
    /// was not written down would be sent again, which is harmless, but a decision this instance
    /// has given up on and did not record would be retried for ever.
    /// </remarks>
    public async Task<InterestDeliveryReport> DeliverAsync(CancellationToken cancellationToken)
    {
        var due = await _outbox
            .ListDueAsync(_policy.BatchSize, cancellationToken)
            .ConfigureAwait(false);

        if (due.Count == 0)
        {
            return InterestDeliveryReport.Empty;
        }

        var report = await RunAsync(due, cancellationToken).ConfigureAwait(false);

        await _outbox.SaveAsync(cancellationToken).ConfigureAwait(false);

        return report;
    }

    private async Task<InterestDeliveryReport> RunAsync(
        IReadOnlyList<DueInterestDelivery> due,
        CancellationToken cancellationToken)
    {
        var delivered = 0;
        var gaveUp = 0;
        var retrying = 0;

        for (var index = 0; index < due.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var interest = due[index].Interest;

            var (landed, result) = await BringInLineAsync(due[index], cancellationToken)
                .ConfigureAwait(false);

            delivered += landed;

            var now = _time.GetUtcNow();

            if (result.IsSuccess)
            {
                continue;
            }

            var failure = result.Failure!.Value;

            if (IsAccountWide(failure))
            {
                // Nothing can be delivered for this account right now, so the rest of the batch is
                // put off too rather than spending a call each to learn the same thing. Uncounted:
                // a busy minute or a token somebody will replace must not exhaust the budget of
                // decisions that are perfectly good.
                var wait = failure == JobInterestDeliveryFailure.RateLimited
                    ? result.RetryAfter ?? _policy.BaseDelay
                    : _policy.BlockedDelay;

                return new InterestDeliveryReport(
                    delivered,
                    gaveUp,
                    retrying,
                    Defer(due, index, failure, now, wait));
            }

            if (IsPermanent(failure))
            {
                // This row's problem, not the batch's: a slug the provider does not know does not
                // say anything about the next one, so the pass carries on.
                interest.RecordDeliveryFailure(failure, now, retryIn: null);
                gaveUp++;

                continue;
            }

            var retryIn = _policy.NextDelay(interest.DeliveryAttempts + 1);

            interest.RecordDeliveryFailure(failure, now, retryIn);

            if (retryIn is null)
            {
                gaveUp++;
            }
            else
            {
                retrying++;
            }

            // The provider being unreachable for one row means it is unreachable for the next.
            // Everything after this stays due and is tried on the following poll, by which time
            // this row has moved to the back of the queue — so a backlog drains instead of
            // hammering its first entry.
            break;
        }

        return new InterestDeliveryReport(delivered, gaveUp, retrying, Deferred: 0);
    }

    /// <summary>
    /// Brings one row in line with the provider: the stage first, then the hiding.
    /// </summary>
    /// <returns>
    /// How many calls the provider accepted, and the failure that stopped the row — success when
    /// nothing stopped it. The count is of calls rather than of rows because a row can need two,
    /// and a pass that landed one of them did do something.
    /// </returns>
    /// <remarks>
    /// <para>
    /// The order is not a preference. Delivering <c>Closed</c> hides the job at the provider as a
    /// side effect, so a pass that unhid first and closed after would finish by reporting success
    /// over a row it had just put back out of line — and the next pass would unhide it again, for
    /// ever. Stage first means the side effect happens before the value that answers for it is
    /// written, and <see cref="JobInterest.RecordStageDelivered"/> records the hiding the provider
    /// now holds so the second half of this method sees the difference.
    /// </para>
    /// <para>
    /// Each half is skipped when it has nothing to say, so the ordinary hide of a job nobody
    /// follows is still one call. Both are read from the row before their call and recorded
    /// afterwards as what was sent: the row can move while a request is in flight — somebody
    /// pressing a button again — and recording the value it has on return would claim a delivery
    /// that never happened.
    /// </para>
    /// </remarks>
    private async Task<(int Landed, InterestDeliveryResult Result)> BringInLineAsync(
        DueInterestDelivery due,
        CancellationToken cancellationToken)
    {
        var (interest, slug) = due;
        var landed = 0;

        if (interest.StagePending)
        {
            var stage = interest.Stage;
            var outcome = interest.Outcome;

            var result = await _publisher
                .PublishStageAsync(slug, stage, outcome, cancellationToken)
                .ConfigureAwait(false);

            if (!result.IsSuccess)
            {
                return (landed, result);
            }

            interest.RecordStageDelivered(stage, outcome, _time.GetUtcNow());
            landed++;
        }

        if (!interest.HiddenPending)
        {
            return (landed, InterestDeliveryResult.Delivered);
        }

        var hidden = interest.Hidden;

        var hiding = await _publisher
            .PublishHiddenAsync(slug, hidden, cancellationToken)
            .ConfigureAwait(false);

        if (!hiding.IsSuccess)
        {
            return (landed, hiding);
        }

        interest.RecordHiddenDelivered(hidden, _time.GetUtcNow());

        return (landed + 1, InterestDeliveryResult.Delivered);
    }

    /// <summary>Puts off every row from <paramref name="from"/> onwards.</summary>
    /// <returns>How many were put off.</returns>
    private static int Defer(
        IReadOnlyList<DueInterestDelivery> due,
        int from,
        JobInterestDeliveryFailure reason,
        DateTimeOffset now,
        TimeSpan wait)
    {
        for (var index = from; index < due.Count; index++)
        {
            due[index].Interest.DeferDelivery(reason, now, wait);
        }

        return due.Count - from;
    }

    /// <summary>
    /// Whether the failure is about the account rather than the decision.
    /// </summary>
    /// <remarks>
    /// <see cref="JobInterestDeliveryFailure.ListFull"/> is one of them: the ceiling is on the
    /// account's list, so the next row in the batch would hit the same wall. Deferred rather than
    /// given up on, because somebody pruning their Rebase list fixes it — and the reason is left
    /// on the row, which is how the screen can say what is in the way instead of only that
    /// something is.
    /// </remarks>
    private static bool IsAccountWide(JobInterestDeliveryFailure failure) => failure
        is JobInterestDeliveryFailure.TokenRejected
        or JobInterestDeliveryFailure.AccountWithoutAccess
        or JobInterestDeliveryFailure.NoCredential
        or JobInterestDeliveryFailure.RateLimited
        or JobInterestDeliveryFailure.ListFull;

    /// <summary>
    /// Whether repeating the call could ever change the answer.
    /// </summary>
    private static bool IsPermanent(JobInterestDeliveryFailure failure) => failure
        is JobInterestDeliveryFailure.JobUnknown
        or JobInterestDeliveryFailure.Refused;
}
