using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Infrastructure.Persistence;
using Vaga.Lumi.Infrastructure.Rebase;
using Vaga.Lumi.Infrastructure.Security;

namespace Vaga.Lumi.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// The configuration key holding the PostgreSQL connection string.
    /// </summary>
    public const string ConnectionStringName = "Default";

    /// <summary>
    /// The configuration key holding the directory for the Data Protection key ring.
    /// </summary>
    public const string KeysDirectoryKey = "DataProtection:KeysDirectory";

    /// <summary>
    /// The application name the key ring is derived for. Both hosts must pass the same value or the
    /// worker cannot decrypt what the API encrypted: Data Protection folds the application name
    /// into every purpose, and the default is the entry assembly name — which differs per host.
    /// </summary>
    private const string DataProtectionApplicationName = "Vaga.Lumi";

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

        AddDataProtection(services, configuration);
        AddRebaseClient(services, configuration);

        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<ProviderCredentialProtector>();
        services.AddScoped<IProviderCredentialStore, ProviderCredentialStore>();
        services.AddScoped<IUserSessionStore, UserSessionStore>();
        services.AddScoped<IUserAccountStore, UserAccountStore>();
        services.AddScoped<IAuditTrail, AuditTrail>();

        // A fallback, unlike ICurrentUser: a host with no request context still has a legitimate
        // answer for "where did this come from" — nowhere — whereas scoping data to a default user
        // has no safe default at all. TryAdd, so a host that knows better wins.
        services.TryAddScoped<IRequestOrigin, NoRequestOrigin>();

        return services;
    }

    /// <summary>
    /// Sets up the key ring that encrypts the third-party tokens.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// When the directory is not configured. This is deliberately fatal. Left unset in a container,
    /// Data Protection finds no profile directory to fall back to, warns, and keeps the key ring in
    /// memory: encryption still appears to work, every token stored in that run is written with a
    /// key that dies with the process, and the rows become undecryptable at the next restart. The
    /// damage shows up long after the mistake, so the mistake has to stop start-up.
    /// </exception>
    private static void AddDataProtection(IServiceCollection services, IConfiguration configuration)
    {
        var keysDirectory = configuration[KeysDirectoryKey];

        if (string.IsNullOrWhiteSpace(keysDirectory))
        {
            throw new InvalidOperationException(
                $"{KeysDirectoryKey} is not configured. Set DataProtection__KeysDirectory to a "
                + "writable directory that outlives the container.");
        }

        // The repository creates the directory lazily, but a path that cannot be created should
        // fail here rather than at the first write — which would be the first token a user saves.
        var directory = Directory.CreateDirectory(keysDirectory);

        services.AddDataProtection()
            .SetApplicationName(DataProtectionApplicationName)
            .PersistKeysToFileSystem(directory);
    }

    private static void AddRebaseClient(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RebaseOptions>()
            .Bind(configuration.GetSection(RebaseOptions.SectionName))
            .Validate(
                options => options.IsValid(),
                $"'{RebaseOptions.SectionName}' is invalid: the base address must be an absolute "
                + "https URL and the timeout must be between one second and one minute.");

        services.AddHttpClient<IRebaseTokenProbe, RebaseTokenProbe>((provider, client) =>
        {
            var options = provider.GetRequiredService<IOptions<RebaseOptions>>().Value;

            client.BaseAddress = options.ResolvedBaseAddress;
            client.Timeout = options.Timeout;

            // Identifies this instance to the API without naming its owner. Security rule: nothing
            // personal travels in a header to a third party.
            client.DefaultRequestHeaders.UserAgent.ParseAdd("VagaLumi/1.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        });
    }
}
