using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Tailoring;

namespace Vaga.Lumi.Infrastructure.Llm;

/// <summary>
/// The rewriter on a host with no provider: every call is unavailable.
/// </summary>
/// <remarks>
/// Registered rather than leaving the port missing, so that a model row queued before the operator
/// turned the provider off still ends — as <c>ModelUnavailable</c> — instead of waiting for ever.
/// </remarks>
internal sealed class UnconfiguredBulletRewriter : IBulletRewriter
{
    public bool IsConfigured => false;

    public Task<BulletRewriteResult> RewriteAsync(ChatPrompt prompt, CancellationToken cancellationToken) =>
        Task.FromResult(new BulletRewriteResult(BulletRewriteStatus.Unavailable, "none", null, ModelUsage.None));
}
