namespace PowerPosition.Worker.Domain;

public sealed record Trade(DateOnly Date, IReadOnlyList<TradePeriod> Periods);

/// <param name="Period">1-based period of the trading day.</param>
public sealed record TradePeriod(int Period, double Volume);

public sealed record HourlyPosition(DateTimeOffset LocalTime, decimal Volume);
