using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Tailoring;

namespace Vaga.Lumi.Infrastructure.Llm;

/// <summary>
/// Asks the configured chat model to reword résumé lines, once, within a time limit.
/// </summary>
/// <remarks>
/// <para>
/// The schema is handed to the provider as structured output, which the ones that support it
/// enforce; the answer is still parsed strictly by the caller, because enforcement differs by
/// provider and the check must not depend on which one answered.
/// </para>
/// <para>
/// Whatever goes wrong with the call — an error status, a dropped connection, the time limit — is
/// an answer of its own, <see cref="BulletRewriteStatus.Unavailable"/>, rather than an exception:
/// one failed call fails one generation, and the next row in the batch still gets its turn.
/// </para>
/// <para>
/// The logs say which provider and model, how long, how many tokens and how it ended. Never the
/// prompt, the advert, the lines or the answer — those are a person's résumé and someone else's
/// text — and never the exception's message, which a client library may fill with either.
/// </para>
/// </remarks>
internal sealed partial class ChatBulletRewriter : IBulletRewriter
{
    private static readonly JsonElement Schema = JsonDocument.Parse(RewriteAnswer.JsonSchema).RootElement.Clone();

    private readonly IChatClient _client;
    private readonly LlmConnectionOptions _options;
    private readonly LlmPolicy _policy;
    private readonly ILogger<ChatBulletRewriter> _logger;

    public ChatBulletRewriter(
        IChatClient client,
        LlmConnectionOptions options,
        LlmPolicy policy,
        ILogger<ChatBulletRewriter> logger)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(logger);

        _client = client;
        _options = options;
        _policy = policy;
        _logger = logger;
    }

    public bool IsConfigured => true;

    public async Task<BulletRewriteResult> RewriteAsync(ChatPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        var model = _options.Model!;
        var started = Stopwatch.GetTimestamp();

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_options.Timeout);

        ChatResponse response;

        try
        {
            response = await _client.GetResponseAsync(
                    [new ChatMessage(ChatRole.System, prompt.System), new ChatMessage(ChatRole.User, prompt.User)],
                    new ChatOptions
                    {
                        MaxOutputTokens = _policy.MaxOutputTokens,
                        ResponseFormat = ChatResponseFormat.ForJsonSchema(Schema, "bullets"),
                    },
                    limit.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            var waited = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            LogTimedOut(_options.Provider, model, waited);
            return Unavailable(model);
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not OutOfMemoryException)
        {
            // Caught whole: each client library throws its own types, and every one of them means
            // the same thing here. Only the type is logged; its message may quote the request.
            var waited = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            LogFailed(_options.Provider, model, exception.GetType().Name, waited);
            return Unavailable(model);
        }

        var answer = response.Text;
        var usage = Usage(response.Usage, prompt, answer);
        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

        LogAnswered(
            _options.Provider,
            model,
            elapsed,
            usage.InputTokens,
            usage.OutputTokens,
            usage.Estimated);

        return new BulletRewriteResult(BulletRewriteStatus.Answered, model, answer, usage);
    }

    /// <summary>
    /// The provider's own counts, or an estimate of about four characters a token when it gave
    /// none — so a call is never charged as free. A count of no input is no count at all: every
    /// prompt sent is read, so a provider reporting zero is reporting nothing.
    /// </summary>
    private static ModelUsage Usage(UsageDetails? usage, ChatPrompt prompt, string answer)
    {
        if (usage is { InputTokenCount: > 0 and var input, OutputTokenCount: { } output })
        {
            return new ModelUsage(Clamp(input), Clamp(output), Estimated: false);
        }

        return new ModelUsage(
            (prompt.System.Length + prompt.User.Length) / 4,
            answer.Length / 4,
            Estimated: true);
    }

    private static int Clamp(long tokens) => (int)Math.Clamp(tokens, 0, int.MaxValue);

    private static BulletRewriteResult Unavailable(string model) =>
        new(BulletRewriteStatus.Unavailable, model, null, ModelUsage.None);

    [LoggerMessage(
        EventId = 1709,
        Level = LogLevel.Information,
        Message = "{Provider} {Model} answered in {ElapsedMs:F0} ms: {InputTokens} tokens in, {OutputTokens} out (estimated: {Estimated})")]
    private partial void LogAnswered(
        LlmProvider provider,
        string model,
        double elapsedMs,
        int inputTokens,
        int outputTokens,
        bool estimated);

    [LoggerMessage(
        EventId = 1710,
        Level = LogLevel.Warning,
        Message = "{Provider} {Model} did not answer within the time limit ({ElapsedMs:F0} ms)")]
    private partial void LogTimedOut(LlmProvider provider, string model, double elapsedMs);

    [LoggerMessage(
        EventId = 1711,
        Level = LogLevel.Warning,
        Message = "{Provider} {Model} failed with {ExceptionType} after {ElapsedMs:F0} ms")]
    private partial void LogFailed(LlmProvider provider, string model, string exceptionType, double elapsedMs);
}
