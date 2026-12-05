using Vaga.Lumi.Application.Abstractions;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// An <see cref="ICurrentUser"/> that never has one.
/// </summary>
/// <remarks>
/// For contexts built outside a request, such as the design-time factory that scaffolds migrations.
/// The global filter then matches nothing and writes are refused, which is the correct behaviour for
/// a context with no owner: fail closed rather than fall back to some default user.
/// </remarks>
internal sealed class NoCurrentUser : ICurrentUser
{
    public Guid? Id => null;
}
