using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Domain.Credentials;
using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// Writes this account's hidden list and pipeline on the Rebase API.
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
/// Two states, not three. The stage and the hiding are each a value the provider holds and each
/// written by a pair of idempotent calls, which is what lets a delivery be retried without a
/// request id. The history is not here: a note is an event rather than a state, so delivering one
/// needs per-event bookkeeping and a dedup rule of its own — the provider only promises that the
/// same note repeated <em>immediately</em> is not stored twice. That is a different mechanism and
/// it gets its own change.
/// </para>
/// </remarks>
public interface IRebaseInterests
{
    public Task<InterestDeliveryResult> SetHiddenAsync(
        ProviderToken token,
        string slug,
        bool hidden,
        CancellationToken cancellationToken);

    /// <summary>
    /// Puts the job in this account's pipeline at a stage, or takes it out.
    /// </summary>
    /// <param name="token">The account's credential.</param>
    /// <param name="slug">The job, as the provider names it.</param>
    /// <param name="stage">
    /// Where to put it, or <see langword="null"/> to take it off the list.
    /// </param>
    /// <param name="outcome">
    /// How the process ended, which the provider accepts only with
    /// <see cref="PipelineStage.Closed"/> and answers 422 for anywhere else.
    /// </param>
    /// <param name="cancellationToken">Cancellation.</param>
    public Task<InterestDeliveryResult> SetStageAsync(
        ProviderToken token,
        string slug,
        PipelineStage? stage,
        PipelineOutcome? outcome,
        CancellationToken cancellationToken);
}
