using Vaga.Lumi.Infrastructure.Rebase;

namespace Vaga.Lumi.IntegrationTests.Rebase;

public sealed class RebaseOptionsTests
{
    /// <summary>
    /// The bug this guards against is quiet. <see cref="HttpClient"/> resolves a relative request
    /// URI the way a browser resolves a link, so a base address without a trailing slash drops its
    /// last segment: <c>https://host/api/v1</c> plus <c>eu/skills</c> gives
    /// <c>https://host/api/eu/skills</c>. The API answers 404, and a probe that read 404 as a
    /// verdict would report a perfectly good token as broken.
    /// </summary>
    [Theory]
    [InlineData("https://rebasedev.com.br/api/v1")]
    [InlineData("https://rebasedev.com.br/api/v1/")]
    public void ResolvedBaseAddress_Keeps_TheWholeConfiguredPath(string configured)
    {
        var options = new RebaseOptions { BaseAddress = configured };

        var resolved = new Uri(options.ResolvedBaseAddress, "eu/skills");

        Assert.Equal("https://rebasedev.com.br/api/v1/eu/skills", resolved.AbsoluteUri);
    }

    [Fact]
    public void TheDefault_PointsAtTheDocumentedApiRoot()
    {
        var options = new RebaseOptions();

        Assert.True(options.IsValid());
        Assert.Equal(
            "https://rebasedev.com.br/api/v1/",
            options.ResolvedBaseAddress.AbsoluteUri);
    }

    /// <summary>
    /// The token rides in the <c>Authorization</c> header of every call, so a plain-HTTP base
    /// address would put it on the wire in clear text. Refused at start-up rather than allowed with
    /// a warning nobody reads.
    /// </summary>
    [Theory]
    [InlineData("http://rebasedev.com.br/api/v1/")]
    [InlineData("http://localhost:8080/api/v1/")]
    public void IsValid_Refuses_APlainHttpBaseAddress(string configured)
    {
        Assert.False(new RebaseOptions { BaseAddress = configured }.IsValid());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("/api/v1/")]
    [InlineData("ftp://rebasedev.com.br/api/v1/")]
    public void IsValid_Refuses_AnythingThatIsNotAnAbsoluteHttpsUrl(string configured)
    {
        Assert.False(new RebaseOptions { BaseAddress = configured }.IsValid());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(61)]
    public void IsValid_Refuses_AnUnusableTimeout(int seconds)
    {
        var options = new RebaseOptions { Timeout = TimeSpan.FromSeconds(seconds) };

        Assert.False(options.IsValid());
    }

    /// <summary>
    /// The provider documents sixty calls a minute per account. Configuration may tighten that,
    /// never loosen it: a larger number here would not buy more calls, it would just spend the
    /// account's quota and earn 429s.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(61)]
    [InlineData(600)]
    public void IsValid_Refuses_ACallBudgetOutsideTheProvidersLimit(int callsPerMinute)
    {
        Assert.False(new RebaseOptions { CallsPerMinute = callsPerMinute }.IsValid());
    }

    [Fact]
    public void TheDefaultBudget_Leaves_MarginUnderTheProvidersLimit()
    {
        var options = new RebaseOptions();

        Assert.True(options.CallsPerMinute < 60);
        Assert.True(options.IsValid());
    }

    /// <summary>
    /// The refill period is what turns "fifty a minute" into pacing. Getting it wrong by a factor
    /// of sixty is the kind of mistake that only shows up as a rate limit in production.
    /// </summary>
    [Theory]
    [InlineData(60, 1000)]
    [InlineData(50, 1200)]
    [InlineData(30, 2000)]
    public void ReplenishmentPeriod_Spreads_TheBudgetAcrossTheMinute(
        int callsPerMinute,
        int expectedMilliseconds)
    {
        var options = new RebaseOptions { CallsPerMinute = callsPerMinute };

        Assert.Equal(expectedMilliseconds, options.ReplenishmentPeriod.TotalMilliseconds);
    }

    /// <summary>
    /// The budget is consulted inside the per-attempt timeout. A wait that does not fit inside one
    /// attempt would surface as an attempt timeout, be retried as if it were a network failure, and
    /// spend the very calls the budget was holding back.
    /// </summary>
    [Fact]
    public void IsValid_Refuses_ABudgetWaitLongerThanOneAttempt()
    {
        var options = new RebaseOptions
        {
            MaxBudgetWait = TimeSpan.FromSeconds(30),
            CatalogAttemptTimeout = TimeSpan.FromSeconds(30),
        };

        Assert.False(options.IsValid());
    }

    /// <summary>
    /// A total that does not exceed one attempt cuts the first retry off before it runs, which
    /// looks like a retry policy and is not one.
    /// </summary>
    [Fact]
    public void IsValid_Refuses_ATotalTimeoutThatLeavesNoRoomForARetry()
    {
        var options = new RebaseOptions
        {
            CatalogAttemptTimeout = TimeSpan.FromSeconds(45),
            CatalogTotalTimeout = TimeSpan.FromSeconds(45),
        };

        Assert.False(options.IsValid());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1024)]
    public void IsValid_Refuses_AResponseCeilingTooSmallForAPage(int maxResponseBytes)
    {
        Assert.False(new RebaseOptions { MaxResponseBytes = maxResponseBytes }.IsValid());
    }
}
