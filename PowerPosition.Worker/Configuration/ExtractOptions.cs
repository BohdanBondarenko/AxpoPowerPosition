using System.ComponentModel.DataAnnotations;

namespace PowerPosition.Worker.Configuration;

public sealed class ExtractOptions
{
    public const string SectionName = "Extract";

    /// <summary>Folder for the CSV reports. Created if missing.</summary>
    [Required(AllowEmptyStrings = false)]
    public string OutputFolder { get; set; } = string.Empty;

    [Range(1, 1440)]
    public int IntervalMinutes { get; set; }
}
