using Vaga.Lumi.Application.Jobs;

namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// Reads one job, with the current user's score for it.
/// </summary>
/// <remarks>
/// <para>
/// Separate from <see cref="IJobListStore"/> even though both read the same two tables for the same
/// reader. They share a table and not a shape: the list is a page of trimmed projections with
/// filters, an order and a count, while this is one row carrying an advert of up to 200 kB. Keeping
/// them apart is also what keeps the advert out of the list by construction rather than by
/// everybody remembering not to select it.
/// </para>
/// <para>
/// What this returns has <strong>not</strong> been sanitised. <see cref="JobReader"/> is the caller
/// that does it, and is what an endpoint should depend on.
/// </para>
/// </remarks>
public interface IJobDetailStore
{
    /// <summary>
    /// The job with this slug, or <see langword="null"/> when the catalogue has no such job.
    /// </summary>
    /// <remarks>
    /// Null means "no job", never "not yours": the catalogue is shared, so every reader can see
    /// every job. Only the score beside it is personal, and it is absent rather than hidden for a
    /// reader who has none.
    /// </remarks>
    public Task<JobDetail?> FindAsync(string slug, CancellationToken cancellationToken);
}
