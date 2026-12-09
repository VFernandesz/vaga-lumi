using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.CircuitBreaker;
using Polly.Timeout;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Domain.Interests;
using Vaga.Lumi.Infrastructure.Rebase.Contracts;

namespace Vaga.Lumi.Infrastructure.Rebase;

/// <summary>
/// Writes this account's hidden list and pipeline, each through a pair of idempotent calls.
/// </summary>
/// <remarks>
/// <para>
/// Hiding is <c>PUT</c> and <c>DELETE /eu/ocultas/{slug}</c>; the pipeline is
/// <c>PUT /eu/vagas/{slug}</c> with the stage in the body and <c>DELETE</c> to leave the list. The
/// shape of both pairs is the provider's, and it is the shape this application's own routes were
/// given: assert the state, or withdraw it. That is what lets a delivery be retried without
/// anything keeping track of whether it already happened — the provider documents a repeated stage
/// as changing nothing at all, not even its own timestamp, and a removal as answering 204 for a
/// job already off the list.
/// </para>
/// <para>
/// No response body is read on either route. The provider answers with the state that was just
/// sent to it; believing its copy over the request would only create a way for the two to
/// disagree. The status code carries everything that matters, including the 404 that means the
/// slug is not one the provider knows and the 409 that means the account's list is full.
/// </para>
/// <para>
/// Like the catalogue client, it returns a result and throws nothing the caller has to catch
/// beyond its own cancellation. Every failure here is an ordinary day for a background job and
/// each leads to a different row being written.
/// </para>
/// </remarks>
internal sealed partial class RebaseInterestClient : IRebaseInterests
{
    /// <summary>
    /// Relative and without a leading slash, so they resolve under the configured <c>/api/v1/</c>
    /// rather than at the host root.
    /// </summary>
    private const string HiddenPath = "eu/ocultas";

    private const string PipelinePath = "eu/vagas";

    private readonly HttpClient _client;
    private readonly RebaseOptions _options;
    private readonly ILogger<RebaseInterestClient> _logger;

    public RebaseInterestClient(
        HttpClient client,
        IOptions<RebaseOptions> options,
        ILogger<RebaseInterestClient> logger)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _client = client;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>What a call was writing, for the log line and for reading a 409.</summary>
    private enum Wrote
    {
        Hiding,
        Stage,
    }

    public async Task<InterestDeliveryResult> SetHiddenAsync(
        ProviderToken token,
        string slug,
        bool hidden,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);

        using var request = new HttpRequestMessage(
            hidden ? HttpMethod.Put : HttpMethod.Delete,
            BuildPath(HiddenPath, slug));

        return await SendAsync(request, token, Wrote.Hiding, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<InterestDeliveryResult> SetStageAsync(
        ProviderToken token,
        string slug,
        PipelineStage? stage,
        PipelineOutcome? outcome,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);

        if (outcome is not null && stage != PipelineStage.Closed)
        {
            // The provider answers 422, which this client would then report as Refused and the row
            // would give up on a decision nothing was wrong with. The domain refuses the pairing
            // and so does the API, so reaching here is a bug on this side; failing loudly is how
            // it gets found in a test rather than in a row that stopped trying.
            throw new ArgumentException(
                "Only a closed process has an outcome.", nameof(outcome));
        }

        using var request = BuildStageRequest(slug, stage, outcome);

        return await SendAsync(request, token, Wrote.Stage, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Builds the write, which is a <c>PUT</c> with a body or a <c>DELETE</c> without one.
    /// </summary>
    private static HttpRequestMessage BuildStageRequest(
        string slug,
        PipelineStage? stage,
        PipelineOutcome? outcome)
    {
        var path = BuildPath(PipelinePath, slug);

        if (stage is not { } target)
        {
            return new HttpRequestMessage(HttpMethod.Delete, path);
        }

        var word = RebasePipelineWords.Of(target);

        // Closed carries the outcome and carries it even when there is none, because null is how
        // an ending is cleared. Every other stage sends the stage alone: the provider refuses the
        // field there, and it clears the ending by itself when a process leaves Closed.
        var content = target == PipelineStage.Closed
            ? JsonContent.Create(
                new ClosePayload
                {
                    Stage = word,
                    Outcome = outcome is { } ending ? RebasePipelineWords.Of(ending) : null,
                },
                RebaseJsonContext.Default.ClosePayload)
            : JsonContent.Create(
                new FollowPayload { Stage = word },
                RebaseJsonContext.Default.FollowPayload);

        return new HttpRequestMessage(HttpMethod.Put, path) { Content = content };
    }

    /// <summary>
    /// Sends one write and turns everything that can happen to it into a result.
    /// </summary>
    /// <remarks>
    /// Shared by both routes because the failure vocabulary is shared: the transport does not care
    /// which list was being written, and neither does the row that records why it has to wait.
    /// </remarks>
    private async Task<InterestDeliveryResult> SendAsync(
        HttpRequestMessage request,
        ProviderToken token,
        Wrote wrote,
        CancellationToken cancellationToken)
    {
        // On the request, never on the client: the client is pooled and shared across users, so a
        // header set on it would outlive this call and leak into the next user's request.
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Reveal());

        HttpResponseMessage response;

        try
        {
            response = await _client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (RebaseBudgetExhaustedException exception)
        {
            // The local budget, not the provider. Reported the same way, because the caller's
            // choice is the same: put the decision off and come back.
            return InterestDeliveryResult.Failed(
                JobInterestDeliveryFailure.RateLimited,
                exception.RetryAfter);
        }
        catch (BrokenCircuitException)
        {
            LogCircuitOpen(_logger, wrote);
            return InterestDeliveryResult.Failed(JobInterestDeliveryFailure.Unavailable);
        }
        catch (TimeoutRejectedException)
        {
            LogTimedOut(_logger, wrote);
            return InterestDeliveryResult.Failed(JobInterestDeliveryFailure.Unavailable);
        }
        catch (HttpRequestException exception)
        {
            LogUnreachable(_logger, wrote, exception);
            return InterestDeliveryResult.Failed(JobInterestDeliveryFailure.Unavailable);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Cancellation nobody asked for is a timeout wearing the wrong exception type.
            LogTimedOut(_logger, wrote, exception);
            return InterestDeliveryResult.Failed(JobInterestDeliveryFailure.Unavailable);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                LogDelivered(_logger, wrote);

                return InterestDeliveryResult.Delivered;
            }

            return Classify(response, wrote);
        }
    }

    /// <summary>
    /// Builds the relative path for one job.
    /// </summary>
    /// <remarks>
    /// The slug is escaped rather than trusted. It reaches here from a database row that came from
    /// the provider, which is as close to safe as third-party data gets and still not a reason to
    /// paste it into a URL: a value holding a slash or a question mark would address a different
    /// route, and the point of escaping is that nobody has to reason about which values can.
    /// </remarks>
    private static string BuildPath(string resource, string slug) =>
        $"{resource}/{Uri.EscapeDataString(slug)}";

    /// <summary>
    /// Turns a failed response into a reason.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The 401/403 split is the provider's and matters for the same reason it does in the
    /// catalogue client: 401 is a bad token, 403 is a working token on an account without
    /// catalogue access, and a new token does not fix the second.
    /// </para>
    /// <para>
    /// 404 does not mean "already in the asked-for state" — the provider documents both pairs as
    /// idempotent and answers success for a job already there — it means the slug is in neither
    /// the catalogue nor this account's list. Nothing about that changes by asking again, so it is
    /// permanent.
    /// </para>
    /// <para>
    /// 409 is read only on the pipeline route, where the provider documents it for a list that has
    /// reached its ceiling. That is about the account rather than the decision: the person pruning
    /// their Rebase list fixes it, so the stage waits instead of being thrown away. On the hidden
    /// route a 409 is undocumented, and an undocumented answer is this client asking for something
    /// the API does not offer.
    /// </para>
    /// </remarks>
    private InterestDeliveryResult Classify(HttpResponseMessage response, Wrote wrote)
    {
        var status = (int)response.StatusCode;

        LogRejected(_logger, wrote, status);

        return response.StatusCode switch
        {
            HttpStatusCode.Unauthorized =>
                InterestDeliveryResult.Failed(JobInterestDeliveryFailure.TokenRejected),

            HttpStatusCode.Forbidden =>
                InterestDeliveryResult.Failed(JobInterestDeliveryFailure.AccountWithoutAccess),

            HttpStatusCode.NotFound =>
                InterestDeliveryResult.Failed(JobInterestDeliveryFailure.JobUnknown),

            HttpStatusCode.Conflict when wrote == Wrote.Stage =>
                InterestDeliveryResult.Failed(JobInterestDeliveryFailure.ListFull),

            HttpStatusCode.TooManyRequests => InterestDeliveryResult.Failed(
                JobInterestDeliveryFailure.RateLimited,
                response.Headers.RetryAfter?.Delta ?? _options.RateLimitCooldown),

            // Somebody else's problem, and it says nothing about the token or the request.
            _ when status >= 500 =>
                InterestDeliveryResult.Failed(JobInterestDeliveryFailure.Unavailable),

            // Any other 4xx: a 422 on the slug, a 405 on a route that moved. This client is asking
            // for something the API does not offer, and repeating it repeats the mistake.
            _ when status >= 400 =>
                InterestDeliveryResult.Failed(JobInterestDeliveryFailure.Refused),

            _ => InterestDeliveryResult.Failed(JobInterestDeliveryFailure.Unavailable),
        };
    }

    // No slug and no stage in any of these. A slug names a job somebody chose to follow or hide,
    // and the stage says how that application is going; both are statements about a person's job
    // search, and the logs are not the place for either (security rule 10). What is left is enough
    // to work with: which list was being written, and what the provider said about it.

    [LoggerMessage(
        EventId = 1501,
        Level = LogLevel.Debug,
        Message = "The provider accepted a write to {Wrote}.")]
    private static partial void LogDelivered(ILogger logger, Wrote wrote);

    [LoggerMessage(
        EventId = 1502,
        Level = LogLevel.Warning,
        Message = "The provider refused a write to {Wrote} with status {Status}.")]
    private static partial void LogRejected(ILogger logger, Wrote wrote, int status);

    [LoggerMessage(
        EventId = 1503,
        Level = LogLevel.Warning,
        Message = "The circuit to the provider is open; the write to {Wrote} was not sent.")]
    private static partial void LogCircuitOpen(ILogger logger, Wrote wrote);

    [LoggerMessage(
        EventId = 1504,
        Level = LogLevel.Warning,
        Message = "A write to {Wrote} timed out.")]
    private static partial void LogTimedOut(
        ILogger logger,
        Wrote wrote,
        Exception? exception = null);

    [LoggerMessage(
        EventId = 1505,
        Level = LogLevel.Warning,
        Message = "The provider could not be reached to write to {Wrote}.")]
    private static partial void LogUnreachable(ILogger logger, Wrote wrote, Exception exception);
}
