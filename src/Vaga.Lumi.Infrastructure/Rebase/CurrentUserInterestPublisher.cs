using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Infrastructure.Rebase;

/// <summary>
/// Writes the current user's hidden list with their stored credential.
/// </summary>
/// <remarks>
/// The write-side twin of <see cref="CurrentUserCatalogSource"/>, down to how it gets the token:
/// through <see cref="CurrentUserRebaseToken"/>, which is the only place one is decrypted.
/// </remarks>
internal sealed class CurrentUserInterestPublisher : IInterestPublisher
{
    private readonly CurrentUserRebaseToken _credential;
    private readonly IRebaseInterests _interests;

    public CurrentUserInterestPublisher(
        CurrentUserRebaseToken credential,
        IRebaseInterests interests)
    {
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(interests);

        _credential = credential;
        _interests = interests;
    }

    public async Task<InterestDeliveryResult> PublishHiddenAsync(
        string slug,
        bool hidden,
        CancellationToken cancellationToken)
    {
        var token = await _credential.ResolveAsync(cancellationToken).ConfigureAwait(false);

        if (token is null)
        {
            // Nothing was asked of the provider, so this says nothing about any token and must not
            // count against the decision's attempts. The dispatcher treats it as account-wide.
            return InterestDeliveryResult.Failed(JobInterestDeliveryFailure.NoCredential);
        }

        return await _interests
            .SetHiddenAsync(token, slug, hidden, cancellationToken)
            .ConfigureAwait(false);
    }
}
