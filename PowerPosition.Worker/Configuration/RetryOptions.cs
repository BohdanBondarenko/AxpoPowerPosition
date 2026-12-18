using System.ComponentModel.DataAnnotations;

namespace PowerPosition.Worker.Configuration;

public sealed class RetryOptions : IValidatableObject
{
    public const string SectionName = "Retry";

    [Range(typeof(TimeSpan), "00:00:00.1", "00:10:00")]
    public TimeSpan InitialDelay { get; set; } = TimeSpan.FromSeconds(1);

    [Range(typeof(TimeSpan), "00:00:00.1", "00:10:00")]
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(10);

    [Range(typeof(TimeSpan), "00:00:01", "00:10:00")]
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (MaxDelay < InitialDelay)
            yield return new ValidationResult("MaxDelay must be greater than or equal to InitialDelay.", [nameof(MaxDelay)]);
    }
}
