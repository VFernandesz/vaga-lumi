using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.Infrastructure.Catalog;

/// <summary>
/// Registers the scheduled catalogue sync and the ambient identity it runs under.
/// </summary>
/// <remarks>
/// Apart from <see cref="DependencyInjection.AddInfrastructure"/>, because this is the half of the
/// set-up only the worker may have. <c>AddInfrastructure</c> registers no
/// <see cref="ICurrentUser"/> at all, so each host supplies its own: the API reads the authenticated
/// cookie, and the worker declares an identity per scope. Mixing the two would put a settable
/// identity behind a request.
/// </remarks>
public static class CatalogSyncRegistration
{
    /// <summary>
    /// Adds the scheduler. Call after <see cref="DependencyInjection.AddInfrastructure"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// When an <see cref="ICurrentUser"/> is already registered — which means this is being called
    /// in a host that has its own identity, almost certainly the API. The guard exists because the
    /// failure it prevents is silent: the last registration wins, so the API would carry on serving
    /// requests with every query scoped to whatever the last background scope declared.
    /// </exception>
    public static IServiceCollection AddCatalogSync(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        if (services.Any(service => service.ServiceType == typeof(ICurrentUser)))
        {
            throw new InvalidOperationException(
                "An ICurrentUser is already registered. The scheduled sync declares its own "
                + "identity per scope and must only be added to a host that has no request "
                + "identity of its own.");
        }

        services.AddOptions<SyncOptions>()
            .Bind(configuration.GetSection(SyncOptions.SectionName))
            .Validate(
                options => options.IsValid(),
                $"'{SyncOptions.SectionName}' is invalid: every entry in TimesUtc must be an "
                + "HH:mm time in UTC.")
            .ValidateOnStart();

        services.AddScoped<WorkerCurrentUser>();
        services.AddScoped<ICurrentUser>(provider =>
            provider.GetRequiredService<WorkerCurrentUser>());

        // A singleton: it owns no connection of its own and opens a scope per unit of work.
        services.AddSingleton<CatalogSyncRunner>();
        services.AddHostedService<CatalogSyncWorker>();

        return services;
    }
}
