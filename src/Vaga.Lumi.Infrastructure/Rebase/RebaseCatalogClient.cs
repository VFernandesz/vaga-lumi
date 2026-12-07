using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.CircuitBreaker;
using Polly.Timeout;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Rebase;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Infrastructure.Rebase.Contracts;

namespace Vaga.Lumi.Infrastructure.Rebase;

/// <summary>
/// Reads pages of jobs from <c>GET /agent/jobs</c>.
/// </summary>
/// <remarks>
/// <para>
/// The resilience strategy, the shared call budget and the pooled connection all live in the
/// handler chain the typed client was registered with, not here. This class is left with the three
/// things that are genuinely its own: building a request the API will accept, deciding what each
/// response means, and reading the body without trusting it.
/// </para>
/// <para>
/// It returns a result and throws nothing a caller has to catch, apart from the cancellation the
/// caller itself asked for. Every failure the provider can hand out is an ordinary day for a sync
/// job, and the sync has to record which one it was.
/// </para>
/// </remarks>
internal sealed partial class RebaseCatalogClient : IRebaseCatalog
{
    /// <summary>
    /// Relative and without a leading slash, so it resolves under the configured
    /// <c>/api/v1/</c> path rather than at the host root.
    /// </summary>
    private const string JobsPath = "agent/jobs";

    private readonly HttpClient _client;
    private readonly RebaseOptions _options;
    private readonly ILogger<RebaseCatalogClient> _logger;

    public RebaseCatalogClient(
        HttpClient client,
        IOptions<RebaseOptions> options,
        ILogger<RebaseCatalogClient> logger)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _client = client;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<RebaseCatalogResult> GetJobsAsync(
        ProviderToken token,
        RebaseJobQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(query);

        using var request = new HttpRequestMessage(HttpMethod.Get, BuildPath(query));

        // On the request, never on the client: the client is pooled and shared across users, so a
        // header set on it would outlive this call and leak into the next user's request.
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Reveal());

        HttpResponseMessage response;

        try
        {
            // ResponseHeadersRead, because the body is read under a size cap below rather than
            // buffered whole by HttpClient before this method sees it.
            response = await _client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (RebaseBudgetExhaustedException exception)
        {
            // The local budget, not the provider. Reported the same way, because the caller's
            // choice is the same: stop the round and come back later.
            return RebaseCatalogResult.Failure(
                RebaseCatalogOutcome.RateLimited,
                exception.RetryAfter);
        }
        catch (BrokenCircuitException)
        {
            LogCircuitOpen(_logger);
            return RebaseCatalogResult.Failure(RebaseCatalogOutcome.Unavailable);
        }
        catch (TimeoutRejectedException)
        {
            LogTimedOut(_logger);
            return RebaseCatalogResult.Failure(RebaseCatalogOutcome.Unavailable);
        }
        catch (HttpRequestException exception)
        {
            LogUnreachable(_logger, exception);
            return RebaseCatalogResult.Failure(RebaseCatalogOutcome.Unavailable);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Cancellation nobody asked for is a timeout wearing the wrong exception type.
            LogTimedOut(_logger, exception);
            return RebaseCatalogResult.Failure(RebaseCatalogOutcome.Unavailable);
        }

        using (response)
        {
            if (response.StatusCode != HttpStatusCode.OK)
            {
                return Classify(response);
            }

            var page = await ReadPageAsync(response, cancellationToken).ConfigureAwait(false);

            if (page is null)
            {
                return RebaseCatalogResult.Failure(RebaseCatalogOutcome.UnexpectedResponse);
            }

            LogPageRead(_logger, page.Jobs.Count, page.Rejected, page.Page);

            if (page.Rejected > 0)
            {
                // Loud on purpose. A non-zero count is the first sign of a contract change, and it
                // is the kind of thing that is easy to let run for weeks while jobs quietly vanish.
                LogRejectedEntries(_logger, page.Rejected, page.Page);
            }

            return RebaseCatalogResult.Success(page);
        }
    }

    /// <summary>
    /// Builds the relative path with its query string.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The page bounds are enforced by <see cref="RebaseJobQuery"/> before the request is built,
    /// because the API answers 422 rather than clamping — asking for 100 jobs a page returns
    /// nothing and still spends a call.
    /// </para>
    /// <para>
    /// <c>formato=markdown</c> is always sent: it is what adds <c>description_md</c> to each entry,
    /// and the advert is stored and rendered as Markdown. The values here are integers and fixed
    /// literals, so there is nothing to escape; it is written with the invariant culture anyway, so
    /// a host locale that formats integers with separators cannot produce a 422.
    /// </para>
    /// </remarks>
    private static string BuildPath(RebaseJobQuery query)
    {
        var builder = new StringBuilder(JobsPath);

        builder.Append(CultureInfo.InvariantCulture, $"?pagina={query.Page}");
        builder.Append(CultureInfo.InvariantCulture, $"&por_pagina={query.PageSize}");
        builder.Append("&formato=markdown");
        builder.Append(query.IncludeHidden ? "&esconder_ocultas=false" : "&esconder_ocultas=true");

        return builder.ToString();
    }

    /// <summary>
    /// Turns a non-200 response into an outcome.
    /// </summary>
    /// <remarks>
    /// The 401/403 split is the one that matters: the provider documents 401 as a bad token and 403
    /// as a working token on an account without catalogue access, adding that a new token does not
    /// fix the second. Collapsing them would mark a working credential invalid and send the user to
    /// replace it. The status code carries all of this, so the error body is never parsed.
    /// </remarks>
    private RebaseCatalogResult Classify(HttpResponseMessage response)
    {
        var status = (int)response.StatusCode;

        LogRejected(_logger, status);

        return response.StatusCode switch
        {
            HttpStatusCode.Unauthorized =>
                RebaseCatalogResult.Failure(RebaseCatalogOutcome.TokenInvalid),

            HttpStatusCode.Forbidden =>
                RebaseCatalogResult.Failure(RebaseCatalogOutcome.AccountWithoutAccess),

            HttpStatusCode.TooManyRequests => RebaseCatalogResult.Failure(
                RebaseCatalogOutcome.RateLimited,
                response.Headers.RetryAfter?.Delta ?? _options.RateLimitCooldown),

            // A 5xx, a redirect this client did not follow, or anything else: somebody else's
            // problem, and it says nothing about the token or the request.
            _ when status >= 500 => RebaseCatalogResult.Failure(RebaseCatalogOutcome.Unavailable),

            // Any other 4xx — a 422 on a parameter, a 404 on a renamed route — means this client is
            // asking for something the API does not offer. Retrying would repeat the mistake.
            _ when status >= 400 =>
                RebaseCatalogResult.Failure(RebaseCatalogOutcome.UnexpectedResponse),

            _ => RebaseCatalogResult.Failure(RebaseCatalogOutcome.Unavailable),
        };
    }

    /// <summary>
    /// Reads and maps the body, or returns <c>null</c> if it cannot be trusted.
    /// </summary>
    private async Task<RebaseJobPage?> ReadPageAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var body = await ReadBoundedBodyAsync(response, cancellationToken).ConfigureAwait(false);

        if (body is null)
        {
            return null;
        }

        using (body)
        {
            JobListPayload? payload;

            try
            {
                // The generated JsonTypeInfo, not a type argument: that is what keeps the read on
                // the compile-time metadata instead of falling back to reflection.
                payload = JsonSerializer.Deserialize(body, RebaseJsonContext.Default.JobListPayload);
            }
            catch (JsonException exception)
            {
                // The exception message quotes the offending JSON, so it is not logged: the body is
                // third-party content and nothing guarantees it holds no personal data.
                LogUnreadableBody(_logger, exception.LineNumber ?? -1);
                return null;
            }

            var page = RebaseJobMapper.MapPage(payload);

            if (page is null)
            {
                LogMissingEnvelope(_logger);
            }

            return page;
        }
    }

    /// <summary>
    /// Copies the response body into memory, refusing to read past the configured ceiling.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>Content-Length</c> is checked first because it is free, but it is not relied on: it is
    /// absent on a chunked response and is in any case a claim by the sender. The copy loop is what
    /// actually enforces the bound, which is why it stops at the limit instead of reading the whole
    /// stream and measuring afterwards.
    /// </para>
    /// <para>
    /// The body is buffered rather than parsed from the live stream so that the connection is not
    /// held open for the duration of the mapping, and so that a slow trickle of bytes cannot keep a
    /// deserializer waiting outside the resilience pipeline's timeout.
    /// </para>
    /// </remarks>
    private async Task<MemoryStream?> ReadBoundedBodyAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var limit = _options.MaxResponseBytes;

        if (response.Content.Headers.ContentLength is { } declared && declared > limit)
        {
            LogBodyTooLarge(_logger, limit);
            return null;
        }

        var stream = await response.Content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);

        await using (stream.ConfigureAwait(false))
        {
            var buffer = new MemoryStream();

            try
            {
                var chunk = new byte[81920];

                while (true)
                {
                    var read = await stream
                        .ReadAsync(chunk, cancellationToken)
                        .ConfigureAwait(false);

                    if (read == 0)
                    {
                        break;
                    }

                    if (buffer.Length + read > limit)
                    {
                        LogBodyTooLarge(_logger, limit);
                        await buffer.DisposeAsync().ConfigureAwait(false);
                        return null;
                    }

                    await buffer.WriteAsync(
                        chunk.AsMemory(0, read),
                        cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                await buffer.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            buffer.Position = 0;
            return buffer;
        }
    }

    // Compile-time templates (CA1848), and none of them takes a string. That is not a style
    // choice: it means no part of a token, a URL or a response body can reach a log line by way of
    // somebody adding a parameter to a call site in a hurry (security rule 10).

    [LoggerMessage(
        EventId = 1201,
        Level = LogLevel.Information,
        Message = "Read {Count} jobs from Rebase page {Page}, refusing {Rejected} entries.")]
    private static partial void LogPageRead(ILogger logger, int count, int rejected, int page);

    [LoggerMessage(
        EventId = 1202,
        Level = LogLevel.Warning,
        Message = "Refused {Rejected} unusable entries on Rebase page {Page}. "
            + "A non-zero count suggests the catalogue contract changed.")]
    private static partial void LogRejectedEntries(ILogger logger, int rejected, int page);

    [LoggerMessage(
        EventId = 1203,
        Level = LogLevel.Warning,
        Message = "The Rebase catalogue answered {StatusCode}.")]
    private static partial void LogRejected(ILogger logger, int statusCode);

    [LoggerMessage(
        EventId = 1204,
        Level = LogLevel.Warning,
        Message = "The Rebase API could not be reached while reading the catalogue.")]
    private static partial void LogUnreachable(ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = 1205,
        Level = LogLevel.Warning,
        Message = "A Rebase catalogue call timed out.")]
    private static partial void LogTimedOut(ILogger logger, Exception? exception = null);

    [LoggerMessage(
        EventId = 1206,
        Level = LogLevel.Warning,
        Message = "The resilience circuit for the Rebase catalogue is open; no call was attempted.")]
    private static partial void LogCircuitOpen(ILogger logger);

    [LoggerMessage(
        EventId = 1207,
        Level = LogLevel.Error,
        Message = "The Rebase catalogue body is not readable JSON, at line {Line}.")]
    private static partial void LogUnreadableBody(ILogger logger, long line);

    [LoggerMessage(
        EventId = 1208,
        Level = LogLevel.Error,
        Message = "The Rebase catalogue body is missing its data or meta envelope.")]
    private static partial void LogMissingEnvelope(ILogger logger);

    [LoggerMessage(
        EventId = 1209,
        Level = LogLevel.Error,
        Message = "The Rebase catalogue body is larger than the {Limit} byte ceiling and was not read.")]
    private static partial void LogBodyTooLarge(ILogger logger, int limit);
}
