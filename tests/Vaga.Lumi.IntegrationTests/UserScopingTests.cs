using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Domain.Auditing;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.IntegrationTests;

/// <summary>
/// Proves user isolation against a real PostgreSQL: the BOLA tests security rule 3 asks for.
/// </summary>
/// <remarks>
/// Every context here is built from one shared <see cref="DbContextOptions"/> instance. That is not
/// incidental — it means all of them share EF Core's model cache, which is the condition under which
/// a filter that captured a value instead of reading it per query would leak. A fresh options
/// instance per context would hide that bug.
/// </remarks>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class UserScopingTests : IAsyncLifetime
{
    private readonly DbContextOptions<AppDbContext> _options;

    public UserScopingTests(PostgresFixture postgres)
    {
        ArgumentNullException.ThrowIfNull(postgres);

        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(postgres.ConnectionString)
            .Options;
    }

    public async ValueTask InitializeAsync()
    {
        using var context = CreateContext(null);
        await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private AppDbContext CreateContext(Guid? currentUserId) =>
        new(_options, new TestCurrentUser { Id = currentUserId });

    /// <summary>
    /// The audit trail is a personal entity like any other, so security rule 3 applies to it too:
    /// one user's record of what happened to their account must be unreachable from another's
    /// session. It is worth its own test rather than trusting the shared filter, because this is
    /// the table that would be consulted after a suspected compromise.
    /// </summary>
    [Fact]
    public async Task AUser_CannotReadAnotherUsersAuditTrail()
    {
        var (alice, bob) = await SeedAsync();

        using (var asAlice = CreateContext(alice))
        {
            asAlice.AuditLogs.Add(AuditLog.Record(
                alice,
                AuditAction.RebaseTokenSaved,
                nameof(CredentialProvider.Rebase),
                "203.0.113.7",
                DateTimeOffset.UtcNow));

            await asAlice.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        using var asBob = CreateContext(bob);

        Assert.Empty(await asBob.AuditLogs.ToListAsync(TestContext.Current.CancellationToken));

        // And the row is really there, so the assertion above is the filter and not an empty table.
        using var asAliceAgain = CreateContext(alice);
        Assert.NotEmpty(await asAliceAgain.AuditLogs.ToListAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// The write side of the same rule. An audit entry stamped with somebody else's id would put
    /// one user's actions into another's trail, which is worse than hiding them: it is a false
    /// record rather than a missing one.
    /// </summary>
    [Fact]
    public async Task AUser_CannotWriteAnAuditEntryForAnotherUser()
    {
        var (alice, bob) = await SeedAsync();

        using var asBob = CreateContext(bob);

        asBob.AuditLogs.Add(AuditLog.Record(
            alice,
            AuditAction.RebaseTokenRemoved,
            nameof(CredentialProvider.Rebase),
            null,
            DateTimeOffset.UtcNow));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => asBob.SaveChangesAsync(TestContext.Current.CancellationToken));

        Assert.Contains("belongs to another user", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Seeds two users and gives the first one a credential. Users are not
    /// <see cref="Vaga.Lumi.Domain.IUserOwned"/>, so they can be written by a context with no
    /// current user; the credential cannot, which is the write guard doing its job.
    /// </summary>
    private async Task<(Guid Alice, Guid Bob)> SeedAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");

        var alice = User.Register($"alice-{suffix}@example.com", $"gh-alice-{suffix}", DateTimeOffset.UtcNow);
        var bob = User.Register($"bob-{suffix}@example.com", $"gh-bob-{suffix}", DateTimeOffset.UtcNow);

        using (var seed = CreateContext(null))
        {
            seed.Users.AddRange(alice, bob);
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        using (var asAlice = CreateContext(alice.Id))
        {
            asAlice.ProviderCredentials.Add(ProviderCredential.Issue(
                alice.Id,
                CredentialProvider.Rebase,
                "ciphertext-for-alice",
                "Vaga.Lumi.ProviderCredential.Rebase.v1",
                DateTimeOffset.UtcNow));

            await asAlice.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        return (alice.Id, bob.Id);
    }

    [Fact]
    public async Task AUser_ReadsTheirOwnCredential()
    {
        var (alice, _) = await SeedAsync();

        using var asAlice = CreateContext(alice);
        var credentials = await asAlice.ProviderCredentials
            .ToListAsync(TestContext.Current.CancellationToken);

        var credential = Assert.Single(credentials);
        Assert.Equal(alice, credential.UserId);
    }

    /// <summary>
    /// The BOLA case. Bob is authenticated and allowed to use the instance; the row simply is not
    /// his. The filter makes it absent rather than forbidden, which is why the API can answer 404
    /// without turning the id into an oracle.
    /// </summary>
    [Fact]
    public async Task AUser_CannotSeeAnotherUsersCredential()
    {
        var (_, bob) = await SeedAsync();

        using var asBob = CreateContext(bob);
        var credentials = await asBob.ProviderCredentials
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Empty(credentials);
    }

    /// <summary>
    /// Fetching by primary key is the shape an attacker actually uses: the id is known, taken from
    /// a URL. The filter has to apply here too, not only to list queries.
    /// </summary>
    [Fact]
    public async Task AUser_CannotFetchAnotherUsersCredential_ByItsId()
    {
        var (alice, bob) = await SeedAsync();

        Guid credentialId;
        using (var asAlice = CreateContext(alice))
        {
            credentialId = (await asAlice.ProviderCredentials
                .SingleAsync(TestContext.Current.CancellationToken)).Id;
        }

        using var asBob = CreateContext(bob);
        var stolen = await asBob.ProviderCredentials
            .FirstOrDefaultAsync(c => c.Id == credentialId, TestContext.Current.CancellationToken);

        Assert.Null(stolen);
    }

    /// <summary>
    /// The regression test for the bug this whole design is shaped around. EF Core caches the model
    /// once per context type, so a filter that captured the first user's id would serve it to
    /// everyone afterwards. Alice queries first and therefore builds the model; Bob queries second
    /// through the same cache and must still see nothing.
    /// </summary>
    [Fact]
    public async Task TheFilter_RereadsTheCurrentUser_PerQuery()
    {
        var (alice, bob) = await SeedAsync();

        int aliceCount;
        using (var asAlice = CreateContext(alice))
        {
            aliceCount = await asAlice.ProviderCredentials
                .CountAsync(TestContext.Current.CancellationToken);
        }

        int bobCount;
        using (var asBob = CreateContext(bob))
        {
            bobCount = await asBob.ProviderCredentials
                .CountAsync(TestContext.Current.CancellationToken);
        }

        // And back to Alice, so a filter stuck on Bob would fail too.
        int aliceAgain;
        using (var asAlice = CreateContext(alice))
        {
            aliceAgain = await asAlice.ProviderCredentials
                .CountAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(1, aliceCount);
        Assert.Equal(0, bobCount);
        Assert.Equal(1, aliceAgain);
    }

    /// <summary>
    /// With no authenticated user the filter compares against null and matches nothing. Failing
    /// closed matters more here than anywhere: this is the state every request is in before login.
    /// </summary>
    [Fact]
    public async Task AContextWithNoUser_ReadsNoPersonalData()
    {
        await SeedAsync();

        using var anonymous = CreateContext(null);
        var credentials = await anonymous.ProviderCredentials
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Empty(credentials);
    }

    [Fact]
    public async Task Writing_AnotherUsersCredential_IsRefused()
    {
        var (alice, bob) = await SeedAsync();

        using var asBob = CreateContext(bob);
        asBob.ProviderCredentials.Add(ProviderCredential.Issue(
            alice,
            CredentialProvider.Rebase,
            "ciphertext-planted-by-bob",
            "Vaga.Lumi.ProviderCredential.Rebase.v1",
            DateTimeOffset.UtcNow));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => asBob.SaveChangesAsync(TestContext.Current.CancellationToken));

        Assert.Contains("belongs to another user", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Writing_WithNoAuthenticatedUser_IsRefused()
    {
        var (alice, _) = await SeedAsync();

        using var anonymous = CreateContext(null);
        anonymous.ProviderCredentials.Add(ProviderCredential.Issue(
            alice,
            CredentialProvider.Rebase,
            "ciphertext-planted-anonymously",
            "Vaga.Lumi.ProviderCredential.Rebase.v1",
            DateTimeOffset.UtcNow));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => anonymous.SaveChangesAsync(TestContext.Current.CancellationToken));

        Assert.Contains("without an authenticated user", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The message must not name the other user's id: an error is an information channel too.
    /// </summary>
    [Fact]
    public async Task TheRefusalMessage_DoesNotLeakTheOtherUsersId()
    {
        var (alice, bob) = await SeedAsync();

        using var asBob = CreateContext(bob);
        asBob.ProviderCredentials.Add(ProviderCredential.Issue(
            alice,
            CredentialProvider.Rebase,
            "ciphertext",
            "Vaga.Lumi.ProviderCredential.Rebase.v1",
            DateTimeOffset.UtcNow));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => asBob.SaveChangesAsync(TestContext.Current.CancellationToken));

        Assert.DoesNotContain(alice.ToString(), exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The case the read filter cannot cover. Loading a row before deleting it goes through the
    /// filter, so it is always the caller's own — but the usual shortcut skips the load entirely:
    /// attach a stub carrying only the id and mark it Deleted. No query runs, so no filter runs, and
    /// the delete would reach another user's row. The write guard has to cover Deleted for that
    /// reason, and this test is what keeps it covering it.
    /// </summary>
    [Fact]
    public async Task AUser_CannotDeleteAnotherUsersCredential_ByAttachingAStub()
    {
        var (alice, bob) = await SeedAsync();

        Guid credentialId;

        using (var asAlice = CreateContext(alice))
        {
            credentialId = (await asAlice.ProviderCredentials
                .SingleAsync(TestContext.Current.CancellationToken)).Id;
        }

        using var asBob = CreateContext(bob);

        // Bob never queried the row, so he never had to be allowed to see it.
        var stub = asBob.ProviderCredentials.Attach(
            (ProviderCredential)System.Runtime.CompilerServices.RuntimeHelpers
                .GetUninitializedObject(typeof(ProviderCredential)));
        asBob.Entry(stub.Entity).Property(credential => credential.Id).CurrentValue = credentialId;
        stub.State = EntityState.Deleted;

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => asBob.SaveChangesAsync(TestContext.Current.CancellationToken));

        Assert.Contains("belongs to another user", exception.Message, StringComparison.Ordinal);

        // And the row is still there.
        using var check = CreateContext(alice);
        Assert.NotNull(await check.ProviderCredentials
            .SingleOrDefaultAsync(TestContext.Current.CancellationToken));
    }
}
