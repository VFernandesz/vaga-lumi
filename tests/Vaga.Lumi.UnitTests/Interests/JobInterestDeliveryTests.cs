using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.UnitTests.Interests;

/// <summary>
/// The half of <see cref="JobInterest"/> that owes the provider something: what makes a delivery
/// due, what makes one stop being due, and what each kind of failure does to the row.
/// </summary>
/// <remarks>
/// Written against the entity alone, with no store and no clock but the values handed in. Every
/// rule here is one the worker depends on and none of them needs a database to be wrong in.
/// </remarks>
public sealed class JobInterestDeliveryTests
{
    private static readonly Guid User = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Job = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_FreshRow_OwesNothing()
    {
        var interest = JobInterest.For(User, Job, Now);

        Assert.False(interest.HiddenDelivered);
        Assert.False(interest.DeliveryPending);
        Assert.False(interest.DeliveryGaveUp);
        Assert.Null(interest.DeliveryDueAt);
        Assert.Null(interest.DeliveredAt);
        Assert.Null(interest.DeliveryFailure);
        Assert.Equal(0, interest.DeliveryAttempts);
    }

    [Fact]
    public void Hiding_Queues_ADelivery()
    {
        var interest = JobInterest.For(User, Job, Now);

        interest.Apply(JobInterestAction.Hide, Now);

        Assert.True(interest.DeliveryPending);
        Assert.Equal(Now, interest.DeliveryDueAt);
        Assert.False(interest.DeliveryGaveUp);
    }

    /// <summary>
    /// Following is kept here and never forwarded: the provider's equivalent carries a pipeline
    /// stage and its removal takes the process history with it. Without this, a star pressed on a
    /// card would quietly start writing to somebody's real account.
    /// </summary>
    [Theory]
    [InlineData(JobInterestAction.Track)]
    [InlineData(JobInterestAction.Untrack)]
    public void Following_Queues_Nothing(JobInterestAction action)
    {
        var interest = JobInterest.For(User, Job, Now);

        interest.Apply(action, Now);

        Assert.False(interest.DeliveryPending);
        Assert.Null(interest.DeliveryDueAt);
    }

    /// <summary>
    /// The reason the outbox reconciles a state instead of replaying events. Two calls that cancel
    /// out are not two calls.
    /// </summary>
    [Fact]
    public void Hiding_And_UnhidingBeforeItGoesOut_LeavesNothingToSend()
    {
        var interest = JobInterest.For(User, Job, Now);

        interest.Apply(JobInterestAction.Hide, Now);
        interest.Apply(JobInterestAction.Unhide, Now.AddSeconds(5));

        Assert.False(interest.DeliveryPending);
        Assert.Null(interest.DeliveryDueAt);
        Assert.Null(interest.DeliveryFailure);
    }

    [Fact]
    public void A_DeliveredDecision_IsSettled()
    {
        var interest = JobInterest.For(User, Job, Now);
        interest.Apply(JobInterestAction.Hide, Now);

        interest.RecordDelivered(hiddenAsSent: true, Now.AddSeconds(30));

        Assert.True(interest.HiddenDelivered);
        Assert.Equal(Now.AddSeconds(30), interest.DeliveredAt);
        Assert.False(interest.DeliveryPending);
        Assert.Null(interest.DeliveryDueAt);
        Assert.Null(interest.DeliveryFailure);
        Assert.Equal(0, interest.DeliveryAttempts);
    }

    /// <summary>
    /// The race the dispatcher is written around: the button is pressed again while the call is in
    /// flight. Recording what was sent rather than what the row now says is what keeps the two
    /// from drifting apart silently — the delivery is true, and the new decision is queued behind
    /// it.
    /// </summary>
    [Fact]
    public void A_DecisionThatMovedMidFlight_IsQueuedAgain()
    {
        var interest = JobInterest.For(User, Job, Now);
        interest.Apply(JobInterestAction.Hide, Now);

        // The worker read "hidden" and called; the user unhid before the answer came back.
        interest.Apply(JobInterestAction.Unhide, Now.AddSeconds(1));
        interest.RecordDelivered(hiddenAsSent: true, Now.AddSeconds(2));

        Assert.True(interest.HiddenDelivered);
        Assert.False(interest.Hidden);
        Assert.True(interest.DeliveryPending);
        Assert.Equal(Now.AddSeconds(2), interest.DeliveryDueAt);
    }

    [Fact]
    public void A_FailedAttempt_IsCountedAndRescheduled()
    {
        var interest = JobInterest.For(User, Job, Now);
        interest.Apply(JobInterestAction.Hide, Now);

        interest.RecordDeliveryFailure(
            JobInterestDeliveryFailure.Unavailable,
            Now.AddSeconds(5),
            TimeSpan.FromSeconds(30));

        Assert.Equal(1, interest.DeliveryAttempts);
        Assert.Equal(JobInterestDeliveryFailure.Unavailable, interest.DeliveryFailure);
        Assert.Equal(Now.AddSeconds(35), interest.DeliveryDueAt);
        Assert.True(interest.DeliveryPending);
        Assert.False(interest.DeliveryGaveUp);
    }

    /// <summary>
    /// No retry time means no retry, and that is the one state a screen has to show: the decision
    /// still differs from what the provider holds and nothing is going to change that on its own.
    /// </summary>
    [Fact]
    public void A_FailureWithNoRetry_IsGivenUpOn()
    {
        var interest = JobInterest.For(User, Job, Now);
        interest.Apply(JobInterestAction.Hide, Now);

        interest.RecordDeliveryFailure(
            JobInterestDeliveryFailure.JobUnknown,
            Now.AddSeconds(5),
            retryIn: null);

        Assert.Null(interest.DeliveryDueAt);
        Assert.True(interest.DeliveryPending);
        Assert.True(interest.DeliveryGaveUp);
        Assert.Equal(JobInterestDeliveryFailure.JobUnknown, interest.DeliveryFailure);
    }

    /// <summary>
    /// A rate limit is not the decision's fault. Counting it would let a busy minute spend the
    /// attempt budget of every row in the batch at once, for a problem none of them caused.
    /// </summary>
    [Fact]
    public void A_DeferredAttempt_DoesNotCountAgainstTheBudget()
    {
        var interest = JobInterest.For(User, Job, Now);
        interest.Apply(JobInterestAction.Hide, Now);

        interest.DeferDelivery(
            JobInterestDeliveryFailure.RateLimited,
            Now.AddSeconds(5),
            TimeSpan.FromMinutes(1));

        Assert.Equal(0, interest.DeliveryAttempts);
        Assert.Equal(JobInterestDeliveryFailure.RateLimited, interest.DeliveryFailure);
        Assert.Equal(Now.AddSeconds(65), interest.DeliveryDueAt);
        Assert.False(interest.DeliveryGaveUp);
    }

    /// <summary>
    /// Changing your mind is a fresh start, failure and all. A row that had given up and is then
    /// decided again must be tried, or the first permanent failure would silence the job for good.
    /// </summary>
    [Fact]
    public void A_NewDecision_ClearsTheFailureAndTheCount()
    {
        var interest = JobInterest.For(User, Job, Now);
        interest.Apply(JobInterestAction.Hide, Now);
        interest.RecordDeliveryFailure(
            JobInterestDeliveryFailure.Unavailable,
            Now.AddSeconds(5),
            TimeSpan.FromMinutes(5));

        // Unhide, then hide again: back to differing from the provider, and freshly due.
        interest.Apply(JobInterestAction.Unhide, Now.AddMinutes(1));
        interest.Apply(JobInterestAction.Hide, Now.AddMinutes(2));

        Assert.Equal(0, interest.DeliveryAttempts);
        Assert.Null(interest.DeliveryFailure);
        Assert.Equal(Now.AddMinutes(2), interest.DeliveryDueAt);
    }

    /// <summary>
    /// Unhiding something the provider was told about is itself a delivery. The obvious bug here
    /// is treating "not hidden" as "nothing to say".
    /// </summary>
    [Fact]
    public void Unhiding_ADeliveredHide_QueuesTheUndo()
    {
        var interest = JobInterest.For(User, Job, Now);
        interest.Apply(JobInterestAction.Hide, Now);
        interest.RecordDelivered(hiddenAsSent: true, Now.AddSeconds(30));

        interest.Apply(JobInterestAction.Unhide, Now.AddMinutes(5));

        Assert.True(interest.DeliveryPending);
        Assert.Equal(Now.AddMinutes(5), interest.DeliveryDueAt);
    }

    [Fact]
    public void A_NegativeWait_IsRefused()
    {
        var interest = JobInterest.For(User, Job, Now);

        Assert.Throws<ArgumentOutOfRangeException>(() => interest.RecordDeliveryFailure(
            JobInterestDeliveryFailure.Unavailable,
            Now,
            TimeSpan.FromSeconds(-1)));

        Assert.Throws<ArgumentOutOfRangeException>(() => interest.DeferDelivery(
            JobInterestDeliveryFailure.RateLimited,
            Now,
            TimeSpan.FromSeconds(-1)));
    }
}
