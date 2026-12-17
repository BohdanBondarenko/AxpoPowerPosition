using System.Globalization;

namespace PowerPosition.Worker.Domain;

/// <summary>
/// Calendar rules of the power trading day: it starts at 23:00 Europe/London on the previous day,
/// and period 1 is its first hour. On DST change days the day has 23 or 25 periods.
/// </summary>
public static class TradingDay
{
    private const int StartHour = 23;

    // Windows id of Europe/London: PowerService.dll uses it too, and it resolves even without ICU.
    public static readonly TimeZoneInfo London = TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time");

    /// <summary>The trading date that contains <paramref name="moment"/>.</summary>
    public static DateOnly For(DateTimeOffset moment)
    {
        var local = TimeZoneInfo.ConvertTime(moment, London);
        var date = DateOnly.FromDateTime(local.DateTime);
        return local.Hour >= StartHour ? date.AddDays(1) : date;
    }

    public static int PeriodCount(DateOnly tradingDate) =>
        (int)(Start(tradingDate.AddDays(1)) - Start(tradingDate)).TotalHours;

    /// <summary>Local London start time of a 1-based period.</summary>
    public static DateTimeOffset PeriodStart(DateOnly tradingDate, int period)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(period, PeriodCount(tradingDate));

        // Step in UTC: adding hours to a local time would be wrong across a DST change.
        return TimeZoneInfo.ConvertTime(Start(tradingDate).AddHours(period - 1), London);
    }

    public static string FormatLondon(DateTimeOffset time) =>
        TimeZoneInfo.ConvertTime(time, London).ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);

    // 23:00 is never skipped or repeated in London (clocks change at 01:00 UTC), so the offset is unambiguous.
    private static DateTimeOffset Start(DateOnly tradingDate)
    {
        var local = tradingDate.AddDays(-1).ToDateTime(new TimeOnly(StartHour, 0));
        return new DateTimeOffset(local, London.GetUtcOffset(local)).ToUniversalTime();
    }
}
