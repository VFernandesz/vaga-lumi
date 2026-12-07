using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Rebase;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Infrastructure.Rebase;

namespace Vaga.Lumi.IntegrationTests.Rebase;

/// <summary>
/// The handler chain as it is actually registered: resilience pipeline, shared call budget and the
/// two typed clients.
/// </summary>
/// <remarks>
/// <para>
/// These tests go through the real registration rather than composing handlers by hand, because the
/// substance of this task is the order of the handlers and the shape of the retry predicate. A test
/// that rebuilt the chain itself would be asserting against its own copy of the thing under test.
/// </para>
/// <para>
/// The network is replaced at the primary handler, so no socket is opened and no clock is waited
/// on: every assertion is about how many attempts were made and what came back. That is also what
/// lets the base address stay <c>https</c>, which the options refuse to do without — the token
/// travels in an <c>Authorization</c> header on every call.
/// </para>
/// </remarks>
public sealed class RebaseClientRegistrationTests
{
    private const string Token = "rbj_aaaaaaaaaaaaaaaa";

    /// <summary>
    /// A 5xx is somebody else's restart. Retrying it is the whole reason the pipeline exists.
    /// </summary>
    [Fact]
    public async Task Catalog_Retries_AServerError_AndSucceeds()
    {
        using var world = Build((_, attempt) =>
            attempt == 1 ? Status(HttpStatusCode.ServiceUnavailable) : Page());

        var result = await world.GetCatalogAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal(2, world.Catalog.Attempts);
    }

    [Fact]
    public async Task Catalog_Retries_ATransportFailure()
    {
        using var world = Build((_, attempt) => attempt == 1
            ? throw new HttpRequestException("The connection was reset.")
            : Page());

        var result = await world.GetCatalogAsync();

        Assert.True(result.IsSuccess);
        Assert.Equal(2, world.Catalog.Attempts);
    }

    /// <summary>
    /// Bounded, and bounded by configuration. An unbounded retry against an API that allows sixty
    /// calls a minute would spend the account's whole budget on one page.
    /// </summary>
    [Fact]
    public async Task Catalog_Stops_RetryingAtTheConfiguredLimit()
    {
        using var world = Build((_, _) => Status(HttpStatusCode.BadGateway));

        var result = await world.GetCatalogAsync();

        Assert.Equal(RebaseCatalogOutcome.Unavailable, result.Outcome);

        // One attempt plus the two retries the test configuration allows.
        Assert.Equal(3, world.Catalog.Attempts);
    }

    /// <summary>
    /// 429 says the budget is spent. Retrying it spends more of it, and the call budget already
    /// holds calls back after one — a retry here would be fighting it.
    /// </summary>
    /// <remarks>
    /// The cooldown is set to a millisecond on purpose, which is what makes this a test of the
    /// retry predicate. Left at its default, the budget's own hold would refuse the second attempt
    /// and the assertion below would pass even with 429 wrongly listed as transient — the two
    /// mechanisms agree here, and a test that cannot tell them apart pins neither.
    /// </remarks>
    [Fact]
    public async Task Catalog_Never_RetriesARateLimit()
    {
        using var world = Build(
            (_, _) => Status(HttpStatusCode.TooManyRequests),
            overrides: new Dictionary<string, string?>
            {
                ["Rebase:RateLimitCooldown"] = "00:00:00.001",
            });

        var result = await world.GetCatalogAsync();

        Assert.Equal(RebaseCatalogOutcome.RateLimited, result.Outcome);
        Assert.Equal(1, world.Catalog.Attempts);
    }

    /// <summary>
    /// A verdict about the token or the request does not change by being repeated, and for 401 the
    /// repeat spends budget on a credential already known to be rejected.
    /// </summary>
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, RebaseCatalogOutcome.TokenInvalid)]
    [InlineData(HttpStatusCode.Forbidden, RebaseCatalogOutcome.AccountWithoutAccess)]
    [InlineData(HttpStatusCode.UnprocessableContent, RebaseCatalogOutcome.UnexpectedResponse)]
    [InlineData(HttpStatusCode.NotFound, RebaseCatalogOutcome.UnexpectedResponse)]
    public async Task Catalog_Never_RetriesAVerdict(
        HttpStatusCode statusCode,
        RebaseCatalogOutcome expected)
    {
        using var world = Build((_, _) => Status(statusCode));

        var result = await world.GetCatalogAsync();

        Assert.Equal(expected, result.Outcome);
        Assert.Equal(1, world.Catalog.Attempts);
    }

    /// <summary>
    /// The circuit breaker. Once the API has failed enough times in the sampling window, calls stop
    /// being attempted at all — which is the difference between a sync round that gives up and one
    /// that keeps a dead API company for the length of its total timeout.
    /// </summary>
    [Fact]
    public async Task Catalog_Stops_CallingOnceTheCircuitOpens()
    {
        using var world = Build((_, _) => Status(HttpStatusCode.InternalServerError));

        await world.GetCatalogAsync();
        await world.GetCatalogAsync();

        var attemptsBefore = world.Catalog.Attempts;
        var result = await world.GetCatalogAsync();

        Assert.Equal(RebaseCatalogOutcome.Unavailable, result.Outcome);
        Assert.Equal(attemptsBefore, world.Catalog.Attempts);
    }

    /// <summary>
    /// The probe gets no pipeline. It runs while a person waits on a form, where failing fast beats
    /// being thorough, and a hidden retry would multiply every save of a token against a budget of
    /// sixty calls a minute.
    /// </summary>
    [Fact]
    public async Task Probe_Makes_ExactlyOneCall_WhateverHappens()
    {
        using var world = Build(
            (_, _) => Page(),
            (_, _) => Status(HttpStatusCode.ServiceUnavailable));

        var status = await world.ProbeAsync();

        Assert.Equal(RebaseTokenStatus.Unavailable, status);
        Assert.Equal(1, world.Probe.Attempts);
    }

    /// <summary>
    /// The reason the budget is a singleton rather than a per-client handler. The probe and the
    /// catalogue are separate typed clients spending the same sixty calls a minute, so what one of
    /// them learns from a response header has to hold the other one back.
    /// </summary>
    [Fact]
    public async Task Clients_Share_OneAccountBudget()
    {
        var reset = DateTimeOffset.UtcNow.AddMinutes(1).ToString("O");

        using var world = Build(
            (_, _) => Page(),
            (_, _) => Status(
                HttpStatusCode.OK,
                ("X-RateLimit-Remaining", "0"),
                ("X-RateLimit-Reset", reset)));

        // The probe succeeds, and its answer says the account's minute is spent.
        Assert.Equal(RebaseTokenStatus.Valid, await world.ProbeAsync());

        var result = await world.GetCatalogAsync();

        Assert.Equal(RebaseCatalogOutcome.RateLimited, result.Outcome);

        // Not merely refused: never sent. A budget that let the call out and relied on the API to
        // say no would be spending the very calls it exists to protect.
        Assert.Equal(0, world.Catalog.Attempts);
    }

    /// <summary>
    /// The budget's own refusal reaches the caller as a rate limit, not as an unexplained failure,
    /// and carries how long to wait.
    /// </summary>
    [Fact]
    public async Task Catalog_Reports_TheLocalBudget_AsARateLimit()
    {
        var reset = DateTimeOffset.UtcNow.AddMinutes(1).ToString("O");

        using var world = Build((_, _) => Status(
            HttpStatusCode.OK,
            ("X-RateLimit-Remaining", "0"),
            ("X-RateLimit-Reset", reset)));

        // The first call returns a page the mapper refuses; what matters is that it taught the
        // budget the window is spent.
        await world.GetCatalogAsync();

        var result = await world.GetCatalogAsync();

        Assert.Equal(RebaseCatalogOutcome.RateLimited, result.Outcome);
        Assert.NotNull(result.RetryAfter);
        Assert.True(
            result.RetryAfter > TimeSpan.FromSeconds(30),
            $"The hint was {result.RetryAfter}.");
    }

    /// <summary>
    /// Plain HTTP would put the token on the wire in clear text on every call, so the options
    /// refuse it. The check runs when the settings are first read, which is start-up rather than
    /// the first sync — a typo should not wait twelve hours to surface.
    /// </summary>
    [Fact]
    public void Registration_Refuses_ABaseAddressThatIsNotHttps()
    {
        using var world = Build(
            (_, _) => Page(),
            overrides: new Dictionary<string, string?>
            {
                ["Rebase:BaseAddress"] = "http://rebase.invalid/api/v1/",
            });

        Assert.Throws<OptionsValidationException>(
            () => world.Provider.GetRequiredService<IOptions<RebaseOptions>>().Value);
    }

    /// <summary>
    /// A budget above the provider's documented sixty is not a configuration choice, it is a
    /// mistake that spends somebody else's quota. Configuration may tighten the limit, never
    /// loosen it.
    /// </summary>
    [Fact]
    public void Registration_Refuses_ABudgetAboveTheProvidersLimit()
    {
        using var world = Build(
            (_, _) => Page(),
            overrides: new Dictionary<string, string?> { ["Rebase:CallsPerMinute"] = "600" });

        Assert.Throws<OptionsValidationException>(
            () => world.Provider.GetRequiredService<IOptions<RebaseOptions>>().Value);
    }

    /// <summary>
    /// The budget is consulted inside the per-attempt timeout, so waiting for it has to fit inside
    /// one attempt. If it did not, a wait for the local budget would surface as an attempt timeout,
    /// be retried as a network failure, and spend the calls the budget was holding back.
    /// </summary>
    [Fact]
    public void Registration_Refuses_ABudgetWaitLongerThanOneAttempt()
    {
        using var world = Build(
            (_, _) => Page(),
            overrides: new Dictionary<string, string?>
            {
                ["Rebase:MaxBudgetWait"] = "00:00:30",
                ["Rebase:CatalogAttemptTimeout"] = "00:00:10",
            });

        Assert.Throws<OptionsValidationException>(
            () => world.Provider.GetRequiredService<IOptions<RebaseOptions>>().Value);
    }

    private static World Build(
        Func<HttpRequestMessage, int, HttpResponseMessage> catalog,
        Func<HttpRequestMessage, int, HttpResponseMessage>? probe = null,
        Dictionary<string, string?>? overrides = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Rebase:BaseAddress"] = "https://rebase.invalid/api/v1/",
            ["Rebase:Timeout"] = "00:00:10",

            // Small but still inside every bound the options enforce, so a failing pipeline costs
            // milliseconds rather than the production backoff.
            ["Rebase:RetryBaseDelay"] = "00:00:00.010",
            ["Rebase:MaxRetryAttempts"] = "2",
            ["Rebase:MaxBudgetWait"] = "00:00:00.200",
            ["Rebase:CatalogAttemptTimeout"] = "00:00:05",
            ["Rebase:CatalogTotalTimeout"] = "00:00:30",
            ["Rebase:CallBurst"] = "20",
        };

        foreach (var (key, value) in overrides ?? [])
        {
            settings[key] = value;
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();

        var catalogHandler = new ScriptedHandler(catalog);
        var probeHandler = new ScriptedHandler(probe ?? ((_, _) => Page()));

        var services = new ServiceCollection();

        services.AddLogging();
        services.AddSingleton(TimeProvider.System);

        RebaseClientRegistration.AddRebaseClients(services, configuration);

        // Replacing the primary handler keeps the whole registered chain — pipeline, budget — and
        // swaps only the socket at the end of it. Calling AddHttpClient again with the same type
        // arguments addresses the client already registered above, so the name never has to be
        // guessed at as a string.
        services.AddHttpClient<IRebaseCatalog, RebaseCatalogClient>()
            .ConfigurePrimaryHttpMessageHandler(() => catalogHandler);

        services.AddHttpClient<IRebaseTokenProbe, RebaseTokenProbe>()
            .ConfigurePrimaryHttpMessageHandler(() => probeHandler);

        return new World(services.BuildServiceProvider(), catalogHandler, probeHandler);
    }

    private static HttpResponseMessage Status(
        HttpStatusCode statusCode,
        params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(statusCode);

        foreach (var (name, value) in headers)
        {
            response.Headers.TryAddWithoutValidation(name, value);
        }

        return response;
    }

    private static HttpResponseMessage Page() => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            """
            {"data":[{"slug":"dev","title":"Dev"}],
             "meta":{"total":1,"pagina":1,"paginas":1,"por_pagina":50} }
            """),
    };

    /// <summary>The provider under test, with the two handlers that stand in for the network.</summary>
    private sealed record World(
        ServiceProvider Provider,
        ScriptedHandler Catalog,
        ScriptedHandler Probe) : IDisposable
    {
        public Task<RebaseCatalogResult> GetCatalogAsync() =>
            Provider.GetRequiredService<IRebaseCatalog>().GetJobsAsync(
                ProviderToken.Create(Token),
                new RebaseJobQuery(),
                TestContext.Current.CancellationToken);

        public Task<RebaseTokenStatus> ProbeAsync() =>
            Provider.GetRequiredService<IRebaseTokenProbe>().ProbeAsync(
                ProviderToken.Create(Token),
                TestContext.Current.CancellationToken);

        public void Dispose() => Provider.Dispose();
    }

    /// <summary>
    /// Stands in for the network, counting attempts. The attempt number is passed to the script so
    /// a test can say "fail the first call and answer the second" without keeping its own counter.
    /// </summary>
    private sealed class ScriptedHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, int, HttpResponseMessage> _respond;
        private int _attempts;

        public ScriptedHandler(Func<HttpRequestMessage, int, HttpResponseMessage> respond) =>
            _respond = respond;

        public int Attempts => Volatile.Read(ref _attempts);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(_respond(request, Interlocked.Increment(ref _attempts)));
    }
}
