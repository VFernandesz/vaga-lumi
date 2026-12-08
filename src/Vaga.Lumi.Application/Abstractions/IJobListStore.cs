using Vaga.Lumi.Application.Jobs;

namespace Vaga.Lumi.Application.Abstractions;

/// <summary>
/// Reads the catalogue as the current user sees it: every job, with their own score beside it.
/// </summary>
/// <remarks>
/// Separate from <see cref="IJobCatalogStore"/>, which the sync writes through. The two touch the
/// same table and have nothing else in common — one is a write path that matches on slugs and knows
/// nothing about a user, the other is a read path scoped to one and joined to their scores — and a
/// single interface would be a place for a filter to be added to the wrong half.
/// </remarks>
public interface IJobListStore
{
    /// <summary>
    /// One page of jobs, best score first.
    /// </summary>
    /// <remarks>
    /// Every job that passes the filters is returned, scored or not: the score orders and filters
    /// the list, it never hides a job. The order is total — score, then publication date, then id —
    /// so page two cannot repeat a row from page one, which an order on the score alone would allow
    /// the moment two jobs tie. They tie constantly: a reader with no profile has every job at no
    /// score at all.
    /// </remarks>
    public Task<JobListPage> ListAsync(JobListQuery query, CancellationToken cancellationToken);
}
