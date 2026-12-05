using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// Lets <c>dotnet ef</c> build the model without the API project, a configuration file or a live
/// database.
/// </summary>
/// <remarks>
/// Generating a migration only needs the shape of the model, never a connection, so the string
/// below is a placeholder that is never dialled. Without this factory, <c>dotnet ef</c> would boot
/// the API host and demand a real connection string — which would mean either a secret on the
/// command line or a developer unable to add a migration offline.
/// </remarks>
internal sealed class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    private const string DesignTimeConnectionString =
        "Host=localhost;Database=vagalumi_design_time;Username=postgres";

    public AppDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(DesignTimeConnectionString)
            .Options;

        return new AppDbContext(options, new NoCurrentUser());
    }
}
