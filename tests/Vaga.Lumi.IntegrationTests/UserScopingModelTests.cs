using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Domain;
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
            .ToArray();

        Assert.Empty(missingMarker);
    }

    /// <summary>
    /// The user is the identity the filter compares against, so filtering it by itself would be
    /// circular — and would make an authenticated user unable to read their own account row.
    /// </summary>
    [Fact]
    public void User_IsNotFiltered()
    {
        using var context = CreateContext();

        var user = context.Model.FindEntityType(typeof(Domain.Users.User));

        Assert.NotNull(user);
        Assert.Empty(user.GetDeclaredQueryFilters());
    }
}
