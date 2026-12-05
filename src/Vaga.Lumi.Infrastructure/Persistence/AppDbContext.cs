using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Domain.Users;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// The only EF Core context in the solution.
/// </summary>
/// <remarks>
/// Personal entities will be scoped by <c>UserId</c> through a global query filter as they arrive
/// (see docs/PLAN.md, phase 1). <see cref="User"/> is deliberately not one of them: it is the
/// identity the filter will compare against, so filtering it by itself would be circular.
/// </remarks>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        base.OnModelCreating(modelBuilder);

        // Configuration lives next to the entity it configures, never inline here: one file per
        // table keeps the mapping reviewable as the model grows.
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }
}
