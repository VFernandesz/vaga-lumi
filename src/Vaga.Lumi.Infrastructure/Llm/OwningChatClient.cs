using Microsoft.Extensions.AI;

namespace Vaga.Lumi.Infrastructure.Llm;

/// <summary>
/// An <see cref="IChatClient"/> that also disposes the SDK client it was adapted from.
/// </summary>
internal sealed class OwningChatClient(IChatClient inner, IDisposable owned) : DelegatingChatClient(inner)
{
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            owned.Dispose();
        }

        base.Dispose(disposing);
    }
}
