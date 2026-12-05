using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// The configuration key holding the PostgreSQL connection string.
    /// </summary>
    public const string ConnectionStringName = "Default";

    /// <summary>
    /// Registers the persistence layer.
    /// </summary>
    /// <remarks>
    /// The context is registered but no schema work happens here. Migrations are applied by a
    /// separate deployment step and never by the application at start-up: two instances starting
    /// together would race for the same migration.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// When the connection string is missing. Failing at start-up is deliberate — a service that
    /// boots without a database only moves the error to the first request.
    /// </exception>
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString(ConnectionStringName);

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"The connection string '{ConnectionStringName}' is not configured. "
                + "Set ConnectionStrings__Default. The value itself is never logged.");
        }

        services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connectionString));

        // No fallback registration for ICurrentUser on purpose. If the host forgets to provide one,
        // the context fails to resolve at the first request instead of quietly scoping every query
        // to nobody — or worse, to a default user.

        return services;
    }
}
