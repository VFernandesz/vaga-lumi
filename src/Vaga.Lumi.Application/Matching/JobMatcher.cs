using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Domain.Matching;

namespace Vaga.Lumi.Application.Matching;

/// <summary>
/// Scores every job against the current user's profile and stores what changed.
/// </summary>
/// <remarks>
/// <para>
/// Runs for one user, the one the scope was opened for. The catalogue is shared, so a pass over
/// several accounts reads the same jobs again for each — which is the right shape anyway, because
/// what it writes is per-user and the read is the cheap half.
/// </para>
/// <para>
/// Every job, every time, rather than only the jobs a sync round touched. Two reasons, and the
/// second is the one that matters: a changed profile re-scores jobs the catalogue never touched,
/// and a changed <see cref="JobScorer.Version"/> re-scores all of them. Tracking which rows need
/// which recalculation would be a second rule to keep in step with the first, and getting it wrong
/// leaves a wrong score on screen — the failure this whole feature is written to avoid.
/// </para>
/// <para>
/// No logger, by design, and no clock beyond the one timestamp it writes.
/// </para>
/// </remarks>
public sealed class JobMatcher
{
    /// <summary>
    /// How many jobs are read and scored at a time.
    /// </summary>
    /// <remarks>
    /// A bound on memory, not a performance tuning knob: the whole catalogue in one list would be
    /// every advert's Markdown in memory at once, and the adverts are allowed to be 200 kB each.
    /// </remarks>
    public const int BatchSize = 200;

    private readonly IProfileStore _profiles;
    private readonly IJobCatalogStore _jobs;
    private readonly IJobMatchStore _matches;
    private readonly TimeProvider _time;

    public JobMatcher(
        IProfileStore profiles,
        IJobCatalogStore jobs,
        IJobMatchStore matches,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(matches);
        ArgumentNullException.ThrowIfNull(time);

        _profiles = profiles;
        _jobs = jobs;
        _matches = matches;
        _time = time;
    }

    /// <summary>
    /// Recalculates the current user's scores for the whole catalogue.
    /// </summary>
    /// <remarks>
    /// Idempotent: running it twice over an unchanged catalogue and an unchanged profile writes
    /// nothing the second time and reports every job as unchanged.
    /// </remarks>
    public async Task<MatchRecalculationReport> RecalculateAsync(CancellationToken cancellationToken)
    {
        var profile = await _profiles.GetAsync(cancellationToken).ConfigureAwait(false);

        if (profile is null)
        {
            return MatchRecalculationReport.NoProfile;
        }

        // One timestamp for the whole recalculation, read once. Per batch, the rows would carry
        // times a few milliseconds apart and "scored in the same pass" would stop being a question
        // the data can answer.
        var computedAt = _time.GetUtcNow();

        var report = new MatchRecalculationReport { HasProfile = true };
        Guid? after = null;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var batch = await _jobs
                .ListBatchAsync(after, BatchSize, cancellationToken)
                .ConfigureAwait(false);

            if (batch.Count == 0)
            {
                return report;
            }

            var scores = new ScoredJob[batch.Count];

            for (var index = 0; index < batch.Count; index++)
            {
                var job = batch[index];
                scores[index] = new ScoredJob(job.Id, JobScorer.Score(job, profile));
            }

            var counts = await _matches
                .UpsertAsync(scores, computedAt, cancellationToken)
                .ConfigureAwait(false);

            report = report with
            {
                JobsScored = report.JobsScored + batch.Count,
                Created = report.Created + counts.Created,
                Updated = report.Updated + counts.Updated,
                Unchanged = report.Unchanged + counts.Unchanged,
            };

            if (batch.Count < BatchSize)
            {
                // A short batch is the end of the table. Asking for one more would be a round trip
                // to learn what this already said.
                return report;
            }

            after = batch[^1].Id;
        }
    }
}
