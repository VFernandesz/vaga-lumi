using Vaga.Lumi.Application.Interests;

namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// Tells the provider what the current user has hidden.
/// </summary>
/// <remarks>
/// <para>
/// Takes no token, exactly like <see cref="ICatalogSource"/> and for the same reason: the
/// implementation finds the current scope's credential and decrypts it inside the infrastructure
/// layer, so no use case can be handed one. A port that cannot express "give me the token" cannot
/// be misused into doing so (security rule 2), and this is the second feature whose whole job is
/// to use one.
/// </para>
/// <para>
/// Which means the caller establishes whose scope it is before calling, as the sync does: one
/// scope per user with something to deliver.
/// </para>
/// </remarks>
public interface IInterestPublisher
{
    /// <summary>
    /// Hides a job for this account, or stops hiding it.
    /// </summary>
    /// <param name="slug">The job, as the provider names it.</param>
    /// <param name="hidden">The state to put it in.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <remarks>
    /// Idempotent at both ends: the provider documents its hide and unhide as answering the same
    /// state when the job is already in it, which is what makes a retried delivery safe without a
    /// request id or a deduplication table.
    /// </remarks>
    public Task<InterestDeliveryResult> PublishHiddenAsync(
        string slug,
        bool hidden,
        CancellationToken cancellationToken);
}
