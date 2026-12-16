using Vaga.Lumi.Application.Tailoring;
using Vaga.Lumi.Domain.Resumes;
using Vaga.Lumi.Domain.Tailoring;

namespace Vaga.Lumi.UnitTests.Tailoring;

/// <summary>
/// The daily token budget: a request is allowed only if its reservation still fits.
/// </summary>
public sealed class LlmPolicyTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 15, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Defaults_AreTheDocumentedOnes_AndValid()
    {
        var policy = new LlmPolicy();

        Assert.Equal(200_000, policy.DailyTokenLimit);
        Assert.Equal(13_000, policy.ReservedTokensPerRequest);
        Assert.Equal(6_000, policy.MaxOutputTokens);
        Assert.True(policy.IsValid());
    }

    /// <summary>
    /// The largest request the prompt allows is forty lines of 400 characters and a 6,000-character
    /// advert. An answer cut at the output limit is invalid JSON and still paid for, so the limit
    /// has to fit forty full lines, and the reservation has to cover that request whole.
    /// </summary>
    [Fact]
    public void Defaults_Fit_TheLargestRequest()
    {
        var policy = new LlmPolicy();
        var lines = BulletIds.MaxSent * ResumeBullet.TextMaxLength;

        var largestAnswer = (lines / 4) + (BulletIds.MaxSent * 15);
        var largestPrompt = ((lines + TailoringPrompt.AdvertMaxLength) / 4) + 1_000;

        Assert.True(policy.MaxOutputTokens >= largestAnswer, $"{policy.MaxOutputTokens} < {largestAnswer}");
        Assert.True(
            policy.ReservedTokensPerRequest >= largestPrompt + policy.MaxOutputTokens,
            $"{policy.ReservedTokensPerRequest} < {largestPrompt + policy.MaxOutputTokens}");
    }

    [Fact]
    public void UnderCap_Allows()
    {
        var policy = new LlmPolicy { DailyTokenLimit = 30_000, ReservedTokensPerRequest = 12_000 };

        Assert.Null(policy.RefusedUntil([(T0, 18_000)], T0.AddHours(1)));
    }

    [Fact]
    public void ReservationPushesOver_Refuses()
    {
        var policy = new LlmPolicy { DailyTokenLimit = 30_000, ReservedTokensPerRequest = 12_000 };

        Assert.NotNull(policy.RefusedUntil([(T0, 18_001)], T0.AddHours(1)));
    }

    [Fact]
    public void RetryAt_IsWhenEnoughAgesOut()
    {
        var policy = new LlmPolicy { DailyTokenLimit = 30_000, ReservedTokensPerRequest = 12_000 };

        var until = policy.RefusedUntil([(T0.AddHours(1), 10_000), (T0, 10_000)], T0.AddHours(2));

        Assert.Equal(T0.AddHours(24), until);
    }

    [Fact]
    public void RetryAt_WaitsFor_AsManyAsItTakes()
    {
        var policy = new LlmPolicy { DailyTokenLimit = 30_000, ReservedTokensPerRequest = 12_000 };

        var until = policy.RefusedUntil([(T0, 10_000), (T0.AddHours(1), 10_000), (T0.AddHours(2), 10_000)], T0.AddHours(3));

        Assert.Equal(T0.AddHours(25), until);
    }

    [Fact]
    public void Spending_OutsideTheWindow_IsIgnored()
    {
        var policy = new LlmPolicy { DailyTokenLimit = 30_000, ReservedTokensPerRequest = 12_000 };

        Assert.Null(policy.RefusedUntil([(T0.AddHours(-25), 30_000)], T0));
    }

    [Theory]
    [InlineData(999, 1, 2_000)]
    [InlineData(10_000_001, 1, 2_000)]
    [InlineData(10_000, 0, 2_000)]
    [InlineData(10_000, 10_001, 2_000)]
    [InlineData(10_000, 1, 255)]
    [InlineData(10_000, 1, 16_001)]
    public void OutOfBounds_IsInvalid(int limit, int reserved, int maxOutput) =>
        Assert.False(new LlmPolicy
        {
            DailyTokenLimit = limit,
            ReservedTokensPerRequest = reserved,
            MaxOutputTokens = maxOutput,
        }.IsValid());
}
