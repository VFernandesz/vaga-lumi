using Testcontainers.PostgreSql;

namespace Vaga.Lumi.IntegrationTests;

/// <summary>
/// A real PostgreSQL in a container, shared by every test in the collection.
/// </summary>
/// <remarks>
/// Real PostgreSQL rather than an in-memory provider: the things worth testing here — the readiness
/// probe actually connecting, and later the global query filter and jsonb — are precisely what an
/// in-memory provider does not reproduce. The image matches the one in compose.yaml, so a test does
/// not pass against a version the application never runs on.
/// </remarks>
public sealed class PostgresFixture : IAsyncLifetime
{
    private const string Image = "postgres:18-alpine";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(Image)
        .WithDatabase("vagalumi")
        .WithUsername("vagalumi")
        .WithPassword("vagalumi")
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public ValueTask InitializeAsync() => new(_container.StartAsync());

    public ValueTask DisposeAsync() => _container.DisposeAsync();
}

/// <summary>
/// Shares one container across the test classes that need a database, instead of starting one per
/// class. The suffix avoids CA1711, which objects to a type name ending in "Collection".
/// </summary>
[CollectionDefinition(Name)]
public sealed class PostgresCollectionDefinition : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
