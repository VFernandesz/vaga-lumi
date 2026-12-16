using Vaga.Lumi.Application.Tailoring;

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
        Assert.Equal(12_000, policy.ReservedTokensPerRequest);
        Assert.Equal(2_000, policy.MaxOutputTokens);
        Assert.True(policy.IsValid());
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
