using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Domain.Interests;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure;
using Vaga.Lumi.Infrastructure.Catalog;
using Vaga.Lumi.Infrastructure.Interests;
using Vaga.Lumi.Infrastructure.Persistence;
using Vaga.Lumi.Infrastructure.Security;
using Vaga.Lumi.IntegrationTests.Persistence;

namespace Vaga.Lumi.IntegrationTests.Interests;

/// <summary>
/// The outbox as the worker actually composes it: a real container built by
/// <see cref="DependencyInjection.AddInfrastructure"/> and
/// <see cref="InterestDeliveryRegistration.AddInterestDelivery"/>, a real database, a real Data
/// Protection key ring, and only the socket replaced.
/// </summary>
/// <remarks>
/// <para>
/// Through the real registration, for the reason <c>ScheduledSyncTests</c> gives: most of what
/// this feature adds is composition — an identity per scope, a lock around a pass, a hosted
/// service, a second typed client — and composition is the one thing a test that builds its own
/// objects cannot check.
/// </para>
/// <para>
/// The one claim worth the whole file is the second test. Every decision here goes out under the
/// account's own token, and a pass that mixed two accounts up would hide one person's jobs in
/// another person's Rebase panel.
/// </para>
/// </remarks>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class InterestDeliveryTests : IAsyncLifetime, IDisposable
{
    // A run of one repeated character after the documented rbj_ prefix: a fixture with real
    // entropy is indistinguishable from a leak to the secret scanner guarding this public
    // repository, and it should not have to guess.
    private const string MyToken = "rbj_aaaaaaaaaaaaaaaa";
    private const string TheirToken = "rbj_bbbbbbbbbbbbbbbb";

    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private readonly string _connectionString;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly DirectoryInfo _keys;

    public InterestDeliveryTests(PostgresFixture postgres)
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

        // The catalogue is shared, so the counts below can only be asserted against tables this
        // class controls. The interests go with the jobs, since they point at them.
        await context.JobInterests
            .IgnoreQueryFilters()
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        // A tailored resume holds its job by a restrictive key, so it goes first.
        await context.TailoredResumes
            .IgnoreQueryFilters()
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        await context.Jobs.ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        await context.ProviderCredentials
            .IgnoreQueryFilters()
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public void Dispose() => _keys.Delete(recursive: true);

    /// <summary>
    /// The pass end to end, with nothing standing in for the wiring: the identity declared for the
    /// scope reaches the credential, the credential is decrypted with the key ring the host built,
    /// and the decision arrives at the provider as a <c>PUT</c> on the slug.
    /// </summary>
    [Fact]
    public async Task Pass_Hides_TheJob_AtTheProvider()
    {
        using var world = Build();
        var user = await SeedUserAsync();

        await world.SeedCredentialAsync(user, MyToken);
        await HideAsync(user, "dotnet-dev");

        var visited = await world.RunPassAsync();

        Assert.Equal(1, visited);

        var call = Assert.Single(world.Calls);

        Assert.Equal(HttpMethod.Put, call.Method);
        Assert.Equal("/api/v1/eu/ocultas/dotnet-dev", call.Path);
        Assert.Equal($"Bearer {MyToken}", call.Authorization);

        Assert.False(await IsDueAsync(user));
    }

    /// <summary>
    /// Each account's decisions go out under that account's own token. The pass opens a scope per
    /// user and the global query filter does the rest, but the failure this guards against is
    /// silent and lands in somebody else's Rebase panel.
    /// </summary>
    [Fact]
    public async Task Each_AccountsDecision_GoesOutUnderItsOwnToken()
    {
        using var world = Build();

        var mine = await SeedUserAsync();
        var theirs = await SeedUserAsync();

        await world.SeedCredentialAsync(mine, MyToken);
        await world.SeedCredentialAsync(theirs, TheirToken);

        await HideAsync(mine, "mine-only");
        await HideAsync(theirs, "theirs-only");

        await world.RunPassAsync();

        Assert.Equal(2, world.Calls.Count);

        var mineCall = world.Calls.Single(call => call.Path.EndsWith("mine-only", StringComparison.Ordinal));
        var theirsCall = world.Calls.Single(call => call.Path.EndsWith("theirs-only", StringComparison.Ordinal));

        Assert.Equal($"Bearer {MyToken}", mineCall.Authorization);
        Assert.Equal($"Bearer {TheirToken}", theirsCall.Authorization);
    }

    /// <summary>
    /// Undoing is a delivery too. A pass that only ever sent <c>PUT</c> would leave the provider
    /// holding a job the person has already put back on their list.
    /// </summary>
    [Fact]
    public async Task Pass_Withdraws_AJobThatWasUnhidden()
    {
        using var world = Build();
        var user = await SeedUserAsync();

        await world.SeedCredentialAsync(user, MyToken);
        await HideAsync(user, "go-dev");
        await world.RunPassAsync();

        // At the same instant the container's clock is frozen at, so the undo is due rather than
        // scheduled a minute into a future this host never reaches.
        await ApplyAsync(user, "go-dev", JobInterestAction.Unhide, Now);
        await world.RunPassAsync();

        Assert.Equal(2, world.Calls.Count);
        Assert.Equal(HttpMethod.Delete, world.Calls[1].Method);
        Assert.Equal("/api/v1/eu/ocultas/go-dev", world.Calls[1].Path);
    }

    /// <summary>
    /// A 404 is a slug the provider does not know, which asking again cannot change. The decision
    /// stops being due and the row says why, which is what a screen shows.
    /// </summary>
    [Fact]
    public async Task A_JobTheProviderDoesNotKnow_IsNotRetriedForEver()
    {
        using var world = Build(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var user = await SeedUserAsync();

        await world.SeedCredentialAsync(user, MyToken);
        await HideAsync(user, "vanished");

        await world.RunPassAsync();

        var interest = await RowAsync(user);

        Assert.True(interest.DeliveryGaveUp);
        Assert.Equal(JobInterestDeliveryFailure.JobUnknown, interest.DeliveryFailure);
        Assert.False(await IsDueAsync(user));
    }

    /// <summary>
    /// A rejected token is not the decision's fault, so the decision survives it: nothing is
    /// counted against the row and it comes back round once the person has stored a new one.
    /// </summary>
    [Fact]
    public async Task A_RejectedToken_PutsTheDecisionOffRatherThanLosingIt()
    {
        using var world = Build(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var user = await SeedUserAsync();

        await world.SeedCredentialAsync(user, MyToken);
        await HideAsync(user, "waiting");

        await world.RunPassAsync();

        var interest = await RowAsync(user);

        Assert.Equal(0, interest.DeliveryAttempts);
        Assert.Equal(JobInterestDeliveryFailure.TokenRejected, interest.DeliveryFailure);
        Assert.True(interest.DeliveryPending);
        Assert.False(interest.DeliveryGaveUp);
        Assert.NotNull(interest.DeliveryDueAt);
    }

    /// <summary>
    /// An account with something to say and no token has to be told so on its own row, rather than
    /// skipped silently — otherwise a person who never stored one would see "oculta" on a screen
    /// for ever with nothing explaining it.
    /// </summary>
    [Fact]
    public async Task An_AccountWithNoCredential_IsRecordedAndNotCalled()
    {
        using var world = Build();
        var user = await SeedUserAsync();

        await HideAsync(user, "nowhere");

        await world.RunPassAsync();

        Assert.Empty(world.Calls);
        Assert.Equal(JobInterestDeliveryFailure.NoCredential, (await RowAsync(user)).DeliveryFailure);
    }

    /// <summary>
    /// Following reaches the provider now, at the stage the board put it in, and under this
    /// account's own credential.
    /// </summary>
    [Fact]
    public async Task Following_Reaches_TheProvider_AtTheStageItWasSavedAt()
    {
        using var world = Build();
        var user = await SeedUserAsync();

        await world.SeedCredentialAsync(user, MyToken);
        await ApplyAsync(user, "followed", JobInterestAction.Track, Now);

        await world.RunPassAsync();

        var call = Assert.Single(world.Calls);

        Assert.Equal(HttpMethod.Put, call.Method);
        Assert.Equal("/api/v1/eu/vagas/followed", call.Path);
        Assert.Equal($"Bearer {MyToken}", call.Authorization);
        Assert.Equal("""{"etapa":"guardada"}""", call.Body);

        var row = await RowAsync(user);

        Assert.Equal(PipelineStage.Saved, row.StageDelivered);
        Assert.False(row.DeliveryPending);
    }

    /// <summary>
    /// Leaving the board is a <c>DELETE</c> on the pipeline route, with no body. Which the
    /// provider documents as leaving the hiding alone — so this pass must not send a second call
    /// about something it was not asked to change.
    /// </summary>
    [Fact]
    public async Task Unfollowing_Reaches_TheProvider_AsARemoval()
    {
        using var world = Build();
        var user = await SeedUserAsync();

        await world.SeedCredentialAsync(user, MyToken);
        await ApplyAsync(user, "dropped", JobInterestAction.Track, Now);
        await world.RunPassAsync();
        await ApplyAsync(user, "dropped", JobInterestAction.Untrack, Now);

        await world.RunPassAsync();

        Assert.Equal(2, world.Calls.Count);

        var removal = world.Calls[1];

        Assert.Equal(HttpMethod.Delete, removal.Method);
        Assert.Equal("/api/v1/eu/vagas/dropped", removal.Path);
        Assert.Equal(string.Empty, removal.Body);

        var row = await RowAsync(user);

        Assert.Null(row.StageDelivered);
        Assert.False(row.DeliveryPending);
    }

    /// <summary>
    /// A closed process carries its ending, and the ending is sent even when there is none —
    /// <c>null</c> is how one is cleared at the provider.
    /// </summary>
    [Fact]
    public async Task Closing_Sends_TheOutcome_WithTheStage()
    {
        using var world = Build();
        var user = await SeedUserAsync();

        await world.SeedCredentialAsync(user, MyToken);
        await MoveAsync(user, "over", PipelineStage.Closed, PipelineOutcome.NotSelected, Now);

        await world.RunPassAsync();

        var call = world.Calls[0];

        Assert.Equal("/api/v1/eu/vagas/over", call.Path);
        Assert.Equal("""{"etapa":"encerrada","desfecho":"nao_passei"}""", call.Body);
    }

    /// <summary>
    /// The documented side effect, end to end. Closing a process hides the job at the provider,
    /// and nobody hid it here — so the same pass unhides it, in that order, and the row settles.
    /// </summary>
    [Fact]
    public async Task Closing_AJobNobodyHid_Unhides_ItAtTheProvider()
    {
        using var world = Build();
        var user = await SeedUserAsync();

        await world.SeedCredentialAsync(user, MyToken);
        await MoveAsync(user, "over", PipelineStage.Closed, PipelineOutcome.NoReply, Now);

        await world.RunPassAsync();

        Assert.Equal(2, world.Calls.Count);

        // The stage first. Unhiding before closing would re-hide the job and leave the pass
        // reporting success over a row it had just put back out of line.
        Assert.Equal("/api/v1/eu/vagas/over", world.Calls[0].Path);

        Assert.Equal(HttpMethod.Delete, world.Calls[1].Method);
        Assert.Equal("/api/v1/eu/ocultas/over", world.Calls[1].Path);

        var row = await RowAsync(user);

        Assert.False(row.DeliveryPending);
        Assert.False(row.HiddenDelivered);
    }

    /// <summary>
    /// The same close by somebody who also hid the job here. The side effect is then what they
    /// asked for, so the second call is not spent.
    /// </summary>
    [Fact]
    public async Task Closing_AJobAlreadyHidden_Sends_OneCall()
    {
        using var world = Build();
        var user = await SeedUserAsync();

        await world.SeedCredentialAsync(user, MyToken);
        await HideAsync(user, "over");
        await MoveAsync(user, "over", PipelineStage.Closed, null, Now);

        await world.RunPassAsync();

        var call = Assert.Single(world.Calls);

        Assert.Equal("/api/v1/eu/vagas/over", call.Path);
        Assert.True((await RowAsync(user)).HiddenDelivered);
    }

    /// <summary>
    /// 409 on the pipeline route is the account's list being full. About the account rather than
    /// the decision, so the stage waits with the reason on it instead of being thrown away: the
    /// person pruning their Rebase list is what fixes it.
    /// </summary>
    [Fact]
    public async Task A_FullListAtTheProvider_Defers_TheStage_WithoutGivingUp()
    {
        using var world = Build(_ => new HttpResponseMessage(HttpStatusCode.Conflict));
        var user = await SeedUserAsync();

        await world.SeedCredentialAsync(user, MyToken);
        await ApplyAsync(user, "crowded", JobInterestAction.Track, Now);

        await world.RunPassAsync();

        var row = await RowAsync(user);

        Assert.Equal(JobInterestDeliveryFailure.ListFull, row.DeliveryFailure);
        Assert.True(row.DeliveryPending);
        Assert.False(row.DeliveryGaveUp);

        // Uncounted, like every other account-wide reason: a full list says nothing about the
        // stage somebody chose, and burning its budget would discard a perfectly good decision.
        Assert.Equal(0, row.DeliveryAttempts);
    }

    /// <summary>
    /// The hosted service itself, started the way the host starts it.
    /// </summary>
    [Fact]
    public async Task Worker_Delivers_WithoutWaitingForASecondPoll()
    {
        using var world = Build();
        var user = await SeedUserAsync();

        await world.SeedCredentialAsync(user, MyToken);
        await HideAsync(user, "promptly");

        await world.StartWorkerAsync();

        try
        {
            Assert.True(
                await WaitUntilAsync(async () => !await IsDueAsync(user)),
                "The worker did not deliver the decision within the timeout.");
        }
        finally
        {
            await world.StopWorkerAsync();
        }

        Assert.Equal($"Bearer {MyToken}", Assert.Single(world.Calls).Authorization);
    }

    /// <summary>
    /// Off means off, and the host still comes up. Somebody working against a shared Rebase
    /// account needs hiding that does not reach it.
    /// </summary>
    /// <remarks>
    /// The assertion is that the service <em>finishes</em>, not merely that no call was made: a
    /// disabled worker that was ignored would be inside its first pass or asleep until the next
    /// poll, and a test that only looked at the calls would pass either way.
    /// </remarks>
    [Fact]
    public async Task Worker_Delivers_Nothing_WhenForwardingIsDisabled()
    {
        using var world = Build(overrides: new Dictionary<string, string?>
        {
            ["InterestDelivery:Enabled"] = "false",
        });

        var user = await SeedUserAsync();

        await world.SeedCredentialAsync(user, MyToken);
        await HideAsync(user, "stays-here");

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

        Assert.Empty(world.Calls);

        // Still recorded locally, and still waiting: turning the forwarding off must not throw the
        // decision away.
        Assert.True(await IsDueAsync(user));
    }

    /// <summary>
    /// Without an identity per scope, every pass would run with none and the owner filter would
    /// scope the outbox to nobody: a worker that polls for ever, finds nothing, and looks healthy.
    /// </summary>
    [Fact]
    public void Registration_Refuses_AHostWithNoIdentityToDeclare()
    {
        var services = new ServiceCollection();

        Assert.Throws<InvalidOperationException>(
            () => services.AddInterestDelivery(new ConfigurationBuilder().Build()));
    }

    /// <summary>
    /// A setting that cannot work has to stop the host rather than produce a policy that never
    /// retries or never gives up. In a host this throws at start-up; here it is provoked by
    /// reading the value, since there is no host to start.
    /// </summary>
    [Fact]
    public void Registration_Refuses_APolicyThatCannotWork()
    {
        using var world = Build(overrides: new Dictionary<string, string?>
        {
            ["InterestDelivery:MaxAttempts"] = "0",
        });

        Assert.Throws<OptionsValidationException>(
            () => world.Provider.GetRequiredService<IOptions<InterestDeliveryPolicy>>().Value);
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
        };

        foreach (var (key, value) in overrides ?? [])
        {
            settings[key] = value;
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();

        var handler = new RecordingHandler(
            respond ?? (_ => new HttpResponseMessage(HttpStatusCode.OK)));

        var services = new ServiceCollection();

        services.AddLogging();

        // Before AddInfrastructure, which registers the system clock with TryAdd.
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));

        services.AddInfrastructure(configuration);
        services.AddCatalogSync(configuration);
        services.AddInterestDelivery(configuration);

        // Calling AddHttpClient again with the same type arguments addresses the client already
        // registered, so the name never has to be guessed at as a string.
        services.AddHttpClient<IRebaseInterests, Infrastructure.Rebase.RebaseInterestClient>()
            .ConfigurePrimaryHttpMessageHandler(() => handler);

        return new World(services.BuildServiceProvider(), handler, _options);
    }

    private static async Task<bool> WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);

        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken);
        }

        return false;
    }

    private async Task<bool> IsDueAsync(Guid user)
    {
        using var context = Context(user);

        var due = await new InterestOutboxStore(context, new FakeTimeProvider(Now))
            .ListDueAsync(10, TestContext.Current.CancellationToken);

        return due.Count > 0;
    }

    private async Task<JobInterest> RowAsync(Guid user)
    {
        using var context = Context(user);

        return await context.JobInterests
            .AsNoTracking()
            .SingleAsync(TestContext.Current.CancellationToken);
    }

    private Task HideAsync(Guid user, string slug) =>
        ApplyAsync(user, slug, JobInterestAction.Hide, Now);

    private async Task ApplyAsync(
        Guid user,
        string slug,
        JobInterestAction action,
        DateTimeOffset at)
    {
        await SeedJobAsync(slug);

        using var context = Context(user);

        await new JobInterestStore(context, new FakeTimeProvider(at))
            .ApplyAsync(slug, action, TestContext.Current.CancellationToken);
    }

    /// <summary>Puts a job at a stage, through the store the API uses.</summary>
    private async Task MoveAsync(
        Guid user,
        string slug,
        PipelineStage? stage,
        PipelineOutcome? outcome,
        DateTimeOffset at)
    {
        await SeedJobAsync(slug);

        using var context = Context(user);

        await new JobInterestStore(context, new FakeTimeProvider(at)).MoveAsync(
            slug,
            new PipelineMove { Stage = stage, Outcome = outcome },
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// The shared job row, created once. Owned by nobody — the same slug is the same job for
    /// everybody — so it is seeded through a context with no current user.
    /// </summary>
    private async Task SeedJobAsync(string slug)
    {
        using var seed = Context(null);

        if (await seed.Jobs.AnyAsync(
            job => job.Slug == slug,
            TestContext.Current.CancellationToken))
        {
            return;
        }

        seed.Jobs.Add(Job.FromCatalog(new CatalogJob { Slug = slug, Title = $"Job {slug}" }, Now));

        await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private AppDbContext Context(Guid? currentUserId) =>
        new(_options, new TestCurrentUser { Id = currentUserId });

    private async Task<Guid> SeedUserAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = User.Register($"owner-{suffix}@example.com", $"gh-{suffix}", Now);

        using var context = Context(null);
        context.Users.Add(user);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return user.Id;
    }

    /// <summary>One call the provider was sent, reduced to what a test has an opinion about.</summary>
    /// <summary>
    /// One request as it went out. The body is kept because the pipeline route carries the stage
    /// in it, and a test that only saw the method and the path could not tell a job being saved
    /// from one being closed.
    /// </summary>
    private sealed record Call(
        HttpMethod Method,
        string Path,
        string? Authorization,
        string Body);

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

        public IReadOnlyList<Call> Calls => _handler.Calls;

        public Task<int> RunPassAsync() =>
            Provider.GetRequiredService<InterestDeliveryRunner>()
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
        /// application name folded into every purpose is part of what has to line up, and it is
        /// set by <see cref="DependencyInjection.AddInfrastructure"/>.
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
                Now);

            using var context = new AppDbContext(_options, new TestCurrentUser { Id = userId });
            context.ProviderCredentials.Add(credential);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        public void Dispose() => Provider.Dispose();

        private InterestDeliveryWorker Worker() =>
            Provider.GetServices<IHostedService>().OfType<InterestDeliveryWorker>().Single();
    }

    /// <summary>
    /// Stands in for the network and keeps what each request asked for, which is how a test can
    /// tell whose credential a decision went out under.
    /// </summary>
    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        private readonly List<Call> _calls = [];

        public RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
            _respond = respond;

        public IReadOnlyList<Call> Calls
        {
            get
            {
                lock (_calls)
                {
                    return [.. _calls];
                }
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);

            // Read before the response is built, because the client disposes the request as soon
            // as the call returns and the content goes with it.
            var body = request.Content is null
                ? string.Empty
                : await request.Content
                    .ReadAsStringAsync(cancellationToken)
                    .ConfigureAwait(false);

            lock (_calls)
            {
                _calls.Add(new Call(
                    request.Method,
                    request.RequestUri?.AbsolutePath ?? string.Empty,
                    request.Headers.Authorization?.ToString(),
                    body));
            }

            return _respond(request);
        }
    }
}
