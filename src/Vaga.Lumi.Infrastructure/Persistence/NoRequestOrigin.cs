using Vaga.Lumi.Application.Abstractions;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// An <see cref="IRequestOrigin"/> for contexts built outside a request, such as the design-time
/// factory that scaffolds migrations. There is no caller, so there is no address.
/// </summary>
internal sealed class NoRequestOrigin : IRequestOrigin
{
    public string? ClientAddress => null;
}
