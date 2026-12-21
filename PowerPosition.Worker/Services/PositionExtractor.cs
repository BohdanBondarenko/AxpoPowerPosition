using System.Globalization;
using Microsoft.Extensions.Options;
using PowerPosition.Worker.Configuration;
using PowerPosition.Worker.Domain;

namespace PowerPosition.Worker.Services;

public sealed class PositionExtractor(
    ITradeSource tradeSource,
    IPositionWriter positionWriter,
    TimeProvider timeProvider,
    IOptions<RetryOptions> retryOptions,
    ILogger<PositionExtractor> logger)
{
    public async Task<bool> RunAsync(DateTimeOffset extractTime, DateTimeOffset nextExtractDue, CancellationToken stoppingToken)
    {
        // The trading date is fixed by the scheduled time, so a retry after 23:00 still reports the same day.
        var tradingDate = TradingDay.For(extractTime);
        var localTime = TimeZoneInfo.ConvertTime(extractTime, TradingDay.London);
        var extractId = string.Create(CultureInfo.InvariantCulture, $"[{localTime:HH:mm:ss}#{Guid.NewGuid().ToString("N")[..4]}]");
        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            // ISO strings in London time, the same clock as the report name; DateTimeOffset would log machine-culture UTC.
            ["ExtractId"] = extractId,
            ["ExtractTime"] = TradingDay.FormatLondon(extractTime),
            ["TradingDate"] = tradingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        });

        var started = timeProvider.GetTimestamp();
        var options = retryOptions.Value;
        var delay = options.InitialDelay;
        var retryDeadline = extractTime + options.MaxRetryWindow < nextExtractDue
            ? extractTime + options.MaxRetryWindow
            : nextExtractDue;

        // Retry until the earlier of MaxRetryWindow (keeps data timely) or nextExtractDue (newer tick replaces this one).
        for (var attempt = 1; ; attempt++)
        {
            stoppingToken.ThrowIfCancellationRequested();

            try
            {
                await ExtractOnceAsync(extractTime, tradingDate, attempt, started);
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                if (stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning("Extract attempt {Attempt} failed during shutdown ({ErrorType}): {Error}; skipping further retries",
                        attempt, ex.GetType().Name, ex.Message);
                    return false;
                }

                if (timeProvider.GetUtcNow() + delay >= retryDeadline)
                {
                    logger.LogError(ex, "Extract failed on attempt {Attempt}; giving up because retry deadline {RetryDeadline} was reached",
                        attempt, TradingDay.FormatLondon(retryDeadline));
                    return false;
                }

                logger.LogWarning("Extract attempt {Attempt} failed ({ErrorType}): {Error}; retrying in {Delay}",
                    attempt, ex.GetType().Name, ex.Message, delay);
                await Task.Delay(delay, timeProvider, stoppingToken);
                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, options.MaxDelay.Ticks));
            }
        }
    }

    private async Task ExtractOnceAsync(DateTimeOffset extractTime, DateOnly tradingDate, int attempt, long started)
    {
        // Do not cancel an in-flight fetch/write on shutdown so a report already underway can finish cleanly.
        var fetchTask = tradeSource.GetTradesAsync(tradingDate, CancellationToken.None);
        IReadOnlyList<Trade> trades;
        try
        {
            trades = await fetchTask.WaitAsync(retryOptions.Value.AttemptTimeout, timeProvider);
        }
        catch (TimeoutException)
        {
            // Observe any late exception on the abandoned task so GC never raises UnobservedTaskException.
            _ = fetchTask.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            throw;
        }
        var position = PositionAggregator.Aggregate(tradingDate, trades);
        var path = await positionWriter.WriteAsync(extractTime, position, CancellationToken.None);

        logger.LogInformation(
            "Extract written to {Path}: {TradeCount} trades, {PeriodCount} periods, attempt {Attempt}, took {Elapsed}",
            path, trades.Count, position.Count, attempt, timeProvider.GetElapsedTime(started));
    }
}
