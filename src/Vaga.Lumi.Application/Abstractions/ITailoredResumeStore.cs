using Vaga.Lumi.Application.Tailoring;
using Vaga.Lumi.Domain.Tailoring;

namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// The current user's tailored résumés: asking for one, and reading what was made.
/// </summary>
/// <remarks>
/// Scoped to one user by the persistence layer rather than by a parameter, like every other
/// personal store here. A job is named by its slug, as on every other job route.
/// </remarks>
public interface ITailoredResumeStore
{
    /// <summary>
    /// Asks for a tailored résumé of the current base version for a job, made by
    /// <paramref name="method"/>.
    /// </summary>
    /// <remarks>
    /// Idempotent while one is waiting: a second request for a job that already has a pending
    /// generation answers with that one instead of queueing another, so a double click is one PDF.
    /// </remarks>
    /// <remarks>
    /// A model request is also refused when no model is configured, and when this person's token
    /// budget would not cover it; a rules request never touches the budget.
    /// </remarks>
    public Task<TailoringRequest> RequestAsync(
        string slug,
        TailoringMethod method,
        CancellationToken cancellationToken);

    /// <summary>
    /// The generations for a job, newest first, at most <paramref name="limit"/> of them;
    /// <see langword="null"/> when there is no such job.
    /// </summary>
    public Task<IReadOnlyList<TailoredResume>?> ListForJobAsync(
        string slug,
        int limit,
        CancellationToken cancellationToken);

    /// <summary>One generation, or <see langword="null"/> when this user has none with that id.</summary>
    public Task<TailoredResume?> GetAsync(Guid id, CancellationToken cancellationToken);
}

/// <summary>
/// The current user's generations waiting for the worker.
/// </summary>
/// <remarks>
/// The rows come back tracked, so the use case applies the domain's own methods and saves — the
/// same shape as <see cref="IInterestOutbox"/>.
/// </remarks>
public interface ITailoringBacklog
{
    /// <summary>The pending generations, oldest first, at most <paramref name="limit"/>.</summary>
    public Task<IReadOnlyList<PendingTailoring>> ListPendingAsync(
        int limit,
        CancellationToken cancellationToken);

    /// <summary>Writes back what the worker did to the rows it read.</summary>
    public Task SaveAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Whose generations are waiting.
/// </summary>
/// <remarks>
/// The same narrow shape as <see cref="IInterestOutboxTargets"/>, for the same reason: the worker
/// has no signed-in user, so this is the one question asked across users, and the answer is a list
/// of ids to become — never anything about what they asked for.
/// </remarks>
public interface ITailoringTargets
{
    /// <summary>The users with at least one pending generation, in a stable order.</summary>
    public Task<IReadOnlyList<Guid>> ListUserIdsWithPendingAsync(CancellationToken cancellationToken);
}
