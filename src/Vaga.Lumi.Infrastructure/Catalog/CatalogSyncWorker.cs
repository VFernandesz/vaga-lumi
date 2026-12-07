using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Vaga.Lumi.Application.Catalog;

namespace Vaga.Lumi.Infrastructure.Catalog;

/// <summary>
/// Waits for the next slot and runs a sync pass, twice a day, for as long as the host lives.
/// </summary>
/// <remarks>
/// <para>
/// Deliberately the thinnest part of this feature. When to run is <see cref="SyncSchedule"/>, what
/// to run is <see cref="CatalogSyncRunner"/>, and both are tested without a host; what is left here
/// is a wait and a call. No Hangfire, no Quartz: a schedule of two fixed times needs neither a job
/// store nor a dashboard, and the distributed part of the problem — two instances, one round — is
/// already solved by a lock in the database both of them share.
/// </para>
/// <para>
/// It lives in the infrastructure layer rather than in the worker's entry point, which keeps the
/// entry point to composition and lets the integration tests drive the real service against a real
/// database instead of a copy of it.
/// </para>
/// </remarks>
internal sealed partial class CatalogSyncWorker : BackgroundService
{
    private readonly CatalogSyncRunner _runner;
    private readonly IOptions<SyncOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<CatalogSyncWorker> _logger;

    public CatalogSyncWorker(
        CatalogSyncRunner runner,
        IOptions<SyncOptions> options,
        TimeProvider time,
        ILogger<CatalogSyncWorker> logger)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);

        _runner = runner;
        _options = options;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = _options.Value;

        if (!options.Enabled)
        {
            LogDisabled(_logger);

            return;
        }

        var times = options.ResolveTimes();

        LogScheduled(_logger, times.Count);

        if (options.RunOnStartup)
        {
            await RunAsync(stoppingToken).ConfigureAwait(false);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var now = _time.GetUtcNow();
            var next = SyncSchedule.Next(now, times);

            LogWaiting(_logger, next);

            try
            {
                await Task.Delay(next - now, _time, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The host is shutting down. Not an error, and nothing to report beyond the stop
                // the host logs itself.
                return;
            }

            await RunAsync(stoppingToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Runs a pass, surviving whatever it throws.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An exception escaping <see cref="ExecuteAsync"/> stops the host — that is the default
    /// <see cref="BackgroundServiceExceptionBehavior"/> — so a single bad round would take the
    /// worker down until something restarted it, and the next slot would never come. A round is
    /// idempotent, so the honest response to a failure is to record it and wait for the next one.
    /// The exception is logged through the formatter that masks sensitive values, which is why it
    /// can be logged whole rather than reduced to its type name.
    /// </para>
    /// <para>
    /// Everything except running out of memory. A process in that state is not one to log from and
    /// go back to sleep in for twelve hours; letting it end is what gets it restarted by the
    /// container runtime, which is the only recovery available.
    /// </para>
    /// </remarks>
    private async Task RunAsync(CancellationToken stoppingToken)
    {
        try
        {
            await _runner.RunPassAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            LogStoppedMidRound(_logger);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogRoundThrew(_logger, exception);
        }
    }

    [LoggerMessage(
        EventId = 1406,
        Level = LogLevel.Warning,
        Message = "The scheduled catalogue sync is disabled; the worker is idle.")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(
        EventId = 1407,
        Level = LogLevel.Information,
        Message = "The catalogue sync is scheduled for {Slots} time(s) a day, in UTC.")]
    private static partial void LogScheduled(ILogger logger, int slots);

    [LoggerMessage(
        EventId = 1408,
        Level = LogLevel.Information,
        Message = "The next catalogue sync is due at {DueAt:O}.")]
    private static partial void LogWaiting(ILogger logger, DateTimeOffset dueAt);

    [LoggerMessage(
        EventId = 1409,
        Level = LogLevel.Information,
        Message = "The host stopped while a sync round was running; it will resume at the next slot.")]
    private static partial void LogStoppedMidRound(ILogger logger);

    [LoggerMessage(
        EventId = 1410,
        Level = LogLevel.Error,
        Message = "A sync round threw. The schedule is kept and the next slot will try again.")]
    private static partial void LogRoundThrew(ILogger logger, Exception exception);
}
