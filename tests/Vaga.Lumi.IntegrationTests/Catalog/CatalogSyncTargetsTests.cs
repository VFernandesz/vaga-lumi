using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Persistence;
using Vaga.Lumi.Infrastructure.Security;

namespace Vaga.Lumi.IntegrationTests.Catalog;

/// <summary>
/// The one query that is allowed to look across users, and the limits on what it may see.
/// </summary>
/// <remarks>
/// Security rule 3 makes the global query filter the rule and this the single documented exception,
/// so the exception is pinned by tests: it answers from a context with no identity, it returns only
/// the ids of accounts that actually have a Rebase credential, and it returns nothing else.
/// </remarks>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class CatalogSyncTargetsTests : IAsyncLifetime, IDisposable
{
    private const string Token = "rbj_aaaaaaaaaaaaaaaa";

    private static readonly DateTimeOffset Now = new(2026, 12, 7, 9, 15, 0, TimeSpan.Zero);

    private readonly DbContextOptions<AppDbContext> _options;
    private readonly DirectoryInfo _keys;
    private readonly ProviderCredentialProtector _protector;

    public CatalogSyncTargetsTests(PostgresFixture postgres)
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

        // This class counts rows across every user, so credentials left by another class would be
        // indistinguishable from its own. Ignoring the filter is what makes the delete reach them.
        await context.ProviderCredentials
            .IgnoreQueryFilters()
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public void Dispose() => _keys.Delete(recursive: true);

    /// <summary>
    /// The reason the filter has to be ignored here at all: a worker has no signed-in user, so a
    /// filtered query would match nobody and the sync would find no credentials to use.
    /// </summary>
    [Fact]
    public async Task Targets_Are_Found_FromAContextWithNoIdentity()
    {
        var user = await SeedUserAsync();
        await SeedCredentialAsync(user);

        using var context = CreateContext(null);
        var ids = await new CatalogSyncTargets(context)
            .ListUserIdsAsync(TestContext.Current.CancellationToken);

        Assert.Equal([user], ids);
    }

    [Fact]
    public async Task Targets_Skip_AUserWithNoCredential()
    {
        var withToken = await SeedUserAsync();
        var withoutToken = await SeedUserAsync();
        await SeedCredentialAsync(withToken);

        using var context = CreateContext(null);
        var ids = await new CatalogSyncTargets(context)
            .ListUserIdsAsync(TestContext.Current.CancellationToken);

        Assert.Contains(withToken, ids);
        Assert.DoesNotContain(withoutToken, ids);
    }

    /// <summary>
    /// Nothing is cached and nothing is tracked: the next round sees a credential that was removed
    /// in between as removed. A no-tracking query is what makes that true per call.
    /// </summary>
    [Fact]
    public async Task Targets_Reflect_ACredentialThatWasRemoved()
    {
        var user = await SeedUserAsync();
        await SeedCredentialAsync(user);

        using var context = CreateContext(null);
        var targets = new CatalogSyncTargets(context);

        Assert.Single(await targets.ListUserIdsAsync(TestContext.Current.CancellationToken));

        using (var other = CreateContext(user))
        {
            await other.ProviderCredentials
                .ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        }

        Assert.Empty(await targets.ListUserIdsAsync(TestContext.Current.CancellationToken));
    }

    private AppDbContext CreateContext(Guid? currentUserId) =>
        new(_options, new TestCurrentUser { Id = currentUserId });

    private async Task<Guid> SeedUserAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var user = User.Register($"owner-{suffix}@example.com", $"gh-{suffix}", Now);

        using var context = CreateContext(null);
        context.Users.Add(user);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        return user.Id;
    }

    private async Task SeedCredentialAsync(Guid userId)
    {
        var credential = ProviderCredential.Issue(
            userId,
            CredentialProvider.Rebase,
            _protector.Protect(CredentialProvider.Rebase, ProviderToken.Create(Token)),
            ProviderCredentialProtector.SchemeVersion,
            Now);

        using var context = CreateContext(userId);
        context.ProviderCredentials.Add(credential);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}
