using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Credentials;

namespace Vaga.Lumi.Infrastructure.Rebase;

/// <summary>
/// Probes a Rebase token by calling a route that requires it.
/// </summary>
/// <remarks>
/// <para>
/// The route is <c>eu/skills</c>: account-scoped, token-protected, and small. The obvious
/// alternative, <c>meta</c>, cannot work — the API documentation states it answers without a token,
/// so probing it would accept any string, including an empty one, and report success. There is no
/// token-introspection endpoint to use instead. <c>companies</c> was also rejected: it has no
/// pagination and returns the whole list.
/// </para>
/// <para>
/// The token goes on the request, never on the <see cref="HttpClient"/>: the client is pooled and
/// shared across users, so a header set on it would outlive the call that set it.
/// </para>
/// </remarks>
internal sealed partial class RebaseTokenProbe : IRebaseTokenProbe
{
    /// <summary>
    /// Relative on purpose, and with no leading slash: a leading slash would discard the base
    /// address's path and send the call to the host root.
    /// </summary>
    private const string ProbePath = "eu/skills";

    private readonly HttpClient _client;
    private readonly ILogger<RebaseTokenProbe> _logger;

    public RebaseTokenProbe(HttpClient client, ILogger<RebaseTokenProbe> logger)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(logger);
        _client = client;
        _logger = logger;
    }

    public async Task<RebaseTokenStatus> ProbeAsync(
        ProviderToken token,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);

        using var request = new HttpRequestMessage(HttpMethod.Get, ProbePath);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Reveal());

        HttpResponseMessage response;

        try
        {
            // HttpCompletionOption.ResponseHeadersRead: the status code is the whole answer, so the
            // body is never read. For a valid token that avoids pulling the skill list over the wire.
            response = await _client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            // The message names no part of the request. See the note on the log templates below.
            LogUnreachable(_logger, exception);
            return RebaseTokenStatus.Unavailable;
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Cancellation that the caller did not ask for is the client's own timeout.
            LogTimedOut(_logger, exception);
            return RebaseTokenStatus.Unavailable;
        }

        using (response)
        {
            var status = Classify(response.StatusCode);

            LogProbed(_logger, (int)response.StatusCode, status);

            return status;
        }
    }

    /// <summary>
    /// Maps the HTTP status to a conclusion.
    /// </summary>
    /// <remarks>
    /// The split between 401 and 403 is the point of this method. The API documents 401 as a
    /// missing, invalid or revoked token, and 403 as a valid token on an account without catalogue
    /// access — explicitly adding that generating another token does not fix it. Treating them alike
    /// would send the user to replace a token that was never the problem. The status code carries
    /// this, so the error body is not parsed: a body is attacker-adjacent input, and the code is
    /// enough.
    /// </remarks>
    private static RebaseTokenStatus Classify(HttpStatusCode statusCode) => statusCode switch
    {
        HttpStatusCode.OK => RebaseTokenStatus.Valid,
        HttpStatusCode.Unauthorized => RebaseTokenStatus.Invalid,
        HttpStatusCode.Forbidden => RebaseTokenStatus.AccountWithoutAccess,
        HttpStatusCode.TooManyRequests => RebaseTokenStatus.RateLimited,

        // Anything else — a 5xx, a redirect, a 404 from a moved route — says nothing about the
        // token. Reporting Invalid here would discard a working credential over an API outage.
        _ => RebaseTokenStatus.Unavailable,
    };

    // Compile-time templates, which CA1848 asks for and security rule 10 benefits from: the message
    // text is fixed at build time and the parameters are typed, so a token cannot be interpolated
    // into a log line by someone editing a call site in a hurry. None of these takes a string.

    [LoggerMessage(
        EventId = 1001,
        Level = LogLevel.Warning,
        Message = "The Rebase API could not be reached while probing a token.")]
    private static partial void LogUnreachable(ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = 1002,
        Level = LogLevel.Warning,
        Message = "The Rebase API did not answer a token probe within the configured timeout.")]
    private static partial void LogTimedOut(ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = 1003,
        Level = LogLevel.Information,
        Message = "Probing a Rebase token returned {StatusCode}, read as {Status}.")]
    private static partial void LogProbed(ILogger logger, int statusCode, RebaseTokenStatus status);
}
