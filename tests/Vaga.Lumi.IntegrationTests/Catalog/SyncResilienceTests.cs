using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Catalog;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure;
using Vaga.Lumi.Infrastructure.Catalog;
using Vaga.Lumi.Infrastructure.Persistence;
using Vaga.Lumi.Infrastructure.Rebase;
using Vaga.Lumi.Infrastructure.Security;
using Vaga.Lumi.IntegrationTests.Rebase;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;

namespace Vaga.Lumi.IntegrationTests.Catalog;

/// <summary>
/// A sync round the way the application runs it, against an HTTPS stub of the Rebase API: the
/// registered resilience pipeline and call budget, a real socket, a real database and a real key
/// ring, with only the provider replaced.
/// </summary>
/// <remarks>
/// <para>
/// This is the one combination the rest of the suite does not cover, and the gap was not academic.
/// <see cref="CatalogSyncTests"/> drives whole rounds against a stub, but builds
/// <see cref="RebaseCatalogClient"/> by hand over a bare <see cref="HttpClient"/> — so a 503 there
/// is one 503 and the round gives up, which is not what the application does.
/// <see cref="Rebase.RebaseClientRegistrationTests"/> covers the pipeline through the real
/// registration, but replaces the socket and never reaches a sync round or a
/// <see cref="SyncRun"/> row. Between the two, nothing showed that a round survives somebody
/// else's restart.
/// </para>
/// <para>
/// So the assertions here are about how many calls left the process and how the round ended, for
/// the three answers the plan names: a 5xx, which is retried; a 429, which is not, because
/// retrying it spends more of the very budget it says is gone; and a 401, which is a verdict about
/// the token and does not change by being repeated.
/// </para>
/// <para>
/// The real clock, deliberately. The retry delays are configured down to milliseconds instead, as
/// a fake clock nobody advances would leave the pipeline waiting for a delay that never elapses —
/// and the budget, which reads the same <see cref="TimeProvider"/>, holding calls for a window
/// that never passes.
/// </para>
/// </remarks>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class SyncResilienceTests : IAsyncLifetime, IDisposable, IClassFixture<RebaseHttpsStub>
{
    private const string JobsPath = "/api/v1/agent/jobs";

    // A run of one repeated character after the documented rbj_ prefix: a fixture with real
    // entropy is indistinguishable from a leak to the secret scanner guarding this public
    // repository, and it should not have to guess.
    private const string Token = "rbj_aaaaaaaaaaaaaaaa";

    /// <summary>
    /// Two, not the production three: it is the number the test asserts against, and reading it
    /// back from configuration would let a retry policy that had stopped working agree with itself.
    /// </summary>
    private const int RetryAttempts = 2;

    private static readonly DateTimeOffset Now = new(2026, 12, 7, 9, 15, 0, TimeSpan.Zero);

    private readonly RebaseHttpsStub _stub;
    private readonly string _connectionString;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly DirectoryInfo _keys;

    public SyncResilienceTests(PostgresFixture postgres, RebaseHttpsStub stub)
    {
        ArgumentNullException.ThrowIfNull(postgres);

        _stub = stub;
        _connectionString = postgres.ConnectionString;

        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(_connectionString)
            .Options;

        _keys = Directory.CreateDirectory(Path.Join(
            Path.GetTempPath(),
            "vaga-lumi-tests",
            Guid.NewGuid().ToString("n")));
    }

    public async ValueTask InitializeAsync()
    {
        _stub.Reset();

        using var context = Context(null);

        await context.Database.MigrateAsync(TestContext.Current.CancellationToken);

        // The catalogue and the run log are shared rather than personal, so they cannot be scoped
        // by owner the way the other tables are. Emptying them is what lets a count mean something.
        // A tailored resume holds its job by a restrictive key, so it goes first.
        await context.TailoredResumes
            .IgnoreQueryFilters()
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        await context.Jobs.ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        await context.SyncRuns.ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        await context.ProviderCredentials
            .IgnoreQueryFilters()
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public void Dispose() => _keys.Delete(recursive: true);

    /// <summary>
    /// The headline. A page answers 503 and then, on the retry, answers. The round finishes, writes
    /// the job and records a success — which is the difference between tolerating a restart on the
    /// provider's side and skipping a slot over it.
    /// </summary>
    [Fact]
    public async Task Round_Finishes_WhenAServerErrorPassesBetweenAttempts()
    {
        const string Scenario = "a restart";

        _stub.Server
            .Given(Request.Create().WithPath(JobsPath).UsingGet())
            .InScenario(Scenario)
            .WillSetStateTo("over")
            .RespondWith(Response.Create().WithStatusCode(503));

        _stub.Server
            .Given(Request.Create().WithPath(JobsPath).UsingGet())
            .InScenario(Scenario)
            .WhenStateIs("over")
            .RespondWith(Response.Create().WithStatusCode(200).WithBody(Page()));

        await using var world = await BuildAsync();

        var report = await world.RunRoundAsync();

        Assert.True(report.IsSuccess);
        Assert.Equal(1, report.Counts.Created);
        Assert.Equal(2, _stub.Server.LogEntries.Count);

        using var context = Context(null);
        var job = await context.Jobs.SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal("dev", job.Slug);
        Assert.Equal(JobStatus.Open, job.Status);

        var run = await context.SyncRuns.SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SyncRunStatus.Succeeded, run.Status);
        Assert.Null(run.Error);
    }

    /// <summary>
    /// And the bound on that tolerance. An outage that does not pass costs one call and its
    /// configured retries, not the account's whole minute, and the round still ends with a row
    /// saying why.
    /// </summary>
    [Fact]
    public async Task Round_Stops_RetryingAServerError_AtTheConfiguredLimit()
    {
        StubStatus(503);

        await using var world = await BuildAsync();

        var report = await world.RunRoundAsync();

        Assert.Equal("Unavailable", report.Error);
        Assert.Equal(RetryAttempts + 1, _stub.Server.LogEntries.Count);

        using var context = Context(null);
        var run = await context.SyncRuns.SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SyncRunStatus.Failed, run.Status);
        Assert.Equal("Unavailable", run.Error);
    }

    /// <summary>
    /// A 429 is not retried, however transient it looks. It says the minute's calls are gone, so a
    /// retry spends more of what is already spent — and the round hands the provider's own
    /// <c>Retry-After</c> back to the scheduler rather than inventing a wait of its own.
    /// </summary>
    [Fact]
    public async Task Round_Ends_AsRateLimited_WithoutRetrying()
    {
        _stub.Server
            .Given(Request.Create().WithPath(JobsPath).UsingGet())
            .RespondWith(Response.Create()
                .WithStatusCode(429)
                .WithHeader("Retry-After", "30"));

        await using var world = await BuildAsync();

        var report = await world.RunRoundAsync();

        Assert.Equal("RateLimited", report.Error);
        Assert.Equal(TimeSpan.FromSeconds(30), report.RetryAfter);
        Assert.Single(_stub.Server.LogEntries);

        using var context = Context(null);
        var run = await context.SyncRuns.SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal("RateLimited", run.Error);
    }

    /// <summary>
    /// Nor is a verdict about the token. Repeating a 401 changes nothing and spends the budget on a
    /// credential the provider has already refused.
    /// </summary>
    [Fact]
    public async Task Round_Ends_AsTokenInvalid_WithoutRetrying()
    {
        StubStatus(401);

        await using var world = await BuildAsync();

        var report = await world.RunRoundAsync();

        Assert.Equal("TokenInvalid", report.Error);
        Assert.Single(_stub.Server.LogEntries);
        Assert.Equal(0, report.Counts.PagesRead);
    }

    /// <summary>
    /// The security property the HTTPS stub exists for: the token comes out of the database,
    /// through the key ring, and onto a TLS connection as a bearer header. The stub matches only
    /// the exact header, so a round that sent none — or sent ciphertext — gets a 404 and fails.
    /// </summary>
    [Fact]
    public async Task Round_Sends_TheDecryptedToken_OverTls()
    {
        _stub.Server
            .Given(Request.Create()
                .WithPath(JobsPath)
                .UsingGet()
                .WithHeader("Authorization", $"Bearer {Token}"))
            .RespondWith(Response.Create().WithStatusCode(200).WithBody(Page()));

        await using var world = await BuildAsync();

        var report = await world.RunRoundAsync();

        Assert.True(report.IsSuccess);

        var request = Assert.Single(_stub.Server.LogEntries).RequestMessage;

        Assert.NotNull(request);
        Assert.StartsWith("https://", request.AbsoluteUrl, StringComparison.Ordinal);
    }

    private void StubStatus(int statusCode) =>
        _stub.Server
            .Given(Request.Create().WithPath(JobsPath).UsingGet())
            .RespondWith(Response.Create()
                .WithStatusCode(statusCode)
                .WithBody("""{"error":{}}"""));

    private static string Page() =>
        """
        {"data":[{"slug":"dev","title":"Dev"}],
         "meta":{"total":1,"pagina":1,"paginas":1,"por_pagina":50} }
        """;

    private AppDbContext Context(Guid? currentUserId) =>
        new(_options, new TestCurrentUser { Id = currentUserId });

    private async Task<World> BuildAsync()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = _connectionString,
                ["DataProtection:KeysDirectory"] = _keys.FullName,
                ["FileStorage:Root"] = Path.Join(_keys.FullName, "files"),
                ["Rebase:BaseAddress"] = _stub.BaseAddress,
                ["Rebase:MaxRetryAttempts"] = RetryAttempts.ToString(
                    System.Globalization.CultureInfo.InvariantCulture),

                // Short enough that the retries cost no measurable time, and still a real wait on a
                // real clock: the point is how many attempts are made, not how patient they are.
                ["Rebase:RetryBaseDelay"] = "00:00:00.010",
                ["Sync:TimesUtc:0"] = "09:15",
            })
            .Build();

        var services = new ServiceCollection();

        services.AddLogging();
        services.AddInfrastructure(configuration);
        services.AddCatalogSync(configuration);

        // Calling AddHttpClient again with the same type arguments addresses the client already
        // registered, so its name never has to be guessed at as a string. Only the innermost
        // handler is replaced, which leaves the pipeline and the budget above it in place.
        services.AddHttpClient<IRebaseCatalog, RebaseCatalogClient>()
            .ConfigurePrimaryHttpMessageHandler(_stub.CreateHandler);

        var world = new World(services.BuildServiceProvider(), _options);

        await world.SeedAsync(await SeedUserAsync());

        return world;
    }

    private async Task<Guid> SeedUserAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = User.Register($"owner-{suffix}@example.com", $"gh-{suffix}", Now);

        using var context = Context(null);
        context.Users.Add(user);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return user.Id;
    }

    /// <summary>The container under test, and the one scope a round runs in.</summary>
    private sealed class World : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly DbContextOptions<AppDbContext> _options;
        private Guid _user;

        public World(ServiceProvider provider, DbContextOptions<AppDbContext> options)
        {
            _provider = provider;
            _options = options;
        }

        /// <summary>
        /// Encrypts the token with the key ring the host built, not one the test made up: the
        /// application name folded into every purpose is part of what has to line up, and it is set
        /// by <see cref="DependencyInjection.AddInfrastructure"/>.
        /// </summary>
        public async Task SeedAsync(Guid userId)
        {
            _user = userId;

            var protector = new ProviderCredentialProtector(
                _provider.GetRequiredService<IDataProtectionProvider>());

            var credential = ProviderCredential.Issue(
                userId,
                CredentialProvider.Rebase,
                protector.Protect(CredentialProvider.Rebase, ProviderToken.Create(Token)),
                ProviderCredentialProtector.SchemeVersion,
                Now);

            using var context = new AppDbContext(_options, new TestCurrentUser { Id = userId });
            context.ProviderCredentials.Add(credential);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        /// <summary>
        /// One round, in a scope that declares whose it is — exactly as the scheduled pass does.
        /// </summary>
        public async Task<CatalogSyncReport> RunRoundAsync()
        {
            await using var scope = _provider.CreateAsyncScope();

            scope.ServiceProvider.GetRequiredService<WorkerCurrentUser>().Become(_user);

            return await scope.ServiceProvider
                .GetRequiredService<CatalogSynchronizer>()
                .RunAsync(TestContext.Current.CancellationToken);
        }

        public ValueTask DisposeAsync() => _provider.DisposeAsync();
    }
}
