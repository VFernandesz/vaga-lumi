using Vaga.Lumi.Application.Abstractions;

namespace Vaga.Lumi.IntegrationTests;

/// <summary>
/// A fixed caller address for tests, standing in for what the request pipeline would supply.
/// </summary>
internal sealed class TestRequestOrigin : IRequestOrigin
{
    public const string Address = "203.0.113.7";

    public string? ClientAddress { get; init; } = Address;
}
