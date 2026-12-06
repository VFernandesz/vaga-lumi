using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.IntegrationTests.Persistence;

/// <summary>
/// Exercises server-side sessions against a real PostgreSQL and a real key ring.
/// </summary>
/// <remarks>
/// This table is the one personal table with no query filter, so the properties asserted here are
/// what replaces it: an unguessable key, expiry enforced on read, and a removal that really ends
/// the session.
/// </remarks>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class UserSessionStoreTests : IAsyncLifetime, IDisposable
{
    private static readonly byte[] Payload = Encoding.UTF8.GetBytes("a serialized ticket");

    private readonly DbContextOptions<AppDbContext> _options;
    private readonly DirectoryInfo _keys;
    private readonly IDataProtectionProvider _protection;
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(
        2026, 12, 6, 12, 0, 0, TimeSpan.Zero));

    public UserSessionStoreTests(PostgresFixture postgres)
    {
        ArgumentNullException.ThrowIfNull(postgres);

        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(postgres.ConnectionString)
            .Options;

        _keys = Directory.CreateDirectory(Path.Join(
            Path.GetTempPath(),
            "vaga-lumi-tests",
            Guid.NewGuid().ToString("n")));

        _protection = DataProtectionProvider.Create(_keys);
    }

    public async ValueTask InitializeAsync()
    {
        using var context = CreateContext();
        await context.Database.MigrateAsync(TestContext.Current.CancellationToken);

        // This is the one personal table with no query filter, so a test cannot scope a whole-table
        // assertion by simply having its own user: it sees every row every other test left behind.
        // Emptying it first is what lets the assertions below say "the table holds exactly this".
        // Safe because the tests sharing this container run one at a time, and no other class
        // touches UserSessions.
        await context.UserSessions.ExecuteDeleteAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public void Dispose() => _keys.Delete(recursive: true);

    [Fact]
    public async Task Create_ThenFind_ReturnsThePayload()
    {
        var user = await SeedUserAsync();
        var store = CreateStore();

        var key = await store.CreateAsync(user, Payload, Expiry(), Cancellation);

        Assert.Equal(Payload, await store.FindAsync(key, Cancellation));
    }

    /// <summary>
    /// The property that stands in for the missing query filter. A short or sequential key would
    /// make every session reachable by guessing, since there is nothing else restricting the lookup.
    /// </summary>
    [Fact]
    public async Task Create_Produces_AnUnguessableKey()
    {
        var user = await SeedUserAsync();
        var store = CreateStore();

        var keys = new List<string>();

        for (var i = 0; i < 20; i++)
        {
            keys.Add(await store.CreateAsync(user, Payload, Expiry(), Cancellation));
        }

        // 32 random bytes in base64url is 43 characters.
        Assert.All(keys, key => Assert.Equal(43, key.Length));

        // No repeats, and nothing that looks like a counter or the user's id.
        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.All(keys, key => Assert.DoesNotContain(
            user.ToString("n"),
            key,
            StringComparison.OrdinalIgnoreCase));

        // Base64url only, so it is safe in a cookie without escaping.
        Assert.All(keys, key => Assert.Matches("^[A-Za-z0-9_-]+$", key));
    }

    [Fact]
    public async Task Find_Returns_Null_ForAKeyThatWasNeverIssued()
    {
        await SeedUserAsync();

        Assert.Null(await CreateStore().FindAsync("a-key-nobody-issued", Cancellation));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Find_Returns_Null_ForAnEmptyKey(string key)
    {
        Assert.Null(await CreateStore().FindAsync(key, Cancellation));
    }

    /// <summary>
    /// The decision this table exists for. After signing out, a copy of the cookie is worthless
    /// because the ticket it points at is gone — which is not true of a stateless cookie.
    /// </summary>
    [Fact]
    public async Task Remove_Ends_TheSession()
    {
        var user = await SeedUserAsync();
        var store = CreateStore();
        var key = await store.CreateAsync(user, Payload, Expiry(), Cancellation);

        await store.RemoveAsync(key, Cancellation);

        Assert.Null(await store.FindAsync(key, Cancellation));
    }

    [Fact]
    public async Task Remove_Is_Idempotent()
    {
        var store = CreateStore();

        await store.RemoveAsync("never-issued", Cancellation);
        await store.RemoveAsync("never-issued", Cancellation);
    }

    /// <summary>
    /// Expiry is checked when the session is read, not only when the cleanup job runs. Otherwise a
    /// job that fails, or simply has not run yet, would leave expired sessions authenticating.
    /// </summary>
    [Fact]
    public async Task Find_Refuses_AnExpiredSession_EvenWhileTheRowIsStillThere()
    {
        var user = await SeedUserAsync();
        var store = CreateStore();
        var key = await store.CreateAsync(user, Payload, Expiry(TimeSpan.FromMinutes(30)), Cancellation);

        _clock.Advance(TimeSpan.FromMinutes(31));

        Assert.Null(await store.FindAsync(key, Cancellation));

        // The row has not been cleaned up: this is the read refusing, not the job.
        using var context = CreateContext();
        Assert.NotNull(await context.UserSessions.SingleOrDefaultAsync(
            session => session.Id == key,
            Cancellation));
    }

    [Fact]
    public async Task Renew_Replaces_ThePayloadAndExtendsTheExpiry()
    {
        var user = await SeedUserAsync();
        var store = CreateStore();
        var key = await store.CreateAsync(user, Payload, Expiry(TimeSpan.FromMinutes(30)), Cancellation);

        _clock.Advance(TimeSpan.FromMinutes(20));
        var renewed = Encoding.UTF8.GetBytes("a renewed ticket");
        await store.RenewAsync(key, renewed, Expiry(TimeSpan.FromMinutes(30)), Cancellation);

        // Past the original expiry, inside the renewed one.
        _clock.Advance(TimeSpan.FromMinutes(15));

        Assert.Equal(renewed, await store.FindAsync(key, Cancellation));
    }

    /// <summary>
    /// A renewal must not recreate a session that was signed out. The cookie middleware renews on
    /// its own schedule, so an upsert here would undo a logout whenever a copied cookie arrived
    /// just after it.
    /// </summary>
    [Fact]
    public async Task Renew_Does_Nothing_ForASessionThatWasSignedOut()
    {
        var user = await SeedUserAsync();
        var store = CreateStore();
        var key = await store.CreateAsync(user, Payload, Expiry(), Cancellation);

        await store.RemoveAsync(key, Cancellation);
        await store.RenewAsync(key, Payload, Expiry(), Cancellation);

        Assert.Null(await store.FindAsync(key, Cancellation));

        using var context = CreateContext();
        Assert.Empty(await context.UserSessions.ToListAsync(Cancellation));
    }

    [Fact]
    public async Task RemoveAllForUser_Ends_EveryDevice_AndLeavesOtherUsersAlone()
    {
        var alice = await SeedUserAsync();
        var bob = await SeedUserAsync();
        var store = CreateStore();

        var aliceKeys = new[]
        {
            await store.CreateAsync(alice, Payload, Expiry(), Cancellation),
            await store.CreateAsync(alice, Payload, Expiry(), Cancellation),
        };
        var bobKey = await store.CreateAsync(bob, Payload, Expiry(), Cancellation);

        await store.RemoveAllForUserAsync(alice, Cancellation);

        foreach (var key in aliceKeys)
        {
            Assert.Null(await store.FindAsync(key, Cancellation));
        }

        Assert.NotNull(await store.FindAsync(bobKey, Cancellation));
    }

    [Fact]
    public async Task RemoveExpired_Deletes_OnlyWhatHasExpired()
    {
        var user = await SeedUserAsync();
        var store = CreateStore();

        var shortLived = await store.CreateAsync(user, Payload, Expiry(TimeSpan.FromMinutes(10)), Cancellation);
        var longLived = await store.CreateAsync(user, Payload, Expiry(TimeSpan.FromHours(10)), Cancellation);

        _clock.Advance(TimeSpan.FromMinutes(11));

        Assert.Equal(1, await store.RemoveExpiredAsync(Cancellation));

        using var context = CreateContext();
        var remaining = await context.UserSessions.ToListAsync(Cancellation);

        Assert.Equal(longLived, Assert.Single(remaining).Id);
        Assert.Null(await store.FindAsync(shortLived, Cancellation));
    }

    /// <summary>
    /// The ticket holds the user's claims, the e-mail among them, so the column must not be readable
    /// from a database dump.
    /// </summary>
    [Fact]
    public async Task TheStoredTicket_IsEncrypted()
    {
        var user = await SeedUserAsync();
        var readable = Encoding.UTF8.GetBytes("person@example.com");
        var key = await CreateStore().CreateAsync(user, readable, Expiry(), Cancellation);

        using var context = CreateContext();
        var session = await context.UserSessions.SingleAsync(s => s.Id == key, Cancellation);

        Security.ProviderCredentialProtectorTests
            .AssertDoesNotRevealTheToken(session.ProtectedTicket, "person@example.com");
    }

    /// <summary>
    /// A row whose payload cannot be decrypted leaves the caller anonymous. Returning anything else
    /// — empty bytes, a partially read ticket — would be a way to be authenticated as nobody.
    /// </summary>
    [Fact]
    public async Task Find_Returns_Null_WhenThePayloadCannotBeDecrypted()
    {
        var user = await SeedUserAsync();
        var store = CreateStore();
        var key = await store.CreateAsync(user, Payload, Expiry(), Cancellation);

        using (var tamper = CreateContext())
        {
            var session = await tamper.UserSessions.SingleAsync(s => s.Id == key, Cancellation);
            session.Renew("not a payload at all", _clock.GetUtcNow(), Expiry());
            await tamper.SaveChangesAsync(Cancellation);
        }

        Assert.Null(await store.FindAsync(key, Cancellation));
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private DateTimeOffset Expiry(TimeSpan? lifetime = null) =>
        _clock.GetUtcNow().Add(lifetime ?? TimeSpan.FromHours(1));

    /// <summary>
    /// A context with no current user, which is the state the ticket store really runs in: it is
    /// asked who the caller is before anyone has been authenticated.
    /// </summary>
    private AppDbContext CreateContext() => new(_options, new TestCurrentUser());

    private UserSessionStore CreateStore() =>
        new UserSessionStore(CreateContext(), _protection, _clock);

    private async Task<Guid> SeedUserAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = User.Register($"owner-{suffix}@example.com", $"gh-{suffix}", _clock.GetUtcNow());

        using var context = CreateContext();
        context.Users.Add(user);
        await context.SaveChangesAsync(Cancellation);

        return user.Id;
    }
}
