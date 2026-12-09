using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Application.Interests;

/// <summary>
/// One decision waiting to go out, with the name the provider knows the job by.
/// </summary>
/// <remarks>
/// <para>
/// The slug comes alongside rather than from the row. <see cref="JobInterest"/> holds a
/// <c>JobId</c>, which is this application's identifier and means nothing to the provider; the
/// slug is the provider's own, lives on the shared <c>Job</c> row, and is the natural key the
/// catalogue sync matches on. Copying it onto the interest when the decision is made would create
/// a second place holding the same truth, and the one that goes stale is the one that produces a
/// 404.
/// </para>
/// <para>
/// There is no case of a row without a slug: the foreign key from the interest to the job cascades,
/// so a job that leaves the catalogue takes its interests with it.
/// </para>
/// </remarks>
/// <param name="Interest">The tracked row, to be told how the delivery went.</param>
/// <param name="Slug">The job, as the provider names it.</param>
public sealed record DueInterestDelivery(JobInterest Interest, string Slug);

/// <summary>
/// What one pass over one user's outbox did.
/// </summary>
/// <param name="Delivered">
/// Calls the provider accepted, which is not the same as rows: a row whose stage and hiding are
/// both behind needs two, and a pass that landed one of them did half the work rather than none.
/// </param>
/// <param name="GaveUp">
/// Decisions this instance has stopped trying to deliver, because repeating them cannot work or
/// because the attempt budget ran out. The only figure here worth an alert.
/// </param>
/// <param name="Retrying">Decisions that failed and are scheduled to be tried again.</param>
/// <param name="Deferred">
/// Decisions put off without an attempt counted against them, because nothing could be delivered
/// for this account: no token, a rejected one, or a spent rate limit. Includes the rows the pass
/// never got to.
/// </param>
public readonly record struct InterestDeliveryReport(
    int Delivered,
    int GaveUp,
    int Retrying,
    int Deferred)
{
    /// <summary>A pass that found nothing to do.</summary>
    public static InterestDeliveryReport Empty => default;

    /// <summary>Whether the pass touched anything at all.</summary>
    public bool IsEmpty => this == Empty;
}
