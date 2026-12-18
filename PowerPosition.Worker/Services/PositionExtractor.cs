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

        // Retry until the next extract is due; after that its newer data replaces this report.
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

                if (timeProvider.GetUtcNow() + delay >= nextExtractDue)
                {
                    logger.LogError(ex, "Extract failed on attempt {Attempt}; giving up because the next extract is due at {NextExtractDue}",
                        attempt, TradingDay.FormatLondon(nextExtractDue));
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
        var trades = await tradeSource.GetTradesAsync(tradingDate, CancellationToken.None)
            .WaitAsync(retryOptions.Value.AttemptTimeout, timeProvider);
        var position = PositionAggregator.Aggregate(tradingDate, trades);
        var path = await positionWriter.WriteAsync(extractTime, position, CancellationToken.None);

        logger.LogInformation(
            "Extract written to {Path}: {TradeCount} trades, {PeriodCount} periods, attempt {Attempt}, took {Elapsed}",
            path, trades.Count, position.Count, attempt, timeProvider.GetElapsedTime(started));
    }
}
