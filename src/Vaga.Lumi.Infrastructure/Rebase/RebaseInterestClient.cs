using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.CircuitBreaker;
using Polly.Timeout;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Infrastructure.Rebase;

/// <summary>
/// Hides and unhides a job through <c>PUT</c> and <c>DELETE /eu/ocultas/{slug}</c>.
/// </summary>
/// <remarks>
/// <para>
/// The shape of the pair is the provider's, and it is the shape this application's own routes were
/// given in the previous change: a <c>PUT</c> to assert the state, a <c>DELETE</c> to withdraw it,
/// no body either way, and both idempotent. That is what lets a delivery be retried without
/// anything keeping track of whether it already happened.
/// </para>
/// <para>
/// No response body is read. The provider answers <c>{"oculta": …}</c>, which is what was just
/// sent back again; believing it over the request would only create a way for the two to disagree.
/// The status code carries everything that matters, including the 404 that means the slug is not
/// one the provider knows.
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
    /// Relative and without a leading slash, so it resolves under the configured <c>/api/v1/</c>
    /// rather than at the host root.
    /// </summary>
    private const string HiddenPath = "eu/ocultas";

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
            BuildPath(slug));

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
            LogCircuitOpen(_logger);
            return InterestDeliveryResult.Failed(JobInterestDeliveryFailure.Unavailable);
        }
        catch (TimeoutRejectedException)
        {
            LogTimedOut(_logger);
            return InterestDeliveryResult.Failed(JobInterestDeliveryFailure.Unavailable);
        }
        catch (HttpRequestException exception)
        {
            LogUnreachable(_logger, exception);
            return InterestDeliveryResult.Failed(JobInterestDeliveryFailure.Unavailable);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Cancellation nobody asked for is a timeout wearing the wrong exception type.
            LogTimedOut(_logger, exception);
            return InterestDeliveryResult.Failed(JobInterestDeliveryFailure.Unavailable);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                LogDelivered(_logger, hidden);

                return InterestDeliveryResult.Delivered;
            }

            return Classify(response);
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
    private static string BuildPath(string slug) =>
        $"{HiddenPath}/{Uri.EscapeDataString(slug)}";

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
    /// 404 is the one this route adds. It does not mean "already not hidden" — the provider
    /// documents both calls as idempotent and answers 200 for a job already in the asked-for
    /// state — it means the slug is in neither the catalogue nor this account's hidden list.
    /// Nothing about that changes by asking again, so it is permanent.
    /// </para>
    /// </remarks>
    private InterestDeliveryResult Classify(HttpResponseMessage response)
    {
        var status = (int)response.StatusCode;

        LogRejected(_logger, status);

        return response.StatusCode switch
        {
            HttpStatusCode.Unauthorized =>
                InterestDeliveryResult.Failed(JobInterestDeliveryFailure.TokenRejected),

            HttpStatusCode.Forbidden =>
                InterestDeliveryResult.Failed(JobInterestDeliveryFailure.AccountWithoutAccess),

            HttpStatusCode.NotFound =>
                InterestDeliveryResult.Failed(JobInterestDeliveryFailure.JobUnknown),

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

    // No slug in any of these. A slug names a job somebody chose to hide, which is a statement
    // about a person's job search, and the logs are not the place for it (security rule 10).

    [LoggerMessage(
        EventId = 1501,
        Level = LogLevel.Debug,
        Message = "The provider accepted a hidden-job change (hidden: {Hidden}).")]
    private static partial void LogDelivered(ILogger logger, bool hidden);

    [LoggerMessage(
        EventId = 1502,
        Level = LogLevel.Warning,
        Message = "The provider refused a hidden-job change with status {Status}.")]
    private static partial void LogRejected(ILogger logger, int status);

    [LoggerMessage(
        EventId = 1503,
        Level = LogLevel.Warning,
        Message = "The circuit to the provider is open; the hidden-job change was not sent.")]
    private static partial void LogCircuitOpen(ILogger logger);

    [LoggerMessage(
        EventId = 1504,
        Level = LogLevel.Warning,
        Message = "A hidden-job change timed out.")]
    private static partial void LogTimedOut(ILogger logger, Exception? exception = null);

    [LoggerMessage(
        EventId = 1505,
        Level = LogLevel.Warning,
        Message = "The provider could not be reached to send a hidden-job change.")]
    private static partial void LogUnreachable(ILogger logger, Exception exception);
}
