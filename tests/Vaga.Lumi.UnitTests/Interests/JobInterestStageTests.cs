using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.UnitTests.Interests;

/// <summary>
/// The pipeline half of <see cref="JobInterest"/>: where a process may go, what is recorded when
/// it goes there, and the three ways of asking for something that is already true.
/// </summary>
public sealed class JobInterestStageTests
{
    private static readonly Guid User = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Job = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(PipelineStage.Saved)]
    [InlineData(PipelineStage.Applied)]
    [InlineData(PipelineStage.InProcess)]
    [InlineData(PipelineStage.Offer)]
    [InlineData(PipelineStage.Closed)]
    public void A_JobEnters_TheBoardAtWhicheverStageIsAsked(PipelineStage stage)
    {
        var interest = JobInterest.For(User, Job, Now);

        var change = interest.MoveTo(stage, null, null, Now, Now);

        Assert.True(change.Changed);
        Assert.Equal(stage, interest.Stage);
        Assert.True(interest.Tracked);
        Assert.Equal(Now, interest.TrackedAt);
        Assert.Equal(Now, interest.StageSince);
        Assert.Null(change.Event!.FromStage);
        Assert.Equal(stage, change.Event.ToStage);
    }

    /// <summary>
    /// Any stage may follow any other. A process that was called off and reopened, or an offer
    /// that went back to interviews, is a thing that happens — and a state machine that refused it
    /// would be modelling how hiring is supposed to work rather than how it does.
    /// </summary>
    [Theory]
    [InlineData(PipelineStage.Offer, PipelineStage.InProcess)]
    [InlineData(PipelineStage.Closed, PipelineStage.Applied)]
    [InlineData(PipelineStage.InProcess, PipelineStage.Saved)]
    public void A_ProcessMay_GoBackwards(PipelineStage from, PipelineStage to)
    {
        var interest = At(from);

        var change = interest.MoveTo(to, null, null, Now, Now);

        Assert.True(change.Changed);
        Assert.Equal(to, interest.Stage);
        Assert.Equal(from, change.Event!.FromStage);
        Assert.Equal(to, change.Event.ToStage);
    }

    [Fact]
    public void Asking_ForTheStageItIsAlreadyAt_ChangesNothing()
    {
        var interest = At(PipelineStage.Applied);

        var change = interest.MoveTo(PipelineStage.Applied, null, null, Now.AddDays(1), Now.AddDays(1));

        Assert.False(change.Changed);
        Assert.Null(change.Event);
        Assert.Equal(Now, interest.StageSince);
        Assert.Equal(Now, interest.UpdatedAt);
    }

    /// <summary>
    /// A note on a stage that did not move is a note, not a move. Recording it as a move would
    /// fill the history with "Aplicada → Aplicada" every time somebody wrote down a phone call.
    /// </summary>
    [Fact]
    public void A_NoteWithoutAMove_IsRecordedAsANote()
    {
        var interest = At(PipelineStage.Applied);

        var change = interest.MoveTo(
            PipelineStage.Applied, null, "ligaram", Now.AddDays(1), Now.AddDays(1));

        Assert.True(change.Changed);
        Assert.Equal(JobInterestEventKind.Note, change.Event!.Kind);
        Assert.Equal("ligaram", change.Event.Note);
        Assert.Null(change.Event.FromStage);
        Assert.Null(change.Event.ToStage);

        // The stage did not move, so the column it is in has not changed how long it has been
        // waiting. Only the clock's "last touched" moves.
        Assert.Equal(Now, interest.StageSince);
        Assert.Equal(Now.AddDays(1), interest.UpdatedAt);
    }

    [Fact]
    public void A_MoveCarries_ItsNoteIntoTheHistory()
    {
        var interest = At(PipelineStage.Applied);

        var change = interest.MoveTo(
            PipelineStage.InProcess, null, "  técnica na quinta  ", Now, Now);

        Assert.Equal(JobInterestEventKind.StageChange, change.Event!.Kind);
        Assert.Equal("técnica na quinta", change.Event.Note);
    }

    [Fact]
    public void Closing_Records_HowItEnded()
    {
        var interest = At(PipelineStage.InProcess);

        var change = interest.MoveTo(
            PipelineStage.Closed, PipelineOutcome.NotSelected, null, Now, Now);

        Assert.Equal(PipelineOutcome.NotSelected, interest.Outcome);
        Assert.Equal(PipelineOutcome.NotSelected, change.Event!.Outcome);
    }

    /// <summary>
    /// "Sem resposta" turning out to have been "não passei" moved nothing and is still worth a
    /// row: the two are different endings, and the row is the only thing that remembers the first.
    /// </summary>
    [Fact]
    public void Correcting_TheOutcome_IsAChangeWorthRecording()
    {
        var interest = At(PipelineStage.InProcess);
        interest.MoveTo(PipelineStage.Closed, PipelineOutcome.NoReply, null, Now, Now);

        var change = interest.MoveTo(
            PipelineStage.Closed, PipelineOutcome.NotSelected, null, Now.AddDays(1), Now.AddDays(1));

        Assert.True(change.Changed);
        Assert.Equal(PipelineOutcome.NotSelected, interest.Outcome);
        Assert.Equal(JobInterestEventKind.StageChange, change.Event!.Kind);
        Assert.Equal(PipelineStage.Closed, change.Event.FromStage);
        Assert.Equal(PipelineStage.Closed, change.Event.ToStage);
        Assert.Equal(PipelineOutcome.NotSelected, change.Event.Outcome);
    }

    [Fact]
    public void Asking_ForTheSameEnding_ChangesNothing()
    {
        var interest = At(PipelineStage.InProcess);
        interest.MoveTo(PipelineStage.Closed, PipelineOutcome.NoReply, null, Now, Now);

        var change = interest.MoveTo(
            PipelineStage.Closed, PipelineOutcome.NoReply, null, Now.AddDays(1), Now.AddDays(1));

        Assert.False(change.Changed);
        Assert.Null(change.Event);
    }

    /// <summary>
    /// A process that reopened has no ending yet, and a stale one would be read as the ending of
    /// whatever happens next. The provider clears it the same way.
    /// </summary>
    [Fact]
    public void Reopening_Clears_TheEnding()
    {
        var interest = At(PipelineStage.InProcess);
        interest.MoveTo(PipelineStage.Closed, PipelineOutcome.Withdrew, null, Now, Now);

        interest.MoveTo(PipelineStage.InProcess, null, null, Now.AddDays(1), Now.AddDays(1));

        Assert.Null(interest.Outcome);
    }

    [Theory]
    [InlineData(PipelineStage.Saved)]
    [InlineData(PipelineStage.Offer)]
    public void An_Outcome_BelongsOnlyToAClosedProcess(PipelineStage stage)
    {
        var interest = JobInterest.For(User, Job, Now);

        var refused = Assert.Throws<ArgumentException>(
            () => interest.MoveTo(stage, PipelineOutcome.NoReply, null, Now, Now));

        Assert.Equal("outcome", refused.ParamName);
        Assert.Null(interest.Stage);
    }

    [Fact]
    public void MoveTo_Refuses_AStageItDoesNotKnow()
    {
        var interest = JobInterest.For(User, Job, Now);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => interest.MoveTo((PipelineStage)99, null, null, Now, Now));
    }

    [Fact]
    public void MoveTo_Refuses_AnOutcomeItDoesNotKnow()
    {
        var interest = JobInterest.For(User, Job, Now);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => interest.MoveTo(PipelineStage.Closed, (PipelineOutcome)99, null, Now, Now));
    }

    /// <summary>
    /// The date on the event is the one the reader gave; the date on the row's <c>UpdatedAt</c> is
    /// the clock's. Back-dating an application to the Tuesday it was sent has to make "aplicada há
    /// 3 dias" true without claiming the row was written then.
    /// </summary>
    [Fact]
    public void A_BackDatedMove_IsRecordedWhenItHappened()
    {
        var interest = JobInterest.For(User, Job, Now);
        var tuesday = Now.AddDays(-4);

        var change = interest.MoveTo(PipelineStage.Applied, null, null, tuesday, Now);

        Assert.Equal(tuesday, interest.StageSince);
        Assert.Equal(tuesday, interest.TrackedAt);
        Assert.Equal(tuesday, change.Event!.OccurredAt);
        Assert.Equal(Now, interest.UpdatedAt);
        Assert.Equal(Now, change.Event.RecordedAt);
    }

    /// <summary>
    /// How long the job has been on the board does not reset when it moves between columns, which
    /// is why it is a field of its own rather than the stage's date.
    /// </summary>
    [Fact]
    public void Moving_Between_StagesKeepsWhenTheJobArrived()
    {
        var interest = At(PipelineStage.Saved);

        interest.MoveTo(PipelineStage.Applied, null, null, Now.AddDays(3), Now.AddDays(3));

        Assert.Equal(Now, interest.TrackedAt);
        Assert.Equal(Now.AddDays(3), interest.StageSince);
    }

    [Fact]
    public void Leaving_TheBoard_ClearsEverythingAboutTheProcess()
    {
        var interest = At(PipelineStage.InProcess);

        var change = interest.MoveTo(null, null, "desisti", Now.AddDays(1), Now.AddDays(1));

        Assert.True(change.Changed);
        Assert.False(interest.Tracked);
        Assert.Null(interest.Stage);
        Assert.Null(interest.StageSince);
        Assert.Null(interest.TrackedAt);
        Assert.Null(interest.Outcome);
        Assert.Equal(PipelineStage.InProcess, change.Event!.FromStage);
        Assert.Null(change.Event.ToStage);
        Assert.Equal("desisti", change.Event.Note);
    }

    /// <summary>
    /// Nothing to take off the board, and so nothing a note could be about. Without this, "stop
    /// following" on a job nobody follows would write a row to say so.
    /// </summary>
    [Fact]
    public void Leaving_ABoardTheJobIsNotOn_RecordsNothing()
    {
        var interest = JobInterest.For(User, Job, Now);

        var change = interest.MoveTo(null, null, "qualquer coisa", Now, Now);

        Assert.False(change.Changed);
        Assert.Null(change.Event);
        Assert.Equal(Now, interest.UpdatedAt);
    }

    /// <summary>
    /// The one thing "Salvar" must get right: pressed on a process that reached an interview three
    /// weeks ago, it must not send it back to the first column.
    /// </summary>
    [Fact]
    public void Track_Leaves_AProcessWhereItIs()
    {
        var interest = At(PipelineStage.InProcess);

        var change = interest.Apply(JobInterestAction.Track, Now.AddDays(1));

        Assert.False(change.Changed);
        Assert.Null(change.Event);
        Assert.Equal(PipelineStage.InProcess, interest.Stage);
        Assert.Equal(Now, interest.StageSince);
    }

    [Fact]
    public void Hiding_Leaves_TheStageAlone()
    {
        var interest = At(PipelineStage.Offer);

        interest.Apply(JobInterestAction.Hide, Now.AddDays(1));

        Assert.Equal(PipelineStage.Offer, interest.Stage);
        Assert.True(interest.Hidden);
        Assert.False(interest.IsEmpty);
    }

    [Fact]
    public void A_NoteIsWritten_AgainstTheProcessItIsAbout()
    {
        var interest = At(PipelineStage.Applied);

        var written = interest.AddNote(
            JobInterestEventKind.Interview, "conversa com o time", Now.AddDays(1), Now.AddDays(1));

        Assert.Equal(JobInterestEventKind.Interview, written.Kind);
        Assert.Equal("conversa com o time", written.Note);
        Assert.Equal(interest.Id, written.JobInterestId);
        Assert.Equal(User, written.UserId);
        Assert.Null(written.FromStage);
        Assert.Null(written.ToStage);

        // Activity on the process, so "last touched" moves even though no column did.
        Assert.Equal(Now.AddDays(1), interest.UpdatedAt);
        Assert.Equal(Now, interest.StageSince);
    }

    [Fact]
    public void A_JobNotOnTheBoard_HasNoHistoryToAddTo()
    {
        var interest = JobInterest.For(User, Job, Now);

        Assert.Throws<InvalidOperationException>(() => interest.AddNote(
            JobInterestEventKind.Note, "oi", Now, Now));
    }

    /// <summary>A stage change is a move, and moves do not come through the note door.</summary>
    [Fact]
    public void A_NoteCannotClaim_ToBeAStageChange()
    {
        var interest = At(PipelineStage.Applied);

        Assert.Throws<ArgumentOutOfRangeException>(() => interest.AddNote(
            JobInterestEventKind.StageChange, "oi", Now, Now));
    }

    private static JobInterest At(PipelineStage stage)
    {
        var interest = JobInterest.For(User, Job, Now);
        interest.MoveTo(stage, null, null, Now, Now);

        return interest;
    }
}
