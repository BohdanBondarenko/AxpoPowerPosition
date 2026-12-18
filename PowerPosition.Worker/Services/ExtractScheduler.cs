using Microsoft.Extensions.Options;
using PowerPosition.Worker.Configuration;
using PowerPosition.Worker.Domain;

namespace PowerPosition.Worker.Services;

public sealed class ExtractScheduler(
    PositionExtractor extractor,
    TimeProvider timeProvider,
    IOptions<ExtractOptions> options,
    ILogger<ExtractScheduler> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMinutes(options.Value.IntervalMinutes);
        logger.LogInformation("Extracting every {Interval} to {OutputFolder}", interval, Path.GetFullPath(options.Value.OutputFolder));

        var running = new List<Task>();
        using var timer = new PeriodicTimer(interval, timeProvider);
        try
        {
            do
            {
                var extractTime = timeProvider.GetUtcNow();
                running.RemoveAll(task => task.IsCompleted);
                if (running.Count > 0)
                {
                    logger.LogWarning("Starting extract for {ExtractTime} while {Count} previous extract(s) are still running",
                        TradingDay.FormatLondon(extractTime), running.Count);
                }
                // Fire without awaiting so a slow or retrying extract never delays the next tick.
                running.Add(RunExtractAsync(extractTime, nextExtractDue: extractTime + interval, stoppingToken));
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }

        // Let in-flight attempts finish; extracts waiting to retry stop immediately via stoppingToken.
        logger.LogInformation("Stopping; waiting for {Count} running extracts", running.Count(task => !task.IsCompleted));
        await Task.WhenAll(running);
        logger.LogInformation("All extracts finished");
    }

    private async Task RunExtractAsync(DateTimeOffset extractTime, DateTimeOffset nextExtractDue, CancellationToken stoppingToken)
    {
        await Task.Yield(); // let the loop go back to the timer at once
        try
        {
            await extractor.RunAsync(extractTime, nextExtractDue, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogInformation("Extract scheduled at {ExtractTime} stopped retrying on shutdown", TradingDay.FormatLondon(extractTime));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Extract scheduled at {ExtractTime} failed unexpectedly", TradingDay.FormatLondon(extractTime));
        }
    }
}
