using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Tailoring;
using Vaga.Lumi.Infrastructure.Llm;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.Infrastructure.Tailoring;

public static class TailoringRegistration
{
    /// <summary>
    /// Adds the background generation of tailored résumés: the dispatcher, the renderer, the model
    /// client and the poll that drives them.
    /// </summary>
    /// <remarks>
    /// The worker's half only. The policy, the stores and the file storage are in
    /// <see cref="DependencyInjection.AddInfrastructure"/>, because the API needs them too — to
    /// apply the daily limit and to serve the PDF. The renderer is here and nowhere else: the API
    /// never draws a PDF, so it does not carry the code that does. The model client is here for the
    /// same reason: only the worker calls a provider, so only the worker holds its key.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// When the host has no <see cref="WorkerCurrentUser"/> to declare an identity with.
    /// </exception>
    public static IServiceCollection AddTailoring(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        if (!services.Any(service => service.ServiceType == typeof(WorkerCurrentUser)))
        {
            throw new InvalidOperationException(
                "No WorkerCurrentUser is registered. The tailoring pass declares an identity per "
                + "scope and must only be added to a host that has one to declare.");
        }

        // Stateless apart from the logger: one instance draws every document.
        services.AddSingleton<IResumeRenderer, QuestPdfResumeRenderer>();

        AddModel(services, configuration);

        services.AddScoped<TailoringDispatcher>();

        services.AddSingleton<TailoringRunner>();
        services.AddHostedService<TailoringWorker>();

        return services;
    }

    /// <summary>
    /// The connection to the operator's provider, refused at start-up when it is incomplete, and
    /// the rewriter over it — or one that is always unavailable, when there is no provider.
    /// </summary>
    private static void AddModel(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<LlmConnectionOptions>()
            .Bind(configuration.GetSection(LlmConnectionOptions.SectionName))
            .Validate(
                options => options.IsValid(),
                $"'{LlmConnectionOptions.SectionName}' is incomplete: a provider other than None needs a "
                + "model, OpenAI, Anthropic and Gemini need an API key, Ollama needs an absolute endpoint, and the "
                + "timeout must be between one second and ten minutes.")
            .ValidateOnStart();

        // A host or a test may bring its own client; otherwise it is built from the options, once.
        services.TryAddSingleton(provider =>
            ChatClientFactory.Create(provider.GetRequiredService<IOptions<LlmConnectionOptions>>().Value));

        services.AddSingleton<IBulletRewriter>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<LlmConnectionOptions>>().Value;

            return options.Provider == LlmProvider.None
                ? new UnconfiguredBulletRewriter()
                : new ChatBulletRewriter(
                    provider.GetRequiredService<IChatClient>(),
                    options,
                    provider.GetRequiredService<LlmPolicy>(),
                    provider.GetRequiredService<ILogger<ChatBulletRewriter>>());
        });
    }
}
