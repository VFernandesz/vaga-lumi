using System.Reflection;
using NetArchTest.Rules;
using Vaga.Lumi.Application;
using Vaga.Lumi.Domain;
using Vaga.Lumi.Infrastructure;
using ArchTestResult = NetArchTest.Rules.TestResult;

namespace Vaga.Lumi.ArchitectureTests;

/// <summary>
/// Enforces the dependency rule from docs/adr/0001-layered-solution-structure.md:
/// Domain &lt;- Application &lt;- Infrastructure / Api / Worker.
/// </summary>
public sealed class LayerDependencyTests
{
    private const string Domain = "Vaga.Lumi.Domain";
    private const string Application = "Vaga.Lumi.Application";
    private const string Infrastructure = "Vaga.Lumi.Infrastructure";
    private const string Api = "Vaga.Lumi.Api";
    private const string Worker = "Vaga.Lumi.Worker";

    private static readonly Assembly DomainAssembly = typeof(DomainAssemblyMarker).Assembly;
    private static readonly Assembly ApplicationAssembly = typeof(ApplicationAssemblyMarker).Assembly;
    private static readonly Assembly InfrastructureAssembly = typeof(InfrastructureAssemblyMarker).Assembly;

    // The entry points expose no public type to anchor on, so they are loaded by name.
    private static readonly Assembly ApiAssembly = Assembly.Load(new AssemblyName(Api));
    private static readonly Assembly WorkerAssembly = Assembly.Load(new AssemblyName(Worker));

    [Fact]
    public void Domain_DoesNotDependOnAnyOtherLayer()
    {
        AssertNoDependency(DomainAssembly, Application, Infrastructure, Api, Worker);
    }

    [Fact]
    public void Application_DoesNotDependOnInfrastructureOrEntryPoints()
    {
        AssertNoDependency(ApplicationAssembly, Infrastructure, Api, Worker);
    }

    [Fact]
    public void Infrastructure_DoesNotDependOnEntryPoints()
    {
        AssertNoDependency(InfrastructureAssembly, Api, Worker);
    }

    [Fact]
    public void Api_DoesNotDependOnWorker()
    {
        AssertNoDependency(ApiAssembly, Worker);
    }

    [Fact]
    public void Worker_DoesNotDependOnApi()
    {
        AssertNoDependency(WorkerAssembly, Api);
    }

    /// <summary>
    /// The domain stays persistence and transport agnostic. This guard is in place before EF Core
    /// and ASP.NET Core actually enter the solution, so the first offending using statement fails CI.
    /// </summary>
    [Fact]
    public void Domain_DoesNotDependOnPersistenceOrWebFrameworks()
    {
        AssertNoDependency(
            DomainAssembly,
            "Microsoft.EntityFrameworkCore",
            "Microsoft.AspNetCore",
            "Npgsql");
    }

    private static void AssertNoDependency(Assembly assembly, params string[] forbiddenNamespaces)
    {
        var result = Types.InAssembly(assembly)
            .Should()
            .NotHaveDependencyOnAny(forbiddenNamespaces)
            .GetResult();

        Assert.True(result.IsSuccessful, Explain(assembly, forbiddenNamespaces, result));
    }

    private static string Explain(Assembly assembly, string[] forbiddenNamespaces, ArchTestResult result)
    {
        var offenders = result.FailingTypes is null
            ? "none reported"
            : string.Join("; ", result.FailingTypes.Select(type => $"{type.FullName} ({type.Explanation})"));

        return $"{assembly.GetName().Name} must not depend on [{string.Join(", ", forbiddenNamespaces)}]. "
            + $"Offending types: {offenders}";
    }
}
