using System.Globalization;
using Microsoft.Extensions.Options;
using PowerPosition.Worker.Configuration;
using PowerPosition.Worker.Domain;

namespace PowerPosition.Worker.Services;

/// <summary>
/// One extract: request the trades of the trading day, aggregate them and write the report.
/// Failed attempts are retried with exponential backoff until success, shutdown, or the next extract is due.
/// </summary>
public sealed class PositionExtractor(
    ITradeSource tradeSource,
    IPositionWriter positionWriter,
    TimeProvider timeProvider,
    IOptions<RetryOptions> retryOptions,
    ILogger<PositionExtractor> logger)
{
    /// <returns><c>true</c> when the report was written, <c>false</c> when it gave up.</returns>
    public async Task<bool> RunAsync(DateTimeOffset extractTime, DateTimeOffset nextExtractDue, CancellationToken stoppingToken)
    {
        // The trading date is fixed by the scheduled time, so a retry after 23:00 still reports the same day.
        var tradingDate = TradingDay.For(extractTime);
        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            // ISO strings in London time, the same clock as the report name; DateTimeOffset would log machine-culture UTC.
            ["ExtractTime"] = TradingDay.FormatLondon(extractTime),
            ["TradingDate"] = tradingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        });

        var started = timeProvider.GetTimestamp();
        var options = retryOptions.Value;
        var delay = options.InitialDelay;

        // R7: retry until the next extract is due; from then on its newer data replaces this report.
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
                    logger.LogWarning("Extract attempt {Attempt} failed during shutdown: {Error}; skipping further retries",
                        attempt, ex.Message);
                    return false;
                }

                if (timeProvider.GetUtcNow() + delay >= nextExtractDue)
                {
                    logger.LogError(ex, "Extract failed on attempt {Attempt}; giving up because the next extract is due at {NextExtractDue}",
                        attempt, TradingDay.FormatLondon(nextExtractDue));
                    return false;
                }

                // Message only: the full exception is logged once, when the extract gives up.
                logger.LogWarning("Extract attempt {Attempt} failed: {Error}; retrying in {Delay}", attempt, ex.Message, delay);
                await Task.Delay(delay, timeProvider, stoppingToken);
                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, options.MaxDelay.Ticks));
            }
        }
    }

    private async Task ExtractOnceAsync(DateTimeOffset extractTime, DateOnly tradingDate, int attempt, long started)
    {
        // Do not cancel an in-flight fetch/write on shutdown so a report already underway can finish cleanly.
        var trades = await tradeSource.GetTradesAsync(tradingDate, CancellationToken.None)         // trading system
            .WaitAsync(retryOptions.Value.AttemptTimeout, timeProvider);
        var position = PositionAggregator.Aggregate(tradingDate, trades);                          // R2: per hour, London time
        var path = await positionWriter.WriteAsync(extractTime, position, CancellationToken.None); // R3, R4: CSV file

        logger.LogInformation(
            "Extract written to {Path}: {TradeCount} trades, {PeriodCount} periods, attempt {Attempt}, took {Elapsed}",
            path, trades.Count, position.Count, attempt, timeProvider.GetElapsedTime(started));
    }
}
