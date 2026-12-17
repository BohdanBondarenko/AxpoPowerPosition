using PowerPosition.Worker.Domain;

namespace PowerPosition.Tests;

public sealed class PositionAggregatorTests
{
    private static readonly DateOnly Date = new(2015, 4, 1);

    [Fact]
    public void Aggregates_the_README_example()
    {
        var trades = new[]
        {
            Trade(Date, p => 100),
            Trade(Date, p => p <= 11 ? 50 : -20),
        };

        var position = PositionAggregator.Aggregate(Date, trades);

        Assert.Equal(24, position.Count);
        Assert.Equal(new DateTime(2015, 3, 31, 23, 0, 0), position[0].LocalTime.DateTime);
        Assert.All(position.Take(11), row => Assert.Equal(150m, row.Volume));
        Assert.All(position.Skip(11), row => Assert.Equal(80m, row.Volume));
        Assert.Equal(10, position[11].LocalTime.Hour);
        Assert.Equal(22, position[^1].LocalTime.Hour);
    }

    [Fact]
    public void Without_trades_every_period_is_zero()
    {
        var position = PositionAggregator.Aggregate(Date, []);

        Assert.Equal(24, position.Count);
        Assert.All(position, row => Assert.Equal(0m, row.Volume));
    }

    [Fact]
    public void Clocks_back_day_keeps_both_01_00_periods_apart()
    {
        var date = new DateOnly(2026, 10, 25);

        var position = PositionAggregator.Aggregate(date, [Trade(date, p => p, periods: 25)]);

        Assert.Equal(25, position.Count);
        Assert.Equal((1, 3m), (position[2].LocalTime.Hour, position[2].Volume));
        Assert.Equal((1, 4m), (position[3].LocalTime.Hour, position[3].Volume));
    }

    [Fact]
    public void Avoids_floating_point_drift_across_many_trades()
    {
        var trades = Enumerable.Range(0, 10_000).Select(_ => new Trade(Date, [new TradePeriod(1, 0.1)]));

        var position = PositionAggregator.Aggregate(Date, trades);

        Assert.Equal(1000m, position[0].Volume);
    }

    [Fact]
    public void Preserves_precision_when_large_volumes_cancel_out()
    {
        var trades = new[]
        {
            new Trade(Date, [new TradePeriod(1, 1e15)]),
            new Trade(Date, [new TradePeriod(1, 0.1)]),
            new Trade(Date, [new TradePeriod(1, -1e15)]),
        };

        var position = PositionAggregator.Aggregate(Date, trades);

        Assert.Equal(0.1m, position[0].Volume);
    }

    [Fact]
    public void Rejects_a_period_outside_the_day() =>
        Assert.Throws<ArgumentException>(() => PositionAggregator.Aggregate(Date, [Trade(Date, p => 1, periods: 25)]));

    [Fact]
    public void Rejects_a_trade_for_another_date() =>
        Assert.Throws<ArgumentException>(() => PositionAggregator.Aggregate(Date, [Trade(Date.AddDays(1), p => 1)]));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(1e30)]
    public void Rejects_a_volume_that_is_not_a_valid_number(double volume) =>
        Assert.Throws<ArgumentException>(() => PositionAggregator.Aggregate(Date, [Trade(Date, p => volume)]));

    private static Trade Trade(DateOnly date, Func<int, double> volume, int periods = 24) =>
        new(date, Enumerable.Range(1, periods).Select(p => new TradePeriod(p, volume(p))).ToList());
}
