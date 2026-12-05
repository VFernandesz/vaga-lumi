using Vaga.Lumi.Application.Abstractions;

namespace Vaga.Lumi.IntegrationTests;

/// <summary>
/// An <see cref="ICurrentUser"/> whose identity the test controls.
/// </summary>
internal sealed class TestCurrentUser : ICurrentUser
{
    public Guid? Id { get; set; }
}
