using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Infrastructure;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.IntegrationTests.Profiles;

/// <summary>
/// The registration, which has no caller yet: the profile reaches a reader through
/// <c>/me/profile</c>, which arrives with the next task. Without this, a store that was never
/// resolvable would look finished until the endpoint was written on top of it.
/// </summary>
/// <remarks>
/// Needs no container. <c>AddInfrastructure</c> validates that a connection string is configured and
/// hands it to Npgsql, which connects on first use — and nothing here uses it.
/// </remarks>
public sealed class ProfileRegistrationTests
{
    [Fact]
    public void ProfileStore_Is_ResolvableFromTheContainer()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = "Host=nowhere;Database=nothing",
                ["DataProtection:KeysDirectory"] = Path.Join(Path.GetTempPath(), "vaga-lumi-tests"),
                ["FileStorage:Root"] = Path.Join(Path.GetTempPath(), "vaga-lumi-tests", "files"),
            })
            .Build();

        var services = new ServiceCollection();

        services.AddLogging();
        services.AddInfrastructure(configuration);

        // The one thing AddInfrastructure refuses to supply, because scoping data to a default user
        // has no safe default. A host that forgets it fails here rather than at the first request.
        services.AddScoped<ICurrentUser>(_ => new TestCurrentUser { Id = Guid.CreateVersion7() });

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        Assert.IsType<ProfileStore>(scope.ServiceProvider.GetRequiredService<IProfileStore>());
    }
}
