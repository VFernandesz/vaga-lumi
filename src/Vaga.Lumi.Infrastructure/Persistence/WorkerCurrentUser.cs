using Vaga.Lumi.Application.Abstractions;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// The identity a background scope works as.
/// </summary>
/// <remarks>
/// <para>
/// The worker has no request to read an identity from, so it states one: it opens a scope per user
/// and declares, once, whose data that scope is for. Everything resolved inside it — the context,
/// the credential, the global query filter — then behaves exactly as it does for a request, which
/// is the point. The alternative is a second code path where background work passes user ids around
/// by hand, and that path is where a missing <c>WHERE UserId</c> eventually lands.
/// </para>
/// <para>
/// Settable once, on purpose. A scope belongs to one user for its whole life: the context it holds
/// may already have cached entities and a compiled filter for that user, so letting the identity
/// move would leave tracked rows from one user in a scope now claiming to be another. Trying it is
/// a bug, so it throws rather than being quietly allowed.
/// </para>
/// <para>
/// Registered only by the worker's own set-up, never by <see cref="DependencyInjection
/// .AddInfrastructure"/>. The API has exactly one <see cref="ICurrentUser"/> — the one that reads
/// the authenticated cookie — and a settable identity must not be reachable from a request.
/// </para>
/// </remarks>
internal sealed class WorkerCurrentUser : ICurrentUser
{
    public Guid? Id { get; private set; }

    /// <summary>
    /// Declares whose data this scope is for.
    /// </summary>
    /// <exception cref="ArgumentException">When the id is empty.</exception>
    /// <exception cref="InvalidOperationException">When the scope already has an identity.</exception>
    public void Become(Guid userId)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException(
                "A scope cannot become the empty user; leave the identity unset instead.",
                nameof(userId));
        }

        if (Id is not null)
        {
            throw new InvalidOperationException(
                "This scope already belongs to a user. Open a new scope per user: the context in "
                + "this one has already resolved its query filter and may be tracking that user's "
                + "rows.");
        }

        Id = userId;
    }
}
