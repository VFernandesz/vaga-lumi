using Microsoft.EntityFrameworkCore;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Credentials;

namespace Vaga.Lumi.Infrastructure.Persistence;

/// <summary>
/// Finds whose credentials a sync round can use.
/// </summary>
/// <remarks>
/// <para>
/// The only query in the application that calls <see cref="EntityFrameworkQueryableExtensions
/// .IgnoreQueryFilters{TEntity}(IQueryable{TEntity})"/> on a personal table, and it is written to
/// be auditable at a glance. It has to: a background round has no signed-in user, so the global
/// filter would scope it to nobody and the worker would find no credentials and sync nothing.
/// </para>
/// <para>
/// What makes the exception safe is how little it reads. The projection selects
/// <see cref="ProviderCredential.UserId"/> alone, so no ciphertext, key version or timestamp is
/// ever materialised — and the ids it returns are used to open one scope per user, where the filter
/// applies again to everything that follows. The filter is skipped to decide who to become, never
/// to read across users.
/// </para>
/// <para>
/// Internal and in the persistence layer, rather than exposed through anything a request can reach.
/// Nothing in the API has a reason to ask this question.
/// </para>
/// </remarks>
internal sealed class CatalogSyncTargets : ICatalogSyncTargets
{
    private readonly AppDbContext _context;

    public CatalogSyncTargets(AppDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        _context = context;
    }

    public async Task<IReadOnlyList<Guid>> ListUserIdsAsync(CancellationToken cancellationToken)
    {
        // Ordered explicitly so the sequence is a contract rather than a side effect of the plan.
        // The pass spends the first usable credential it is given, so whose account pays for the
        // sync should not change because a DISTINCT started hashing instead of walking an index.
        var ids = await _context.ProviderCredentials
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(credential => credential.Provider == CredentialProvider.Rebase)
            .Select(credential => credential.UserId)
            .Distinct()
            .OrderBy(id => id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return ids;
    }
}
