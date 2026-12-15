using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Domain.Matching;
using Vaga.Lumi.Domain.Profiles;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure;
using Vaga.Lumi.Infrastructure.Catalog;
using Vaga.Lumi.Infrastructure.Persistence;
using Vaga.Lumi.Infrastructure.Rebase;
using Vaga.Lumi.Infrastructure.Security;
using Vaga.Lumi.IntegrationTests.Persistence;

namespace Vaga.Lumi.IntegrationTests.Catalog;

/// <summary>
/// The scheduled sync as the worker actually composes it: a real container built by
/// <see cref="DependencyInjection.AddInfrastructure"/> and
/// <see cref="CatalogSyncRegistration.AddCatalogSync"/>, a real database, a real Data Protection
/// key ring, and only the socket replaced.
/// </summary>
/// <remarks>
/// <para>
/// Through the real registration on purpose. What this task adds is mostly composition — an
/// identity declared per scope, a lock around a pass, a hosted service — and composition is the one
/// thing a test that builds its own objects cannot check. The bug this guards against is a worker
/// that comes up, finds nobody, and logs nothing wrong twice a day.
/// </para>
/// <para>
/// The network is replaced at the primary handler, which keeps the registered chain — the
/// resilience pipeline and the shared call budget — and lets the base address stay <c>https</c>, as
/// the options insist.
/// </para>
/// </remarks>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ScheduledSyncTests : IAsyncLifetime, IDisposable
{
    // A run of one repeated character after the documented rbj_ prefix: a fixture with real
    // entropy is indistinguishable from a leak to the secret scanner guarding this public
    // repository, and it should not have to guess.
    private const string FirstToken = "rbj_aaaaaaaaaaaaaaaa";
    private const string SecondToken = "rbj_bbbbbbbbbbbbbbbb";

    private static readonly DateTimeOffset Slot = new(2026, 12, 7, 9, 15, 0, TimeSpan.Zero);

    private readonly string _connectionString;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly DirectoryInfo _keys;

    public ScheduledSyncTests(PostgresFixture postgres)
    {
        ArgumentNullException.ThrowIfNull(postgres);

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
        using var context = Context(null);

        await context.Database.MigrateAsync(TestContext.Current.CancellationToken);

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
    /// The pass end to end, with nothing standing in for the wiring: the identity declared for the
    /// scope reaches the credential, the credential is decrypted with the key ring the host built,
    /// and the token arrives at the provider as a bearer header.
    /// </summary>
    [Fact]
    public async Task Pass_Syncs_TheCatalogue_WithTheStoredCredential()
    {
        using var world = Build();
        var user = await SeedUserAsync();
        await world.SeedCredentialAsync(user, FirstToken);

        var rounds = await world.RunPassAsync();

        Assert.Equal(1, rounds);
        Assert.Equal([$"Bearer {FirstToken}"], world.Bearers);

        using var context = Context(null);
        var job = await context.Jobs.SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal("dev", job.Slug);

        var run = await context.SyncRuns.SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SyncRunStatus.Succeeded, run.Status);
        Assert.Equal(1, run.Created);
    }

    /// <summary>
    /// One round per pass, whatever the number of accounts. The catalogue belongs to the provider,
    /// so a second round would re-read the same pages for the same rows on somebody else's share of
    /// sixty calls a minute.
    /// </summary>
    [Fact]
    public async Task Pass_Stops_AtTheFirstCredentialThatWorks()
    {
        using var world = Build();
        await world.SeedCredentialAsync(await SeedUserAsync(), FirstToken);
        await world.SeedCredentialAsync(await SeedUserAsync(), SecondToken);

        var rounds = await world.RunPassAsync();

        Assert.Equal(1, rounds);
        Assert.Single(world.Bearers);

        using var context = Context(null);

        Assert.Equal(1, await context.SyncRuns.CountAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// And what the other credentials are for. A revoked token would otherwise leave the catalogue
    /// stale until somebody read the log; instead the pass moves on and the round that follows
    /// succeeds.
    /// </summary>
    [Fact]
    public async Task Pass_Tries_TheNextCredential_WhenOneIsRejected()
    {
        // Whichever account is tried first is rejected, so the test does not depend on which id
        // sorted lower.
        using var world = Build(request =>
            request.Headers.Authorization?.Parameter == FirstToken
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : Page());

        await world.SeedCredentialAsync(await SeedUserAsync(), FirstToken);
        await world.SeedCredentialAsync(await SeedUserAsync(), SecondToken);

        var rounds = await world.RunPassAsync();

        Assert.Equal(2, rounds);

        using var context = Context(null);
        var runs = await context.SyncRuns.ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, runs.Count);

        // Both rounds are on the record. The failure is not swallowed by the success that followed
        // it: a token that stopped working is the thing somebody has to go and fix.
        var failed = runs.Single(run => run.Status == SyncRunStatus.Failed);

        Assert.Equal("TokenInvalid", failed.Error);
        Assert.Single(runs, run => run.Status == SyncRunStatus.Succeeded);
        Assert.Equal(1, await context.Jobs.CountAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// A fresh instance, before anybody has saved a token. It must not call the provider: there is
    /// nothing to authenticate with, and a call without a token teaches nothing and still counts
    /// against the account that is not there.
    /// </summary>
    [Fact]
    public async Task Pass_Does_Nothing_WhenNobodyHasACredential()
    {
        using var world = Build();
        await SeedUserAsync();

        var rounds = await world.RunPassAsync();

        Assert.Equal(0, rounds);
        Assert.Empty(world.Bearers);

        using var context = Context(null);

        Assert.Empty(await context.SyncRuns.ToListAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Two containers of the same image come up with the same two slots a day, so the lock is what
    /// stops them both syncing at 09:15. The one that loses skips the slot entirely — it does not
    /// wait for the lock, because the work it would be waiting for is the work being done.
    /// </summary>
    [Fact]
    public async Task Pass_Skips_WhenAnotherInstanceHoldsTheLock()
    {
        using var world = Build();
        await world.SeedCredentialAsync(await SeedUserAsync(), FirstToken);

        var other = new PostgresAdvisoryLock(
            _connectionString,
            NullLogger<PostgresAdvisoryLock>.Instance);

        await using var held = await other.TryAcquireAsync(SyncLockName.Catalog, TestContext.Current.CancellationToken);

        Assert.NotNull(held);

        var rounds = await world.RunPassAsync();

        Assert.Equal(0, rounds);
        Assert.Empty(world.Bearers);

        using var context = Context(null);

        Assert.Empty(await context.SyncRuns.ToListAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// A successful round is followed by a recalculation of the scores, for everybody with a
    /// profile rather than only the account whose token paid for the round.
    /// </summary>
    /// <remarks>
    /// The catalogue the stored scores were computed against has just changed, so this is the only
    /// moment a background process can keep them honest. Alice has the credential and Bob only a
    /// profile, which is the arrangement that would break a pass that rescored its own account and
    /// stopped there.
    /// </remarks>
    [Fact]
    public async Task Pass_Rescores_EveryProfile_AfterASuccessfulRound()
    {
        using var world = Build(_ => PageWithSkills());

        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();

        await world.SeedCredentialAsync(alice, FirstToken);
        await SeedProfileAsync(alice, "csharp");
        await SeedProfileAsync(bob, "docker");

        var rounds = await world.RunPassAsync();

        Assert.Equal(1, rounds);

        using var context = Context(null);
        var job = await context.Jobs.SingleAsync(TestContext.Current.CancellationToken);

        // Scoped to these two users rather than counting the table. The profiles table is shared
        // with the classes that test the profile itself, and their users get scored too — which is
        // the behaviour under test here, not interference with it.
        var scores = await context.JobMatches
            .IgnoreQueryFilters()
            .Where(match => match.JobId == job.Id)
            .Where(match => match.UserId == alice || match.UserId == bob)
            .ToListAsync(TestContext.Current.CancellationToken);

        // The job asks for C# as a core skill and Docker as a bonus, so the denominator is
        // (3 + 1) * 5 = 20. Alice holds the core one at full weight and earns 15 of it, Bob the
        // bonus one and earns 5 — the two numbers differing is the proof that each row was
        // computed from its own profile.
        Assert.Equal(2, scores.Count);
        Assert.Equal(75, scores.Single(score => score.UserId == alice).SkillsScore);
        Assert.Equal(25, scores.Single(score => score.UserId == bob).SkillsScore);
        Assert.All(scores, score => Assert.Equal(JobScorer.Version, score.AlgorithmVersion));
    }

    /// <summary>
    /// A failed round leaves the scores alone. Nothing in the catalogue moved, so recomputing would
    /// write the same numbers — and the honest report of the pass is the failure, not a tidy-up.
    /// </summary>
    /// <remarks>
    /// The catalogue is seeded before the pass, which is what gives the assertion teeth: with an
    /// empty table, a pass that rescored anyway would write nothing and look identical to one that
    /// did not try. A deliberate sabotage of the ordering proved exactly that about the first
    /// version of this test.
    /// </remarks>
    [Fact]
    public async Task Pass_Rescores_Nothing_WhenTheRoundFails()
    {
        using var world = Build(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var user = await SeedUserAsync();
        await world.SeedCredentialAsync(user, FirstToken);
        await SeedProfileAsync(user, "csharp");
        await SeedJobAsync();

        await world.RunPassAsync();

        using var context = Context(null);

        Assert.Empty(await context.JobMatches
            .IgnoreQueryFilters()
            .Where(match => match.UserId == user)
            .ToListAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// The hosted service itself, started the way the host starts it. Covers the one path that does
    /// not wait on a clock, which is also the one a person uses after <c>docker compose up</c>.
    /// </summary>
    [Fact]
    public async Task Worker_Runs_APass_OnStartup_WhenAskedTo()
    {
        using var world = Build(overrides: new Dictionary<string, string?>
        {
            ["Sync:RunOnStartup"] = "true",
        });

        await world.SeedCredentialAsync(await SeedUserAsync(), FirstToken);

        await world.StartWorkerAsync();

        try
        {
            Assert.True(
                await WaitForSyncRunAsync(),
                "The worker did not finish a sync run within the timeout.");
        }
        finally
        {
            await world.StopWorkerAsync();
        }

        Assert.Equal([$"Bearer {FirstToken}"], world.Bearers);
    }

    /// <summary>
    /// Off means off, and the host still comes up. A developer working against a shared Rebase
    /// account needs a worker that does not sync behind their back.
    /// </summary>
    /// <remarks>
    /// The assertion is that the service <em>finishes</em>, not merely that no row appeared. Both
    /// settings here say "run now", so a disabled schedule that was ignored would still be inside
    /// a pass or parked until the next slot — while a test that only looked at the table would pass
    /// either way, since stopping the host cancels a pass before it writes anything.
    /// </remarks>
    [Fact]
    public async Task Worker_Runs_Nothing_WhenTheScheduleIsDisabled()
    {
        using var world = Build(overrides: new Dictionary<string, string?>
        {
            ["Sync:Enabled"] = "false",
            ["Sync:RunOnStartup"] = "true",
        });

        await world.SeedCredentialAsync(await SeedUserAsync(), FirstToken);

        await world.StartWorkerAsync();

        var execution = world.WorkerExecution;

        Assert.NotNull(execution);

        // Not IsCompleted: the host starts ExecuteAsync on the thread pool, so even a service that
        // returns at its first statement has not necessarily got there by the time StartAsync does.
        var finished = await Task.WhenAny(
            execution,
            Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

        Assert.Same(execution, finished);

        await world.StopWorkerAsync();

        Assert.Empty(world.Bearers);

        using var context = Context(null);

        Assert.Empty(await context.SyncRuns.ToListAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// The guard that keeps a settable identity out of the API. Registering both would not fail
    /// anywhere visible: the last registration wins, so the API would serve requests with every
    /// query scoped to whatever a background scope last declared.
    /// </summary>
    [Fact]
    public void Registration_Refuses_AHostThatAlreadyHasAnIdentity()
    {
        var services = new ServiceCollection();

        services.AddScoped<ICurrentUser>(_ => new TestCurrentUser());

        Assert.Throws<InvalidOperationException>(
            () => services.AddCatalogSync(new ConfigurationBuilder().Build()));
    }

    /// <summary>
    /// A typo in the one setting that decides when anything happens at all.
    /// </summary>
    /// <remarks>
    /// The settings are registered with <c>ValidateOnStart</c>, so in a host this throws while the
    /// host is coming up rather than at a slot that then never arrives. Here the same validation is
    /// provoked by reading the value, since there is no host to start.
    /// </remarks>
    [Fact]
    public void Registration_Refuses_ATimeThatIsNotAnHourAndMinute()
    {
        using var world = Build(overrides: new Dictionary<string, string?>
        {
            ["Sync:TimesUtc:0"] = "quarter past nine",
        });

        Assert.Throws<OptionsValidationException>(
            () => world.Provider.GetRequiredService<IOptions<SyncOptions>>().Value);
    }

    private World Build(
        Func<HttpRequestMessage, HttpResponseMessage>? respond = null,
        Dictionary<string, string?>? overrides = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = _connectionString,
            ["DataProtection:KeysDirectory"] = _keys.FullName,
            ["FileStorage:Root"] = Path.Join(_keys.FullName, "files"),

            // Never reached: the primary handler below stands in for the socket. It stays https
            // because the options refuse anything else, the token being in every request's header.
            ["Rebase:BaseAddress"] = "https://rebase.invalid/api/v1/",
            ["Sync:TimesUtc:0"] = "09:15",
            ["Sync:TimesUtc:1"] = "21:15",
        };

        foreach (var (key, value) in overrides ?? [])
        {
            settings[key] = value;
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();

        var handler = new RecordingHandler(respond ?? (_ => Page()));
        var services = new ServiceCollection();

        services.AddLogging();

        // Before AddInfrastructure, which registers the system clock with TryAdd.
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(Slot));

        services.AddInfrastructure(configuration);
        services.AddCatalogSync(configuration);

        // Calling AddHttpClient again with the same type arguments addresses the client already
        // registered, so the name never has to be guessed at as a string.
        services.AddHttpClient<IRebaseCatalog, RebaseCatalogClient>()
            .ConfigurePrimaryHttpMessageHandler(() => handler);

        return new World(services.BuildServiceProvider(), handler, _options);
    }

    /// <summary>
    /// Waits for the worker's first pass to land a row, instead of sleeping for a guess.
    /// </summary>
    /// <summary>
    /// Waits for a round that has <em>finished</em>.
    /// </summary>
    /// <remarks>
    /// Not merely for a row to exist, which is a race the CI runner lost before this was written: a
    /// round writes its row when it starts, precisely so a crashed round is visible
    /// (<see cref="SyncRunStatus.Running"/>), and that write lands before the first call to the
    /// provider. Waiting on the row let the assertion about what the provider was sent run against a
    /// round that had not sent it yet.
    /// </remarks>
    private async Task<bool> WaitForSyncRunAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);

        while (DateTime.UtcNow < deadline)
        {
            using var context = Context(null);

            if (await context.SyncRuns.AnyAsync(
                run => run.Status != SyncRunStatus.Running,
                TestContext.Current.CancellationToken))
            {
                return true;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken);
        }

        return false;
    }

    private AppDbContext Context(Guid? currentUserId) =>
        new(_options, new TestCurrentUser { Id = currentUserId });

    private async Task<Guid> SeedUserAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = User.Register($"owner-{suffix}@example.com", $"gh-{suffix}", Slot);

        using var context = Context(null);
        context.Users.Add(user);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return user.Id;
    }

    /// <summary>
    /// A job already in the catalogue, for the tests that need something to score before the pass
    /// fetches anything.
    /// </summary>
    private async Task SeedJobAsync()
    {
        using var context = Context(null);

        context.Jobs.Add(Job.FromCatalog(
            new CatalogJob { Slug = "already-here", Title = "Already here", CoreSkills = ["C#"] },
            Slot));

        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// A profile with one skill at full weight, saved the way the API saves it.
    /// </summary>
    private async Task SeedProfileAsync(Guid user, string skill)
    {
        using var context = Context(user);

        await new ProfileStore(context, new FakeTimeProvider(Slot)).SaveAsync(
            new ProfileDraft { Skills = [ProfileSkill.Create(skill, 5)] },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// The same single job, with a core skill and a bonus one, so a score computed from it is a
    /// number worth asserting rather than the neutral 50 an untagged job gets.
    /// </summary>
    private static HttpResponseMessage PageWithSkills() => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            """
            {"data":[{"slug":"dev","title":"Dev",
                      "skills_principais":["C#"],
                      "skills_diferenciais":["Docker"]}],
             "meta":{"total":1,"pagina":1,"paginas":1,"por_pagina":50} }
            """),
    };

    private static HttpResponseMessage Page() => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            """
            {"data":[{"slug":"dev","title":"Dev"}],
             "meta":{"total":1,"pagina":1,"paginas":1,"por_pagina":50} }
            """),
    };

    /// <summary>The container under test, with the handler that stands in for the network.</summary>
    private sealed class World : IDisposable
    {
        private readonly RecordingHandler _handler;
        private readonly DbContextOptions<AppDbContext> _options;

        public World(
            ServiceProvider provider,
            RecordingHandler handler,
            DbContextOptions<AppDbContext> options)
        {
            Provider = provider;
            _handler = handler;
            _options = options;
        }

        public ServiceProvider Provider { get; }

        /// <summary>The <c>Authorization</c> headers the provider was called with, in order.</summary>
        public IReadOnlyList<string> Bearers => _handler.Authorizations;

        public Task<int> RunPassAsync() =>
            Provider.GetRequiredService<CatalogSyncRunner>()
                .RunPassAsync(TestContext.Current.CancellationToken);

        /// <summary>
        /// The task the hosted service is running, or a completed one once it has stopped.
        /// </summary>
        public Task? WorkerExecution => Worker().ExecuteTask;

        public Task StartWorkerAsync() =>
            Worker().StartAsync(TestContext.Current.CancellationToken);

        public Task StopWorkerAsync() => Worker().StopAsync(CancellationToken.None);

        /// <summary>
        /// Encrypts the token with the key ring the host built, not with one the test made up: the
        /// application name folded into every purpose is part of what has to line up, and it is set
        /// by <see cref="DependencyInjection.AddInfrastructure"/>.
        /// </summary>
        public async Task SeedCredentialAsync(Guid userId, string token)
        {
            var protector = new ProviderCredentialProtector(
                Provider.GetRequiredService<IDataProtectionProvider>());

            var credential = ProviderCredential.Issue(
                userId,
                CredentialProvider.Rebase,
                protector.Protect(CredentialProvider.Rebase, ProviderToken.Create(token)),
                ProviderCredentialProtector.SchemeVersion,
                Slot);

            using var context = new AppDbContext(_options, new TestCurrentUser { Id = userId });
            context.ProviderCredentials.Add(credential);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        public void Dispose() => Provider.Dispose();

        private CatalogSyncWorker Worker() =>
            Provider.GetServices<IHostedService>().OfType<CatalogSyncWorker>().Single();
    }

    /// <summary>
    /// Stands in for the network and keeps every <c>Authorization</c> header it was sent, which is
    /// how a test can tell whose credential a round actually used.
    /// </summary>
    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        private readonly List<string> _authorizations = [];

        public RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
            _respond = respond;

        public IReadOnlyList<string> Authorizations
        {
            get
            {
                lock (_authorizations)
                {
                    return [.. _authorizations];
                }
            }
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);

            var header = request.Headers.Authorization?.ToString();

            if (header is not null)
            {
                lock (_authorizations)
                {
                    _authorizations.Add(header);
                }
            }

            return Task.FromResult(_respond(request));
        }
    }
}
