using Vaga.Lumi.Application.Rebase;

namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// Reads the catalogue on behalf of whoever the current scope belongs to.
/// </summary>
/// <remarks>
/// <para>
/// Deliberately takes no token, unlike <see cref="IRebaseCatalog"/>. The implementation resolves
/// the current user's stored credential and decrypts it itself, inside the infrastructure layer.
/// That keeps security rule 2 intact where it is easiest to lose: a port that cannot express "give
/// me the token" cannot be misused into handing one to a use case, and the sync — which needs the
/// token to do its job — never holds it.
/// </para>
/// <para>
/// It follows that a caller has to establish whose scope it is before calling. For the worker that
/// means one scope per user with a stored credential.
/// </para>
/// </remarks>
public interface ICatalogSource
{
    public Task<RebaseCatalogResult> GetJobsAsync(
        RebaseJobQuery query,
        CancellationToken cancellationToken);
}
