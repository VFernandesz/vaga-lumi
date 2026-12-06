using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Domain;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.IntegrationTests;

/// <summary>
/// Inspects the built model. Needs no database and no container: building the model requires the
/// provider to be configured, never a connection.
/// </summary>
public sealed class UserScopingModelTests
{
    private static AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=postgres")
            .Options;

        return new AppDbContext(options, new TestCurrentUser());
    }

    /// <summary>
    /// The guard that makes the protection hold as the model grows. A new personal entity is
    /// protected by implementing <see cref="IUserOwned"/>; this fails if one ever claims the
    /// interface without picking up the filter.
    /// </summary>
    [Fact]
    public void EveryUserOwnedEntity_HasAQueryFilter()
    {
        using var context = CreateContext();

        var unprotected = context.Model.GetEntityTypes()
            .Where(entity => typeof(IUserOwned).IsAssignableFrom(entity.ClrType))
            .Where(entity => entity.GetDeclaredQueryFilters().Count == 0)
            .Select(entity => entity.ClrType.Name)
            .ToArray();

        Assert.Empty(unprotected);
    }

    /// <summary>
    /// Entities that carry a <c>UserId</c> and stay outside the filter on purpose. The list is here,
    /// in the test, so adding one is a visible decision with a reason attached rather than a test
    /// that quietly keeps passing.
    /// </summary>
    /// <remarks>
    /// <see cref="UserSession"/> is read in order to discover who the caller is, so a filter
    /// comparing against the current user would need the answer it is being asked to produce. Its
    /// protection is a 256-bit random primary key that is never derived from the user: reaching a
    /// row means already holding the session key. Asserted in <c>UserSessionStoreTests</c>.
    /// </remarks>
    private static readonly string[] IntentionallyUnfiltered = [nameof(UserSession)];

    /// <summary>
    /// The inverse direction: an entity that carries a UserId but forgot the interface would get no
    /// filter and no write check, and nothing else would notice.
    /// </summary>
    [Fact]
    public void EveryEntityWithAUserId_ImplementsIUserOwned()
    {
        using var context = CreateContext();

        var missingMarker = context.Model.GetEntityTypes()
            .Where(entity => entity.FindProperty(nameof(IUserOwned.UserId)) is not null)
            .Where(entity => !typeof(IUserOwned).IsAssignableFrom(entity.ClrType))
            .Select(entity => entity.ClrType.Name)
            .Where(name => !IntentionallyUnfiltered.Contains(name, StringComparer.Ordinal))
            .ToArray();

        Assert.Empty(missingMarker);
    }

    /// <summary>
    /// Keeps the exemption list honest in the other direction: an entry that no longer names a real
    /// entity would silently widen the exemption for whatever is added next under that name.
    /// </summary>
    [Fact]
    public void EveryExemptedEntity_StillExists()
    {
        using var context = CreateContext();

        var known = context.Model.GetEntityTypes()
            .Select(entity => entity.ClrType.Name)
            .ToArray();

        Assert.Empty(IntentionallyUnfiltered.Except(known, StringComparer.Ordinal));
    }

    /// <summary>
    /// And that the exemption is not doing more than it says: an exempted entity must still be
    /// unfiltered for the stated reason, not accidentally filtered and the list left stale.
    /// </summary>
    [Fact]
    public void UserSession_IsNotFiltered()
    {
        using var context = CreateContext();

        var session = context.Model.FindEntityType(typeof(UserSession));

        Assert.NotNull(session);
        Assert.Empty(session.GetDeclaredQueryFilters());
    }

    /// <summary>
    /// The user is the identity the filter compares against, so filtering it by itself would be
    /// circular — and would make an authenticated user unable to read their own account row.
    /// </summary>
    [Fact]
    public void User_IsNotFiltered()
    {
        using var context = CreateContext();

        var user = context.Model.FindEntityType(typeof(User));

        Assert.NotNull(user);
        Assert.Empty(user.GetDeclaredQueryFilters());
    }
}
