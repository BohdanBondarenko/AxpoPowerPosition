using PowerPosition.Worker.Domain;

namespace PowerPosition.Tests;

public sealed class TradingDayTests
{
    [Theory]
    [InlineData("2026-12-16T22:59:00Z", "2026-12-16")] // winter: London = UTC
    [InlineData("2026-12-16T23:00:00Z", "2026-12-17")]
    [InlineData("2026-07-01T21:59:00Z", "2026-07-01")] // summer: 22:59 BST
    [InlineData("2026-07-01T22:00:00Z", "2026-07-02")] // 23:00 BST
    [InlineData("2026-07-02T00:30:00Z", "2026-07-02")]
    [InlineData("2026-03-28T22:59:00Z", "2026-03-28")] // 22:59 GMT, clocks go forward that night
    [InlineData("2026-03-28T23:00:00Z", "2026-03-29")]
    [InlineData("2026-10-24T21:59:00Z", "2026-10-24")] // 22:59 BST, clocks go back that night
    [InlineData("2026-10-24T22:00:00Z", "2026-10-25")]
    [InlineData("2026-10-25T00:30:00Z", "2026-10-25")] // first 01:30
    [InlineData("2026-10-25T01:30:00Z", "2026-10-25")] // second 01:30
    public void For_switches_to_next_date_at_23_00_London(string moment, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), TradingDay.For(DateTimeOffset.Parse(moment)));

    [Fact]
    public void Normal_day_has_24_hourly_periods_from_23_00()
    {
        var date = new DateOnly(2026, 12, 16);

        Assert.Equal(24, TradingDay.PeriodCount(date));
        Assert.Equal([23, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22], Hours(date));
        Assert.Equal(new DateTime(2026, 12, 15, 23, 0, 0), TradingDay.PeriodStart(date, 1).DateTime);
    }

    [Fact]
    public void Clocks_forward_day_has_23_periods_without_01_00()
    {
        var date = new DateOnly(2026, 3, 29);

        Assert.Equal(23, TradingDay.PeriodCount(date));
        Assert.Equal([23, 0, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22], Hours(date));
    }

    [Fact]
    public void Clocks_back_day_has_25_periods_with_01_00_twice()
    {
        var date = new DateOnly(2026, 10, 25);

        Assert.Equal(25, TradingDay.PeriodCount(date));
        Assert.Equal([23, 0, 1, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22], Hours(date));
        Assert.NotEqual(TradingDay.PeriodStart(date, 3).Offset, TradingDay.PeriodStart(date, 4).Offset);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(25)]
    public void PeriodStart_rejects_period_outside_the_day(int period) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => TradingDay.PeriodStart(new DateOnly(2026, 12, 16), period));

    private static int[] Hours(DateOnly date) =>
        Enumerable.Range(1, TradingDay.PeriodCount(date)).Select(p => TradingDay.PeriodStart(date, p).Hour).ToArray();
}
