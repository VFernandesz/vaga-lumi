using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Auditing;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.IntegrationTests.Credentials;

/// <summary>
/// The HTTP half of storing a Rebase token: what each answer from Rebase becomes on the wire, and
/// what never appears in a response.
/// </summary>
/// <remarks>
/// Against a real database, because the point of the write path is the row it leaves behind and the
/// audit entry beside it. The probe is stubbed: how it classifies a response is
/// <c>RebaseTokenProbeTests</c>' job.
/// </remarks>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class CredentialEndpointsTests : IAsyncLifetime
{
    private const string Token = "rbj_aaaaaaaaaaaaaaaa";

    private readonly string _connectionString;
    private readonly DbContextOptions<AppDbContext> _options;

    public CredentialEndpointsTests(PostgresFixture postgres)
    {
        ArgumentNullException.ThrowIfNull(postgres);

        _connectionString = postgres.ConnectionString;
        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(_connectionString)
            .Options;
    }

    public async ValueTask InitializeAsync()
    {
        using var context = new AppDbContext(_options, new TestCurrentUser());
        await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Saving_AValidToken_Stores_ItAndAnswersNoContent()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user, RebaseTokenStatus.Valid);
        using var client = await SignedInClientAsync(factory);

        using var response = await PutTokenAsync(client, Token);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        using var context = Context(user);
        var credential = await context.ProviderCredentials.SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CredentialProvider.Rebase, credential.Provider);
        Security.ProviderCredentialProtectorTests
            .AssertDoesNotRevealTheToken(credential.TokenCiphertext, Token);
    }

    /// <summary>
    /// The security note the plan attaches to these routes. A change of credential that leaves no
    /// trace is the one an intruder would most like to make.
    /// </summary>
    [Fact]
    public async Task Saving_AToken_Leaves_AnAuditEntry()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user, RebaseTokenStatus.Valid);
        using var client = await SignedInClientAsync(factory);

        using var response = await PutTokenAsync(client, Token);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        using var context = Context(user);
        var entry = await context.AuditLogs.SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal(AuditAction.RebaseTokenSaved, entry.Action);
        Assert.Equal(nameof(CredentialProvider.Rebase), entry.TargetId);
        Assert.Equal(user, entry.UserId);
    }

    [Fact]
    public async Task Removing_AToken_Leaves_AnAuditEntry_AndDeletesTheCredential()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user, RebaseTokenStatus.Valid);
        using var client = await SignedInClientAsync(factory);

        using var saved = await PutTokenAsync(client, Token);
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);

        using var removed = await DeleteTokenAsync(client);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);

        using var context = Context(user);

        Assert.Empty(await context.ProviderCredentials.ToListAsync(TestContext.Current.CancellationToken));

        var actions = await context.AuditLogs
            .OrderBy(entry => entry.At)
            .Select(entry => entry.Action)
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            [AuditAction.RebaseTokenSaved, AuditAction.RebaseTokenRemoved],
            actions);
    }

    /// <summary>
    /// Removing a token that was never there is not an error, and must not become one just because
    /// it would be easy to return 404. It also must not invent an audit entry for a removal that
    /// did not happen.
    /// </summary>
    [Fact]
    public async Task Removing_WhenNothingIsStored_Succeeds_AndRecordsNothing()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user, RebaseTokenStatus.Valid);
        using var client = await SignedInClientAsync(factory);

        using var response = await DeleteTokenAsync(client);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        using var context = Context(user);
        Assert.Empty(await context.AuditLogs.ToListAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// 401 from Rebase and 403 from Rebase are different problems with opposite remedies, so they
    /// must not arrive at the user as the same message. See adr/0006.
    /// </summary>
    [Theory]
    [InlineData(RebaseTokenStatus.Invalid, HttpStatusCode.BadRequest)]
    [InlineData(RebaseTokenStatus.AccountWithoutAccess, HttpStatusCode.UnprocessableEntity)]
    [InlineData(RebaseTokenStatus.RateLimited, HttpStatusCode.TooManyRequests)]
    [InlineData(RebaseTokenStatus.Unavailable, HttpStatusCode.ServiceUnavailable)]
    public async Task ARefusedToken_Maps_ToItsOwnStatus(
        RebaseTokenStatus status,
        HttpStatusCode expected)
    {
        var user = await SeedUserAsync();
        using var factory = Host(user, status);
        using var client = await SignedInClientAsync(factory);

        using var response = await PutTokenAsync(client, Token);

        Assert.Equal(expected, response.StatusCode);

        using var context = Context(user);
        Assert.Empty(await context.ProviderCredentials.ToListAsync(TestContext.Current.CancellationToken));
        Assert.Empty(await context.AuditLogs.ToListAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// The one that is easy to get wrong: a token the account cannot use is not a token to replace.
    /// If the two refusals read alike, the user regenerates tokens forever.
    /// </summary>
    [Fact]
    public async Task TheTwoRefusals_Do_NotReadAlike()
    {
        var user = await SeedUserAsync();

        using var invalidHost = Host(user, RebaseTokenStatus.Invalid);
        using var invalidClient = await SignedInClientAsync(invalidHost);
        using var invalid = await PutTokenAsync(invalidClient, Token);
        var invalidBody = await invalid.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        using var deniedHost = Host(user, RebaseTokenStatus.AccountWithoutAccess);
        using var deniedClient = await SignedInClientAsync(deniedHost);
        using var denied = await PutTokenAsync(deniedClient, Token);
        var deniedBody = await denied.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.NotEqual(invalidBody, deniedBody);

        // The one that cannot be fixed by a new token says so.
        Assert.Contains("will not help", deniedBody, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("generate a new one", invalidBody, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Security rule 2 in the place it is most likely to be broken: an error path. A token that is
    /// echoed back in a validation message or a problem detail has left the system.
    /// </summary>
    [Theory]
    [InlineData(RebaseTokenStatus.Valid)]
    [InlineData(RebaseTokenStatus.Invalid)]
    [InlineData(RebaseTokenStatus.AccountWithoutAccess)]
    [InlineData(RebaseTokenStatus.Unavailable)]
    public async Task NoResponse_Ever_RepeatsTheToken(RebaseTokenStatus status)
    {
        var user = await SeedUserAsync();
        using var factory = Host(user, status);
        using var client = await SignedInClientAsync(factory);

        using var save = await PutTokenAsync(client, Token);
        var saveBody = await save.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        using var read = await client.GetAsync(
            new Uri("/me/credentials/rebase", UriKind.Relative),
            TestContext.Current.CancellationToken);
        var readBody = await read.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        foreach (var body in new[] { saveBody, readBody })
        {
            Assert.DoesNotContain(Token, body, StringComparison.Ordinal);
            Assert.DoesNotContain("rbj_", body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task TheStatus_Reports_WhetherATokenIsStored()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user, RebaseTokenStatus.Valid);
        using var client = await SignedInClientAsync(factory);

        var before = await ReadStatusAsync(client);
        Assert.False(before.GetProperty("configured").GetBoolean());
        Assert.Equal(JsonValueKind.Null, before.GetProperty("lastValidatedAt").ValueKind);

        using var saved = await PutTokenAsync(client, Token);
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);

        var after = await ReadStatusAsync(client);
        Assert.True(after.GetProperty("configured").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, after.GetProperty("lastValidatedAt").ValueKind);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task AnEmptyToken_Is_Refused_WithoutAskingRebase(string? token)
    {
        var user = await SeedUserAsync();
        using var factory = Host(user, RebaseTokenStatus.Valid);
        using var client = await SignedInClientAsync(factory);

        using var response = await PutTokenAsync(client, token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        using var context = Context(user);
        Assert.Empty(await context.ProviderCredentials.ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AnOversizedToken_Is_Refused()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user, RebaseTokenStatus.Valid);
        using var client = await SignedInClientAsync(factory);

        using var response = await PutTokenAsync(client, new string('a', ProviderToken.MaxLength + 1));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    /// The refusal names the field, never the value. A validation message that quotes the input
    /// puts the token into whatever logs or error reports the caller keeps.
    /// </summary>
    [Fact]
    public async Task TheValidationMessage_Does_NotQuoteTheValue()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user, RebaseTokenStatus.Valid);
        using var client = await SignedInClientAsync(factory);

        var oversized = new string('a', ProviderToken.MaxLength + 1);

        using var response = await PutTokenAsync(client, oversized);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.DoesNotContain(oversized, body, StringComparison.Ordinal);
        Assert.Contains("Token", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EveryRoute_Refuses_AnAnonymousCaller()
    {
        using var factory = new VagaLumiApiFactory(VagaLumiApiFactory.UnreachableDatabase);
        using var client = Client(factory);

        using var read = await client.GetAsync(
            new Uri("/me/credentials/rebase", UriKind.Relative),
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, read.StatusCode);

        using var write = await client.PutAsJsonAsync(
            new Uri("/me/credentials/rebase", UriKind.Relative),
            new { token = Token },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, write.StatusCode);

        using var remove = await client.DeleteAsync(
            new Uri("/me/credentials/rebase", UriKind.Relative),
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, remove.StatusCode);
    }

    /// <summary>
    /// Both state-changing routes carry the antiforgery filter. Without it they are reachable from
    /// another origin with the session cookie the browser attaches on its own — which for these two
    /// means replacing or deleting somebody's stored credential.
    /// </summary>
    [Fact]
    public async Task TheWritingRoutes_Refuse_ACallerWithNoAntiforgeryToken()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user, RebaseTokenStatus.Valid);
        using var client = Client(factory);

        using var write = await client.PutAsJsonAsync(
            new Uri("/me/credentials/rebase", UriKind.Relative),
            new { token = Token },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, write.StatusCode);

        using var remove = await client.DeleteAsync(
            new Uri("/me/credentials/rebase", UriKind.Relative),
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, remove.StatusCode);

        // Nothing was written by either.
        using var context = Context(user);
        Assert.Empty(await context.ProviderCredentials.ToListAsync(TestContext.Current.CancellationToken));
        Assert.Empty(await context.AuditLogs.ToListAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Reading the status needs no antiforgery token: the page fetches it before it has one, and
    /// requiring one would be a chicken and egg.
    /// </summary>
    [Fact]
    public async Task TheStatusRoute_Needs_NoAntiforgeryToken()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user, RebaseTokenStatus.Valid);
        using var client = Client(factory);

        using var response = await client.GetAsync(
            new Uri("/me/credentials/rebase", UriKind.Relative),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>
    /// Saving twice replaces rather than accumulates, and the trail keeps both events: the unique
    /// index says there is one credential, the audit log says it changed twice.
    /// </summary>
    [Fact]
    public async Task SavingTwice_Replaces_TheCredential_AndRecordsBoth()
    {
        var user = await SeedUserAsync();
        using var factory = Host(user, RebaseTokenStatus.Valid);
        using var client = await SignedInClientAsync(factory);

        using var first = await PutTokenAsync(client, Token);
        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);

        using var second = await PutTokenAsync(client, "rbj_bbbbbbbbbbbbbbbb");
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);

        using var context = Context(user);

        Assert.Single(await context.ProviderCredentials.ToListAsync(TestContext.Current.CancellationToken));
        Assert.Equal(
            2,
            await context.AuditLogs.CountAsync(
                entry => entry.Action == AuditAction.RebaseTokenSaved,
                TestContext.Current.CancellationToken));
    }

    private VagaLumiApiFactory Host(Guid user, RebaseTokenStatus status) =>
        new(_connectionString, signedInAs: user, probeStatus: status);

    private AppDbContext Context(Guid user) =>
        new(_options, new TestCurrentUser { Id = user });

    private static HttpClient Client(VagaLumiApiFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    /// <summary>
    /// A client that already holds a matching antiforgery pair, which is what a real page has by
    /// the time it posts. The cookie rides along on the handler; the request token goes in the
    /// header the filter reads.
    /// </summary>
    private static async Task<HttpClient> SignedInClientAsync(VagaLumiApiFactory factory)
    {
        var client = Client(factory);

        using var issued = await client.GetAsync(
            new Uri("/auth/antiforgery", UriKind.Relative),
            TestContext.Current.CancellationToken);

        issued.EnsureSuccessStatusCode();

        var body = await issued.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var token = JsonDocument.Parse(body).RootElement.GetProperty("token").GetString();

        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", token);

        return client;
    }

    private static Task<HttpResponseMessage> PutTokenAsync(HttpClient client, string? token) =>
        client.PutAsJsonAsync(
            new Uri("/me/credentials/rebase", UriKind.Relative),
            new { token },
            TestContext.Current.CancellationToken);

    private static Task<HttpResponseMessage> DeleteTokenAsync(HttpClient client) =>
        client.DeleteAsync(
            new Uri("/me/credentials/rebase", UriKind.Relative),
            TestContext.Current.CancellationToken);

    private static async Task<JsonElement> ReadStatusAsync(HttpClient client)
    {
        using var response = await client.GetAsync(
            new Uri("/me/credentials/rebase", UriKind.Relative),
            TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private async Task<Guid> SeedUserAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = User.Register($"owner-{suffix}@example.com", $"gh-{suffix}", DateTimeOffset.UtcNow);

        using var context = new AppDbContext(_options, new TestCurrentUser());
        context.Users.Add(user);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return user.Id;
    }
}
