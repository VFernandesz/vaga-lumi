using System.Text.Json;
using Microsoft.Extensions.Logging;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Tailoring;
using Vaga.Lumi.Domain.Tailoring;
using Vaga.Lumi.Infrastructure.Llm;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace Vaga.Lumi.IntegrationTests.Llm;

/// <summary>
/// The adapters against a stand-in for each provider's HTTP API: what is sent, what is read back,
/// and that a failure is an answer of its own rather than an exception.
/// </summary>
public sealed class ChatBulletRewriterTests : IAsyncLifetime
{
    // Plainly fake, so the secret scanner guarding this public repository has nothing to weigh.
    private const string Key = "test-key-aaaaaaaaaaaaaaaa";

    private const string Answer = """{"bullets":[{"id":"b1","text":"Desenvolvi a API"}]}""";

    private static readonly ChatPrompt Prompt = new("INSTRUCOES-SECRETAS", "DADOS-SECRETOS da vaga");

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
    public async Task OpenAI_Answer_ReturnsTextAndUsage()
    {
        Stub(200, OpenAIBody(Answer, usage: true));

        var result = await RewriteAsync(LlmProvider.OpenAI);

        Assert.Equal(BulletRewriteStatus.Answered, result.Status);
        Assert.Equal(Answer, result.Answer);
        Assert.Equal(new ModelUsage(120, 30, Estimated: false), result.Usage);
        Assert.Equal("test-model", result.Model);
    }

    [Fact]
    public async Task OpenAI_NoUsage_Estimates()
    {
        Stub(200, OpenAIBody(Answer, usage: false));

        var result = await RewriteAsync(LlmProvider.OpenAI);

        Assert.Equal(BulletRewriteStatus.Answered, result.Status);
        Assert.True(result.Usage.Estimated);
        Assert.Equal((Prompt.System.Length + Prompt.User.Length) / 4, result.Usage.InputTokens);
        Assert.Equal(Answer.Length / 4, result.Usage.OutputTokens);
    }

    [Fact]
    public async Task OpenAI_ZeroUsage_OnAnAnswer_Estimates()
    {
        // A provider that reports nothing spent on a prompt it plainly read would make the call free.
        Stub(200, OpenAIBody(Answer, usage: true, input: 0, output: 0));

        var result = await RewriteAsync(LlmProvider.OpenAI);

        Assert.True(result.Usage.Estimated);
        Assert.Equal((Prompt.System.Length + Prompt.User.Length) / 4, result.Usage.InputTokens);
        Assert.Equal(Answer.Length / 4, result.Usage.OutputTokens);
    }

    [Fact]
    public async Task OpenAI_500_IsUnavailable_AndNotRetried()
    {
        Stub(500, """{"error":{"message":"boom"}}""");

        var result = await RewriteAsync(LlmProvider.OpenAI);

        Assert.Equal(BulletRewriteStatus.Unavailable, result.Status);
        Assert.Null(result.Answer);
        Assert.Equal(ModelUsage.None, result.Usage);
        Assert.Single(_server.LogEntries);
    }

    [Fact]
    public async Task OpenAI_SlowerThanTimeout_IsUnavailable()
    {
        _server.Given(Request.Create().UsingPost())
            .RespondWith(Response.Create()
                .WithStatusCode(200)
                .WithHeader("Content-Type", "application/json")
                .WithBody(OpenAIBody(Answer, usage: true))
                .WithDelay(TimeSpan.FromSeconds(3)));

        var result = await RewriteAsync(LlmProvider.OpenAI, timeout: TimeSpan.FromSeconds(1));

        Assert.Equal(BulletRewriteStatus.Unavailable, result.Status);
    }

    [Fact]
    public async Task OpenAI_Request_CarriesTheKey_MaxTokens_AndTheSchema()
    {
        Stub(200, OpenAIBody(Answer, usage: true));

        await RewriteAsync(LlmProvider.OpenAI);

        var request = Assert.Single(_server.LogEntries).RequestMessage!;
        Assert.EndsWith("/chat/completions", request.Path, StringComparison.Ordinal);
        Assert.Equal($"Bearer {Key}", Header(request.Headers!, "Authorization"));

        using var body = JsonDocument.Parse(request.Body!);
        var root = body.RootElement;
        Assert.Equal("test-model", root.GetProperty("model").GetString());
        Assert.Equal(6_000, MaxTokens(root));
        Assert.Contains("bullets", root.GetProperty("response_format").GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Anthropic_Answer_ReturnsTextAndUsage()
    {
        Stub(200, AnthropicBody(Answer));

        var result = await RewriteAsync(LlmProvider.Anthropic);

        Assert.Equal(BulletRewriteStatus.Answered, result.Status);
        Assert.Equal(Answer, result.Answer);
        Assert.Equal(new ModelUsage(110, 25, Estimated: false), result.Usage);

        var request = Assert.Single(_server.LogEntries).RequestMessage!;
        Assert.EndsWith("/v1/messages", request.Path, StringComparison.Ordinal);
        // The SDK documents ApiKey as sent in Authorization: Bearer (Anthropic 13.x, ClientOptions.ApiKey).
        Assert.Equal($"Bearer {Key}", Header(request.Headers!, "Authorization"));

        using var body = JsonDocument.Parse(request.Body!);
        Assert.Equal(6_000, body.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.Equal("test-model", body.RootElement.GetProperty("model").GetString());

        // Structured output, so the model cannot wrap the JSON in prose or a code fence.
        var format = body.RootElement.GetProperty("output_config").GetProperty("format");
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        Assert.Contains("bullets", format.GetProperty("schema").GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Anthropic_500_IsUnavailable_AndNotRetried()
    {
        Stub(500, """{"type":"error","error":{"type":"api_error","message":"boom"}}""");

        var result = await RewriteAsync(LlmProvider.Anthropic);

        Assert.Equal(BulletRewriteStatus.Unavailable, result.Status);
        Assert.Single(_server.LogEntries);
    }

    [Fact]
    public async Task Gemini_Answer_ReturnsTextAndUsage()
    {
        Stub(200, GeminiBody(Answer, usage: true));

        var result = await RewriteAsync(LlmProvider.Gemini);

        Assert.Equal(BulletRewriteStatus.Answered, result.Status);
        Assert.Equal(Answer, result.Answer);
        Assert.Equal(new ModelUsage(110, 25, Estimated: false), result.Usage);

        var request = Assert.Single(_server.LogEntries).RequestMessage!;
        Assert.EndsWith("/models/test-model:generateContent", request.Path, StringComparison.Ordinal);

        // In a header, never in the URL, where proxies and access logs would keep it.
        Assert.Equal(Key, Header(request.Headers!, "x-goog-api-key"));
        Assert.DoesNotContain(Key, request.Url, StringComparison.Ordinal);

        using var body = JsonDocument.Parse(request.Body!);
        var config = body.RootElement.GetProperty("generationConfig");
        Assert.Equal(6_000, config.GetProperty("maxOutputTokens").GetInt32());
        Assert.Equal("application/json", config.GetProperty("responseMimeType").GetString());
        Assert.Contains("bullets", config.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gemini_NoUsage_Estimates()
    {
        Stub(200, GeminiBody(Answer, usage: false));

        var result = await RewriteAsync(LlmProvider.Gemini);

        Assert.Equal(BulletRewriteStatus.Answered, result.Status);
        Assert.True(result.Usage.Estimated);
    }

    /// <summary>
    /// The SDK reads switches from the environment. One left on the host must not send the résumé to
    /// Vertex AI, a different service under different terms, instead of the configured API.
    /// </summary>
    [Fact]
    public async Task Gemini_IgnoresTheVertexSwitches_OnTheHost()
    {
        Stub(200, GeminiBody(Answer, usage: true));
        string[] names = ["GOOGLE_GENAI_USE_ENTERPRISE", "GOOGLE_GENAI_USE_VERTEXAI", "GOOGLE_GENAI_API_VERSION"];
        var saved = names.ToDictionary(name => name, Environment.GetEnvironmentVariable);

        try
        {
            foreach (var name in names)
            {
                Environment.SetEnvironmentVariable(name, name.EndsWith("VERSION", StringComparison.Ordinal) ? "v9" : "true");
            }

            var result = await RewriteAsync(LlmProvider.Gemini);

            Assert.Equal(BulletRewriteStatus.Answered, result.Status);
            var request = Assert.Single(_server.LogEntries).RequestMessage!;
            Assert.Equal("/v1beta/models/test-model:generateContent", request.Path);
        }
        finally
        {
            foreach (var (name, value) in saved)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }

    [Fact]
    public async Task Gemini_500_IsUnavailable_AndNotRetried()
    {
        // The SDK retries five times by default: five bills for one click.
        Stub(500, """{"error":{"code":500,"message":"boom","status":"INTERNAL"}}""");

        var result = await RewriteAsync(LlmProvider.Gemini);

        Assert.Equal(BulletRewriteStatus.Unavailable, result.Status);
        Assert.Single(_server.LogEntries);
    }

    [Fact]
    public async Task Logs_NeverCarry_ThePrompt_TheAnswer_OrTheKey()
    {
        Stub(200, OpenAIBody(Answer, usage: true));
        var logger = new CapturingLogger();

        await RewriteAsync(LlmProvider.OpenAI, logger: logger);

        Assert.NotEmpty(logger.Lines);
        foreach (var line in logger.Lines)
        {
            Assert.DoesNotContain("SECRETAS", line, StringComparison.Ordinal);
            Assert.DoesNotContain("SECRETOS", line, StringComparison.Ordinal);
            Assert.DoesNotContain("Desenvolvi", line, StringComparison.Ordinal);
            Assert.DoesNotContain(Key, line, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(LlmProvider.OpenAI, "m", null, null, false)]
    [InlineData(LlmProvider.Anthropic, "m", null, null, false)]
    [InlineData(LlmProvider.Ollama, "m", null, null, false)]
    [InlineData(LlmProvider.OpenAI, null, Key, null, false)]
    [InlineData(LlmProvider.Ollama, "m", null, "relative/path", false)]
    [InlineData(LlmProvider.OpenAI, "m", Key, null, true)]
    [InlineData(LlmProvider.Anthropic, "m", Key, null, true)]
    [InlineData(LlmProvider.Ollama, "m", null, "http://ollama:11434", true)]
    [InlineData(LlmProvider.Gemini, "m", null, null, false)]
    [InlineData(LlmProvider.Gemini, "m", Key, "relative/path", false)]
    [InlineData(LlmProvider.Gemini, "m", Key, null, true)]
    [InlineData(LlmProvider.None, null, null, null, true)]
    public void Options_AreValid_OnlyWhenComplete(LlmProvider provider, string? model, string? key, string? endpoint, bool valid)
    {
        var options = new LlmConnectionOptions
        {
            Provider = provider,
            Model = model,
            ApiKey = key,
            Endpoint = endpoint is null ? null : new Uri(endpoint, UriKind.RelativeOrAbsolute),
        };

        Assert.Equal(valid, options.IsValid());
    }

    /// <summary>
    /// The model's name is stored on every row it answers. One longer than the column would throw
    /// after the call was paid for, so it is refused when the host starts instead.
    /// </summary>
    [Fact]
    public void Options_Refuse_AModelName_LongerThanTheRowKeeps()
    {
        var options = new LlmConnectionOptions
        {
            Provider = LlmProvider.OpenAI,
            Model = new string('m', TailoredResume.ModelMaxLength + 1),
            ApiKey = Key,
        };

        Assert.False(options.IsValid());
    }

    /// <summary>The Anthropic adapter does not own its SDK client; the client the factory returns does.</summary>
    [Fact]
    public void Anthropic_Client_IsReleased_WithTheChatClient()
    {
        var owned = new CountingDisposable();
        var client = new OwningChatClient(new StubChatClient(), owned);

        client.Dispose();

        Assert.Equal(1, owned.Disposed);
    }

    private sealed class CountingDisposable : IDisposable
    {
        public int Disposed { get; private set; }

        public void Dispose() => Disposed++;
    }

    private sealed class StubChatClient : Microsoft.Extensions.AI.IChatClient
    {
        public Task<Microsoft.Extensions.AI.ChatResponse> GetResponseAsync(
            IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages,
            Microsoft.Extensions.AI.ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<Microsoft.Extensions.AI.ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages,
            Microsoft.Extensions.AI.ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    [Fact]
    public void Options_ToString_NeverShowsTheKey()
    {
        var options = new LlmConnectionOptions { Provider = LlmProvider.OpenAI, Model = "m", ApiKey = Key };

        Assert.DoesNotContain(Key, options.ToString(), StringComparison.Ordinal);
    }

    private async Task<BulletRewriteResult> RewriteAsync(
        LlmProvider provider,
        TimeSpan? timeout = null,
        ILogger<ChatBulletRewriter>? logger = null)
    {
        var options = new LlmConnectionOptions
        {
            Provider = provider,
            Model = "test-model",
            ApiKey = Key,
            Endpoint = new Uri(provider == LlmProvider.OpenAI ? $"{_server.Url}/v1" : _server.Url!),
            Timeout = timeout ?? TimeSpan.FromSeconds(30),
        };

        using var client = ChatClientFactory.Create(options);
        var rewriter = new ChatBulletRewriter(
            client,
            options,
            new LlmPolicy { Enabled = true },
            logger ?? new CapturingLogger());

        return await rewriter.RewriteAsync(Prompt, TestContext.Current.CancellationToken);
    }

    private void Stub(int status, string body) =>
        _server.Given(Request.Create().UsingPost())
            .RespondWith(Response.Create()
                .WithStatusCode(status)
                .WithHeader("Content-Type", "application/json")
                .WithBody(body));

    // Header names are case-insensitive on the wire; the recorded dictionary keeps them as sent.
    private static string? Header(IDictionary<string, WireMock.Types.WireMockList<string>> headers, string name) =>
        headers.FirstOrDefault(header => string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase)).Value?.SingleOrDefault();

    private static int MaxTokens(JsonElement root) =>
        root.TryGetProperty("max_completion_tokens", out var completion)
            ? completion.GetInt32()
            : root.GetProperty("max_tokens").GetInt32();

    private static string OpenAIBody(string content, bool usage, int input = 120, int output = 30) => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["id"] = "chatcmpl-1",
        ["object"] = "chat.completion",
        ["created"] = 1_765_000_000,
        ["model"] = "test-model",
        ["choices"] = new[]
        {
            new Dictionary<string, object?>
            {
                ["index"] = 0,
                ["message"] = new Dictionary<string, object?> { ["role"] = "assistant", ["content"] = content },
                ["finish_reason"] = "stop",
            },
        },
        ["usage"] = usage
            ? new Dictionary<string, object?> { ["prompt_tokens"] = input, ["completion_tokens"] = output, ["total_tokens"] = input + output }
            : null,
    });

    private static string AnthropicBody(string content) => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["id"] = "msg_1",
        ["type"] = "message",
        ["role"] = "assistant",
        ["model"] = "test-model",
        ["content"] = new[] { new Dictionary<string, object?> { ["type"] = "text", ["text"] = content } },
        ["stop_reason"] = "end_turn",
        ["stop_sequence"] = null,
        ["usage"] = new Dictionary<string, object?> { ["input_tokens"] = 110, ["output_tokens"] = 25 },
    });

    private static string GeminiBody(string content, bool usage) => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["candidates"] = new[]
        {
            new Dictionary<string, object?>
            {
                ["content"] = new Dictionary<string, object?>
                {
                    ["role"] = "model",
                    ["parts"] = new[] { new Dictionary<string, object?> { ["text"] = content } },
                },
                ["finishReason"] = "STOP",
                ["index"] = 0,
            },
        },
        ["usageMetadata"] = usage
            ? new Dictionary<string, object?> { ["promptTokenCount"] = 110, ["candidatesTokenCount"] = 25, ["totalTokenCount"] = 135 }
            : null,
        ["modelVersion"] = "test-model",
    });

    private sealed class CapturingLogger : ILogger<ChatBulletRewriter>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);

            Lines.Add(formatter(state, exception) + " " + exception);

            if (state is IEnumerable<KeyValuePair<string, object?>> properties)
            {
                Lines.AddRange(properties.Select(property => $"{property.Key}={property.Value}"));
            }
        }
    }
}
