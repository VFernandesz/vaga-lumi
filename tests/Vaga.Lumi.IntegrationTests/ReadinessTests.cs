using System.Net;

namespace Vaga.Lumi.IntegrationTests;

/// <summary>
/// The readiness probe against a real PostgreSQL.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ReadinessTests(PostgresFixture postgres)
{
    [Fact]
    public async Task HealthReady_IsHealthy_WhenPostgresAnswers()
    {
        await using var factory = new VagaLumiApiFactory(postgres.ConnectionString);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            "Healthy",
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }
}
