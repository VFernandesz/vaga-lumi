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
}
