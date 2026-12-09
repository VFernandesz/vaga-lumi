using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;
using Polly.CircuitBreaker;
using Polly.Timeout;
using Vaga.Lumi.Application.Abstractions;

namespace Vaga.Lumi.Infrastructure.Rebase;

/// <summary>
/// Registers the typed clients that talk to the Rebase API, with their shared call budget and the
/// catalogue's resilience pipeline.
/// </summary>
/// <remarks>
/// Kept apart from <see cref="DependencyInjection"/> and visible to the integration tests on
/// purpose. The order of the handlers and the shape of the retry predicate are the substance of
/// this task, not glue, and a test that rebuilt the chain by hand would be asserting against its
/// own copy of the thing it is meant to be checking.
/// </remarks>
internal static class RebaseClientRegistration
{
    /// <summary>
    /// The resilience pipeline's name. One pipeline, so one circuit breaker, shared by every
    /// catalogue call.
    /// </summary>
    private const string CatalogPipelineName = "rebase-catalog";

    /// <summary>
    /// The pipeline guarding the calls that write the hidden list. Separate from the catalogue's,
    /// so a provider that is refusing writes does not open the circuit on the reads, and so the
    /// breaker's throughput threshold counts the handful of calls a delivery pass makes rather
    /// than mixing them with a round of pages.
    /// </summary>
    private const string InterestPipelineName = "rebase-interests";

    /// <summary>
    /// Identifies this instance to the API without naming its owner: nothing personal travels in a
    /// header to a third party.
    /// </summary>
    private const string UserAgent = "VagaLumi/1.0";

    internal static void AddRebaseClients(
        IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<RebaseOptions>()
            .Bind(configuration.GetSection(RebaseOptions.SectionName))
            .Validate(
                options => options.IsValid(),
                $"'{RebaseOptions.SectionName}' is invalid: the base address must be an absolute "
                + "https URL, the call budget must not exceed the provider's 60 calls a minute, "
                + "and each timeout must be positive and inside its documented bound.");

        // A singleton, because the 60-calls-a-minute limit belongs to the Rebase account rather
        // than to any one HttpClient. The probe and the catalogue are separate typed clients
        // spending the same budget, so a limiter owned by either would let the pair spend twice it.
        services.AddSingleton<RebaseCallBudget>();
        services.AddTransient<RebaseBudgetHandler>();

        var probe = services.AddHttpClient<IRebaseTokenProbe, RebaseTokenProbe>(
            (provider, client) =>
            {
                var options = provider.GetRequiredService<IOptions<RebaseOptions>>().Value;

                ConfigureCommon(client, options);

                // The probe owns its own timeout and gets no resilience pipeline. It runs while a
                // person waits on a form, where failing fast beats being thorough, and a retry
                // hidden here would multiply every save of a token by an unknown factor against a
                // budget of sixty calls a minute.
                client.Timeout = options.Timeout;
            });

        probe.AddHttpMessageHandler<RebaseBudgetHandler>();

        var catalog = services.AddHttpClient<IRebaseCatalog, RebaseCatalogClient>(
            (provider, client) =>
            {
                var options = provider.GetRequiredService<IOptions<RebaseOptions>>().Value;

                ConfigureCommon(client, options);

                // Infinite on purpose, and only safe because the pipeline below sets both a
                // per-attempt and a total timeout. HttpClient.Timeout applies to the whole
                // send — retries included — so leaving it at its default would cut a retry
                // sequence short and surface as a cancellation rather than as a timeout.
                client.Timeout = Timeout.InfiniteTimeSpan;
            });

        // Added before the budget handler, so it is the outer of the two: a retry then passes
        // through the budget again and costs a call, which is the truth — the provider counts
        // retries against the same sixty.
        catalog.AddResilienceHandler(CatalogPipelineName, BuildCatalogPipeline);
        catalog.AddHttpMessageHandler<RebaseBudgetHandler>();

        var interests = services.AddHttpClient<IRebaseInterests, RebaseInterestClient>(
            (provider, client) =>
            {
                var options = provider.GetRequiredService<IOptions<RebaseOptions>>().Value;

                ConfigureCommon(client, options);

                // A real timeout, unlike the catalogue's, because this chain has no retry for it
                // to cut short. One call, one bound.
                client.Timeout = options.InterestTimeout;
            });

        interests.AddResilienceHandler(InterestPipelineName, BuildInterestPipeline);
        interests.AddHttpMessageHandler<RebaseBudgetHandler>();
    }

    private static void ConfigureCommon(HttpClient client, RebaseOptions options)
    {
        client.BaseAddress = options.ResolvedBaseAddress;
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    /// <summary>
    /// Builds the catalogue's resilience pipeline: total timeout, retry, circuit breaker and
    /// per-attempt timeout, outermost first.
    /// </summary>
    /// <remarks>
    /// The order is the point. The total timeout is outermost so it bounds every attempt and every
    /// delay between them. Retry sits outside the breaker so a retried call is re-examined by it,
    /// and the per-attempt timeout is innermost so its expiry is one failed attempt rather than the
    /// end of the call.
    /// </remarks>
    private static void BuildCatalogPipeline(
        ResiliencePipelineBuilder<HttpResponseMessage> builder,
        ResilienceHandlerContext context)
    {
        var options = context.ServiceProvider
            .GetRequiredService<IOptions<RebaseOptions>>()
            .Value;

        builder
            .AddTimeout(options.CatalogTotalTimeout)
            .AddRetry(new HttpRetryStrategyOptions
            {
                MaxRetryAttempts = options.MaxRetryAttempts,
                Delay = options.RetryBaseDelay,
                BackoffType = DelayBackoffType.Exponential,

                // Jitter, so two instances that went down together do not come back in lockstep
                // and spend the whole minute budget in the same second.
                UseJitter = true,
                ShouldHandle = static args => ValueTask.FromResult(IsTransient(args.Outcome)),
            })
            .AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
            {
                FailureRatio = 0.5,

                // Low, unlike the package default. The sync makes tens of calls a round, not
                // thousands, so a threshold tuned for a busy web service would never be reached
                // and the breaker would be decoration.
                MinimumThroughput = 5,
                SamplingDuration = TimeSpan.FromSeconds(60),
                BreakDuration = TimeSpan.FromSeconds(30),
                ShouldHandle = static args => ValueTask.FromResult(IsTransient(args.Outcome)),
            })
            .AddTimeout(options.CatalogAttemptTimeout);
    }

    /// <summary>
    /// Builds the pipeline for the calls that write the hidden list: a circuit breaker, and
    /// nothing else.
    /// </summary>
    /// <remarks>
    /// <para>
    /// No retry, on purpose, and it is the one decision in this file worth arguing with. The
    /// outbox already retries: a failed delivery is written down with an attempt count and a due
    /// time, and the worker comes back for it. A retry hidden here would spend two or three calls
    /// inside what the row records as one attempt, so the attempt count — the number the give-up
    /// rule is built on — would stop meaning anything, and a provider that is down would cost
    /// three times the budget to discover it.
    /// </para>
    /// <para>
    /// The breaker stays, because it is the opposite: it is what stops a pass from making the
    /// same doomed call once per row while the provider is down.
    /// </para>
    /// </remarks>
    private static void BuildInterestPipeline(
        ResiliencePipelineBuilder<HttpResponseMessage> builder)
    {
        builder.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
        {
            FailureRatio = 0.5,

            // Lower still than the catalogue's. A delivery pass is a handful of calls, and a
            // threshold it could never reach would make the breaker decoration.
            MinimumThroughput = 3,
            SamplingDuration = TimeSpan.FromSeconds(60),
            BreakDuration = TimeSpan.FromSeconds(30),
            ShouldHandle = static args => ValueTask.FromResult(IsTransient(args.Outcome)),
        });
    }

    /// <summary>
    /// Whether an outcome is worth trying again.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only 5xx and transport failures, which is narrower than the package defaults and is what the
    /// plan asks for. The exclusions are deliberate:
    /// </para>
    /// <para>
    /// 429 is not transient in the sense that matters — it means the budget is spent, and retrying
    /// spends more of it. The call budget already holds calls back after a 429, so a retry here
    /// would fight it. It is also kept out of the breaker: being rate-limited is this client
    /// calling too often, not the provider being down, and tripping the breaker on it would punish
    /// the next round for this one's eagerness.
    /// </para>
    /// <para>
    /// 401, 403 and 422 are verdicts about the token or the request. Repeating them changes
    /// nothing and, for 401, spends budget on a credential already known to be rejected.
    /// </para>
    /// </remarks>
    private static bool IsTransient(Outcome<HttpResponseMessage> outcome)
    {
        if (outcome.Exception is { } exception)
        {
            // TimeoutRejectedException is the inner, per-attempt timeout firing. Everything else —
            // a spent local budget, a cancellation the caller asked for, a programming error —
            // either must not be retried or is not ours to retry.
            return exception is HttpRequestException or TimeoutRejectedException;
        }

        return outcome.Result is { } response && (int)response.StatusCode >= 500;
    }
}
