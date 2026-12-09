using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Infrastructure.Rebase;

/// <summary>
/// Writes the current user's hidden list and pipeline with their stored credential.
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
            return NothingAsked;
        }

        return await _interests
            .SetHiddenAsync(token, slug, hidden, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<InterestDeliveryResult> PublishStageAsync(
        string slug,
        PipelineStage? stage,
        PipelineOutcome? outcome,
        CancellationToken cancellationToken)
    {
        var token = await _credential.ResolveAsync(cancellationToken).ConfigureAwait(false);

        if (token is null)
        {
            return NothingAsked;
        }

        return await _interests
            .SetStageAsync(token, slug, stage, outcome, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// No credential, so nothing was asked of the provider.
    /// </summary>
    /// <remarks>
    /// Which says nothing about any token and must not count against the decision's attempts. The
    /// dispatcher treats it as account-wide, because it is: the next row would learn the same
    /// thing by not asking either.
    /// </remarks>
    private static InterestDeliveryResult NothingAsked =>
        InterestDeliveryResult.Failed(JobInterestDeliveryFailure.NoCredential);
}
