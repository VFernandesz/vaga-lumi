using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.UnitTests.Interests;

/// <summary>
/// What a history row will and will not accept.
/// </summary>
/// <remarks>
/// Through <see cref="JobInterest"/>, because that is the only way to make one: an event exists
/// because something happened to a process, and a factory anything could call would be a way to
/// write history that never took place.
/// </remarks>
public sealed class JobInterestEventTests
{
    private static readonly Guid User = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Job = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(JobInterestEventKind.Note)]
    [InlineData(JobInterestEventKind.Interview)]
    [InlineData(JobInterestEventKind.TakeHome)]
    [InlineData(JobInterestEventKind.FollowUp)]
    [InlineData(JobInterestEventKind.Offer)]
    public void A_NoteMayBe_AnyKindButAMove(JobInterestEventKind kind)
    {
        var written = Applied().AddNote(kind, "aconteceu", Now, Now);

        Assert.Equal(kind, written.Kind);
        Assert.False(written.IsStageChange);
    }

    [Fact]
    public void A_NoteIs_Trimmed()
    {
        var written = Applied().AddNote(JobInterestEventKind.Note, "  espaço  ", Now, Now);

        Assert.Equal("espaço", written.Note);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void A_NoteWithNothingInIt_RecordsNothing(string? nothing)
    {
        // ThrowsAny, because null and whitespace arrive as different subclasses of the same
        // refusal and the caller has no reason to tell them apart.
        Assert.ThrowsAny<ArgumentException>(
            () => Applied().AddNote(JobInterestEventKind.Note, nothing!, Now, Now));
    }

    /// <summary>
    /// On a move the note is optional, which is the difference between the two: a move records
    /// itself, and a note records nothing but what was written.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void A_MoveWithoutANote_IsStillAMove(string? nothing)
    {
        var change = Applied().MoveTo(PipelineStage.Offer, null, nothing, Now, Now);

        Assert.True(change.Changed);
        Assert.Null(change.Event!.Note);
    }

    [Fact]
    public void A_NoteHas_ACeiling()
    {
        var interest = Applied();
        var tooLong = new string('a', JobInterestEvent.NoteMaxLength + 1);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => interest.AddNote(JobInterestEventKind.Note, tooLong, Now, Now));

        var justFits = new string('a', JobInterestEvent.NoteMaxLength);

        Assert.Equal(
            JobInterestEvent.NoteMaxLength,
            interest.AddNote(JobInterestEventKind.Note, justFits, Now, Now).Note!.Length);
    }

    /// <summary>
    /// A scheduled interview is an event that has not happened yet, so forward dates are the
    /// point. The bounds are there to catch a year typed wrongly, not to judge a career.
    /// </summary>
    [Fact]
    public void An_EventMayBe_Scheduled()
    {
        var soon = Now.AddDays(10);

        var written = Applied().AddNote(JobInterestEventKind.Interview, "técnica", soon, Now);

        Assert.Equal(soon, written.OccurredAt);
    }

    [Fact]
    public void An_EventCannotHaveHappened_BeforeTheFloor()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Applied().AddNote(
            JobInterestEventKind.Note, "oi", JobInterestEvent.Earliest.AddTicks(-1), Now));
    }

    [Fact]
    public void An_EventCannotBe_TooFarAhead()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Applied().AddNote(
            JobInterestEventKind.Note,
            "oi",
            Now + JobInterestEvent.FurthestAhead + TimeSpan.FromDays(1),
            Now));
    }

    [Fact]
    public void The_BoundsThemselves_AreAccepted()
    {
        var interest = Applied();

        Assert.Equal(
            JobInterestEvent.Earliest,
            interest.AddNote(JobInterestEventKind.Note, "oi", JobInterestEvent.Earliest, Now)
                .OccurredAt);

        Assert.Equal(
            Now + JobInterestEvent.FurthestAhead,
            interest.AddNote(
                JobInterestEventKind.Note, "oi", Now + JobInterestEvent.FurthestAhead, Now)
                .OccurredAt);
    }

    [Fact]
    public void A_MovesDate_IsBoundedTheSameWay()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Applied().MoveTo(
            PipelineStage.Offer, null, null, JobInterestEvent.Earliest.AddTicks(-1), Now));
    }

    [Fact]
    public void An_EventKnows_WhoseItIs()
    {
        var interest = Applied();

        var written = interest.AddNote(JobInterestEventKind.Note, "oi", Now, Now);

        Assert.Equal(User, written.UserId);
        Assert.Equal(interest.Id, written.JobInterestId);
        Assert.NotEqual(Guid.Empty, written.Id);
    }

    private static JobInterest Applied()
    {
        var interest = JobInterest.For(User, Job, Now);
        interest.MoveTo(PipelineStage.Applied, null, null, Now, Now);

        return interest;
    }
}
