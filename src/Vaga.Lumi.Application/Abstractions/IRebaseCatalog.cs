using Vaga.Lumi.Application.Rebase;
using Vaga.Lumi.Domain.Credentials;

namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// Reads the job catalogue from the Rebase API.
/// </summary>
/// <remarks>
/// The token is a parameter rather than something the implementation looks up, for the same reason
/// the probe takes one: the underlying <see cref="HttpClient"/> is pooled and shared, so a token
/// attached to it would outlive the call, and a second user's request would go out under the first
/// user's credential.
/// </remarks>
public interface IRebaseCatalog
{
    public Task<RebaseCatalogResult> GetJobsAsync(
        ProviderToken token,
        RebaseJobQuery query,
        CancellationToken cancellationToken);
}
