namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// The user the current request belongs to.
/// </summary>
/// <remarks>
/// A port, so the domain and persistence layers never reach for <c>HttpContext</c>. The value must
/// be reachable from the <c>DbContext</c> instance rather than captured in a closure: EF Core caches
/// the model once per context type, so a filter that closed over a scoped service would pin every
/// later request to whichever request happened to build the model.
/// </remarks>
public interface ICurrentUser
{
    /// <summary>
    /// The signed-in user's id, or <see langword="null"/> when there is no authenticated user.
    /// </summary>
    /// <remarks>
    /// <see langword="null"/> is the safe value, not an error: the global filter compares against it
    /// and matches nothing, so an unauthenticated context reads no personal data at all.
    /// </remarks>
    public Guid? Id { get; }
}
