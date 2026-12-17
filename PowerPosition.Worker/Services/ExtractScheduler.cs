using Microsoft.Extensions.Options;
using PowerPosition.Worker.Configuration;
using PowerPosition.Worker.Domain;

namespace PowerPosition.Worker.Services;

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
        logger.LogInformation("Extracting every {Interval} to {OutputFolder}", interval, Path.GetFullPath(options.Value.OutputFolder));

        var running = new List<Task>();
        // R6: PeriodicTimer keeps a fixed rate, so the time an extract takes does not shift later ticks.
        using var timer = new PeriodicTimer(interval, timeProvider);
        try
        {
            do // R8: the first extract runs at start, before the first tick
            {
                var extractTime = timeProvider.GetUtcNow();
                running.RemoveAll(task => task.IsCompleted);
                // R7: not awaited, so a slow or retrying extract never delays or skips the next one.
                running.Add(RunExtractAsync(extractTime, nextExtractDue: extractTime + interval, stoppingToken));
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }

        // On stop, in-flight attempts may finish while retrying extracts stop immediately.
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
