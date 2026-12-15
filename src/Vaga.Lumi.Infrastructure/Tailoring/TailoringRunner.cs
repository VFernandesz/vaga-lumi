using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Vaga.Lumi.Application.Abstractions;
using Vaga.Lumi.Application.Tailoring;
using Vaga.Lumi.Infrastructure.Persistence;

namespace Vaga.Lumi.Infrastructure.Tailoring;

/// <summary>
/// One pass of the tailoring backlog: take the lock, then generate for each account that has
/// something pending.
/// </summary>
/// <remarks>
/// The same shape as <see cref="Interests.InterestDeliveryRunner"/>, for the same reasons: no clock
/// and no loop of its own, so it can be tested apart from the poll; and a scope per account,
/// declared as that account before anything is resolved, so the query filter reads the right
/// identity for every row the dispatcher touches.
/// </remarks>
internal sealed partial class TailoringRunner
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ISyncLock _lock;
    private readonly ILogger<TailoringRunner> _logger;

    public TailoringRunner(
        IServiceScopeFactory scopes,
        ISyncLock syncLock,
        ILogger<TailoringRunner> logger)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(syncLock);
        ArgumentNullException.ThrowIfNull(logger);

        _scopes = scopes;
        _lock = syncLock;
        _logger = logger;
    }

    /// <summary>
    /// Generates what is pending, for every account that has something pending.
    /// </summary>
    /// <returns>
    /// How many accounts were visited. Zero when another instance held the lock or the backlog is
    /// empty, which is the ordinary answer and costs one read of a partial index.
    /// </returns>
    public async Task<int> RunPassAsync(CancellationToken cancellationToken)
    {
        await using var held = await _lock
            .TryAcquireAsync(SyncLockName.Tailoring, cancellationToken)
            .ConfigureAwait(false);

        if (held is null)
        {
            LogLockHeldElsewhere(_logger);

            return 0;
        }

        var users = await ListTargetsAsync(cancellationToken).ConfigureAwait(false);

        if (users.Count == 0)
        {
            return 0;
        }

        var visited = 0;

        foreach (var userId in users)
        {
            cancellationToken.ThrowIfCancellationRequested();

            visited++;

            try
            {
                var report = await GenerateOneAsync(userId, cancellationToken).ConfigureAwait(false);

                if (!report.IsEmpty)
                {
                    LogPass(_logger, report.Ready, report.Failed);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException
                && !(exception is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                // Per account, so one account's trouble does not hold up everybody else's PDFs.
                // The row stays pending and the next poll tries it again.
                LogAccountFailed(_logger, exception);
            }
        }

        return visited;
    }

    private async Task<TailoringReport> GenerateOneAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<WorkerCurrentUser>().Become(userId);

        return await scope.ServiceProvider
            .GetRequiredService<TailoringDispatcher>()
            .GenerateAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<Guid>> ListTargetsAsync(CancellationToken cancellationToken)
    {
        // Its own scope, with no identity set, closed before any per-user scope is opened.
        await using var scope = _scopes.CreateAsyncScope();

        return await scope.ServiceProvider
            .GetRequiredService<ITailoringTargets>()
            .ListUserIdsWithPendingAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    [LoggerMessage(
        EventId = 1702,
        Level = LogLevel.Debug,
        Message = "Another instance is drawing tailored résumés; skipping this poll.")]
    private static partial void LogLockHeldElsewhere(ILogger logger);

    /// <remarks>
    /// Counts only. Which person tailored a résumé for which job is a statement about their job
    /// search.
    /// </remarks>
    [LoggerMessage(
        EventId = 1703,
        Level = LogLevel.Information,
        Message = "One account's tailored résumés: {Ready} ready, {Failed} failed.")]
    private static partial void LogPass(ILogger logger, int ready, int failed);

    [LoggerMessage(
        EventId = 1704,
        Level = LogLevel.Error,
        Message = "Drawing one account's tailored résumés threw; the next poll tries again.")]
    private static partial void LogAccountFailed(ILogger logger, Exception exception);
}
