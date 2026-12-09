using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Vaga.Lumi.Application.Interests;

namespace Vaga.Lumi.Infrastructure.Interests;

/// <summary>
/// Polls the outbox and runs a delivery pass, for as long as the host lives.
/// </summary>
/// <remarks>
/// <para>
/// A poll rather than a schedule, which is the opposite of what the catalogue sync does and the
/// right choice for the opposite reason: the catalogue changes twice a day at times the provider
/// publishes, while hiding a job is something a person does and then expects to have happened.
/// A poll that finds nothing costs one read of a partial index holding only the backlog.
/// </para>
/// <para>
/// A poll rather than a notification from the API, too. The API and this worker are separate
/// processes, so "tell the worker" would mean a queue or a channel between them — a second piece
/// of infrastructure to run, and one that would still need this loop underneath it for the
/// decisions made while the worker was down.
/// </para>
/// </remarks>
internal sealed partial class InterestDeliveryWorker : BackgroundService
{
    private readonly InterestDeliveryRunner _runner;
    private readonly InterestDeliveryPolicy _policy;
    private readonly TimeProvider _time;
    private readonly ILogger<InterestDeliveryWorker> _logger;

    public InterestDeliveryWorker(
        InterestDeliveryRunner runner,
        InterestDeliveryPolicy policy,
        TimeProvider time,
        ILogger<InterestDeliveryWorker> logger)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);

        _runner = runner;
        _policy = policy;
        _time = time;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_policy.Enabled)
        {
            LogDisabled(_logger);

            return;
        }

        LogPolling(_logger, _policy.PollInterval);

        while (!stoppingToken.IsCancellationRequested)
        {
            await RunAsync(stoppingToken).ConfigureAwait(false);

            try
            {
                await Task.Delay(_policy.PollInterval, _time, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The host is shutting down. Not an error, and nothing to report beyond the stop
                // the host logs itself.
                return;
            }
        }
    }

    /// <summary>
    /// Runs a pass, surviving whatever it throws.
    /// </summary>
    /// <remarks>
    /// An exception escaping <see cref="ExecuteAsync"/> stops the host — that is the default
    /// <see cref="BackgroundServiceExceptionBehavior"/> — so one bad pass would take the worker
    /// down and with it the catalogue sync sharing the process. A pass is idempotent, so the
    /// honest response to a failure is to record it and wait for the next poll. Everything except
    /// running out of memory: a process in that state is not one to log from and go back to sleep
    /// in.
    /// </remarks>
    private async Task RunAsync(CancellationToken stoppingToken)
    {
        try
        {
            await _runner.RunPassAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            LogStoppedMidPass(_logger);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogPassThrew(_logger, exception);
        }
    }

    [LoggerMessage(
        EventId = 1606,
        Level = LogLevel.Warning,
        Message = "Forwarding hidden jobs to the provider is disabled; decisions stay local.")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(
        EventId = 1607,
        Level = LogLevel.Information,
        Message = "Hidden-job decisions are delivered every {Interval}.")]
    private static partial void LogPolling(ILogger logger, TimeSpan interval);

    [LoggerMessage(
        EventId = 1608,
        Level = LogLevel.Information,
        Message = "The host stopped during a delivery pass; what is left is still due.")]
    private static partial void LogStoppedMidPass(ILogger logger);

    [LoggerMessage(
        EventId = 1609,
        Level = LogLevel.Error,
        Message = "A delivery pass threw. The poll is kept and the next one tries again.")]
    private static partial void LogPassThrew(ILogger logger, Exception exception);
}
