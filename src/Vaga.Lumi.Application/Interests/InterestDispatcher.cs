using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Application.Interests;

/// <summary>
/// Sends the current user's outstanding hide decisions to the provider.
/// </summary>
/// <remarks>
/// <para>
/// Runs for one user, the one the scope was opened for — the credential, the rows and the global
/// query filter all read the identity from it.
/// </para>
/// <para>
/// It reconciles rather than replays. What goes out is the difference between what the person
/// decided and what the provider was last told, so a job hidden, unhidden and hidden again while
/// the worker slept is one call, and a call that lands twice is the same call. Nothing here needs
/// a request id, a deduplication table or an ordering guarantee, because the provider's hide and
/// unhide are both idempotent and the thing being sent is a state rather than an event.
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

            // Read before the call, and recorded after it as what was sent. The row can move while
            // the request is in flight — somebody pressing the button again — and recording the
            // value it has on return would claim a delivery that never happened.
            var hidden = interest.Hidden;

            var result = await _publisher
                .PublishHiddenAsync(due[index].Slug, hidden, cancellationToken)
                .ConfigureAwait(false);

            var now = _time.GetUtcNow();

            if (result.IsSuccess)
            {
                interest.RecordDelivered(hidden, now);
                delivered++;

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
    private static bool IsAccountWide(JobInterestDeliveryFailure failure) => failure
        is JobInterestDeliveryFailure.TokenRejected
        or JobInterestDeliveryFailure.AccountWithoutAccess
        or JobInterestDeliveryFailure.NoCredential
        or JobInterestDeliveryFailure.RateLimited;

    /// <summary>
    /// Whether repeating the call could ever change the answer.
    /// </summary>
    private static bool IsPermanent(JobInterestDeliveryFailure failure) => failure
        is JobInterestDeliveryFailure.JobUnknown
        or JobInterestDeliveryFailure.Refused;
}
