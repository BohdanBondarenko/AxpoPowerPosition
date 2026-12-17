using Axpo;
using PowerPosition.Worker.Domain;
using PowerPosition.Worker.Services;

namespace PowerPosition.Tests;

public sealed class PowerServiceTradeSourceTests
{
    [Fact]
    public void Maps_a_PowerTrade_to_a_Trade()
    {
        var powerTrade = PowerTrade.Create(new DateTime(2026, 10, 25), 25);
        for (var i = 0; i < powerTrade.Periods.Length; i++)
            powerTrade.Periods[i].SetVolume(i * 1.5);

        var trade = PowerServiceTradeSource.ToTrade(powerTrade);

        Assert.Equal(new DateOnly(2026, 10, 25), trade.Date);
        Assert.Equal(25, trade.Periods.Count);
        Assert.Equal(new TradePeriod(1, 0), trade.Periods[0]);
        Assert.Equal(new TradePeriod(25, 36), trade.Periods[^1]);
    }
}
