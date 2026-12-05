using System.Net;

namespace Vaga.Lumi.IntegrationTests;

/// <summary>
/// The probes that need no database. Both run against an unreachable connection string, which is
/// the point: liveness must not depend on PostgreSQL, and readiness must notice that it is gone.
/// </summary>
public sealed class HealthEndpointsTests
{
    [Fact]
    public async Task HealthLive_IsHealthy_WithoutADatabase()
    {
        await using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            "Healthy",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// The regression test for the probe removed in phase 0, which answered Healthy with PostgreSQL
    /// down because it had no checks registered. If this ever returns 200, the probe is lying again.
    /// </summary>
    [Fact]
    public async Task HealthReady_IsUnavailable_WhenPostgresCannotBeReached()
    {
        await using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(
            "Unhealthy",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Liveness must stay blind to the checks registered for readiness. Without the predicate in
    /// Program.cs it would inherit them and start failing for the wrong reason.
    /// </summary>
    [Fact]
    public async Task HealthLive_DoesNotInherit_TheReadinessChecks()
    {
        await using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = factory.CreateClient();

        using var live = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);
        using var ready = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
    }
}
