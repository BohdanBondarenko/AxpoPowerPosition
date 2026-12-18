using Microsoft.Extensions.Options;

namespace PowerPosition.Worker.Configuration;

public sealed class OutputFolderValidator : IValidateOptions<ExtractOptions>
{
    public ValidateOptionsResult Validate(string? name, ExtractOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.OutputFolder))
            return ValidateOptionsResult.Skip; // reported by the [Required] check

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
