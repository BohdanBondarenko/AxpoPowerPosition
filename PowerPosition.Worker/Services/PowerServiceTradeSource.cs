using Axpo;
using PowerPosition.Worker.Domain;

namespace PowerPosition.Worker.Services;

public interface ITradeSource
{
    Task<IReadOnlyList<Trade>> GetTradesAsync(DateOnly tradingDate, CancellationToken cancellationToken);
}

/// <summary>Adapter from the trading system's PowerService.dll to <see cref="ITradeSource"/>.</summary>
public sealed class PowerServiceTradeSource : ITradeSource
{
    public async Task<IReadOnlyList<Trade>> GetTradesAsync(DateOnly tradingDate, CancellationToken cancellationToken)
    {
        // Deliberately a new PowerService per call, not one shared via DI: it keeps an unsynchronised
        // System.Random, so a shared instance is unsafe when extracts overlap (see ExtractScheduler).
        var service = new PowerService();

        // PowerService.dll takes no CancellationToken; WaitAsync honours cancellation if requested.
        var trades = await service.GetTradesAsync(tradingDate.ToDateTime(TimeOnly.MinValue)).WaitAsync(cancellationToken);
        return trades.Select(ToTrade).ToList();
    }

    internal static Trade ToTrade(PowerTrade trade) =>
        new(DateOnly.FromDateTime(trade.Date), trade.Periods.Select(p => new TradePeriod(p.Period, p.Volume)).ToList());
}
