using Microsoft.Extensions.DependencyInjection;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Tailoring;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.Infrastructure.Tailoring;

public static class TailoringRegistration
{
    /// <summary>
    /// Adds the background generation of tailored résumés: the dispatcher, the renderer and the
    /// poll that drives them.
    /// </summary>
    /// <remarks>
    /// The worker's half only. The policy, the stores and the file storage are in
    /// <see cref="DependencyInjection.AddInfrastructure"/>, because the API needs them too — to
    /// apply the daily limit and to serve the PDF. The renderer is here and nowhere else: the API
    /// never draws a PDF, so it does not carry the code that does.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// When the host has no <see cref="WorkerCurrentUser"/> to declare an identity with.
    /// </exception>
    public static IServiceCollection AddTailoring(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        if (!services.Any(service => service.ServiceType == typeof(WorkerCurrentUser)))
        {
            throw new InvalidOperationException(
                "No WorkerCurrentUser is registered. The tailoring pass declares an identity per "
                + "scope and must only be added to a host that has one to declare.");
        }

        // Stateless apart from the logger: one instance draws every document.
        services.AddSingleton<IResumeRenderer, QuestPdfResumeRenderer>();

        services.AddScoped<TailoringDispatcher>();

        services.AddSingleton<TailoringRunner>();
        services.AddHostedService<TailoringWorker>();

        return services;
    }
}
