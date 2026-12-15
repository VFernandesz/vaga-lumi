using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.IntegrationTests.Authentication;
using Vaga.Lumi.IntegrationTests.Persistence;

namespace Vaga.Lumi.IntegrationTests;

/// <summary>
/// Hosts the API in process with an explicit connection string.
/// </summary>
/// <remarks>
/// The connection string has to be supplied because <c>AddInfrastructure</c> refuses to start
/// without one. That is deliberate in the application, so the tests have to honour it rather than
/// work around it.
/// </remarks>
internal sealed class VagaLumiApiFactory(
    string connectionString,
    Guid? signedInAs = null,
    RebaseTokenStatus? probeStatus = null)
    : WebApplicationFactory<Program>
{
    /// <summary>
    /// The one address the test host lets in. Anything else is refused by the allow-list.
    /// </summary>
    internal const string AllowedEmail = "allowed@example.com";

    /// <summary>
    /// Points at a port nothing listens on, with a one second timeout so a failing probe stays
    /// fast. Valid enough to configure Npgsql, impossible to connect to.
    /// </summary>
    internal const string UnreachableDatabase =
        "Host=127.0.0.1;Port=1;Database=vagalumi;Username=vagalumi;Password=unused;Timeout=1";

    /// <summary>
    /// This host's file storage root: a fresh directory per factory, so a test can put a PDF where
    /// the worker would have and see the API serve it.
    /// </summary>
    internal string FilesRoot { get; } =
        Path.Join(Path.GetTempPath(), "vaga-lumi-tests", "files", Guid.NewGuid().ToString("n"));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // Production, not Development: the probes must be exercised in the shape they are deployed,
        // without the OpenAPI endpoint and without developer exception pages.
        builder.UseEnvironment("Production");
        builder.UseSetting("ConnectionStrings:Default", connectionString);

        // Same reasoning as the connection string: AddInfrastructure refuses to start without a
        // key ring directory, on purpose, so the test supplies a throwaway one per factory rather
        // than relaxing the rule. Nothing here reads a key back, so it is never cleaned up.
        builder.UseSetting(
            "DataProtection:KeysDirectory",
            Path.Join(Path.GetTempPath(), "vaga-lumi-tests", Guid.NewGuid().ToString("n")));

        // The same for the file storage, and a directory per factory, so one test's PDFs are never
        // another's. Exposed so a test can look at what the worker would have written.
        builder.UseSetting("FileStorage:Root", FilesRoot);

        // Login is validated at boot, so the host does not start without these. Values that are
        // obviously not credentials: no test here completes a real GitHub exchange.
        builder.UseSetting("Auth:ClientId", "test-client-id");
        builder.UseSetting("Auth:ClientSecret", "test-client-secret");
        builder.UseSetting("Auth:AllowedEmails:0", AllowedEmail);

        // Unwrapped outside the closures, so what they capture is a value rather than a nullable
        // they would have to re-check. A nullable captured by a closure cannot be proven non-null
        // where the closure actually runs, whatever guard precedes it.
        if (probeStatus is { } status)
        {
            // Replaces the typed HTTP client, so no test reaches the real Rebase API. The outward
            // call is covered by RebaseTokenProbeTests against WireMock; here the point is what
            // the endpoint does with each answer.
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IRebaseTokenProbe>();
                services.AddScoped<IRebaseTokenProbe>(_ => new StubRebaseTokenProbe(status));
            });
        }

        if (signedInAs is not { } userId)
        {
            return;
        }

        // Only when a test asks for it. By default the host authenticates the real way, through
        // the cookie and the session table, so a test that forgets to opt in cannot end up
        // accidentally authenticated.
        builder.ConfigureTestServices(services =>
        {
            services.AddAuthentication()
                .AddScheme<StubAuthenticationOptions, StubAuthenticationHandler>(
                    StubAuthenticationHandler.SchemeName,
                    options =>
                    {
                        options.UserId = userId;
                        options.Email = AllowedEmail;
                    });

            services.Configure<AuthenticationOptions>(options =>
            {
                options.DefaultAuthenticateScheme = StubAuthenticationHandler.SchemeName;
                options.DefaultChallengeScheme = StubAuthenticationHandler.SchemeName;
            });
        });
    }
}
