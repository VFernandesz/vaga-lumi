using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Domain.Interests;
using Vaga.Lumi.Infrastructure.Rebase;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace Vaga.Lumi.IntegrationTests.Rebase;

/// <summary>
/// Drives the hidden-list client against a stub of the Rebase API.
/// </summary>
/// <remarks>
/// A stub for the reasons the catalogue client's tests give, and one more that matters here: this
/// client <em>writes</em>. Pointing it at the real API would hide and unhide jobs on somebody's
/// account every time the suite ran. The client is built by hand, without the resilience pipeline,
/// so each assertion is about this class.
/// </remarks>
public sealed class RebaseInterestClientTests : IAsyncLifetime
{
    private const string Slug = "dotnet-dev";
    private const string ExpectedPath = "/api/v1/eu/ocultas/dotnet-dev";

    // A run of one repeated character after the documented rbj_ prefix. A realistic-looking token
    // has real entropy, and the secret scanner guarding this public repository cannot tell a
    // convincing fixture from a leak — nor should it have to guess.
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

    /// <summary>
    /// The pair of methods is the contract: a <c>PUT</c> asserts the state and a <c>DELETE</c>
    /// withdraws it. Sending the wrong one would unhide every job this application hid.
    /// </summary>
    [Theory]
    [InlineData(true, "PUT")]
    [InlineData(false, "DELETE")]
    public async Task Hiding_And_Unhiding_UseTheMethodTheProviderDocuments(
        bool hidden,
        string expected)
    {
        StubStatus(hidden ? 200 : 204);

        var result = await SendAsync(hidden);

        Assert.True(result.IsSuccess);

        var request = Assert.Single(_server.LogEntries).RequestMessage;

        Assert.NotNull(request);
        Assert.Equal(ExpectedPath, request.Path);
        Assert.Equal(expected, request.Method, ignoreCase: true);
    }

    /// <summary>
    /// The provider answers 200 to a hide and 204 to some of its withdrawals. Reading success as
    /// one exact code would turn a delivery that landed into one retried for ever.
    /// </summary>
    [Theory]
    [InlineData(200)]
    [InlineData(204)]
    public async Task Any_SuccessfulStatus_CountsAsDelivered(int status)
    {
        StubStatus(status);

        Assert.True((await SendAsync(hidden: true)).IsSuccess);
    }

    /// <summary>
    /// Without this assertion every other test here would pass against a client that never sent
    /// the token, because the stub does not check it.
    /// </summary>
    [Fact]
    public async Task The_Token_TravelsAsABearerHeader()
    {
        StubStatus(200);

        await SendAsync(hidden: true);

        var request = Assert.Single(_server.LogEntries).RequestMessage;

        Assert.NotNull(request);
        Assert.Equal($"Bearer {Token}", Assert.Single(request.Headers!["Authorization"]));
    }

    /// <summary>
    /// The one status this route adds, and the one most easily read backwards. A 404 is not
    /// "already not hidden" — the provider answers 200 for a job already in the asked-for state —
    /// it is a slug it does not know, which asking again cannot change.
    /// </summary>
    [Fact]
    public async Task A_NotFound_IsAnUnknownJobAndNotASecondSuccess()
    {
        StubStatus(404);

        var result = await SendAsync(hidden: true);

        Assert.False(result.IsSuccess);
        Assert.Equal(JobInterestDeliveryFailure.JobUnknown, result.Failure);
    }

    /// <summary>
    /// The 401/403 split, which must not be collapsed: only the first means the token is bad, and
    /// the provider documents that a new token does not fix the second.
    /// </summary>
    [Theory]
    [InlineData(401, JobInterestDeliveryFailure.TokenRejected)]
    [InlineData(403, JobInterestDeliveryFailure.AccountWithoutAccess)]
    [InlineData(422, JobInterestDeliveryFailure.Refused)]
    [InlineData(405, JobInterestDeliveryFailure.Refused)]
    [InlineData(500, JobInterestDeliveryFailure.Unavailable)]
    [InlineData(503, JobInterestDeliveryFailure.Unavailable)]
    public async Task Each_RefusalIsReadAsWhatItMeans(
        int status,
        JobInterestDeliveryFailure expected)
    {
        StubStatus(status);

        Assert.Equal(expected, (await SendAsync(hidden: true)).Failure);
    }

    [Fact]
    public async Task A_RateLimit_CarriesTheProvidersOwnWait()
    {
        _server
            .Given(Request.Create().WithPath(ExpectedPath).UsingPut())
            .RespondWith(Response.Create()
                .WithStatusCode(429)
                .WithHeader("Retry-After", "42"));

        var result = await SendAsync(hidden: true);

        Assert.Equal(JobInterestDeliveryFailure.RateLimited, result.Failure);
        Assert.Equal(TimeSpan.FromSeconds(42), result.RetryAfter);
    }

    /// <summary>
    /// A 429 with no hint still has to produce one, or the dispatcher would have nothing to wait
    /// for and would come straight back.
    /// </summary>
    [Fact]
    public async Task A_RateLimitWithNoHint_FallsBackToTheConfiguredCooldown()
    {
        StubStatus(429);

        var result = await SendAsync(hidden: true);

        Assert.Equal(new RebaseOptions().RateLimitCooldown, result.RetryAfter);
    }

    [Fact]
    public async Task An_UnreachableProvider_IsNotTheTokensFault()
    {
        var client = new HttpClient
        {
            // A port nothing is listening on, which fails at connect rather than at HTTP.
            BaseAddress = new Uri("http://127.0.0.1:1/api/v1/"),
            Timeout = TimeSpan.FromSeconds(5),
        };

        var result = await CreateClient(client).SetHiddenAsync(
            ProviderToken.Create(Token),
            Slug,
            hidden: true,
            TestContext.Current.CancellationToken);

        Assert.Equal(JobInterestDeliveryFailure.Unavailable, result.Failure);
    }

    /// <summary>
    /// A slug reaches here from a row the provider itself filled, which is as close to safe as
    /// third-party data gets and still not a reason to paste it into a URL. Escaping means nobody
    /// has to reason about which values would address a different route.
    /// </summary>
    [Fact]
    public async Task A_SlugWithASlash_StaysOneSegment()
    {
        _server
            .Given(Request.Create().WithPath("/api/v1/eu/ocultas/*").UsingPut())
            .RespondWith(Response.Create().WithStatusCode(200));

        await CreateClient().SetHiddenAsync(
            ProviderToken.Create(Token),
            "odd/slug",
            hidden: true,
            TestContext.Current.CancellationToken);

        var request = Assert.Single(_server.LogEntries).RequestMessage;

        Assert.NotNull(request);
        Assert.Equal("/api/v1/eu/ocultas/odd%2Fslug", request.Url[request.Url.IndexOf(
            "/api/v1/",
            StringComparison.Ordinal)..]);
    }

    /// <summary>
    /// One call per delivery. The account has sixty a minute, and the row's attempt count is the
    /// number the give-up rule is built on — a retry hidden in this class would make it a lie.
    /// </summary>
    [Fact]
    public async Task A_Delivery_SpendsExactlyOneCall()
    {
        StubStatus(500);

        await SendAsync(hidden: true);

        Assert.Single(_server.LogEntries);
    }

    [Fact]
    public async Task No_BodyIsSentEitherWay()
    {
        StubStatus(200);

        await SendAsync(hidden: true);

        var request = Assert.Single(_server.LogEntries).RequestMessage;

        Assert.NotNull(request);
        Assert.True(string.IsNullOrEmpty(request.Body));
    }

    [Fact]
    public async Task The_Client_RefusesAMissingTokenOrSlug()
    {
        var client = CreateClient();

        await Assert.ThrowsAsync<ArgumentNullException>(() => client.SetHiddenAsync(
            null!,
            Slug,
            hidden: true,
            TestContext.Current.CancellationToken));

        await Assert.ThrowsAsync<ArgumentException>(() => client.SetHiddenAsync(
            ProviderToken.Create(Token),
            "  ",
            hidden: true,
            TestContext.Current.CancellationToken));
    }

    private void StubStatus(int statusCode) =>
        _server
            .Given(Request.Create().WithPath(ExpectedPath))
            .RespondWith(Response.Create().WithStatusCode(statusCode));

    private Task<InterestDeliveryResult> SendAsync(bool hidden) =>
        CreateClient().SetHiddenAsync(
            ProviderToken.Create(Token),
            Slug,
            hidden,
            TestContext.Current.CancellationToken);

    private RebaseInterestClient CreateClient(HttpClient? client = null) =>
        new(
            client ?? new HttpClient
            {
                // The trailing slash is what makes the relative path resolve under /api/v1.
                BaseAddress = new Uri($"{_server.Url}/api/v1/"),
                Timeout = TimeSpan.FromSeconds(30),
            },
            Options.Create(new RebaseOptions()),
            NullLogger<RebaseInterestClient>.Instance);
}
