using System.ComponentModel.DataAnnotations;

namespace PowerPosition.Core;

/// <summary>Pause between failed extract attempts: doubles from <see cref="InitialDelay"/> up to <see cref="MaxDelay"/>.</summary>
public sealed class RetryOptions : IValidatableObject
{
    public const string SectionName = "Retry";

    [Range(typeof(TimeSpan), "00:00:00.1", "00:10:00")]
    public TimeSpan InitialDelay { get; set; } = TimeSpan.FromSeconds(1);

    [Range(typeof(TimeSpan), "00:00:00.1", "00:10:00")]
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(10);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (MaxDelay < InitialDelay)
            yield return new ValidationResult($"{nameof(MaxDelay)} ({MaxDelay}) must not be less than {nameof(InitialDelay)} ({InitialDelay}).",
                [nameof(MaxDelay)]);
    }
}
