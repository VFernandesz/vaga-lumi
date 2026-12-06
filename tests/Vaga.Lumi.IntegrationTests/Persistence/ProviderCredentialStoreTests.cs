using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Persistence;
using Vaga.Lumi.Infrastructure.Security;

namespace Vaga.Lumi.IntegrationTests.Persistence;

/// <summary>
/// Exercises the whole path a saved token takes: probe, encrypt, store — against a real PostgreSQL
/// and a real Data Protection key ring.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ProviderCredentialStoreTests : IAsyncLifetime, IDisposable
{
    // Deliberately a run of one repeated character after the documented rbj_ prefix. A realistic
    // looking token here has real entropy, and the secret scanner that guards this public
    // repository cannot tell a convincing fixture from a leak — nor should it have to guess. This
    // shape keeps the scanner strict instead of teaching it to ignore a pattern.
    private const string Token = "rbj_aaaaaaaaaaaaaaaa";

    private readonly DbContextOptions<AppDbContext> _options;
    private readonly DirectoryInfo _keys;
    private readonly ProviderCredentialProtector _protector;
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(
        2026, 12, 5, 12, 0, 0, TimeSpan.Zero));

    public ProviderCredentialStoreTests(PostgresFixture postgres)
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
        using var context = CreateContext(null);
        await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public void Dispose() => _keys.Delete(recursive: true);

    [Fact]
    public async Task Save_Stores_AValidToken()
    {
        var user = await SeedUserAsync();
        using var context = CreateContext(user);
        var store = CreateStore(context, RebaseTokenStatus.Valid);

        var result = await store.SaveRebaseTokenAsync(
            ProviderToken.Create(Token),
            TestContext.Current.CancellationToken);

        Assert.Equal(RebaseTokenStatus.Valid, result.Status);
        Assert.True(result.Stored);
    }

    /// <summary>
    /// What actually landed in the column. A store that "worked" while writing the token in clear
    /// text would pass every other test in this class.
    /// </summary>
    [Fact]
    public async Task Save_Writes_TheTokenEncrypted()
    {
        var user = await SeedUserAsync();
        await SaveAsync(user, RebaseTokenStatus.Valid);

        using var context = CreateContext(user);
        var stored = await LoadAsync(context);

        Security.ProviderCredentialProtectorTests
            .AssertDoesNotRevealTheToken(stored.TokenCiphertext, Token);
        Assert.Equal(Token, _protector.Unprotect(CredentialProvider.Rebase, stored.TokenCiphertext));
    }

    [Fact]
    public async Task Save_Records_TheSchemeAndTheMomentItWasValidated()
    {
        var user = await SeedUserAsync();
        await SaveAsync(user, RebaseTokenStatus.Valid);

        using var context = CreateContext(user);
        var stored = await LoadAsync(context);

        Assert.Equal(ProviderCredentialProtector.SchemeVersion, stored.KeyVersion);
        Assert.Equal(_clock.GetUtcNow(), stored.LastValidatedAt);
    }

    /// <summary>
    /// The rule the whole class exists for: a token that the provider rejects must not reach the
    /// database. Checked for every failing verdict, because each one is a different code path's
    /// chance to fall through to the write.
    /// </summary>
    [Theory]
    [InlineData(RebaseTokenStatus.Invalid)]
    [InlineData(RebaseTokenStatus.AccountWithoutAccess)]
    [InlineData(RebaseTokenStatus.RateLimited)]
    [InlineData(RebaseTokenStatus.Unavailable)]
    public async Task Save_Stores_Nothing_WhenTheProbeDoesNotSucceed(RebaseTokenStatus status)
    {
        var user = await SeedUserAsync();

        var result = await SaveAsync(user, status);

        Assert.Equal(status, result.Status);
        Assert.False(result.Stored);

        using var context = CreateContext(user);
        Assert.Empty(await context.ProviderCredentials.ToListAsync(
            TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// A failed probe must not destroy the credential that was already there. The user typed a bad
    /// token into a form; that is no reason to log them out of a working integration — and for
    /// <see cref="RebaseTokenStatus.Unavailable"/> it would mean an outage at Rebase wiping local
    /// state.
    /// </summary>
    [Theory]
    [InlineData(RebaseTokenStatus.Invalid)]
    [InlineData(RebaseTokenStatus.AccountWithoutAccess)]
    [InlineData(RebaseTokenStatus.RateLimited)]
    [InlineData(RebaseTokenStatus.Unavailable)]
    public async Task Save_Keeps_TheExistingCredential_WhenTheProbeFails(RebaseTokenStatus status)
    {
        var user = await SeedUserAsync();
        await SaveAsync(user, RebaseTokenStatus.Valid);

        await SaveAsync(user, status, token: "rbj_dddddddddddddddd");

        using var context = CreateContext(user);
        var stored = await LoadAsync(context);

        Assert.Equal(Token, _protector.Unprotect(CredentialProvider.Rebase, stored.TokenCiphertext));
    }

    /// <summary>
    /// Saving again rotates the one row rather than adding a second. The unique index on
    /// (UserId, Provider) would refuse the insert, so getting this wrong surfaces as a database
    /// error rather than as duplicate rows — but surfacing it to the user as a 500 is still wrong.
    /// </summary>
    [Fact]
    public async Task Save_Rotates_AnExistingCredential()
    {
        var user = await SeedUserAsync();
        await SaveAsync(user, RebaseTokenStatus.Valid);

        _clock.Advance(TimeSpan.FromDays(1));
        const string Rotated = "rbj_bbbbbbbbbbbbbbbb";
        await SaveAsync(user, RebaseTokenStatus.Valid, token: Rotated);

        using var context = CreateContext(user);
        var credentials = await context.ProviderCredentials.ToListAsync(
            TestContext.Current.CancellationToken);

        var stored = Assert.Single(credentials);
        Assert.Equal(Rotated, _protector.Unprotect(CredentialProvider.Rebase, stored.TokenCiphertext));
        Assert.Equal(_clock.GetUtcNow(), stored.LastValidatedAt);
    }

    /// <summary>
    /// One probe per save. The account gets 60 calls a minute and the user is waiting on a form.
    /// </summary>
    [Fact]
    public async Task Save_Probes_Once()
    {
        var user = await SeedUserAsync();
        using var context = CreateContext(user);
        var probe = new StubRebaseTokenProbe(RebaseTokenStatus.Valid);

        await CreateStore(context, probe).SaveRebaseTokenAsync(
            ProviderToken.Create(Token),
            TestContext.Current.CancellationToken);

        Assert.Equal(1, probe.Calls);
        Assert.Equal(ProviderToken.Create(Token), probe.LastToken);
    }

    /// <summary>
    /// Nothing is probed when there is nobody to store it for: refusing after the call would spend
    /// the account's budget to reach the same conclusion.
    /// </summary>
    [Fact]
    public async Task Save_Refuses_WithNoAuthenticatedUser_WithoutProbing()
    {
        using var context = CreateContext(null);
        var probe = new StubRebaseTokenProbe(RebaseTokenStatus.Valid);
        var store = CreateStore(context, probe);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.SaveRebaseTokenAsync(
                ProviderToken.Create(Token),
                TestContext.Current.CancellationToken));

        Assert.Equal(0, probe.Calls);
    }

    /// <summary>
    /// Security rule 3, through the store rather than through the context: the credential one user
    /// saves is invisible to another, and a second user saving a token leaves the first one's row
    /// alone instead of overwriting it.
    /// </summary>
    [Fact]
    public async Task OneUsersSave_DoesNotTouch_AnothersCredential()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();

        await SaveAsync(alice, RebaseTokenStatus.Valid);
        await SaveAsync(bob, RebaseTokenStatus.Valid, token: "rbj_cccccccccccccccc");

        using var asAlice = CreateContext(alice);
        var aliceCredential = await LoadAsync(asAlice);

        Assert.Equal(
            Token,
            _protector.Unprotect(CredentialProvider.Rebase, aliceCredential.TokenCiphertext));
        Assert.Equal(alice, aliceCredential.UserId);
    }

    [Fact]
    public async Task GetValidatedAt_Returns_Null_WhenThereIsNoCredential()
    {
        var user = await SeedUserAsync();
        using var context = CreateContext(user);

        Assert.Null(await CreateStore(context, RebaseTokenStatus.Valid)
            .GetRebaseTokenValidatedAtAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task GetValidatedAt_Returns_TheMomentTheTokenWasProven()
    {
        var user = await SeedUserAsync();
        await SaveAsync(user, RebaseTokenStatus.Valid);

        using var context = CreateContext(user);

        Assert.Equal(
            _clock.GetUtcNow(),
            await CreateStore(context, RebaseTokenStatus.Valid)
                .GetRebaseTokenValidatedAtAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// One user's credential must not show up as another's, even though both exist.
    /// </summary>
    [Fact]
    public async Task GetValidatedAt_Returns_Null_ForAUserWhoseCredentialBelongsToSomeoneElse()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        await SaveAsync(alice, RebaseTokenStatus.Valid);

        using var asBob = CreateContext(bob);

        Assert.Null(await CreateStore(asBob, RebaseTokenStatus.Valid)
            .GetRebaseTokenValidatedAtAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Remove_Deletes_TheCredential()
    {
        var user = await SeedUserAsync();
        await SaveAsync(user, RebaseTokenStatus.Valid);

        using var context = CreateContext(user);
        var removed = await CreateStore(context, RebaseTokenStatus.Valid)
            .RemoveRebaseTokenAsync(TestContext.Current.CancellationToken);

        Assert.True(removed);
        Assert.Empty(await context.ProviderCredentials.ToListAsync(
            TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Remove_Reports_NothingRemoved_WhenThereIsNoCredential()
    {
        var user = await SeedUserAsync();
        using var context = CreateContext(user);

        Assert.False(await CreateStore(context, RebaseTokenStatus.Valid)
            .RemoveRebaseTokenAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// The other half of rule 3 for deletes: one user cannot remove another's credential, and the
    /// attempt reports "nothing here" rather than a refusal, so the call cannot be used to find out
    /// whether somebody else has a token.
    /// </summary>
    [Fact]
    public async Task Remove_LeavesAlone_AnotherUsersCredential()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        await SaveAsync(alice, RebaseTokenStatus.Valid);

        using (var asBob = CreateContext(bob))
        {
            Assert.False(await CreateStore(asBob, RebaseTokenStatus.Valid)
                .RemoveRebaseTokenAsync(TestContext.Current.CancellationToken));
        }

        using var asAlice = CreateContext(alice);
        Assert.NotNull(await LoadAsync(asAlice));
    }

    private AppDbContext CreateContext(Guid? currentUserId) =>
        new(_options, new TestCurrentUser { Id = currentUserId });

    private ProviderCredentialStore CreateStore(AppDbContext context, RebaseTokenStatus status) =>
        CreateStore(context, new StubRebaseTokenProbe(status));

    /// <summary>
    /// Built with the real audit trail rather than a stub, so every save and removal here also
    /// exercises the audit write — including the ownership guard, which treats an audit row like
    /// any other personal row.
    /// </summary>
    private ProviderCredentialStore CreateStore(AppDbContext context, StubRebaseTokenProbe probe) =>
        new(context, probe, _protector, new AuditTrail(context, new TestRequestOrigin(), _clock), _clock);

    private async Task<SaveCredentialResult> SaveAsync(
        Guid user,
        RebaseTokenStatus status,
        string token = Token)
    {
        using var context = CreateContext(user);

        return await CreateStore(context, status).SaveRebaseTokenAsync(
            ProviderToken.Create(token),
            TestContext.Current.CancellationToken);
    }

    private static async Task<ProviderCredential> LoadAsync(AppDbContext context)
    {
        var credentials = await context.ProviderCredentials.ToListAsync(
            TestContext.Current.CancellationToken);

        return Assert.Single(credentials);
    }

    /// <summary>
    /// A fresh user per test, so the tests can share one database without sharing rows.
    /// </summary>
    private async Task<Guid> SeedUserAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = User.Register($"owner-{suffix}@example.com", $"gh-{suffix}", _clock.GetUtcNow());

        using var context = CreateContext(null);
        context.Users.Add(user);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return user.Id;
    }
}
