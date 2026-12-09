using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Interests;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.Infrastructure.Interests;

/// <summary>
/// One pass of the outbox: take the lock, then deliver for each account that has something
/// waiting.
/// </summary>
/// <remarks>
/// <para>
/// Separate from the service that decides when to run, so the two can be tested apart — the same
/// split <see cref="Catalog.CatalogSyncRunner"/> makes, and for the same reason: this class has no
/// clock of its own and no loop, and reaching the end of it is the whole behaviour.
/// </para>
/// <para>
/// One pass per account, unlike the catalogue's one round for everybody. The catalogue is shared
/// and a second round would re-read the same pages; a hidden list is not shared at all. Each
/// account's decisions have to go out under that account's own token, so an account is skipped
/// only when it has nothing waiting.
/// </para>
/// </remarks>
internal sealed partial class InterestDeliveryRunner
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ISyncLock _lock;
    private readonly ILogger<InterestDeliveryRunner> _logger;

    public InterestDeliveryRunner(
        IServiceScopeFactory scopes,
        ISyncLock syncLock,
        ILogger<InterestDeliveryRunner> logger)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(syncLock);
        ArgumentNullException.ThrowIfNull(logger);

        _scopes = scopes;
        _lock = syncLock;
        _logger = logger;
    }

    /// <summary>
    /// Delivers what is due, for every account that has something due.
    /// </summary>
    /// <returns>
    /// How many accounts were visited. Zero when another instance held the lock or nobody has
    /// anything waiting, which is the ordinary answer and costs one indexed read.
    /// </returns>
    public async Task<int> RunPassAsync(CancellationToken cancellationToken)
    {
        await using var held = await _lock
            .TryAcquireAsync(SyncLockName.InterestDelivery, cancellationToken)
            .ConfigureAwait(false);

        if (held is null)
        {
            // Not an error and not worth waiting for: the instance holding it is doing this work,
            // and what it does not finish is still due when the next poll comes round.
            LogLockHeldElsewhere(_logger);

            return 0;
        }

        var users = await ListTargetsAsync(cancellationToken).ConfigureAwait(false);

        if (users.Count == 0)
        {
            return 0;
        }

        LogStarting(_logger, users.Count);

        var visited = 0;

        foreach (var userId in users)
        {
            cancellationToken.ThrowIfCancellationRequested();

            visited++;

            try
            {
                var report = await DeliverOneAsync(userId, cancellationToken).ConfigureAwait(false);

                LogPass(
                    _logger,
                    report.Delivered,
                    report.Retrying,
                    report.Deferred,
                    report.GaveUp);

                if (report.GaveUp > 0)
                {
                    // Loud on purpose, and separately from the line above. This is the one figure
                    // that means a decision somebody made is not going to reach the provider
                    // without a person getting involved.
                    LogGaveUp(_logger, report.GaveUp);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException
                && !(exception is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                // Per account, so one broken credential or one unlucky save does not cost everybody
                // else their deliveries. The exception is logged whole through the formatter that
                // masks sensitive values.
                LogAccountFailed(_logger, exception);
            }
        }

        return visited;
    }

    private async Task<InterestDeliveryReport> DeliverOneAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        // A scope per user, settled before anything is resolved from it — the same rule the sync
        // round follows: the context, the credential and the global query filter all read the
        // identity from this scope, so it has to be decided before the first of them exists.
        await using var scope = _scopes.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<WorkerCurrentUser>().Become(userId);

        return await scope.ServiceProvider
            .GetRequiredService<InterestDispatcher>()
            .DeliverAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<Guid>> ListTargetsAsync(CancellationToken cancellationToken)
    {
        // Its own scope, with no identity set. This is the one question that cannot be asked from
        // inside a per-user scope, and the scope is closed before any of them is opened.
        await using var scope = _scopes.CreateAsyncScope();

        return await scope.ServiceProvider
            .GetRequiredService<IInterestOutboxTargets>()
            .ListUserIdsWithDueDeliveriesAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    [LoggerMessage(
        EventId = 1601,
        Level = LogLevel.Debug,
        Message = "Another instance is delivering hidden-job decisions; skipping this poll.")]
    private static partial void LogLockHeldElsewhere(ILogger logger);

    [LoggerMessage(
        EventId = 1602,
        Level = LogLevel.Information,
        Message = "Delivering hidden-job decisions for {Accounts} account(s).")]
    private static partial void LogStarting(ILogger logger, int accounts);

    /// <remarks>
    /// No user id and no slug. Which account hid which job is a statement about somebody's job
    /// search, and counts answer every operational question this line exists for.
    /// </remarks>
    [LoggerMessage(
        EventId = 1603,
        Level = LogLevel.Information,
        Message = "One account's outbox: {Delivered} delivered, {Retrying} to retry, "
            + "{Deferred} put off, {GaveUp} abandoned.")]
    private static partial void LogPass(
        ILogger logger,
        int delivered,
        int retrying,
        int deferred,
        int gaveUp);

    [LoggerMessage(
        EventId = 1604,
        Level = LogLevel.Warning,
        Message = "{Count} hidden-job decision(s) will not be retried. The provider still shows "
            + "them as they were before.")]
    private static partial void LogGaveUp(ILogger logger, int count);

    [LoggerMessage(
        EventId = 1605,
        Level = LogLevel.Error,
        Message = "Delivering one account's hidden-job decisions threw; the next poll tries again.")]
    private static partial void LogAccountFailed(ILogger logger, Exception exception);
}
