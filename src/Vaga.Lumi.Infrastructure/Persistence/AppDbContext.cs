using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain;
using Vaga.Lumi.Domain.Auditing;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Domain.Interests;
using Vaga.Lumi.Domain.Matching;
using Vaga.Lumi.Domain.Profiles;
using Vaga.Lumi.Domain.Resumes;
using Vaga.Lumi.Domain.Tailoring;
using Vaga.Lumi.Domain.Users;
using Vaga.Lumi.Infrastructure.Persistence.Configurations;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// The only EF Core context in the solution.
/// </summary>
/// <remarks>
/// Every entity implementing <see cref="IUserOwned"/> is scoped to <see cref="CurrentUserId"/> on
/// both sides: a global query filter on reads, and a check in
/// <see cref="SaveChangesAsync(CancellationToken)"/> on writes. <see cref="User"/> is deliberately
/// not one of them — it is the identity the filter compares against, so filtering it by itself
/// would be circular.
/// </remarks>
public sealed class AppDbContext : DbContext
{
    private readonly ICurrentUser _currentUser;

    public AppDbContext(DbContextOptions<AppDbContext> options, ICurrentUser currentUser)
        : base(options)
    {
        ArgumentNullException.ThrowIfNull(currentUser);

        _currentUser = currentUser;
    }

    /// <summary>
    /// The owner that the global filter compares against, read fresh on every query.
    /// </summary>
    /// <remarks>
    /// This has to be a property on the context, and the filter has to be rooted at the context
    /// instance, because EF Core caches the model once per context type. A filter that closed over
    /// a scoped service instead would pin every later request to whichever request built the
    /// model — the one-user test passes and the second user reads the first user's rows.
    /// EF Core substitutes the executing context, so reading through this property is correct.
    /// </remarks>
    public Guid? CurrentUserId => _currentUser.Id;

    public DbSet<User> Users => Set<User>();

    public DbSet<ProviderCredential> ProviderCredentials => Set<ProviderCredential>();

    /// <summary>
    /// What each user is looking for. Personal, filtered, one row per user.
    /// </summary>
    public DbSet<Profile> Profiles => Set<Profile>();

    /// <summary>
    /// The record of sensitive actions. Personal like any other: the global filter applies, so one
    /// user's trail is unreachable from another's session.
    /// </summary>
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    /// <summary>
    /// Server-side login sessions. Not filtered by user, and it cannot be: see the remarks on
    /// <see cref="UserSession"/>.
    /// </summary>
    public DbSet<UserSession> UserSessions => Set<UserSession>();

    /// <summary>
    /// The local copy of the provider's catalogue. Not personal and not filtered: the same job has
    /// the same slug for everyone. See the remarks on <see cref="Job"/>.
    /// </summary>
    public DbSet<Job> Jobs => Set<Job>();

    /// <summary>
    /// The record of sync rounds. Shared like the catalogue it syncs.
    /// </summary>
    public DbSet<SyncRun> SyncRuns => Set<SyncRun>();

    /// <summary>
    /// What each user's profile makes of each job. Personal and filtered, unlike the
    /// <see cref="Job"/> it points at: the catalogue is shared, the score is not.
    /// </summary>
    public DbSet<JobMatch> JobMatches => Set<JobMatch>();

    /// <summary>
    /// What each person has decided about a job: where its process stands, whether it is hidden,
    /// or neither any more. Personal, so the owner filter applies.
    /// </summary>
    public DbSet<JobInterest> JobInterests => Set<JobInterest>();

    /// <summary>
    /// What has happened in each process: the stage changes and the notes.
    /// </summary>
    /// <remarks>
    /// Personal in its own right, not only through its parent. The owner filter reaches it because
    /// it carries a <c>UserId</c> of its own, which is what keeps a query that starts here —
    /// "every interview I have had" — inside one person's rows.
    /// </remarks>
    public DbSet<JobInterestEvent> JobInterestEvents => Set<JobInterestEvent>();

    /// <summary>
    /// The versions of each person's base résumé. Personal, so the owner filter applies.
    /// </summary>
    /// <remarks>
    /// Versions, plural, and never updated: a save appends a row. The current résumé is the highest
    /// <see cref="ResumeVersion.Version"/> a user has, which is why there is no flag saying so.
    /// </remarks>
    public DbSet<ResumeVersion> ResumeVersions => Set<ResumeVersion>();

    /// <summary>
    /// Résumés tailored to one job each, generated in the background. Personal, so the owner filter
    /// applies.
    /// </summary>
    /// <remarks>
    /// A row per generation, never overwritten: what was printed for a job stays answerable after
    /// the base résumé or the job has moved on.
    /// </remarks>
    public DbSet<TailoredResume> TailoredResumes => Set<TailoredResume>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        base.OnModelCreating(modelBuilder);

        // Before the configurations, not inside them: see DeclareOwners.
        ResumeDocumentMapping.DeclareOwners(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        ApplyUserScoping(modelBuilder);
    }

    /// <summary>
    /// Attaches the owner filter to every <see cref="IUserOwned"/> entity, so a new personal entity
    /// is protected by implementing the interface rather than by someone remembering to add a line.
    /// </summary>
    private void ApplyUserScoping(ModelBuilder modelBuilder)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (!typeof(IUserOwned).IsAssignableFrom(entityType.ClrType))
            {
                continue;
            }

            var entity = Expression.Parameter(entityType.ClrType, "entity");

            // entity.UserId == this.CurrentUserId
            //
            // Written as an expression tree rather than a lambda because the entity type is only
            // known at runtime. Rooting the right-hand side at this context instance is what makes
            // EF treat it as a query parameter re-evaluated per execution.
            var body = Expression.Equal(
                Expression.Convert(
                    Expression.Property(entity, nameof(IUserOwned.UserId)),
                    typeof(Guid?)),
                Expression.Property(Expression.Constant(this), nameof(CurrentUserId)));

            modelBuilder.Entity(entityType.ClrType)
                .HasQueryFilter(Expression.Lambda(body, entity));
        }
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        GuardOwnership();

        return base.SaveChangesAsync(cancellationToken);
    }

    public override int SaveChanges()
    {
        GuardOwnership();

        return base.SaveChanges();
    }

    /// <summary>
    /// Refuses to write a personal row that belongs to somebody else.
    /// </summary>
    /// <remarks>
    /// The query filter only covers reads. Without this, nothing stopped code from inserting a row
    /// carrying another user's id, or from re-pointing an existing row at another user — the filter
    /// would then dutifully hide the result from the person it was stolen from.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// When an added or modified <see cref="IUserOwned"/> entry does not belong to the current user,
    /// or when there is no current user to own it.
    /// </exception>
    private void GuardOwnership()
    {
        var owner = CurrentUserId;

        foreach (var entry in ChangeTracker.Entries<IUserOwned>())
        {
            // Deleted is included for a reason the query filter does not cover. Loading a row
            // before deleting it goes through the filter, so it is always the caller's own. But the
            // common shortcut — attaching a stub by id and marking it Deleted — never queries, so
            // the filter never runs and the delete would reach another user's row. A stub carries
            // UserId = Guid.Empty, so the check below refuses it.
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                continue;
            }

            if (owner is null)
            {
                throw new InvalidOperationException(
                    $"Cannot change {entry.Entity.GetType().Name} without an authenticated user.");
            }

            if (entry.Entity.UserId != owner)
            {
                // The message names no id: the offending value belongs to another user.
                throw new InvalidOperationException(
                    $"Cannot change a {entry.Entity.GetType().Name} that belongs to another user.");
            }
        }
    }
}
