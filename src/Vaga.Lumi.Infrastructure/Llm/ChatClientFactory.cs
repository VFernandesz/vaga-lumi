using System.ClientModel;
using System.ClientModel.Primitives;
using Anthropic;
using Google.GenAI;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using OllamaSharp;
using OpenAI;
using OpenAI.Chat;

namespace Vaga.Lumi.Infrastructure.Llm;

/// <summary>
/// Builds the <see cref="IChatClient"/> for the configured provider.
/// </summary>
/// <remarks>
/// Every client is built with its own retries turned off. A retry is a second bill for the same
/// answer, and asking again is one click the daily budget already counts; so a failed call is a
/// failed generation, said once, and not three calls hidden inside one.
/// </remarks>
internal static class ChatClientFactory
{
    /// <summary>Builds the client for <paramref name="options"/>' provider, with retries off.</summary>
    /// <exception cref="InvalidOperationException">When the options are incomplete, or the provider is None.</exception>
    public static IChatClient Create(LlmConnectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!options.IsValid() || options.Provider == LlmProvider.None)
        {
            throw new InvalidOperationException($"No chat client can be built for {options}.");
        }

        return options.Provider switch
        {
            LlmProvider.Ollama => new OllamaApiClient(options.Endpoint!, options.Model!),
            LlmProvider.OpenAI => OpenAI(options),
            LlmProvider.Anthropic => Claude(options),
            LlmProvider.Gemini => Gemini(options),
            _ => throw new InvalidOperationException($"Unknown provider {options.Provider}."),
        };
    }

    private static IChatClient OpenAI(LlmConnectionOptions options)
    {
        var clientOptions = new OpenAIClientOptions
        {
            RetryPolicy = new ClientRetryPolicy(maxRetries: 0),
            NetworkTimeout = options.Timeout,
        };

        if (options.Endpoint is { } endpoint)
        {
            clientOptions.Endpoint = endpoint;
        }

        return new ChatClient(options.Model!, new ApiKeyCredential(options.ApiKey!), clientOptions)
            .AsIChatClient();
    }

    private static OwningChatClient Claude(LlmConnectionOptions options)
    {
        // The SDK's own base URL unless the operator points it at a proxy.
        AnthropicClient client = options.Endpoint is { } endpoint
            ? new AnthropicClient
            {
                ApiKey = options.ApiKey!,
                MaxRetries = 0,
                Timeout = options.Timeout,
                BaseUrl = endpoint.ToString().TrimEnd('/'),
            }
            : new AnthropicClient
            {
                ApiKey = options.ApiKey!,
                MaxRetries = 0,
                Timeout = options.Timeout,
            };

        // The adapter does not own the SDK client, so the returned client does: disposing it at host
        // shutdown releases the SDK's HTTP resources too.
        try
        {
            return new OwningChatClient(client.AsIChatClient(options.Model!), client);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static OwningChatClient Gemini(LlmConnectionOptions options)
    {
        // Both flags are passed as false so that GOOGLE_GENAI_USE_ENTERPRISE or
        // GOOGLE_GENAI_USE_VERTEXAI on the host cannot send the résumé to Vertex AI instead. One
        // attempt, because the SDK otherwise makes up to five. The API version is pinned for the same
        // reason as the flags: GOOGLE_GENAI_API_VERSION would otherwise choose it.
        var client = new Client(
            enterprise: false,
            vertexAI: false,
            apiKey: options.ApiKey!,
            httpOptions: new HttpOptions
            {
                BaseUrl = options.Endpoint?.ToString().TrimEnd('/'),
                ApiVersion = "v1beta",
                Timeout = (int)options.Timeout.TotalMilliseconds,
                RetryOptions = new HttpRetryOptions { Attempts = 1 },
            });

        try
        {
            return new OwningChatClient(client.AsIChatClient(options.Model!), client);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }
}
