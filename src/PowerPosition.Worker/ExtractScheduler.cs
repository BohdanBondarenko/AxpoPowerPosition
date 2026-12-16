using Microsoft.Extensions.Options;
using PowerPosition.Core;
using PowerPosition.Core.Domain;

namespace PowerPosition.Worker;

/// <summary>
/// Runs an extract on start and then every <see cref="ExtractOptions.IntervalMinutes"/>.
/// Extracts are started without awaiting them, so a slow or retrying extract never delays the next one.
/// They share no state (each has its own time, data, PowerService and file), so overlapping is safe.
/// </summary>
public sealed class ExtractScheduler(
    PositionExtractor extractor,
    TimeProvider timeProvider,
    IOptions<ExtractOptions> options,
    ILogger<ExtractScheduler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMinutes(options.Value.IntervalMinutes);
        // Touching TradingDay.London here makes a missing time zone fail at start, not in every extract.
        logger.LogInformation("Extracting every {Interval} to {OutputFolder}, trading day in time zone {TimeZone}",
            interval, Path.GetFullPath(options.Value.OutputFolder), TradingDay.London.Id);

        var running = new List<Task>();
        // PeriodicTimer keeps a fixed rate: the time an extract takes does not shift later ticks.
        using var timer = new PeriodicTimer(interval, timeProvider);
        try
        {
            do
            {
                var extractTime = timeProvider.GetUtcNow();
                running.RemoveAll(task => task.IsCompleted);
                running.Add(RunExtractAsync(extractTime, extractTime + interval, stoppingToken));
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }

        await Task.WhenAll(running);
    }

    private async Task RunExtractAsync(DateTimeOffset extractTime, DateTimeOffset deadline, CancellationToken stoppingToken)
    {
        await Task.Yield(); // let the loop go back to the timer at once
        try
        {
            await extractor.RunAsync(extractTime, deadline, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogWarning("Extract scheduled at {ExtractTime} was cancelled by shutdown", extractTime);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Extract scheduled at {ExtractTime} failed unexpectedly", extractTime);
        }
    }
}
