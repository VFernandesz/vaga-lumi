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

    /// <summary>
    /// Moves one job's process, writing the history row the move produced.
    /// </summary>
    /// <remarks>
    /// The row and its history row are saved in one transaction, the way
    /// <see cref="IAuditTrail"/> stages an audit line with the change it describes
    /// (<c>docs/adr/0008</c>): a stage that moved without a history row would be a board that
    /// cannot say when it moved, and the first thing anybody would ask of it is exactly that.
    /// </remarks>
    /// <returns>
    /// The resulting state, or <see langword="null"/> when no job has that slug.
    /// </returns>
    public Task<JobInterestApplied?> MoveAsync(
        string slug,
        PipelineMove move,
        CancellationToken cancellationToken);

    /// <summary>
    /// Writes something in one process's history without moving it.
    /// </summary>
    /// <returns>
    /// What was written, or why it was not: a slug nobody has, or a job that is not on the board.
    /// </returns>
    public Task<PipelineNoteWritten> AddNoteAsync(
        string slug,
        PipelineNote note,
        CancellationToken cancellationToken);
}
