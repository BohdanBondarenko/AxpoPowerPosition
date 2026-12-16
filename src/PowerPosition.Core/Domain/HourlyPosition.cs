namespace PowerPosition.Core.Domain;

/// <summary>One report row: the London local start time of a period and the total volume.</summary>
public sealed record HourlyPosition(DateTimeOffset LocalTime, double Volume);
