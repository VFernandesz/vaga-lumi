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

        // Login is validated at boot, so the host does not start without these. Values that are
        // obviously not credentials: no test here completes a real GitHub exchange.
        builder.UseSetting("Auth:ClientId", "test-client-id");
        builder.UseSetting("Auth:ClientSecret", "test-client-secret");
        builder.UseSetting("Auth:AllowedEmails:0", AllowedEmail);

        // Read before the lambdas rather than inside them. A nullable captured by a closure cannot
        // be proven non-null at the point the closure runs, however the guard reads here.
        var userId = signedInAs;
        var status = probeStatus;

        if (userId is null && status is null)
        {
            return;
        }

        builder.ConfigureTestServices(services =>
        {
            if (status is not null)
            {
                // Replaces the typed HTTP client, so no test reaches the real Rebase API. The
                // outward call is covered by RebaseTokenProbeTests against WireMock; here the
                // point is what the endpoint does with each answer.
                services.RemoveAll<IRebaseTokenProbe>();
                services.AddScoped<IRebaseTokenProbe>(_ => new StubRebaseTokenProbe(status.Value));
            }

            if (userId is null)
            {
                return;
            }

            // Only when a test asks for it. By default the host authenticates the real way,
            // through the cookie and the session table, so a test that forgets to opt in cannot
            // end up accidentally authenticated.
            services.AddAuthentication()
                .AddScheme<StubAuthenticationOptions, StubAuthenticationHandler>(
                    StubAuthenticationHandler.SchemeName,
                    options =>
                    {
                        options.UserId = userId.Value;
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
