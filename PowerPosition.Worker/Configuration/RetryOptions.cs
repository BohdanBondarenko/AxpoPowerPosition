using System.ComponentModel.DataAnnotations;

namespace PowerPosition.Worker.Configuration;

public sealed class RetryOptions : IValidatableObject
{
    public const string SectionName = "Retry";

    [Range(typeof(TimeSpan), "00:00:00.1", "00:10:00")]
    public TimeSpan InitialDelay { get; set; } = TimeSpan.FromSeconds(1);

    [Range(typeof(TimeSpan), "00:00:00.1", "00:10:00")]
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(10);

    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromMinutes(1);

    // Caps how long one extract may retry so reports stay within the +/- 1 minute schedule tolerance even on long intervals.
    [Range(typeof(TimeSpan), "00:00:01", "1.00:00:00")]
    public TimeSpan MaxRetryWindow { get; set; } = TimeSpan.FromMinutes(1);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (MaxDelay < InitialDelay)
            yield return new ValidationResult("MaxDelay must be greater than or equal to InitialDelay.", [nameof(MaxDelay)]);

        if (MaxRetryWindow <= InitialDelay)
            yield return new ValidationResult("MaxRetryWindow must be greater than InitialDelay.", [nameof(MaxRetryWindow)]);
    }
}
