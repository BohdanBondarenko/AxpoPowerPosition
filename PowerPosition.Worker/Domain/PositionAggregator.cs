namespace PowerPosition.Worker.Domain;

public static class PositionAggregator
{
    // Safe upper bound slightly below decimal.MaxValue (~7.92e28) so converting double -> decimal never overflows.
    private const double MaxDecimalVolume = 7.9e28;

    /// <summary>
    /// Sums volumes per period across all trades using exact decimal arithmetic.
    /// Returns one row per period of the day, with 0 for periods no trade covers.
    /// </summary>
    public static IReadOnlyList<HourlyPosition> Aggregate(DateOnly tradingDate, IEnumerable<Trade> trades)
    {
        var volumes = new decimal[TradingDay.PeriodCount(tradingDate)];

        foreach (var trade in trades)
        {
            if (trade.Date != tradingDate)
                throw new ArgumentException($"Trade for {trade.Date} in the position for {tradingDate}.", nameof(trades));

            foreach (var period in trade.Periods)
            {
                if (period.Period < 1 || period.Period > volumes.Length)
                    throw new ArgumentException($"Period {period.Period} is outside the {volumes.Length} periods of {tradingDate}.", nameof(trades));

                if (!double.IsFinite(period.Volume) || Math.Abs(period.Volume) > MaxDecimalVolume)
                    throw new ArgumentException($"Volume {period.Volume} of period {period.Period} is not a valid finite number.", nameof(trades));

                volumes[period.Period - 1] += (decimal)period.Volume;
            }
        }

        return volumes
            .Select((volume, i) => new HourlyPosition(TradingDay.PeriodStart(tradingDate, i + 1), volume))
            .ToList();
    }
}
