using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Vaga.Lumi.Application.Tailoring;

namespace Vaga.Lumi.Infrastructure.Tailoring;

/// <summary>
/// Polls the tailoring backlog and runs a pass, for as long as the host lives.
/// </summary>
/// <remarks>
/// A poll, for the reasons <see cref="Interests.InterestDeliveryWorker"/> gives: somebody pressed a
/// button and is watching for the PDF, and the API and the worker are separate processes with
/// nothing between them but the database. An idle poll reads a partial index holding only the
/// pending rows.
/// </remarks>
internal sealed partial class TailoringWorker : BackgroundService
{
    private readonly TailoringRunner _runner;
    private readonly TailoringPolicy _policy;
    private readonly TimeProvider _time;
    private readonly ILogger<TailoringWorker> _logger;

    public TailoringWorker(
        TailoringRunner runner,
        TailoringPolicy policy,
        TimeProvider time,
        ILogger<TailoringWorker> logger)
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
                return;
            }
        }
    }

    /// <summary>
    /// Runs a pass, surviving whatever it throws — an escaping exception would stop the host and
    /// the catalogue sync with it. A pass is idempotent, so the next poll is the retry.
    /// </summary>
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
        EventId = 1705,
        Level = LogLevel.Warning,
        Message = "Drawing tailored résumés is disabled; requests stay pending.")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(
        EventId = 1706,
        Level = LogLevel.Information,
        Message = "Tailored résumés are drawn every {Interval}.")]
    private static partial void LogPolling(ILogger logger, TimeSpan interval);

    [LoggerMessage(
        EventId = 1707,
        Level = LogLevel.Information,
        Message = "The host stopped during a tailoring pass; what is left is still pending.")]
    private static partial void LogStoppedMidPass(ILogger logger);

    [LoggerMessage(
        EventId = 1708,
        Level = LogLevel.Error,
        Message = "A tailoring pass threw. The poll is kept and the next one tries again.")]
    private static partial void LogPassThrew(ILogger logger, Exception exception);
}
