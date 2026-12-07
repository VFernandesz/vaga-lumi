using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Catalog;
using Vaga.Lumi.Domain.Catalog;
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
    public async Task<int> RunPassAsync(CancellationToken cancellationToken)
    {
        await using var held = await _lock.TryAcquireAsync(cancellationToken).ConfigureAwait(false);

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
                return rounds;
            }

            // The round failed and said why in the log. Another credential might belong to an
            // account that still has access, and trying it costs a call rather than half a day of
            // a stale catalogue.
            LogTryingAnotherCredential(_logger);
        }

        return rounds;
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
