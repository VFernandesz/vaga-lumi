using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Rebase;
using Vaga.Lumi.Domain.Catalog;

namespace Vaga.Lumi.Application.Catalog;

/// <summary>
/// One sync round: read the catalogue page by page, upsert what it says, close what it no longer
/// lists, and record what happened.
/// </summary>
/// <remarks>
/// <para>
/// The round is idempotent, which is the property that makes it safe to repeat after a failure.
/// Running it twice in a row inserts nothing, changes nothing and closes nothing the second time;
/// the only column that moves is <see cref="Job.LastSeenAt"/>, which exists to be moved.
/// </para>
/// <para>
/// No logger, by design. This layer has no logging package, and a use case that returns its outcome
/// instead of reporting it as a side effect is the one that can be tested without a host.
/// </para>
/// </remarks>
public sealed class CatalogSynchronizer
{
    /// <summary>
    /// Recorded when the provider's own paging does not add up — a page with no usable jobs while
    /// it still claims there are more. Named rather than described, because this goes in a column.
    /// </summary>
    internal const string IncompleteSweepError = "IncompleteCatalogSweep";

    private readonly ICatalogSource _source;
    private readonly IJobCatalogStore _jobs;
    private readonly ISyncRunStore _runs;
    private readonly TimeProvider _time;

    public CatalogSynchronizer(
        ICatalogSource source,
        IJobCatalogStore jobs,
        ISyncRunStore runs,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(time);

        _source = source;
        _jobs = jobs;
        _runs = runs;
        _time = time;
    }

    public async Task<CatalogSyncReport> RunAsync(CancellationToken cancellationToken)
    {
        var startedAt = _time.GetUtcNow();
        var run = SyncRun.Start(startedAt);

        await _runs.SaveAsync(run, cancellationToken).ConfigureAwait(false);

        var sweep = await SweepAsync(startedAt, cancellationToken).ConfigureAwait(false);

        if (sweep.Error is { } error)
        {
            return await FailAsync(run, error, sweep, sweep.RetryAfter, cancellationToken)
                .ConfigureAwait(false);
        }

        // Only now, and only because the sweep read the catalogue to its end. Closing on an
        // incomplete round would close every job the round had not reached yet.
        var closed = await _jobs
            .CloseJobsNotSeenAsync(startedAt, _time.GetUtcNow(), cancellationToken)
            .ConfigureAwait(false);

        var counts = sweep.ToCounts(closed);

        run.Succeed(counts, _time.GetUtcNow());

        await _runs.SaveAsync(run, cancellationToken).ConfigureAwait(false);

        return new CatalogSyncReport
        {
            RunId = run.Id,
            Status = SyncRunStatus.Succeeded,
            Counts = counts,
        };
    }

    /// <summary>
    /// Walks the catalogue a page at a time.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The sweep is only allowed to report success when it knows it reached the end, and it decides
    /// that from the provider's own page count:
    /// </para>
    /// <list type="bullet">
    /// <item>
    /// The provider says how many pages there are, and the sweep read the last of them. Done.
    /// </item>
    /// <item>
    /// A page comes back with no usable jobs while the provider still claims there are pages. That
    /// does not add up, so the sweep stops and says so. This is the case that matters: a page of
    /// fifty entries the mapper refused looks exactly like the end of the catalogue, and treating
    /// it as the end would close every job the round never got to.
    /// </item>
    /// <item>
    /// A page comes back empty and the provider claims no pages at all. That is a genuinely empty
    /// catalogue, so the sweep is complete — and the close that follows is correct, because every
    /// job really is gone.
    /// </item>
    /// </list>
    /// </remarks>
    private async Task<Sweep> SweepAsync(DateTimeOffset startedAt, CancellationToken cancellationToken)
    {
        var sweep = new Sweep();

        for (var page = 1; page <= RebaseJobQuery.MaxPage; page++)
        {
            var result = await _source
                .GetJobsAsync(new RebaseJobQuery { Page = page }, cancellationToken)
                .ConfigureAwait(false);

            if (result.Page is not { } fetched)
            {
                return sweep with
                {
                    Error = result.Outcome.ToString(),
                    RetryAfter = result.RetryAfter,
                };
            }

            sweep = sweep with { Rejected = sweep.Rejected + fetched.Rejected };

            if (fetched.Jobs.Count == 0)
            {
                return fetched.Pages <= 0
                    ? sweep
                    : sweep with { Error = IncompleteSweepError };
            }

            var counts = await _jobs
                .UpsertAsync(fetched.Jobs, startedAt, cancellationToken)
                .ConfigureAwait(false);

            sweep = sweep with
            {
                Created = sweep.Created + counts.Created,
                Updated = sweep.Updated + counts.Updated,
                PagesRead = page,
            };

            if (fetched.Pages > 0 && page >= fetched.Pages)
            {
                return sweep;
            }
        }

        // Past the largest page the API accepts without ever being told this was the last one.
        // Either the catalogue grew beyond what this client can read, or the paging is wrong;
        // either way the round has not seen everything and must not close anything.
        return sweep with { Error = IncompleteSweepError };
    }

    private async Task<CatalogSyncReport> FailAsync(
        SyncRun run,
        string error,
        Sweep sweep,
        TimeSpan? retryAfter,
        CancellationToken cancellationToken)
    {
        var counts = sweep.ToCounts(closed: 0);

        run.Fail(error, counts, _time.GetUtcNow());

        await _runs.SaveAsync(run, cancellationToken).ConfigureAwait(false);

        return new CatalogSyncReport
        {
            RunId = run.Id,
            Status = SyncRunStatus.Failed,
            Counts = counts,
            Error = error,
            RetryAfter = retryAfter,
        };
    }

    /// <summary>Running totals for one sweep.</summary>
    private readonly record struct Sweep
    {
        public int Created { get; init; }

        public int Updated { get; init; }

        public int PagesRead { get; init; }

        public int Rejected { get; init; }

        /// <summary>Set when the sweep could not finish. Null means it reached the end.</summary>
        public string? Error { get; init; }

        public TimeSpan? RetryAfter { get; init; }

        public SyncRunCounts ToCounts(int closed) =>
            new(Created, Updated, closed, PagesRead, Rejected);
    }
}
