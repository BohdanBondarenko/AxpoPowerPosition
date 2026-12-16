using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;
using PowerPosition.Core.Abstractions;
using PowerPosition.Core.Domain;

namespace PowerPosition.Worker;

public sealed class CsvPositionWriter(IOptions<ExtractOptions> options) : IPositionWriter
{
    public async Task<string> WriteAsync(DateTimeOffset extractTime, IReadOnlyList<HourlyPosition> position, CancellationToken cancellationToken)
    {
        var folder = options.Value.OutputFolder;
        Directory.CreateDirectory(folder);

        var localExtractTime = TimeZoneInfo.ConvertTime(extractTime, TradingDay.London);
        var path = Path.Combine(folder, FileName(localExtractTime));

        // Write to a temp file and rename, so a reader never sees a half-written report.
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(tempPath, Format(position), cancellationToken);
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(tempPath);
        }

        return path;
    }

    internal static string FileName(DateTimeOffset localExtractTime) =>
        $"PowerPosition_{localExtractTime.ToString("yyyyMMdd_HHmm", CultureInfo.InvariantCulture)}.csv";

    internal static string Format(IReadOnlyList<HourlyPosition> position)
    {
        var csv = new StringBuilder("Local Time,Volume\r\n");
        foreach (var row in position)
        {
            csv.Append(row.LocalTime.ToString("HH:mm", CultureInfo.InvariantCulture))
                .Append(',')
                .Append(row.Volume.ToString(CultureInfo.InvariantCulture))
                .Append("\r\n");
        }
        return csv.ToString();
    }
}
