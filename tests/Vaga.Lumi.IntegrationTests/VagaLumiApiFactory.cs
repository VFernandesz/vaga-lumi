using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Vaga.Lumi.IntegrationTests;

/// <summary>
/// Hosts the API in process with an explicit connection string.
/// </summary>
/// <remarks>
/// The connection string has to be supplied because <c>AddInfrastructure</c> refuses to start
/// without one. That is deliberate in the application, so the tests have to honour it rather than
/// work around it.
/// </remarks>
internal sealed class VagaLumiApiFactory(string connectionString) : WebApplicationFactory<Program>
{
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
    }
}
