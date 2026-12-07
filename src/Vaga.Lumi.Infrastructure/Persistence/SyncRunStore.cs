using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Catalog;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// Persists sync rounds.
/// </summary>
internal sealed class SyncRunStore : ISyncRunStore
{
    private readonly AppDbContext _context;

    public SyncRunStore(AppDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
    }

    /// <summary>
    /// Writes the round, inserting it the first time and updating it after that.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Which of the two this is gets decided from the change tracker rather than from a query. Both
    /// calls in a round share one scoped context, so after the first save the instance is tracked
    /// and saving again is all that is needed — and asking the database would be a round trip to
    /// learn something the context already knows.
    /// </para>
    /// <para>
    /// <see cref="DbContext.Entry{TEntity}(TEntity)"/> is safe to use for the question, which is
    /// worth saying because the opposite is easy to assume: on an entity it is not tracking, it
    /// reports <see cref="EntityState.Detached"/> and leaves it alone. Were it to begin tracking the
    /// entity instead, the branch below would never run and the record of a round that started
    /// would be lost.
    /// </para>
    /// </remarks>
    public Task SaveAsync(SyncRun run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        if (_context.Entry(run).State == EntityState.Detached)
        {
            _context.SyncRuns.Add(run);
        }

        return _context.SaveChangesAsync(cancellationToken);
    }
}
