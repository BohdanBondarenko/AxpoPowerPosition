using System.ComponentModel.DataAnnotations;

namespace PowerPosition.Worker.Configuration;

public sealed class ExtractOptions
{
    public const string SectionName = "Extract";

    [Required(AllowEmptyStrings = false)]
    public string OutputFolder { get; set; } = string.Empty;

    [Range(1, 1440)]
    public int IntervalMinutes { get; set; }
}
