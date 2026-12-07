using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Vaga.Lumi.Application.Rebase;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Infrastructure.Rebase;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace Vaga.Lumi.IntegrationTests.Rebase;

/// <summary>
/// Drives the catalogue client against a stub of the Rebase API.
/// </summary>
/// <remarks>
/// A stub rather than the real API: the real one needs a personal token that cannot live in a
/// public repository, it spends a budget of sixty calls a minute, and it cannot be asked for a 429,
/// a truncated body or a timeout on demand — which are the cases most likely to be handled wrongly.
/// The client is built by hand here, without the resilience pipeline, so that each assertion is
/// about this class. The pipeline has its own tests.
/// </remarks>
public sealed class RebaseCatalogClientTests : IAsyncLifetime
{
    private const string ExpectedPath = "/api/v1/agent/jobs";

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

    [Fact]
    public async Task Catalog_Reads_APageOfJobs()
    {
        StubJobs(Body(JobJson("dotnet-dev"), JobJson("go-dev")));

        var result = await GetAsync();

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Page);
        Assert.Equal(["dotnet-dev", "go-dev"], result.Page.Jobs.Select(job => job.Slug));
        Assert.Equal(2, result.Page.Total);
        Assert.Equal(1, result.Page.Pages);
        Assert.Equal(0, result.Page.Rejected);
        Assert.Null(result.RetryAfter);
    }

    /// <summary>
    /// The advert has to arrive as Markdown, which only happens when the request asks for it, and
    /// the paging has to match what was asked for — the API answers 422 rather than clamping, so a
    /// wrong parameter is a spent call that returns nothing.
    /// </summary>
    [Fact]
    public async Task Catalog_Requests_MarkdownAndTheAskedForPage()
    {
        StubJobs(Body());

        await GetAsync(new RebaseJobQuery { Page = 7, PageSize = 25 });

        var request = Assert.Single(_server.LogEntries).RequestMessage;

        Assert.NotNull(request);
        Assert.Equal(ExpectedPath, request.Path);
        Assert.Equal("GET", request.Method, ignoreCase: true);
        Assert.Contains("pagina=7", request.RawQuery, StringComparison.Ordinal);
        Assert.Contains("por_pagina=25", request.RawQuery, StringComparison.Ordinal);
        Assert.Contains("formato=markdown", request.RawQuery, StringComparison.Ordinal);
    }

    /// <summary>
    /// Hidden jobs are mirrored by default, so the provider must be told not to hide them. The
    /// parameter is inverted with respect to the query's own name, which is exactly the kind of
    /// thing that is wrong once and never noticed.
    /// </summary>
    [Theory]
    [InlineData(true, "esconder_ocultas=false")]
    [InlineData(false, "esconder_ocultas=true")]
    public async Task Catalog_Translates_TheHiddenJobsFlag(bool includeHidden, string expected)
    {
        StubJobs(Body());

        await GetAsync(new RebaseJobQuery { IncludeHidden = includeHidden });

        var request = Assert.Single(_server.LogEntries).RequestMessage;

        Assert.NotNull(request);
        Assert.Contains(expected, request.RawQuery, StringComparison.Ordinal);
    }

    /// <summary>
    /// Without this assertion every other test here would pass against a client that never sent
    /// the token, because the stub does not check it.
    /// </summary>
    [Fact]
    public async Task Catalog_Sends_TheTokenAsABearerHeader()
    {
        _server
            .Given(Request.Create()
                .WithPath(ExpectedPath)
                .UsingGet()
                .WithHeader("Authorization", $"Bearer {Token}"))
            .RespondWith(Response.Create().WithStatusCode(200).WithBody(Body()));

        // The stub matches only when the header is exact; anything else is a 404, which the client
        // reads as an unexpected response rather than as a page.
        Assert.True((await GetAsync()).IsSuccess);
    }

    /// <summary>
    /// The split that matters most. 401 is a bad token; 403 is a working token on an account
    /// without catalogue access, which the provider documents as not fixable by generating a new
    /// one. Collapsing them would mark a working credential invalid and send the owner to replace it.
    /// </summary>
    [Fact]
    public async Task Catalog_Separates_ARejectedTokenFromAnAccountWithoutAccess()
    {
        StubStatus(401);
        var rejected = await GetAsync();

        _server.Reset();
        StubStatus(403);
        var withoutAccess = await GetAsync();

        Assert.Equal(RebaseCatalogOutcome.TokenInvalid, rejected.Outcome);
        Assert.Equal(RebaseCatalogOutcome.AccountWithoutAccess, withoutAccess.Outcome);
    }

    [Theory]
    [InlineData(500, RebaseCatalogOutcome.Unavailable)]
    [InlineData(502, RebaseCatalogOutcome.Unavailable)]
    [InlineData(503, RebaseCatalogOutcome.Unavailable)]
    [InlineData(504, RebaseCatalogOutcome.Unavailable)]
    public async Task Catalog_Reads_AServerError_AsUnavailable(
        int statusCode,
        RebaseCatalogOutcome expected)
    {
        StubStatus(statusCode);

        Assert.Equal(expected, (await GetAsync()).Outcome);
    }

    /// <summary>
    /// A 422 on a parameter or a 404 on a renamed route means this client is asking for something
    /// the API does not offer. That is a bug here, not an outage there, so it must not be reported
    /// as something that will pass on its own.
    /// </summary>
    [Theory]
    [InlineData(400)]
    [InlineData(404)]
    [InlineData(422)]
    public async Task Catalog_Reads_ARejectedRequest_AsAnUnexpectedResponse(int statusCode)
    {
        StubStatus(statusCode);

        Assert.Equal(RebaseCatalogOutcome.UnexpectedResponse, (await GetAsync()).Outcome);
    }

    [Fact]
    public async Task Catalog_Reads_ARateLimit_WithTheRetryHint()
    {
        _server
            .Given(Request.Create().WithPath(ExpectedPath).UsingGet())
            .RespondWith(Response.Create()
                .WithStatusCode(429)
                .WithHeader("Retry-After", "45"));

        var result = await GetAsync();

        Assert.Equal(RebaseCatalogOutcome.RateLimited, result.Outcome);
        Assert.Equal(TimeSpan.FromSeconds(45), result.RetryAfter);
    }

    /// <summary>
    /// A 429 without the header still has to produce a usable hint, or a caller has nothing to
    /// wait on and will come straight back.
    /// </summary>
    [Fact]
    public async Task Catalog_Falls_BackToTheConfiguredCooldown_WhenA429CarriesNoHeader()
    {
        StubStatus(429);

        var result = await GetAsync();

        Assert.Equal(RebaseCatalogOutcome.RateLimited, result.Outcome);
        Assert.Equal(TimeSpan.FromSeconds(60), result.RetryAfter);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{\"data\":[")]
    [InlineData("[]")]
    public async Task Catalog_Reads_AnUnparseableBody_AsAnUnexpectedResponse(string body)
    {
        _server
            .Given(Request.Create().WithPath(ExpectedPath).UsingGet())
            .RespondWith(Response.Create()
                .WithStatusCode(200)
                .WithHeader("Content-Type", "application/json")
                .WithBody(body));

        Assert.Equal(RebaseCatalogOutcome.UnexpectedResponse, (await GetAsync()).Outcome);
    }

    /// <summary>
    /// A 200 with no envelope must not be read as an empty page: the sync closes every job it did
    /// not see in a round, so an empty page would close the whole catalogue.
    /// </summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"data\":[]}")]
    [InlineData("{\"meta\":{\"total\":0,\"pagina\":1,\"paginas\":0,\"por_pagina\":50}}")]
    public async Task Catalog_Refuses_ABodyWithoutBothHalvesOfTheEnvelope(string body)
    {
        _server
            .Given(Request.Create().WithPath(ExpectedPath).UsingGet())
            .RespondWith(Response.Create().WithStatusCode(200).WithBody(body));

        Assert.Equal(RebaseCatalogOutcome.UnexpectedResponse, (await GetAsync()).Outcome);
    }

    /// <summary>
    /// The declared length is checked first because it is free. It is a claim by the sender, so it
    /// is not what actually enforces the bound — see the test below.
    /// </summary>
    [Fact]
    public async Task Catalog_Refuses_ABodyLargerThanTheCeiling()
    {
        var padding = new string('x', 200_000);

        _server
            .Given(Request.Create().WithPath(ExpectedPath).UsingGet())
            .RespondWith(Response.Create()
                .WithStatusCode(200)
                .WithBody(Body(JobJson("big", description: padding))));

        var result = await GetAsync(maxResponseBytes: 64 * 1024);

        Assert.Equal(RebaseCatalogOutcome.UnexpectedResponse, result.Outcome);
    }

    /// <summary>
    /// The same ceiling, with no <c>Content-Length</c> to short-circuit the check. This is the test
    /// that proves the copy loop stops, rather than the header check being the only guard — a
    /// chunked response from a third party would otherwise walk straight past it.
    /// </summary>
    [Fact]
    public async Task Catalog_Refuses_AnUndeclaredBodyLargerThanTheCeiling()
    {
        var limit = 64 * 1024;
        var bytes = Encoding.UTF8.GetBytes(Body(JobJson("big", description: new string('x', 200_000))));

        // Disposed, unlike the clients the other tests build: this one owns a handler that holds
        // the responses it handed out, so letting it fall out of scope would leave that ownership
        // chain decorative.
        using var client = new HttpClient(new UnmeasuredBodyHandler(bytes))
        {
            BaseAddress = new Uri("https://rebase.invalid/api/v1/"),
        };

        var result = await CreateClient(client, maxResponseBytes: limit)
            .GetJobsAsync(
                ProviderToken.Create(Token),
                new RebaseJobQuery(),
                TestContext.Current.CancellationToken);

        Assert.Equal(RebaseCatalogOutcome.UnexpectedResponse, result.Outcome);
    }

    [Fact]
    public async Task Catalog_Counts_TheEntriesItRefused()
    {
        StubJobs(Body(JobJson("good"), """{"title":"No slug here"}""", JobJson("also-good")));

        var result = await GetAsync();

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Page);
        Assert.Equal(2, result.Page.Jobs.Count);
        Assert.Equal(1, result.Page.Rejected);
    }

    [Fact]
    public async Task Catalog_Reads_ATimeout_AsUnavailable()
    {
        _server
            .Given(Request.Create().WithPath(ExpectedPath).UsingGet())
            .RespondWith(Response.Create()
                .WithStatusCode(200)
                .WithBody(Body())
                .WithDelay(TimeSpan.FromSeconds(5)));

        var result = await GetAsync(timeout: TimeSpan.FromMilliseconds(250));

        Assert.Equal(RebaseCatalogOutcome.Unavailable, result.Outcome);
    }

    [Fact]
    public async Task Catalog_Reads_AnUnreachableHost_AsUnavailable()
    {
        // Port 1: valid to configure, nothing listening.
        var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:1/api/v1/") };

        var result = await CreateClient(client).GetJobsAsync(
            ProviderToken.Create(Token),
            new RebaseJobQuery(),
            TestContext.Current.CancellationToken);

        Assert.Equal(RebaseCatalogOutcome.Unavailable, result.Outcome);
    }

    /// <summary>
    /// Cancellation the caller asked for is not an outage. Reporting it as one would make an
    /// abandoned request look like a verdict about the provider.
    /// </summary>
    [Fact]
    public async Task Catalog_Propagates_CancellationFromTheCaller()
    {
        _server
            .Given(Request.Create().WithPath(ExpectedPath).UsingGet())
            .RespondWith(Response.Create()
                .WithStatusCode(200)
                .WithBody(Body())
                .WithDelay(TimeSpan.FromSeconds(5)));

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CreateClient().GetJobsAsync(
                ProviderToken.Create(Token),
                new RebaseJobQuery(),
                cancellation.Token));
    }

    /// <summary>
    /// One call per request. The account has sixty a minute, and a retry hidden in this class — as
    /// opposed to in the pipeline, where it is configured and bounded — would multiply every page
    /// of every round by an unknown factor.
    /// </summary>
    [Fact]
    public async Task Catalog_Spends_ExactlyOneCall()
    {
        StubStatus(500);

        await GetAsync();

        Assert.Single(_server.LogEntries);
    }

    [Fact]
    public async Task Catalog_Rejects_AMissingTokenOrQuery()
    {
        var client = CreateClient();

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => client.GetJobsAsync(null!, new RebaseJobQuery(), TestContext.Current.CancellationToken));

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => client.GetJobsAsync(
                ProviderToken.Create(Token),
                null!,
                TestContext.Current.CancellationToken));
    }

    private void StubJobs(string body) =>
        _server
            .Given(Request.Create().WithPath(ExpectedPath).UsingGet())
            .RespondWith(Response.Create()
                .WithStatusCode(200)
                .WithHeader("Content-Type", "application/json")
                .WithBody(body));

    private void StubStatus(int statusCode) =>
        _server
            .Given(Request.Create().WithPath(ExpectedPath).UsingGet())
            .RespondWith(Response.Create().WithStatusCode(statusCode).WithBody("""{"error":{}}"""));

    // The space before the final brace is not decoration: two consecutive closing braces inside an
    // interpolated raw string literal would be read as an escape for one.
    private static string Body(params string[] jobs) =>
        $$"""
        {"data":[{{string.Join(",", jobs)}}],
         "meta":{"total":{{jobs.Length}},"pagina":1,"paginas":1,"por_pagina":50} }
        """;

    private static string JobJson(string slug, string description = "## Sobre") =>
        $$"""
        {"slug":"{{slug}}","title":"Dev","company":{"slug":"acme","name":"Acme"},
         "location":"Remoto","hires_in_brazil":"yes","remote":true,"work_mode":"remote",
         "remoto_comprovado":true,"seniority":"pleno","skills":["C#"],
         "skills_principais":["C#"],"skills_diferenciais":[],"hiring_models":["pj"],
         "published_at":"2026-12-01T09:00:00-03:00","first_seen_at":"2026-12-01T09:00:00-03:00",
         "closed_at":null,"apply_url":"https://acme.example/apply",
         "url":"https://rebasedev.com.br/jobs/{{slug}}","description":"Sobre",
         "description_md":"{{description}}","oculta":false}
        """;

    private Task<RebaseCatalogResult> GetAsync(
        RebaseJobQuery? query = null,
        TimeSpan? timeout = null,
        int? maxResponseBytes = null)
    {
        var client = new HttpClient
        {
            // The trailing slash is what makes the relative path resolve under /api/v1.
            BaseAddress = new Uri($"{_server.Url}/api/v1/"),
            Timeout = timeout ?? TimeSpan.FromSeconds(30),
        };

        return CreateClient(client, maxResponseBytes).GetJobsAsync(
            ProviderToken.Create(Token),
            query ?? new RebaseJobQuery(),
            TestContext.Current.CancellationToken);
    }

    private RebaseCatalogClient CreateClient(
        HttpClient? client = null,
        int? maxResponseBytes = null) =>
        new(
            client ?? new HttpClient
            {
                BaseAddress = new Uri($"{_server.Url}/api/v1/"),
                Timeout = TimeSpan.FromSeconds(30),
            },
            Options.Create(new RebaseOptions
            {
                MaxResponseBytes = maxResponseBytes ?? 8 * 1024 * 1024,
            }),
            NullLogger<RebaseCatalogClient>.Instance);

    /// <summary>
    /// Answers with a body whose length is not declared, by wrapping it in a stream that cannot be
    /// measured. That is what a chunked response looks like to <see cref="HttpClient"/>, and it is
    /// the case where the size ceiling has nothing but the copy loop to enforce it.
    /// </summary>
    private sealed class UnmeasuredBodyHandler : HttpMessageHandler
    {
        private readonly byte[] _body;

        /// <summary>
        /// The responses handed out, kept so this handler can dispose them.
        /// </summary>
        /// <remarks>
        /// A handler normally gives ownership of the response to whoever called it, and the client
        /// under test does dispose what it receives. Keeping a reference anyway costs one field and
        /// makes the ownership visible to a reader and to static analysis, rather than leaving both
        /// to infer it across the <see cref="HttpClient"/> boundary. Disposing twice is harmless:
        /// <see cref="HttpResponseMessage.Dispose()"/> is idempotent.
        /// </remarks>
        private readonly List<HttpResponseMessage> _handedOut = [];

        public UnmeasuredBodyHandler(byte[] body) => _body = body;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var content = new StreamContent(new UnmeasuredStream(new MemoryStream(_body)));

            content.Headers.ContentLength = null;

            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };

            _handedOut.Add(response);

            return Task.FromResult(response);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (var response in _handedOut)
                {
                    response.Dispose();
                }

                _handedOut.Clear();
            }

            base.Dispose(disposing);
        }
    }

    /// <summary>A read-only stream that refuses to report its length.</summary>
    private sealed class UnmeasuredStream : Stream
    {
        private readonly Stream _inner;

        public UnmeasuredStream(Stream inner) => _inner = inner;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => _inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) =>
            _inner.Read(buffer, offset, count);

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default) =>
            _inner.ReadAsync(buffer, cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
