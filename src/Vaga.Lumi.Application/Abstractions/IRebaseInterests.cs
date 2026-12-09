using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Domain.Credentials;

namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// Writes this account's hidden list on the Rebase API.
/// </summary>
/// <remarks>
/// <para>
/// Takes the token as a parameter, exactly like <see cref="IRebaseCatalog"/> and for the same
/// reason: the underlying <see cref="HttpClient"/> is pooled and shared, so a token attached to it
/// would outlive the call and the next user's request would go out under this user's credential.
/// <see cref="IInterestPublisher"/> is the port a use case gets; this one never leaves the
/// infrastructure.
/// </para>
/// <para>
/// Only the hidden list. The provider's "Minhas vagas" is a pipeline with a stage, and its
/// <c>DELETE</c> removes the process history along with the job; forwarding a local unfollow to it
/// would destroy a record this application cannot yet show. That call belongs to phase 4, with the
/// stage it needs.
/// </para>
/// </remarks>
public interface IRebaseInterests
{
    public Task<InterestDeliveryResult> SetHiddenAsync(
        ProviderToken token,
        string slug,
        bool hidden,
        CancellationToken cancellationToken);
}
