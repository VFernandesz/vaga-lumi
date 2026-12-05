namespace Vaga.Lumi.Domain;

/// <summary>
/// Marks an entity that belongs to exactly one user.
/// </summary>
/// <remarks>
/// Implementing this is what subjects an entity to the global <c>UserId</c> filter and to the
/// write-side check in <c>AppDbContext.SaveChangesAsync</c>. It is a marker rather than a
/// convention on the property name so that the protection is opted into explicitly, and so a test
/// can enumerate every entity that claims it and assert the filter is really there.
/// </remarks>
public interface IUserOwned
{
    /// <summary>
    /// The owning user. Never changes once the row exists.
    /// </summary>
    public Guid UserId { get; }
}
