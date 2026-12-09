using Vaga.Lumi.Application.Interests;

namespace Vaga.Lumi.UnitTests.Interests;

/// <summary>
/// The backoff, and the bounds configuration has to stay inside.
/// </summary>
/// <remarks>
/// Worth its own tests because it is arithmetic nobody reads twice and everybody depends on: the
/// delay between attempts, and the point at which there are no more.
/// </remarks>
public sealed class InterestDeliveryPolicyTests
{
    [Theory]
    [InlineData(1, 30)]
    [InlineData(2, 60)]
    [InlineData(3, 120)]
    [InlineData(4, 240)]
    [InlineData(5, 480)]
    [InlineData(6, 960)]
    [InlineData(7, 1800)]
    public void The_DelayDoubles_UntilItHitsTheCeiling(int attempts, int expectedSeconds)
    {
        var policy = new InterestDeliveryPolicy();

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), policy.NextDelay(attempts));
    }

    /// <summary>
    /// The seventh attempt would wait 32 minutes by doubling alone; the cap is what makes the
    /// answer 30. Without this the ceiling could be absent and every other case would still pass.
    /// </summary>
    [Fact]
    public void The_Ceiling_IsTheCeilingAndNotTheDoubling()
    {
        var policy = new InterestDeliveryPolicy { MaxAttempts = 20 };

        Assert.Equal(policy.MaxDelay, policy.NextDelay(7));
        Assert.Equal(policy.MaxDelay, policy.NextDelay(19));
    }

    [Fact]
    public void There_Is_NoDelayAfterTheLastAttempt()
    {
        var policy = new InterestDeliveryPolicy();

        Assert.Null(policy.NextDelay(policy.MaxAttempts));
        Assert.Null(policy.NextDelay(policy.MaxAttempts + 1));
    }

    /// <summary>
    /// An attempt count is one-based: there is no delay before the first attempt, so asking for
    /// one is a caller's mistake rather than a zero to return.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void An_AttemptBeforeTheFirst_IsRefused(int attempts)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new InterestDeliveryPolicy().NextDelay(attempts));
    }

    /// <summary>
    /// A large budget must not overflow the doubling into a negative or absurd delay. The clamp
    /// is silent when it works, which is exactly why it is asserted.
    /// </summary>
    [Fact]
    public void A_HugeAttemptCount_StillYieldsTheCeiling()
    {
        var policy = new InterestDeliveryPolicy { MaxAttempts = 50 };

        var delay = policy.NextDelay(49);

        Assert.Equal(policy.MaxDelay, delay);
    }

    [Fact]
    public void The_Defaults_AreValid()
    {
        Assert.True(new InterestDeliveryPolicy().IsValid());
    }

    [Theory]
    [InlineData("poll")]
    [InlineData("batch")]
    [InlineData("attempts")]
    [InlineData("base")]
    [InlineData("order")]
    [InlineData("blocked")]
    public void A_SettingOutsideItsBounds_IsRefused(string broken)
    {
        var policy = new InterestDeliveryPolicy();

        switch (broken)
        {
            case "poll": policy.PollInterval = TimeSpan.Zero; break;
            case "batch": policy.BatchSize = 0; break;
            case "attempts": policy.MaxAttempts = 0; break;
            case "base": policy.BaseDelay = TimeSpan.Zero; break;

            // The one that is not a bound but a relation: a ceiling below the first delay would
            // cap every wait to less than the policy says it starts at.
            case "order": policy.MaxDelay = policy.BaseDelay - TimeSpan.FromSeconds(1); break;
            case "blocked": policy.BlockedDelay = TimeSpan.Zero; break;
            default: throw new ArgumentOutOfRangeException(nameof(broken));
        }

        Assert.False(policy.IsValid());
    }
}
