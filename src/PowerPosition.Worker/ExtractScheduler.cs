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
        // R6: PeriodicTimer keeps a fixed rate, so the time an extract takes does not shift later ticks.
        using var timer = new PeriodicTimer(interval, timeProvider);
        try
        {
            do // R8: the first extract runs at start, before the first tick
            {
                var extractTime = timeProvider.GetUtcNow();
                running.RemoveAll(task => task.IsCompleted);
                // R7: not awaited, so a slow or retrying extract never delays or skips the next one.
                running.Add(RunExtractAsync(extractTime, nextExtractDue: extractTime + interval));
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }

        // On stop, running extracts may finish; the host stops waiting after its shutdown timeout (30 s by default).
        await Task.WhenAll(running);
    }

    private async Task RunExtractAsync(DateTimeOffset extractTime, DateTimeOffset nextExtractDue)
    {
        await Task.Yield(); // let the loop go back to the timer at once
        try
        {
            await extractor.RunAsync(extractTime, nextExtractDue, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Extract scheduled at {ExtractTime} failed unexpectedly", extractTime);
        }
    }
}
