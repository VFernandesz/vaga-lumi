using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.Infrastructure.Interests;

/// <summary>
/// Registers the worker that forwards hidden-job decisions to the provider.
/// </summary>
/// <remarks>
/// Apart from <see cref="DependencyInjection.AddInfrastructure"/>, like the catalogue sync and for
/// the same reason: this is a half of the set-up only the worker may have. The ports and stores it
/// drives are registered with everything else, because they are ordinary scoped services; what is
/// here is the loop, the lock and the identity it runs under.
/// </remarks>
public static class InterestDeliveryRegistration
{
    /// <summary>
    /// Adds the delivery worker. Call after <see cref="Catalog.CatalogSyncRegistration
    /// .AddCatalogSync"/>, which is what supplies the per-scope identity it runs under.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// When no <see cref="WorkerCurrentUser"/> is registered. Without one, every pass would run
    /// with no identity and the global query filter would scope the outbox to nobody — a worker
    /// that polls for ever and finds nothing, which is the kind of failure that looks like
    /// success.
    /// </exception>
    public static IServiceCollection AddInterestDelivery(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        if (!services.Any(service => service.ServiceType == typeof(WorkerCurrentUser)))
        {
            throw new InvalidOperationException(
                "No WorkerCurrentUser is registered. The delivery pass declares an identity per "
                + "scope and must only be added to a host that has one to declare.");
        }

        services.AddOptions<InterestDeliveryPolicy>()
            .Bind(configuration.GetSection(InterestDeliveryPolicy.SectionName))
            .Validate(
                policy => policy.IsValid(),
                $"'{InterestDeliveryPolicy.SectionName}' is invalid: the poll interval, the batch "
                + "size, the attempt budget and the delays must each be inside their documented "
                + "bounds, and MaxDelay must not be shorter than BaseDelay.")
            .ValidateOnStart();

        // The value rather than IOptions<>, because the use case that reads it lives in the
        // application layer, which has no dependency on the options package and should not gain
        // one to read five numbers.
        services.AddSingleton(provider =>
            provider.GetRequiredService<IOptions<InterestDeliveryPolicy>>().Value);

        services.AddScoped<InterestDispatcher>();

        // A singleton: it owns no connection of its own and opens a scope per account.
        services.AddSingleton<InterestDeliveryRunner>();
        services.AddHostedService<InterestDeliveryWorker>();

        return services;
    }
}
