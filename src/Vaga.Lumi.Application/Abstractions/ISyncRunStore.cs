using Vaga.Lumi.Domain.Catalog;

namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// Persists the record of sync rounds.
/// </summary>
public interface ISyncRunStore
{
    /// <summary>
    /// Writes the round, inserting it the first time and updating it after that.
    /// </summary>
    /// <remarks>
    /// Called twice per round, once at the start and once at the end. The write at the start is
    /// what makes a crashed round visible: a row left <see cref="SyncRunStatus.Running"/> is the one
    /// failure a record written only on completion could never show.
    /// </remarks>
    public Task SaveAsync(SyncRun run, CancellationToken cancellationToken);
}
