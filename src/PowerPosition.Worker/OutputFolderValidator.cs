using Microsoft.Extensions.Options;

namespace PowerPosition.Worker;

/// <summary>
/// Fails start-up when the report folder cannot be created or written, instead of
/// failing every extract later with the same error.
/// </summary>
public sealed class OutputFolderValidator : IValidateOptions<ExtractOptions>
{
    public ValidateOptionsResult Validate(string? name, ExtractOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.OutputFolder))
            return ValidateOptionsResult.Skip; // reported by the [Required] check

        // "--output --interval 1" takes the next switch as the folder name; do not create that folder.
        if (options.OutputFolder.StartsWith('-'))
            return ValidateOptionsResult.Fail($"Output folder '{options.OutputFolder}' starts with '-'. Is the value after --output missing?");

        try
        {
            var folder = Directory.CreateDirectory(options.OutputFolder).FullName;
            var probe = Path.Combine(folder, $".write-check-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return ValidateOptionsResult.Success;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return ValidateOptionsResult.Fail($"Output folder '{options.OutputFolder}' is not writable: {ex.Message}");
        }
    }
}
