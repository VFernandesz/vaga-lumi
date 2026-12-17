using Vaga.Lumi.Domain.Tailoring;

namespace Vaga.Lumi.Infrastructure.Llm;

/// <summary>Which provider a host talks to, from <c>Llm:Provider</c>.</summary>
public enum LlmProvider
{
    /// <summary>No model: the rules mode only. The default.</summary>
    None = 0,

    /// <summary>A local Ollama server: no key, and nothing leaves the operator's machine.</summary>
    Ollama = 1,

    /// <summary>OpenAI, or any endpoint that speaks its chat completions API.</summary>
    OpenAI = 2,

    /// <summary>Anthropic's Claude API, through the official SDK.</summary>
    Anthropic = 3,

    /// <summary>Google's Gemini API, through the official SDK; never Vertex AI.</summary>
    Gemini = 4,
}

/// <summary>
/// How the worker reaches the model: the operator's own provider, model and key.
/// </summary>
/// <remarks>
/// The key is configuration and nothing else — <c>.env</c> or user-secrets, never the repository,
/// never a response, never a log (security rule 1). <see cref="ToString"/> is overridden so that
/// a debugger, a log template or an exception message that prints these options cannot print it.
/// The endpoint is the operator's too, never request data, so no user-supplied URL is ever fetched
/// (security rule 8).
/// </remarks>
public sealed class LlmConnectionOptions
{
    public const string SectionName = "Llm";

    public LlmProvider Provider { get; set; } = LlmProvider.None;

    /// <summary>The provider's model name. Required unless the provider is <see cref="LlmProvider.None"/>.</summary>
    public string? Model { get; set; }

    /// <summary>
    /// The server to call. Required for Ollama; optional for OpenAI (an OpenAI-compatible service),
    /// Anthropic and Gemini (a proxy), which default to the vendor's own API.
    /// </summary>
    public Uri? Endpoint { get; set; }

    /// <summary>The provider's API key. Required for OpenAI, Anthropic and Gemini.</summary>
    public string? ApiKey { get; set; }

    /// <summary>How long one call may take before the generation fails as unavailable.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(90);

    /// <summary>Whether the values are complete for the chosen provider.</summary>
    public bool IsValid() => Provider switch
    {
        LlmProvider.None => true,
        LlmProvider.Ollama => HasModel && Endpoint is { IsAbsoluteUri: true } && TimeoutInBounds,
        LlmProvider.OpenAI or LlmProvider.Anthropic or LlmProvider.Gemini =>
            HasModel
            && !string.IsNullOrWhiteSpace(ApiKey)
            && (Endpoint is null || Endpoint.IsAbsoluteUri)
            && TimeoutInBounds,
        _ => false,
    };

    public override string ToString() =>
        $"{Provider} {Model} (key {(string.IsNullOrEmpty(ApiKey) ? "absent" : "set")})";

    // Bounded by the column every answered row stores it in: a longer name would throw after the
    // call had been paid for.
    private bool HasModel =>
        !string.IsNullOrWhiteSpace(Model) && Model.Length <= TailoredResume.ModelMaxLength;

    private bool TimeoutInBounds => Timeout >= TimeSpan.FromSeconds(1) && Timeout <= TimeSpan.FromMinutes(10);
}
