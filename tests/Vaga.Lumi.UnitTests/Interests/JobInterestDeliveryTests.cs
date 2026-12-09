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
    /// Following is forwarded too now, and it has to be: the board here and "Minhas vagas" there
    /// are the same list read in two places, and one that silently stopped agreeing with the other
    /// would be worse than no board at all.
    /// </summary>
    [Fact]
    public void Following_Queues_ADelivery()
    {
        var interest = JobInterest.For(User, Job, Now);

        interest.Apply(JobInterestAction.Track, Now);

        Assert.True(interest.StagePending);
        Assert.True(interest.DeliveryPending);
        Assert.Equal(Now, interest.DeliveryDueAt);
        Assert.False(interest.DeliveryGaveUp);
    }

    /// <summary>
    /// Nothing to take off the board is nothing to tell anybody. The row would not exist in
    /// practice; what this pins is that an untrack on an empty row does not invent a call, which
    /// is the shape a retried <c>DELETE</c> from a screen arrives in.
    /// </summary>
    [Fact]
    public void Unfollowing_AJobThatWasNotFollowed_Queues_Nothing()
    {
        var interest = JobInterest.For(User, Job, Now);

        interest.Apply(JobInterestAction.Untrack, Now);

        Assert.False(interest.DeliveryPending);
        Assert.Null(interest.DeliveryDueAt);
    }

    /// <summary>
    /// The stage reconciles exactly like the hiding does: what goes out is where the process ended
    /// up, not the three columns it passed through while the worker slept.
    /// </summary>
    [Fact]
    public void Three_MovesBeforeItGoesOut_Leave_OneStageToSend()
    {
        var interest = JobInterest.For(User, Job, Now);

        interest.Apply(JobInterestAction.Track, Now);
        interest.MoveTo(PipelineStage.Applied, null, null, Now.AddHours(1), Now.AddHours(1));
        interest.MoveTo(PipelineStage.InProcess, null, null, Now.AddHours(2), Now.AddHours(2));

        Assert.Equal(PipelineStage.InProcess, interest.Stage);
        Assert.Null(interest.StageDelivered);
        Assert.True(interest.StagePending);

        interest.RecordStageDelivered(PipelineStage.InProcess, null, Now.AddHours(3));

        Assert.False(interest.DeliveryPending);
        Assert.Null(interest.DeliveryDueAt);
    }

    /// <summary>
    /// Saved, applied, and then taken off the board again: the provider was never told any of it,
    /// so there is nothing left to tell it. The same reconciliation that collapses a hide and an
    /// unhide, on the field next to it.
    /// </summary>
    [Fact]
    public void Following_And_UnfollowingBeforeItGoesOut_LeavesNothingToSend()
    {
        var interest = JobInterest.For(User, Job, Now);

        interest.Apply(JobInterestAction.Track, Now);
        interest.MoveTo(PipelineStage.Applied, null, null, Now.AddMinutes(1), Now.AddMinutes(1));
        interest.Apply(JobInterestAction.Untrack, Now.AddMinutes(2));

        Assert.False(interest.DeliveryPending);
        Assert.Null(interest.DeliveryDueAt);
        Assert.Null(interest.DeliveryFailure);
    }

    /// <summary>
    /// A note is not a move, so it queues nothing. The provider is told the stage, and a note does
    /// not change it.
    /// </summary>
    [Fact]
    public void A_Note_Queues_Nothing()
    {
        var interest = JobInterest.For(User, Job, Now);

        interest.Apply(JobInterestAction.Track, Now);
        interest.RecordStageDelivered(PipelineStage.Saved, null, Now.AddSeconds(1));

        interest.MoveTo(
            PipelineStage.Saved, null, "ligaram", Now.AddSeconds(2), Now.AddSeconds(2));

        Assert.False(interest.DeliveryPending);
        Assert.Null(interest.DeliveryDueAt);
    }

    /// <summary>
    /// The half of that rule a settled row cannot show. Scheduling resets the attempt counter and
    /// the backoff, so a note on a row that is already backing off from a real failure would send
    /// it to the front of the queue with a clean budget — every note buying another eight
    /// attempts at a call that is not working, and the row never reaching "gave up".
    /// </summary>
    [Fact]
    public void A_Note_Does_Not_Clear_AFailingDelivery()
    {
        var interest = JobInterest.For(User, Job, Now);

        interest.Apply(JobInterestAction.Track, Now);
        interest.RecordDeliveryFailure(
            JobInterestDeliveryFailure.Unavailable,
            Now.AddSeconds(1),
            retryIn: TimeSpan.FromMinutes(5));

        var due = interest.DeliveryDueAt;

        interest.MoveTo(
            PipelineStage.Saved, null, "ligaram", Now.AddSeconds(2), Now.AddSeconds(2));

        Assert.Equal(1, interest.DeliveryAttempts);
        Assert.Equal(JobInterestDeliveryFailure.Unavailable, interest.DeliveryFailure);
        Assert.Equal(due, interest.DeliveryDueAt);
    }

    /// <summary>
    /// A move, by contrast, does reset it — and should. The decision being delivered is a
    /// different decision now, so the attempts spent on the old one say nothing about it.
    /// </summary>
    [Fact]
    public void A_Move_Does_Clear_AFailingDelivery()
    {
        var interest = JobInterest.For(User, Job, Now);

        interest.Apply(JobInterestAction.Track, Now);
        interest.RecordDeliveryFailure(
            JobInterestDeliveryFailure.Unavailable,
            Now.AddSeconds(1),
            retryIn: TimeSpan.FromMinutes(5));

        interest.MoveTo(PipelineStage.Applied, null, null, Now.AddSeconds(2), Now.AddSeconds(2));

        Assert.Equal(0, interest.DeliveryAttempts);
        Assert.Null(interest.DeliveryFailure);
        Assert.Equal(Now.AddSeconds(2), interest.DeliveryDueAt);
    }

    /// <summary>
    /// Correcting how a process ended, without moving a column. The provider holds the outcome
    /// beside the stage and takes both in one call, so a reconciliation that only compared stages
    /// would read this as nothing to do — and the ending would be the last thing the row had left
    /// to say.
    /// </summary>
    [Fact]
    public void Correcting_TheOutcomeAlone_Queues_ADelivery()
    {
        var interest = JobInterest.For(User, Job, Now);

        interest.MoveTo(PipelineStage.Closed, PipelineOutcome.NoReply, null, Now, Now);
        interest.RecordStageDelivered(
            PipelineStage.Closed, PipelineOutcome.NoReply, Now.AddSeconds(1));

        interest.MoveTo(
            PipelineStage.Closed,
            PipelineOutcome.NotSelected,
            null,
            Now.AddSeconds(2),
            Now.AddSeconds(2));

        Assert.Equal(PipelineStage.Closed, interest.StageDelivered);
        Assert.True(interest.StagePending);
        Assert.Equal(Now.AddSeconds(2), interest.DeliveryDueAt);
    }

    /// <summary>
    /// The documented side effect, and the whole reason the two fields are reconciled together.
    /// <c>etapa=encerrada</c> hides the job at the provider, so after that delivery the provider
    /// really does hold it hidden — and this instance saying otherwise would be a difference
    /// nothing could ever notice, let alone correct.
    /// </summary>
    [Fact]
    public void Delivering_Closed_Records_TheHidingTheProviderNowHolds()
    {
        var interest = JobInterest.For(User, Job, Now);

        interest.MoveTo(PipelineStage.Closed, PipelineOutcome.NotSelected, null, Now, Now);
        interest.RecordStageDelivered(
            PipelineStage.Closed, PipelineOutcome.NotSelected, Now.AddSeconds(1));

        Assert.False(interest.StagePending);

        // Nobody hid the job here, so the two now differ and the next pass unhides it at the far
        // end. Local is the decision; the side effect is only what the provider happens to hold.
        Assert.False(interest.Hidden);
        Assert.True(interest.HiddenPending);
        Assert.Equal(Now.AddSeconds(1), interest.DeliveryDueAt);
    }

    /// <summary>
    /// The same close, by somebody who also hid the job. The side effect is then what they asked
    /// for, the two agree, and nothing goes out — which is the half of the rule that keeps the
    /// extra call from being spent every time.
    /// </summary>
    [Fact]
    public void Delivering_Closed_OnAJobAlreadyHidden_Leaves_NothingToSend()
    {
        var interest = JobInterest.For(User, Job, Now);

        interest.Apply(JobInterestAction.Hide, Now);
        interest.MoveTo(PipelineStage.Closed, null, null, Now, Now);

        interest.RecordStageDelivered(PipelineStage.Closed, null, Now.AddSeconds(1));

        Assert.True(interest.Hidden);
        Assert.False(interest.HiddenPending);
        Assert.False(interest.DeliveryPending);
        Assert.Null(interest.DeliveryDueAt);
    }

    /// <summary>
    /// Any other stage leaves the hiding alone. Only <c>encerrada</c> carries the side effect, and
    /// a delivery that claimed otherwise would unhide a job the person had hidden on purpose.
    /// </summary>
    [Theory]
    [InlineData(PipelineStage.Saved)]
    [InlineData(PipelineStage.Applied)]
    [InlineData(PipelineStage.InProcess)]
    [InlineData(PipelineStage.Offer)]
    public void Delivering_AnyOtherStage_Leaves_TheHidingAlone(PipelineStage stage)
    {
        var interest = JobInterest.For(User, Job, Now);

        interest.MoveTo(stage, null, null, Now, Now);
        interest.RecordStageDelivered(stage, null, Now.AddSeconds(1));

        Assert.False(interest.HiddenDelivered);
        Assert.False(interest.HiddenPending);
        Assert.False(interest.DeliveryPending);
    }

    /// <summary>
    /// Recorded as sent and not as it reads now. Somebody moving the card while the call is in
    /// flight must not have their new stage recorded as delivered: the row would then believe the
    /// provider holds something it was never told, and nothing would ever send it.
    /// </summary>
    [Fact]
    public void A_StageThatMovedDuringTheCall_Stays_Pending()
    {
        var interest = JobInterest.For(User, Job, Now);

        interest.Apply(JobInterestAction.Track, Now);

        // The move happens while Saved is on the wire.
        interest.MoveTo(PipelineStage.Applied, null, null, Now.AddSeconds(1), Now.AddSeconds(1));
        interest.RecordStageDelivered(PipelineStage.Saved, null, Now.AddSeconds(2));

        Assert.Equal(PipelineStage.Saved, interest.StageDelivered);
        Assert.Equal(PipelineStage.Applied, interest.Stage);
        Assert.True(interest.StagePending);
        Assert.Equal(Now.AddSeconds(2), interest.DeliveryDueAt);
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

        interest.RecordHiddenDelivered(hiddenAsSent: true, Now.AddSeconds(30));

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
        interest.RecordHiddenDelivered(hiddenAsSent: true, Now.AddSeconds(2));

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
        interest.RecordHiddenDelivered(hiddenAsSent: true, Now.AddSeconds(30));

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
