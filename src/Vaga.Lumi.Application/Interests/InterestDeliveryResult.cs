using Vaga.Lumi.Domain.Interests;

namespace Vaga.Lumi.Application.Interests;

/// <summary>
/// How one attempt at telling the provider about a hidden job ended.
/// </summary>
/// <remarks>
/// <para>
/// One vocabulary, not two. The obvious shape here is an outcome enum of its own with a success
/// member and a copy of every failure, mapped onto <see cref="JobInterestDeliveryFailure"/> before
/// anything is stored — and that mapping is a table two enums have to be kept in step through,
/// which is a thing to get wrong for no gain. A failure is the domain's failure; success is the
/// absence of one.
/// </para>
/// <para>
/// A result rather than an exception, for the reason <c>RebaseCatalogResult</c> gives: every one of
/// these is an ordinary day for a background job, and each leads to a different row being written.
/// </para>
/// </remarks>
/// <param name="Failure">
/// What went wrong, or <see langword="null"/> when the provider accepted the call.
/// </param>
/// <param name="RetryAfter">
/// How long the provider asked to be left alone, when it said so. Advisory, and only ever set
/// alongside <see cref="JobInterestDeliveryFailure.RateLimited"/>.
/// </param>
public readonly record struct InterestDeliveryResult(
    JobInterestDeliveryFailure? Failure,
    TimeSpan? RetryAfter = null)
{
    /// <summary>The provider now holds what it was sent.</summary>
    public static readonly InterestDeliveryResult Delivered = new(null);

    public bool IsSuccess => Failure is null;

    public static InterestDeliveryResult Failed(
        JobInterestDeliveryFailure failure,
        TimeSpan? retryAfter = null) => new(failure, retryAfter);
}
