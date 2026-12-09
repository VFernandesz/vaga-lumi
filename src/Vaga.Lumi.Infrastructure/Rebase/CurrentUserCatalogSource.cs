using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Rebase;

namespace Vaga.Lumi.Infrastructure.Rebase;

/// <summary>
/// Reads the catalogue with the current user's stored credential.
/// </summary>
/// <remarks>
/// The token never leaves this method, and finding it is <see cref="CurrentUserRebaseToken"/>'s
/// job rather than this class's. The port above takes no token, so no use case can be handed one —
/// which is what keeps security rule 2 true for a feature whose whole job is to use the token.
/// </remarks>
internal sealed class CurrentUserCatalogSource : ICatalogSource
{
    private readonly CurrentUserRebaseToken _credential;
    private readonly IRebaseCatalog _catalog;

    public CurrentUserCatalogSource(CurrentUserRebaseToken credential, IRebaseCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(catalog);

        _credential = credential;
        _catalog = catalog;
    }

    public async Task<RebaseCatalogResult> GetJobsAsync(
        RebaseJobQuery query,
        CancellationToken cancellationToken)
    {
        var token = await _credential.ResolveAsync(cancellationToken).ConfigureAwait(false);

        if (token is null)
        {
            return RebaseCatalogResult.Failure(RebaseCatalogOutcome.NoCredential);
        }

        return await _catalog
            .GetJobsAsync(token, query, cancellationToken)
            .ConfigureAwait(false);
    }
}
