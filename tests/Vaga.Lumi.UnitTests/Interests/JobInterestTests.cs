using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.UnitTests.Interests;

/// <summary>
/// The four decisions and their undo, and the one property the routes rest on: applying the same
/// one twice changes nothing.
/// </summary>
public sealed class JobInterestTests
{
    private static readonly Guid User = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Job = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void For_Decides_Nothing()
    {
        var interest = JobInterest.For(User, Job, Now);

        Assert.Equal(User, interest.UserId);
        Assert.Equal(Job, interest.JobId);
        Assert.False(interest.Tracked);
        Assert.False(interest.Hidden);
        Assert.Null(interest.TrackedAt);
        Assert.Null(interest.HiddenAt);
        Assert.Equal(Now, interest.CreatedAt);
        Assert.Equal(Now, interest.UpdatedAt);
        Assert.True(interest.IsEmpty);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("job")]
    public void For_Refuses_AMissingIdentifier(string? missing)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => JobInterest.For(
            missing == "job" ? User : Guid.Empty,
            missing == "job" ? Guid.Empty : Job,
            Now));
    }

    [Fact]
    public void Track_Records_WhenItStarted()
    {
        var interest = JobInterest.For(User, Job, Now);

        Assert.True(interest.Apply(JobInterestAction.Track, Now.AddHours(1)));
        Assert.True(interest.Tracked);
        Assert.Equal(Now.AddHours(1), interest.TrackedAt);
        Assert.Equal(Now.AddHours(1), interest.UpdatedAt);
        Assert.False(interest.IsEmpty);
    }

    [Fact]
    public void Hide_Records_WhenItWasHidden()
    {
        var interest = JobInterest.For(User, Job, Now);

        Assert.True(interest.Apply(JobInterestAction.Hide, Now.AddHours(1)));
        Assert.True(interest.Hidden);
        Assert.Equal(Now.AddHours(1), interest.HiddenAt);
        Assert.False(interest.IsEmpty);
    }

    /// <summary>
    /// The property the routes rest on. A <c>PUT</c> that arrives twice — a double click, a retry
    /// after a timeout — must leave the same state and say that nothing moved, or the timestamp
    /// would drift to mean "when a button was last pressed".
    /// </summary>
    [Theory]
    [InlineData(JobInterestAction.Track)]
    [InlineData(JobInterestAction.Hide)]
    public void Applying_TheSameDecisionTwice_ChangesNothing(JobInterestAction action)
    {
        var interest = JobInterest.For(User, Job, Now);

        Assert.True(interest.Apply(action, Now.AddHours(1)));
        Assert.False(interest.Apply(action, Now.AddHours(2)));
        Assert.Equal(Now.AddHours(1), interest.UpdatedAt);
    }

    [Theory]
    [InlineData(JobInterestAction.Untrack)]
    [InlineData(JobInterestAction.Unhide)]
    public void Undoing_WhatWasNeverDone_ChangesNothing(JobInterestAction action)
    {
        var interest = JobInterest.For(User, Job, Now);

        Assert.False(interest.Apply(action, Now.AddHours(1)));
        Assert.Equal(Now, interest.UpdatedAt);
        Assert.True(interest.IsEmpty);
    }

    [Fact]
    public void Untrack_Clears_TheTimestampWithTheFlag()
    {
        var interest = JobInterest.For(User, Job, Now);
        interest.Apply(JobInterestAction.Track, Now);

        Assert.True(interest.Apply(JobInterestAction.Untrack, Now.AddHours(1)));
        Assert.False(interest.Tracked);
        Assert.Null(interest.TrackedAt);
        Assert.Equal(Now.AddHours(1), interest.UpdatedAt);
    }

    [Fact]
    public void Unhide_Clears_TheTimestampWithTheFlag()
    {
        var interest = JobInterest.For(User, Job, Now);
        interest.Apply(JobInterestAction.Hide, Now);

        Assert.True(interest.Apply(JobInterestAction.Unhide, Now.AddHours(1)));
        Assert.False(interest.Hidden);
        Assert.Null(interest.HiddenAt);
    }

    /// <summary>
    /// Following and hiding are independent, which is the whole reason they are two flags. A
    /// process that ended badly is followed and hidden at once.
    /// </summary>
    [Fact]
    public void Following_And_Hiding_DoNotDisturbEachOther()
    {
        var interest = JobInterest.For(User, Job, Now);

        interest.Apply(JobInterestAction.Track, Now);
        interest.Apply(JobInterestAction.Hide, Now.AddHours(1));

        Assert.True(interest.Tracked);
        Assert.True(interest.Hidden);

        interest.Apply(JobInterestAction.Unhide, Now.AddHours(2));

        Assert.True(interest.Tracked);
        Assert.Equal(Now, interest.TrackedAt);
        Assert.False(interest.Hidden);
    }

    [Fact]
    public void An_EmptiedRow_IsEmptyAgain()
    {
        var interest = JobInterest.For(User, Job, Now);

        interest.Apply(JobInterestAction.Track, Now);
        interest.Apply(JobInterestAction.Hide, Now);
        interest.Apply(JobInterestAction.Untrack, Now);
        interest.Apply(JobInterestAction.Unhide, Now);

        Assert.True(interest.IsEmpty);
    }

    [Fact]
    public void Apply_Refuses_AnActionItDoesNotKnow()
    {
        var interest = JobInterest.For(User, Job, Now);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => interest.Apply((JobInterestAction)99, Now));
    }
}
