using Vaga.Lumi.Application;
using Vaga.Lumi.Domain;

namespace Vaga.Lumi.UnitTests;

/// <summary>
/// Placeholder for the real unit tests (scoring, skill normalization, pipeline rules), which arrive
/// with the code they cover. Keeps the project compiling and the layer wiring honest.
/// </summary>
public sealed class SolutionSmokeTests
{
    [Fact]
    public void DomainAssembly_IsResolvable()
    {
        Assert.Equal("Vaga.Lumi.Domain", typeof(DomainAssemblyMarker).Assembly.GetName().Name);
    }

    [Fact]
    public void ApplicationAssembly_IsResolvable()
    {
        Assert.Equal("Vaga.Lumi.Application", typeof(ApplicationAssemblyMarker).Assembly.GetName().Name);
    }
}
