using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// Records what the current user has decided about a job.
/// </summary>
/// <remarks>
/// Scoped to the signed-in user by the persistence layer rather than by a parameter, for the reason
/// <see cref="IProfileStore"/> gives: a port that took a user id would make every call site a place
/// where the wrong one could be passed. The job is named by slug, because that is what the URL
/// carries and resolving it here keeps the edge from having to read the catalogue first.
/// </remarks>
public interface IJobInterestStore
{
    /// <summary>
    /// Applies one decision to one job, creating the row on the first decision about it.
    /// </summary>
    /// <returns>
    /// The resulting state, or <see langword="null"/> when no job has that slug — which is a 404
    /// and not a validation failure: the slug was well formed, the catalogue simply has nothing
    /// under it, possibly because a sync round removed it.
    /// </returns>
    public Task<JobInterestApplied?> ApplyAsync(
        string slug,
        JobInterestAction action,
        CancellationToken cancellationToken);
}
