namespace PowerPosition.Core.Domain;

public sealed record Trade(DateOnly Date, IReadOnlyList<TradePeriod> Periods);

/// <param name="Period">1-based period of the trading day.</param>
public sealed record TradePeriod(int Period, double Volume);
