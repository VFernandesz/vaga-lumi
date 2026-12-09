using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Catalog;
using Vaga.Lumi.Application.Matching;
using Vaga.Lumi.Domain.Catalog;
using Vaga.Lumi.Domain.Matching;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.Infrastructure.Catalog;

/// <summary>
/// One pass of the scheduled sync: take the lock, then sync the catalogue with the first credential
/// that works.
/// </summary>
/// <remarks>
/// <para>
/// Separate from the service that decides when to run, so the two can be tested apart: this class
/// has no clock and no loop, and reaching the end of it is the whole behaviour. The scheduler that
/// calls it has no database and no users.
/// </para>
/// <para>
/// One round per pass, not one per account. The catalogue is shared — it is the provider's, not a
/// user's — so a second round would re-read the same pages for the same rows and spend another
/// account's share of sixty calls a minute to learn nothing. What the other credentials are for is
/// failure: a token that has been revoked makes the round fail, and the pass moves on to the next
/// one rather than leaving the catalogue stale until somebody notices.
/// </para>
/// <para>
/// Which means the first account in the order pays for the sync while the others idle, and the
/// order is stable, so it is the same account every time. That is the right trade for an instance
/// that is normally one person's: spending one token twice a day is cheaper for everybody than
/// spending every token twice a day.
/// </para>
/// </remarks>
internal sealed partial class CatalogSyncRunner
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ISyncLock _lock;
    private readonly ILogger<CatalogSyncRunner> _logger;

    public CatalogSyncRunner(
        IServiceScopeFactory scopes,
        ISyncLock syncLock,
        ILogger<CatalogSyncRunner> logger)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(syncLock);
        ArgumentNullException.ThrowIfNull(logger);

        _scopes = scopes;
        _lock = syncLock;
        _logger = logger;
    }

    /// <summary>
    /// Syncs the catalogue, trying each stored credential in turn until a round succeeds.
    /// </summary>
    /// <returns>
    /// How many rounds ran. Zero when another instance held the lock or nobody has a token; one
    /// when the first credential worked, which is the ordinary case.
    /// </returns>
    /// <remarks>
    /// A successful round is followed by a recalculation of everybody's scores, inside the same
    /// lock. The catalogue the scores were computed against has just changed, and a stored score
    /// that no longer matches the job beside it is the one failure this feature cannot show.
    /// </remarks>
    public async Task<int> RunPassAsync(CancellationToken cancellationToken)
    {
        await using var held = await _lock
            .TryAcquireAsync(SyncLockName.Catalog, cancellationToken)
            .ConfigureAwait(false);

        if (held is null)
        {
            // Not an error and not worth retrying: the instance holding the lock is doing this work.
            LogLockHeldElsewhere(_logger);

            return 0;
        }

        var users = await ListTargetsAsync(cancellationToken).ConfigureAwait(false);

        if (users.Count == 0)
        {
            LogNoTargets(_logger);

            return 0;
        }

        LogStarting(_logger, users.Count);

        var rounds = 0;

        foreach (var userId in users)
        {
            cancellationToken.ThrowIfCancellationRequested();

            rounds++;

            if (await RunOneAsync(userId, cancellationToken).ConfigureAwait(false))
            {
                await RescoreAsync(cancellationToken).ConfigureAwait(false);

                return rounds;
            }

            // The round failed and said why in the log. Another credential might belong to an
            // account that still has access, and trying it costs a call rather than half a day of
            // a stale catalogue.
            LogTryingAnotherCredential(_logger);
        }

        return rounds;
    }

    /// <summary>
    /// Recomputes every profiled user's scores against the catalogue the round just refreshed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Unconditional after a successful round, rather than skipped when the round changed nothing.
    /// The gate looks obvious and is wrong: a profile saved while this process was down, and above
    /// all a change to <see cref="JobScorer.Version"/>, leave every stored score stale with
    /// nothing in the catalogue to announce it. A pass that finds nothing to do says so in one
    /// line and costs a read.
    /// </para>
    /// <para>
    /// Everybody with a profile, not only the account whose credential paid for the round. The
    /// catalogue is shared, so one person's sync refreshes the jobs that everyone else's scores
    /// were computed from.
    /// </para>
    /// <para>
    /// A failure here is logged and swallowed. The catalogue is already updated and the sync
    /// succeeded, so failing the pass would misreport what happened; the recalculation is
    /// idempotent and the next pass — or the user's next profile save — does it again.
    /// </para>
    /// </remarks>
    private async Task RescoreAsync(CancellationToken cancellationToken)
    {
        var users = await ListProfiledAsync(cancellationToken).ConfigureAwait(false);

        if (users.Count == 0)
        {
            LogNoProfiles(_logger);

            return;
        }

        foreach (var userId in users)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var report = await RescoreOneAsync(userId, cancellationToken).ConfigureAwait(false);

                LogRescored(
                    _logger,
                    report.JobsScored,
                    report.Created,
                    report.Updated,
                    report.Unchanged);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException
                && !(exception is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                // Per user, so one broken profile does not cost everybody else their scores. The
                // exception is logged whole through the formatter that masks sensitive values.
                LogRescoreFailed(_logger, exception);
            }
        }
    }

    private async Task<MatchRecalculationReport> RescoreOneAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        // A scope per user, settled before anything is resolved from it — the same rule as the
        // sync round itself, and for the same reason: the context, the profile and the global query
        // filter all read the identity from this scope.
        await using var scope = _scopes.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<WorkerCurrentUser>().Become(userId);

        return await scope.ServiceProvider
            .GetRequiredService<JobMatcher>()
            .RecalculateAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<Guid>> ListProfiledAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();

        return await scope.ServiceProvider
            .GetRequiredService<ICatalogSyncTargets>()
            .ListProfiledUserIdsAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<Guid>> ListTargetsAsync(CancellationToken cancellationToken)
    {
        // Its own scope, with no identity set. This is the one question that cannot be asked from
        // inside a per-user scope, and the scope is closed before any of them is opened.
        await using var scope = _scopes.CreateAsyncScope();

        return await scope.ServiceProvider
            .GetRequiredService<ICatalogSyncTargets>()
            .ListUserIdsAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <returns>Whether the round succeeded.</returns>
    private async Task<bool> RunOneAsync(Guid userId, CancellationToken cancellationToken)
    {
        // A scope per user, declared before anything is resolved from it: the context, the
        // credential lookup and the global query filter all read the identity from this scope, so
        // it has to be settled before the first of them exists.
        await using var scope = _scopes.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<WorkerCurrentUser>().Become(userId);

        var report = await scope.ServiceProvider
            .GetRequiredService<CatalogSynchronizer>()
            .RunAsync(cancellationToken)
            .ConfigureAwait(false);

        if (report.IsSuccess)
        {
            LogRoundSucceeded(
                _logger,
                report.RunId,
                report.Counts.Created,
                report.Counts.Updated,
                report.Counts.Closed,
                report.Counts.PagesRead,
                report.Counts.Rejected);

            return true;
        }

        LogRoundFailed(_logger, report.RunId, report.Status, report.Error, report.RetryAfter);

        return false;
    }

    [LoggerMessage(
        EventId = 1401,
        Level = LogLevel.Information,
        Message = "Another instance is running the catalogue sync; skipping this slot.")]
    private static partial void LogLockHeldElsewhere(ILogger logger);

    [LoggerMessage(
        EventId = 1402,
        Level = LogLevel.Information,
        Message = "No stored Rebase credential, so there is no catalogue to sync.")]
    private static partial void LogNoTargets(ILogger logger);

    [LoggerMessage(
        EventId = 1403,
        Level = LogLevel.Information,
        Message = "Starting a catalogue sync; {Accounts} account(s) have a credential to try.")]
    private static partial void LogStarting(ILogger logger, int accounts);

    [LoggerMessage(
        EventId = 1411,
        Level = LogLevel.Information,
        Message = "Trying the next stored credential.")]
    private static partial void LogTryingAnotherCredential(ILogger logger);

    [LoggerMessage(
        EventId = 1406,
        Level = LogLevel.Information,
        Message = "Nobody has saved a profile, so there is nothing to score.")]
    private static partial void LogNoProfiles(ILogger logger);

    /// <remarks>
    /// No user id in the message. Which account was scored is not information this log needs, and
    /// an id is a step towards a log that identifies people.
    /// </remarks>
    [LoggerMessage(
        EventId = 1407,
        Level = LogLevel.Information,
        Message = "Scored {Jobs} job(s) for one profile: {Created} new, {Updated} changed, "
            + "{Unchanged} unchanged.")]
    private static partial void LogRescored(
        ILogger logger,
        int jobs,
        int created,
        int updated,
        int unchanged);

    [LoggerMessage(
        EventId = 1408,
        Level = LogLevel.Warning,
        Message = "Recalculating one profile's scores failed; the catalogue sync itself succeeded.")]
    private static partial void LogRescoreFailed(ILogger logger, Exception exception);

    [LoggerMessage(
        EventId = 1404,
        Level = LogLevel.Information,
        Message = "Sync round {RunId} finished: {Created} created, {Updated} updated, {Closed} "
            + "closed over {PagesRead} page(s), {Rejected} entries refused.")]
    private static partial void LogRoundSucceeded(
        ILogger logger,
        Guid runId,
        int created,
        int updated,
        int closed,
        int pagesRead,
        int rejected);

    /// <remarks>
    /// The only one of these that takes a string, and the value is safe to log because it is not
    /// free text: <see cref="CatalogSyncReport.Error"/> is an outcome or exception type name picked
    /// from this solution's own enums, never a message from the provider.
    /// </remarks>
    [LoggerMessage(
        EventId = 1405,
        Level = LogLevel.Warning,
        Message = "Sync round {RunId} ended as {Status} ({Reason}); retry hint {RetryAfter}.")]
    private static partial void LogRoundFailed(
        ILogger logger,
        Guid runId,
        SyncRunStatus status,
        string? reason,
        TimeSpan? retryAfter);
}
