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
    // Cancelled only when the host shutdown timeout runs out: a stop lets running extracts finish first.
    private readonly CancellationTokenSource _abortExtracts = new();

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
                running.Add(RunExtractAsync(extractTime, extractTime + interval, _abortExtracts.Token));
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }

        running.RemoveAll(task => task.IsCompleted);
        if (running.Count > 0)
            logger.LogInformation("Stopping: waiting for {Count} running extract(s) to finish", running.Count);
        await Task.WhenAll(running);
    }

    private async Task RunExtractAsync(DateTimeOffset extractTime, DateTimeOffset nextExtractDue, CancellationToken abortToken)
    {
        await Task.Yield(); // let the loop go back to the timer at once
        try
        {
            await extractor.RunAsync(extractTime, nextExtractDue, abortToken);
        }
        catch (OperationCanceledException) when (abortToken.IsCancellationRequested)
        {
            logger.LogError("Extract scheduled at {ExtractTime} was aborted: shutdown timeout reached before it finished", extractTime);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Extract scheduled at {ExtractTime} failed unexpectedly", extractTime);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Returns when ExecuteAsync (and so every running extract) is done, or when the shutdown timeout runs out.
            await base.StopAsync(cancellationToken);
        }
        finally
        {
            if (cancellationToken.IsCancellationRequested)
                await _abortExtracts.CancelAsync();
        }
    }

    public override void Dispose()
    {
        _abortExtracts.Dispose();
        base.Dispose();
    }
}
