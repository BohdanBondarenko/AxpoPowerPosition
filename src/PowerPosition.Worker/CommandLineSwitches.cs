namespace PowerPosition.Worker;

public static class CommandLineSwitches
{
    /// <summary>Short switches: <c>--output &lt;folder&gt;</c> and <c>--interval &lt;minutes&gt;</c>.</summary>
    public static readonly IDictionary<string, string> Mappings = new Dictionary<string, string>
    {
        ["--output"] = $"{ExtractOptions.SectionName}:{nameof(ExtractOptions.OutputFolder)}",
        ["--interval"] = $"{ExtractOptions.SectionName}:{nameof(ExtractOptions.IntervalMinutes)}",
    };
}
