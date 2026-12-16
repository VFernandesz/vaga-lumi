using Vaga.Lumi.Application.Tailoring;

namespace Vaga.Lumi.Application.Abstractions;

/// <summary>What a call to a model cost, in tokens.</summary>
/// <param name="InputTokens">Tokens sent.</param>
/// <param name="OutputTokens">Tokens answered.</param>
/// <param name="Estimated">
/// Whether the counts were estimated because the provider reported none.
/// </param>
public sealed record ModelUsage(int InputTokens, int OutputTokens, bool Estimated)
{
    public static ModelUsage None { get; } = new(0, 0, Estimated: false);
}

/// <summary>Whether a model could be asked at all.</summary>
public enum BulletRewriteStatus
{
    /// <summary>The model answered. Whether the answer is usable is checked separately.</summary>
    Answered = 1,

    /// <summary>The provider failed, timed out, or none is configured.</summary>
    Unavailable = 2,
}

/// <summary>What asking a model to reword lines came to.</summary>
/// <param name="Status">Whether it answered.</param>
/// <param name="Model">The model asked, as configured.</param>
/// <param name="Answer">The answer's text, unchecked; <see langword="null"/> when there is none.</param>
/// <param name="Usage">What the call cost.</param>
public sealed record BulletRewriteResult(
    BulletRewriteStatus Status,
    string Model,
    string? Answer,
    ModelUsage Usage);

/// <summary>
/// Asks the configured language model to reword résumé lines.
/// </summary>
/// <remarks>
/// A port, so the use case never names a provider or a client library. The answer comes back as
/// text and is trusted for nothing: parsing it and checking it are the caller's job, in code that
/// does not depend on which model wrote it.
/// </remarks>
public interface IBulletRewriter
{
    /// <summary>Whether a provider is configured on this host.</summary>
    public bool IsConfigured { get; }

    /// <summary>One call, no retry.</summary>
    public Task<BulletRewriteResult> RewriteAsync(ChatPrompt prompt, CancellationToken cancellationToken);
}
