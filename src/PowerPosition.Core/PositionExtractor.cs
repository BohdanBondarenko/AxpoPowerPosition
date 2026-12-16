using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PowerPosition.Core.Abstractions;
using PowerPosition.Core.Domain;

namespace PowerPosition.Core;

/// <summary>
/// One extract: request the trades of the trading day, aggregate them and write the report.
/// A failed attempt is retried as a whole until it succeeds or the next extract is due.
/// </summary>
public sealed class PositionExtractor(
    ITradeSource tradeSource,
    IPositionWriter positionWriter,
    TimeProvider timeProvider,
    IOptions<RetryOptions> retryOptions,
    ILogger<PositionExtractor> logger)
{
    /// <returns><c>true</c> when the report was written, <c>false</c> when it gave up because the next extract was due.</returns>
    public async Task<bool> RunAsync(DateTimeOffset extractTime, DateTimeOffset nextExtractDue, CancellationToken cancellationToken)
    {
        // The trading date is fixed by the scheduled time, so a retry after 23:00 still reports the same day.
        var tradingDate = TradingDay.For(extractTime);
        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            // ISO strings in London time, the same clock as the report name; DateTimeOffset would log machine-culture UTC.
            ["ExtractTime"] = LondonTime(extractTime),
            ["TradingDate"] = tradingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        });
        var started = timeProvider.GetTimestamp();

        return await RetryUntilAsync(nextExtractDue, cancellationToken, async attempt =>
        {
            var trades = await tradeSource.GetTradesAsync(tradingDate, cancellationToken)        // trading system
                .WaitAsync(retryOptions.Value.AttemptTimeout, timeProvider, cancellationToken);
            var position = PositionAggregator.Aggregate(tradingDate, trades);                   // R2: per hour, London time
            var path = await positionWriter.WriteAsync(extractTime, position, cancellationToken); // R3, R4: CSV file

            logger.LogInformation(
                "Extract written to {Path}: {TradeCount} trades, {PeriodCount} periods, attempt {Attempt}, took {Elapsed}",
                path, trades.Count, position.Count, attempt, timeProvider.GetElapsedTime(started));
        });
    }

    // R7: retry until the next extract is due; from then on its newer data replaces this report.
    // The pause doubles from InitialDelay up to MaxDelay. See docs/design-decisions.md, D13.
    private async Task<bool> RetryUntilAsync(DateTimeOffset nextExtractDue, CancellationToken cancellationToken, Func<int, Task> attemptAsync)
    {
        var options = retryOptions.Value;
        var delay = options.InitialDelay;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await attemptAsync(attempt);
                return true;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                if (timeProvider.GetUtcNow() + delay >= nextExtractDue)
                {
                    logger.LogError(ex, "Extract failed on attempt {Attempt}; giving up because the next extract is due at {NextExtractDue}",
                        attempt, LondonTime(nextExtractDue));
                    return false;
                }

                // Message only: the full exception is logged once, when the extract gives up.
                logger.LogWarning("Extract attempt {Attempt} failed: {Error}; retrying in {Delay}", attempt, ex.Message, delay);
                await Task.Delay(delay, timeProvider, cancellationToken);
                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, options.MaxDelay.Ticks));
            }
        }
    }

    private static string LondonTime(DateTimeOffset time) =>
        TimeZoneInfo.ConvertTime(time, TradingDay.London).ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
}
