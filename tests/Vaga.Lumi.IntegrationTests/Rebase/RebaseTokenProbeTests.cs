using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Infrastructure.Rebase;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace Vaga.Lumi.IntegrationTests.Rebase;

/// <summary>
/// Drives the probe against a stub of the Rebase API.
/// </summary>
/// <remarks>
/// A stub rather than the real API, for three reasons: the real one needs a personal token that
/// cannot live in a public repository, it spends a 60-call-a-minute budget, and it cannot be asked
/// to return a 429 or a timeout on demand — which are the cases most likely to be handled wrongly.
/// </remarks>
public sealed class RebaseTokenProbeTests : IAsyncLifetime
{
    /// <summary>
    /// The path a correctly configured client must hit: the stub's base path plus the probe's own
    /// relative path. Hard-coded here so a change to either breaks the test.
    /// </summary>
    private const string ExpectedPath = "/api/v1/eu/skills";

    // Deliberately a run of one repeated character after the documented rbj_ prefix. A realistic
    // looking token here has real entropy, and the secret scanner that guards this public
    // repository cannot tell a convincing fixture from a leak — nor should it have to guess. This
    // shape keeps the scanner strict instead of teaching it to ignore a pattern.
    private const string Token = "rbj_aaaaaaaaaaaaaaaa";

    private WireMockServer _server = null!;

    public ValueTask InitializeAsync()
    {
        _server = WireMockServer.Start();
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _server.Stop();
        _server.Dispose();
        return ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(200, RebaseTokenStatus.Valid)]
    [InlineData(401, RebaseTokenStatus.Invalid)]
    [InlineData(403, RebaseTokenStatus.AccountWithoutAccess)]
    [InlineData(429, RebaseTokenStatus.RateLimited)]
    public async Task Probe_ReadsTheDocumentedStatusCodes(int statusCode, RebaseTokenStatus expected)
    {
        StubProbePath(statusCode);

        var status = await ProbeAsync();

        Assert.Equal(expected, status);
    }

    /// <summary>
    /// The distinction that matters most. The API documents 401 as a bad token and 403 as a valid
    /// token on an account without catalogue access, adding that generating another token does not
    /// fix it. Collapsing the two would send the user to replace a token that works.
    /// </summary>
    [Fact]
    public async Task Probe_Separates_ARejectedTokenFromAnAccountWithoutAccess()
    {
        StubProbePath(401);
        var rejected = await ProbeAsync();

        _server.Reset();
        StubProbePath(403);
        var withoutAccess = await ProbeAsync();

        Assert.NotEqual(rejected, withoutAccess);
        Assert.Equal(RebaseTokenStatus.Invalid, rejected);
        Assert.Equal(RebaseTokenStatus.AccountWithoutAccess, withoutAccess);
    }

    /// <summary>
    /// A 5xx says nothing about the token. Reading it as Invalid would discard a working credential
    /// over somebody else's outage.
    /// </summary>
    [Theory]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(503)]
    public async Task Probe_Reads_AServerError_AsUnavailable(int statusCode)
    {
        StubProbePath(statusCode);

        Assert.Equal(RebaseTokenStatus.Unavailable, await ProbeAsync());
    }

    /// <summary>
    /// A moved or renamed route answers 404. That is a bug in this client, not a verdict on the
    /// token, so it must not be reported as one.
    /// </summary>
    [Fact]
    public async Task Probe_Reads_ANotFound_AsUnavailable()
    {
        StubProbePath(404);

        Assert.Equal(RebaseTokenStatus.Unavailable, await ProbeAsync());
    }

    [Fact]
    public async Task Probe_Reads_ATimeout_AsUnavailable()
    {
        _server
            .Given(Request.Create().WithPath(ExpectedPath).UsingGet())
            .RespondWith(Response.Create().WithStatusCode(200).WithDelay(TimeSpan.FromSeconds(5)));

        var status = await ProbeAsync(timeout: TimeSpan.FromMilliseconds(250));

        Assert.Equal(RebaseTokenStatus.Unavailable, status);
    }

    [Fact]
    public async Task Probe_Reads_AnUnreachableHost_AsUnavailable()
    {
        var probe = new RebaseTokenProbe(
            // Port 1: valid to configure, nothing listening.
            new HttpClient { BaseAddress = new Uri("http://127.0.0.1:1/api/v1/") },
            NullLogger<RebaseTokenProbe>.Instance);

        var status = await probe.ProbeAsync(
            ProviderToken.Create(Token),
            TestContext.Current.CancellationToken);

        Assert.Equal(RebaseTokenStatus.Unavailable, status);
    }

    /// <summary>
    /// Cancellation the caller asked for is not an outage, so it propagates instead of being
    /// reported as <see cref="RebaseTokenStatus.Unavailable"/> — otherwise an abandoned request
    /// would look like a verdict about the provider.
    /// </summary>
    [Fact]
    public async Task Probe_Propagates_CancellationFromTheCaller()
    {
        _server
            .Given(Request.Create().WithPath(ExpectedPath).UsingGet())
            .RespondWith(Response.Create().WithStatusCode(200).WithDelay(TimeSpan.FromSeconds(5)));

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
        var probe = CreateProbe(TimeSpan.FromSeconds(30));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => probe.ProbeAsync(ProviderToken.Create(Token), cancellation.Token));
    }

    /// <summary>
    /// The token has to actually be sent, and as a bearer token. Without this assertion every test
    /// above would still pass against a client that forgot the header, because the stub does not
    /// check it.
    /// </summary>
    [Fact]
    public async Task Probe_Sends_TheTokenAsABearerHeader()
    {
        _server
            .Given(Request.Create()
                .WithPath(ExpectedPath)
                .UsingGet()
                .WithHeader("Authorization", $"Bearer {Token}"))
            .RespondWith(Response.Create().WithStatusCode(200).WithBody("[]"));

        // The stub only matches when the header is present and exact; anything else is a 404,
        // which the probe reports as Unavailable.
        Assert.Equal(RebaseTokenStatus.Valid, await ProbeAsync());
    }

    /// <summary>
    /// The probe hits the base address plus a relative path, which is easy to get wrong in a way
    /// that looks like a rejected token: a leading slash on the path would discard
    /// <c>/api/v1</c> and hit the host root instead.
    /// </summary>
    [Fact]
    public async Task Probe_Requests_TheAccountScopedRoute_UnderTheConfiguredBasePath()
    {
        StubProbePath(200);

        await ProbeAsync();

        var request = Assert.Single(_server.LogEntries);
        Assert.NotNull(request.RequestMessage);
        Assert.Equal(ExpectedPath, request.RequestMessage.Path);
        Assert.Equal("GET", request.RequestMessage.Method, ignoreCase: true);
    }

    /// <summary>
    /// One call per probe. The account has 60 a minute, and a retry hidden in the client would
    /// multiply every save by an unknown factor.
    /// </summary>
    [Fact]
    public async Task Probe_Spends_ExactlyOneCall()
    {
        StubProbePath(401);

        await ProbeAsync();

        Assert.Single(_server.LogEntries);
    }

    private void StubProbePath(int statusCode) =>
        _server
            .Given(Request.Create().WithPath(ExpectedPath).UsingGet())
            .RespondWith(Response.Create().WithStatusCode(statusCode).WithBody("[]"));

    private RebaseTokenProbe CreateProbe(TimeSpan timeout) =>
        new(
            new HttpClient
            {
                // The trailing slash is what makes the relative path resolve under /api/v1.
                BaseAddress = new Uri($"{_server.Url}/api/v1/"),
                Timeout = timeout,
            },
            NullLogger<RebaseTokenProbe>.Instance);

    private Task<RebaseTokenStatus> ProbeAsync(TimeSpan? timeout = null) =>
        CreateProbe(timeout ?? TimeSpan.FromSeconds(30))
            .ProbeAsync(ProviderToken.Create(Token), TestContext.Current.CancellationToken);
}
