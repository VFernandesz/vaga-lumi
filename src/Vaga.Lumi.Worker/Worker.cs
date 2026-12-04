namespace Vaga.Lumi.Worker;

/// <summary>
/// Placeholder host. The scheduled jobs (catalog sync, match recalculation, resume generation)
/// are added in later phases; this only proves the host starts and shuts down cleanly.
/// </summary>
public sealed partial class Worker(ILogger<Worker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogStarted(logger);
        return Task.CompletedTask;
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        LogStopping(logger);
        await base.StopAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Worker started. No scheduled jobs are registered yet.")]
    private static partial void LogStarted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Worker stopping.")]
    private static partial void LogStopping(ILogger logger);
}
