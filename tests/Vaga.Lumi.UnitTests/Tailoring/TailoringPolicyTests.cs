using Vaga.Lumi.Application.Tailoring;

namespace Vaga.Lumi.UnitTests.Tailoring;

/// <summary>
/// The daily limit: when a request is refused, and when the next one may be made.
/// </summary>
public sealed class TailoringPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Under_TheLimit_ARequest_IsAllowed()
    {
        var policy = new TailoringPolicy { DailyLimit = 3 };

        Assert.Null(policy.RefusedUntil([Now.AddHours(-2), Now.AddHours(-1)], Now));
    }

    /// <summary>
    /// At the limit, the answer is when the oldest recent request ages out of the window — a
    /// moment a <c>Retry-After</c> header can carry, rather than "tomorrow".
    /// </summary>
    [Fact]
    public void At_TheLimit_TheNextSlot_Opens_WhenTheOldestAgesOut()
    {
        var policy = new TailoringPolicy { DailyLimit = 2 };

        var until = policy.RefusedUntil([Now.AddHours(-1), Now.AddHours(-5)], Now);

        Assert.Equal(Now.AddHours(-5) + TailoringPolicy.Window, until);
    }

    /// <summary>
    /// A rolling window: what was asked for more than a day ago no longer counts, with no midnight
    /// in anybody's time zone deciding otherwise.
    /// </summary>
    [Fact]
    public void Requests_OlderThanTheWindow_DoNotCount()
    {
        var policy = new TailoringPolicy { DailyLimit = 2 };

        Assert.Null(policy.RefusedUntil(
            [Now.AddHours(-1), Now - TailoringPolicy.Window, Now.AddDays(-3)],
            Now));
    }

    /// <summary>
    /// Two requests that raced past the check together can leave more rows than the limit. The
    /// answer is still the moment one slot opens, which takes more than one request ageing out.
    /// </summary>
    [Fact]
    public void Over_TheLimit_TheSlot_Opens_WhenEnoughHaveAgedOut()
    {
        var policy = new TailoringPolicy { DailyLimit = 2 };

        var until = policy.RefusedUntil(
            [Now.AddHours(-1), Now.AddHours(-3), Now.AddHours(-6)],
            Now);

        Assert.Equal(Now.AddHours(-3) + TailoringPolicy.Window, until);
    }

    [Fact]
    public void The_Answer_DoesNotDepend_OnTheOrderTheRowsCameIn()
    {
        var policy = new TailoringPolicy { DailyLimit = 2 };

        Assert.Equal(
            policy.RefusedUntil([Now.AddHours(-1), Now.AddHours(-5)], Now),
            policy.RefusedUntil([Now.AddHours(-5), Now.AddHours(-1)], Now));
    }

    [Fact]
    public void The_Defaults_AreValid() => Assert.True(new TailoringPolicy().IsValid());

    [Theory]
    [InlineData(0, 5, 20)]
    [InlineData(400, 5, 20)]
    [InlineData(5, 0, 20)]
    [InlineData(5, 51, 20)]
    [InlineData(5, 5, 0)]
    [InlineData(5, 5, 501)]
    public void A_ValueOutsideItsBounds_IsInvalid(int pollSeconds, int batchSize, int dailyLimit)
    {
        var policy = new TailoringPolicy
        {
            PollInterval = TimeSpan.FromSeconds(pollSeconds),
            BatchSize = batchSize,
            DailyLimit = dailyLimit,
        };

        Assert.False(policy.IsValid());
    }
}
