using Vaga.Lumi.Application.Interests;

namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// The current user's decisions that still have to reach the provider.
/// </summary>
/// <remarks>
/// Scoped to one user by the persistence layer rather than by a parameter, like every other
/// personal store here. The rows come back tracked, so the use case applies the domain's own
/// methods to them and asks for one save at the end — which keeps the decision about what a
/// failure means in the domain, where it can be tested without a database.
/// </remarks>
public interface IInterestOutbox
{
    /// <summary>
    /// The decisions due now, oldest first, at most <paramref name="limit"/> of them.
    /// </summary>
    /// <remarks>
    /// Oldest first so a backlog drains in the order it formed, and so one row failing repeatedly
    /// cannot starve the rest: a failure pushes its own due time forward, which moves it to the
    /// back of this order.
    /// </remarks>
    public Task<IReadOnlyList<DueInterestDelivery>> ListDueAsync(
        int limit,
        CancellationToken cancellationToken);

    /// <summary>Writes back what the deliveries did to the rows this instance read.</summary>
    public Task SaveAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Whose decisions are waiting to go out.
/// </summary>
/// <remarks>
/// The same narrow shape as <see cref="ICatalogSyncTargets"/>, and separate from it because the
/// question is different: that one asks who has a credential, this one asks who has work. An
/// account with a token and nothing to say must not open a scope, and an account with something to
/// say and no token has to be told so on its own row rather than skipped silently.
/// </remarks>
public interface IInterestOutboxTargets
{
    /// <summary>The users with at least one delivery due, in a stable order.</summary>
    public Task<IReadOnlyList<Guid>> ListUserIdsWithDueDeliveriesAsync(
        CancellationToken cancellationToken);
}
