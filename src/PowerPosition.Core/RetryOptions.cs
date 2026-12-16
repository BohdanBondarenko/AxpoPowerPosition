using System.ComponentModel.DataAnnotations;

namespace PowerPosition.Core;

/// <summary>Pause between failed extract attempts: doubles from <see cref="InitialDelay"/> up to <see cref="MaxDelay"/>.</summary>
public sealed class RetryOptions
{
    public const string SectionName = "Retry";

    // A zero pause would call the trading system in a tight loop while it is down.
    [Range(typeof(TimeSpan), "00:00:00.1", "00:10:00")]
    public TimeSpan InitialDelay { get; set; } = TimeSpan.FromSeconds(1);

    [Range(typeof(TimeSpan), "00:00:00.1", "00:10:00")]
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(10);

    // Without a limit a hung call never fails, so it is never retried or logged.
    [Range(typeof(TimeSpan), "00:00:01", "00:10:00")]
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(30);
}
