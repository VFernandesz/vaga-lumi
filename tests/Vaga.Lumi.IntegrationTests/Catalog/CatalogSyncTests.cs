using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Vaga.Lumi.Application.Catalog;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Persistence;
using Vaga.Lumi.Infrastructure.Rebase;
using Vaga.Lumi.Infrastructure.Security;
using Vaga.Lumi.IntegrationTests.Persistence;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace Vaga.Lumi.IntegrationTests.Catalog;

/// <summary>
/// A whole sync round, end to end: a stub of the Rebase API, a real PostgreSQL, a real Data
/// Protection key ring, and the credential actually decrypted on the way out.
/// </summary>
/// <remarks>
/// The pieces are tested on their own elsewhere. What this class is for is the seams between them —
/// a job travelling from JSON through the mapper, the entity and the upsert into a column, and the
/// decision to close something travelling back the other way.
/// </remarks>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class CatalogSyncTests : IAsyncLifetime, IDisposable
{
    private const string JobsPath = "/api/v1/agent/jobs";

    // A run of one repeated character after the documented rbj_ prefix. A fixture with real
    // entropy is indistinguishable from a leak to the secret scanner guarding this public
    // repository, and it should not have to guess.
    private const string Token = "rbj_aaaaaaaaaaaaaaaa";

    private static readonly DateTimeOffset FirstRound =
        new(2026, 12, 7, 9, 15, 0, TimeSpan.Zero);

    private readonly DbContextOptions<AppDbContext> _options;
    private readonly DirectoryInfo _keys;
    private readonly ProviderCredentialProtector _protector;
    private readonly FakeTimeProvider _clock = new(FirstRound);

    private WireMockServer _server = null!;
    private Guid _user;

    public CatalogSyncTests(PostgresFixture postgres)
    {
        ArgumentNullException.ThrowIfNull(postgres);

        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(postgres.ConnectionString)
            .Options;

        _keys = Directory.CreateDirectory(Path.Join(
            Path.GetTempPath(),
            "vaga-lumi-tests",
            Guid.NewGuid().ToString("n")));

        _protector = new ProviderCredentialProtector(DataProtectionProvider.Create(_keys));
    }

    public async ValueTask InitializeAsync()
    {
        _server = WireMockServer.Start();

        using var context = CreateContext(null);

        await context.Database.MigrateAsync(TestContext.Current.CancellationToken);

        // The catalogue and the run log are shared, so they cannot be scoped by owner the way the
        // personal tables are. Emptying them is what lets the assertions below count rows.
        // A tailored resume holds its job by a restrictive key, so it goes first.
        await context.TailoredResumes
            .IgnoreQueryFilters()
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        await context.Jobs.ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        await context.SyncRuns.ExecuteDeleteAsync(TestContext.Current.CancellationToken);

        _user = await SeedUserAsync();
    }

    public ValueTask DisposeAsync()
    {
        _server.Stop();
        _server.Dispose();

        return ValueTask.CompletedTask;
    }

    public void Dispose() => _keys.Delete(recursive: true);

    [Fact]
    public async Task Sync_Loads_TheCatalogue_AndRecordsWhatItDid()
    {
        await SeedCredentialAsync();
        StubPage(1, pages: 2, Job("dotnet-dev"), Job("go-dev"));
        StubPage(2, pages: 2, Job("rust-dev"));

        var report = await SyncAsync();

        Assert.True(report.IsSuccess);
        Assert.Equal(3, report.Counts.Created);
        Assert.Equal(2, report.Counts.PagesRead);

        using var context = CreateContext(null);
        var slugs = await context.Jobs
            .OrderBy(job => job.Slug)
            .Select(job => job.Slug)
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["dotnet-dev", "go-dev", "rust-dev"], slugs);

        var run = await context.SyncRuns.SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SyncRunStatus.Succeeded, run.Status);
        Assert.Equal(3, run.Created);
        Assert.Null(run.Error);
        Assert.NotNull(run.FinishedAt);
    }

    /// <summary>
    /// The whole job, from the provider's JSON to the column: the Markdown advert, the tags, the
    /// translated Portuguese seniority, and the URLs that passed the scheme check.
    /// </summary>
    [Fact]
    public async Task Sync_Carries_AJobAllTheWayIntoTheColumn()
    {
        await SeedCredentialAsync();
        StubPage(1, pages: 1, Job("dotnet-dev"));

        await SyncAsync();

        using var context = CreateContext(null);
        var job = await context.Jobs.SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Dev", job.Title);
        Assert.Equal("Acme", job.CompanyName);
        Assert.Equal(JobSeniority.Mid, job.Seniority);
        Assert.Equal(JobWorkMode.Remote, job.WorkMode);
        Assert.Equal(JobHiringInBrazil.Yes, job.HiringInBrazil);
        Assert.Equal(["C#"], job.Skills);
        Assert.Equal([JobHiringModel.Pj], job.HiringModels);
        Assert.Equal("## Sobre", job.DescriptionMarkdown);
        Assert.Equal("https://rebasedev.com.br/jobs/dotnet-dev", job.SourceUrl);
        Assert.Equal(JobStatus.Open, job.Status);
    }

    /// <summary>
    /// "Running twice in a row changes nothing", which the plan asks for by name. It is what makes
    /// it safe to repeat a round that failed halfway.
    /// </summary>
    [Fact]
    public async Task Sync_Running_Twice_ChangesNothing()
    {
        await SeedCredentialAsync();
        StubPage(1, pages: 1, Job("dotnet-dev"), Job("go-dev"));

        await SyncAsync();

        _clock.Advance(TimeSpan.FromHours(12));

        var second = await SyncAsync();

        Assert.True(second.IsSuccess);
        Assert.Equal(0, second.Counts.Created);
        Assert.Equal(0, second.Counts.Updated);
        Assert.Equal(0, second.Counts.Closed);

        using var context = CreateContext(null);
        Assert.Equal(2, await context.Jobs.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Sync_Closes_AJobTheCatalogueStoppedListing()
    {
        await SeedCredentialAsync();
        StubPage(1, pages: 1, Job("stays"), Job("goes"));

        await SyncAsync();

        _server.Reset();
        _clock.Advance(TimeSpan.FromHours(12));
        StubPage(1, pages: 1, Job("stays"));

        var report = await SyncAsync();

        Assert.True(report.IsSuccess);
        Assert.Equal(1, report.Counts.Closed);

        using var context = CreateContext(null);
        var jobs = await context.Jobs
            .ToDictionaryAsync(job => job.Slug, TestContext.Current.CancellationToken);

        Assert.Equal(JobStatus.Closed, jobs["goes"].Status);
        Assert.Equal(JobStatus.Open, jobs["stays"].Status);
    }

    /// <summary>
    /// The case worth the most care. A round that broke in the middle keeps the jobs it did write —
    /// they were really seen — and closes nothing at all, because it has no idea what else was out
    /// there. Closing here would empty the catalogue over a single failed request.
    /// </summary>
    [Fact]
    public async Task Sync_Closes_Nothing_WhenAPageFailsMidSweep()
    {
        await SeedCredentialAsync();
        StubPage(1, pages: 1, Job("from-before"));
        await SyncAsync();

        _server.Reset();
        _clock.Advance(TimeSpan.FromHours(12));
        StubPage(1, pages: 3, Job("new-one"));
        StubStatus(2, 503);

        var report = await SyncAsync();

        Assert.False(report.IsSuccess);
        Assert.Equal("Unavailable", report.Error);
        Assert.Equal(0, report.Counts.Closed);

        using var context = CreateContext(null);
        var jobs = await context.Jobs
            .ToDictionaryAsync(job => job.Slug, TestContext.Current.CancellationToken);

        // The job from the earlier round was not seen this time and is still open, which is the
        // whole point: not seen is not the same as gone.
        Assert.Equal(JobStatus.Open, jobs["from-before"].Status);
        Assert.Equal(JobStatus.Open, jobs["new-one"].Status);
    }

    /// <summary>
    /// A 401 ends the round and is recorded as what it was. It does not touch the stored
    /// credential — marking it invalid is a separate change, with the screen that shows it.
    /// </summary>
    [Fact]
    public async Task Sync_Stops_AtARejectedToken_AndSaysSo()
    {
        await SeedCredentialAsync();
        StubStatus(1, 401);

        var report = await SyncAsync();

        Assert.False(report.IsSuccess);
        Assert.Equal("TokenInvalid", report.Error);

        using var context = CreateContext(null);
        var run = await context.SyncRuns.SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(SyncRunStatus.Failed, run.Status);
        Assert.Equal("TokenInvalid", run.Error);
        Assert.Equal(0, run.PagesRead);
    }

    /// <summary>
    /// A 403 is a working token on an account without catalogue access, and the provider documents
    /// that a new token does not fix it. It has to arrive as its own reason, or whoever reads the
    /// log will go and generate a token that was never the problem.
    /// </summary>
    [Fact]
    public async Task Sync_Separates_AnAccountWithoutAccess_FromARejectedToken()
    {
        await SeedCredentialAsync();
        StubStatus(1, 403);

        var report = await SyncAsync();

        Assert.Equal("AccountWithoutAccess", report.Error);
    }

    /// <summary>
    /// With nothing stored there is nothing to ask, so no call goes out: a round that ends here
    /// spends none of the account's sixty calls a minute and learns nothing about any token.
    /// </summary>
    [Fact]
    public async Task Sync_Reports_AMissingCredential_WithoutCallingTheProvider()
    {
        StubPage(1, pages: 1, Job("dotnet-dev"));

        var report = await SyncAsync();

        Assert.False(report.IsSuccess);
        Assert.Equal("NoCredential", report.Error);
        Assert.Empty(_server.LogEntries);
    }

    /// <summary>
    /// A credential whose key ring is gone can never be read again, so it is the same situation as
    /// having none — and must not be reported as the provider rejecting a token it never saw.
    /// </summary>
    [Fact]
    public async Task Sync_Reports_AnUndecryptableCredential_AsNoCredential()
    {
        await SeedCredentialAsync(encryptedWithAnotherKeyRing: true);
        StubPage(1, pages: 1, Job("dotnet-dev"));

        var report = await SyncAsync();

        Assert.Equal("NoCredential", report.Error);
        Assert.Empty(_server.LogEntries);
    }

    /// <summary>
    /// One unusable entry costs that entry and is counted, so the figure is there to be noticed —
    /// a non-zero count is the first sign the provider's contract changed.
    /// </summary>
    [Fact]
    public async Task Sync_Records_HowManyEntriesTheMapperRefused()
    {
        await SeedCredentialAsync();
        StubPage(1, pages: 1, Job("dotnet-dev"), """{"title":"No slug at all"}""");

        var report = await SyncAsync();

        Assert.True(report.IsSuccess);
        Assert.Equal(1, report.Counts.Created);
        Assert.Equal(1, report.Counts.Rejected);

        using var context = CreateContext(null);
        var run = await context.SyncRuns.SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, run.Rejected);
    }

    /// <summary>
    /// The token has to actually reach the provider, as a bearer token, after a round trip through
    /// the database and the key ring. Without this every test above would pass against a sync that
    /// sent no credential at all, because the stub does not check.
    /// </summary>
    [Fact]
    public async Task Sync_Sends_TheDecryptedToken_AsABearerHeader()
    {
        await SeedCredentialAsync();

        _server
            .Given(Request.Create()
                .WithPath(JobsPath)
                .UsingGet()
                .WithHeader("Authorization", $"Bearer {Token}"))
            .RespondWith(Response.Create().WithStatusCode(200).WithBody(Body(1, Job("dotnet-dev"))));

        var report = await SyncAsync();

        Assert.True(report.IsSuccess);
        Assert.Equal(1, report.Counts.Created);
    }

    private async Task<CatalogSyncReport> SyncAsync()
    {
        using var context = CreateContext(_user);

        var catalog = new RebaseCatalogClient(
            new HttpClient
            {
                // The trailing slash is what makes the client's relative path resolve under /api/v1.
                BaseAddress = new Uri($"{_server.Url}/api/v1/"),
                Timeout = TimeSpan.FromSeconds(30),
            },
            Options.Create(new RebaseOptions()),
            NullLogger<RebaseCatalogClient>.Instance);

        var source = new CurrentUserCatalogSource(
            new CurrentUserRebaseToken(
                context,
                _protector,
                NullLogger<CurrentUserRebaseToken>.Instance),
            catalog);

        return await new CatalogSynchronizer(
            source,
            new JobCatalogStore(context),
            new SyncRunStore(context),
            _clock)
            .RunAsync(TestContext.Current.CancellationToken);
    }

    private AppDbContext CreateContext(Guid? currentUserId) =>
        new(_options, new TestCurrentUser { Id = currentUserId });

    private async Task<Guid> SeedUserAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = User.Register($"owner-{suffix}@example.com", $"gh-{suffix}", FirstRound);

        using var context = CreateContext(null);
        context.Users.Add(user);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return user.Id;
    }

    private async Task SeedCredentialAsync(bool encryptedWithAnotherKeyRing = false)
    {
        var protector = encryptedWithAnotherKeyRing
            ? new ProviderCredentialProtector(DataProtectionProvider.Create(
                Directory.CreateDirectory(Path.Join(_keys.FullName, "other"))))
            : _protector;

        var credential = ProviderCredential.Issue(
            _user,
            CredentialProvider.Rebase,
            protector.Protect(CredentialProvider.Rebase, ProviderToken.Create(Token)),
            ProviderCredentialProtector.SchemeVersion,
            FirstRound);

        using var context = CreateContext(_user);
        context.ProviderCredentials.Add(credential);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private void StubPage(int page, int pages, params string[] jobs) =>
        _server
            .Given(Request.Create()
                .WithPath(JobsPath)
                .WithParam("pagina", page.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .UsingGet())
            .RespondWith(Response.Create()
                .WithStatusCode(200)
                .WithHeader("Content-Type", "application/json")
                .WithBody(Body(pages, jobs)));

    private void StubStatus(int page, int statusCode) =>
        _server
            .Given(Request.Create()
                .WithPath(JobsPath)
                .WithParam("pagina", page.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .UsingGet())
            .RespondWith(Response.Create()
                .WithStatusCode(statusCode)
                .WithBody("""{"error":{}}"""));

    // The space before the final brace is not decoration: two consecutive closing braces inside an
    // interpolated raw string literal would be read as an escape for one.
    private static string Body(int pages, params string[] jobs) =>
        $$"""
        {"data":[{{string.Join(",", jobs)}}],
         "meta":{"total":{{jobs.Length}},"pagina":1,"paginas":{{pages}},"por_pagina":50} }
        """;

    private static string Job(string slug) =>
        $$"""
        {"slug":"{{slug}}","title":"Dev","company":{"slug":"acme","name":"Acme"},
         "location":"Remoto","hires_in_brazil":"yes","remote":true,"work_mode":"remote",
         "remoto_comprovado":true,"seniority":"pleno","skills":["C#"],
         "skills_principais":["C#"],"skills_diferenciais":[],"hiring_models":["pj"],
         "published_at":"2026-12-01T09:00:00-03:00","first_seen_at":"2026-12-01T09:00:00-03:00",
         "closed_at":null,"apply_url":"https://acme.example/apply",
         "url":"https://rebasedev.com.br/jobs/{{slug}}","description":"Sobre",
         "description_md":"## Sobre","oculta":false}
        """;
}
