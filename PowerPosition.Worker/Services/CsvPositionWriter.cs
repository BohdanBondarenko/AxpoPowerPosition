using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;
using PowerPosition.Worker.Configuration;
using PowerPosition.Worker.Domain;

namespace PowerPosition.Worker.Services;

public interface IPositionWriter
{
    Task<string> WriteAsync(DateTimeOffset extractTime, IReadOnlyList<HourlyPosition> position, CancellationToken cancellationToken);
}

public sealed class CsvPositionWriter(IOptions<ExtractOptions> options, ILogger<CsvPositionWriter> logger) : IPositionWriter
{
    private const int MaxDuplicateCopies = 10;

    public async Task<string> WriteAsync(DateTimeOffset extractTime, IReadOnlyList<HourlyPosition> position, CancellationToken cancellationToken)
    {
        var folder = options.Value.OutputFolder;
        Directory.CreateDirectory(folder);

        var localExtractTime = TimeZoneInfo.ConvertTime(extractTime, TradingDay.London);

        // Write to a temp file and rename, so a reader never sees a half-written report.
        var tempPath = Path.Combine(folder, $"{FileName(localExtractTime, copy: 1)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(tempPath, Format(position), cancellationToken);
            return MoveToFreeName(tempPath, folder, localExtractTime);
        }
        finally
        {
            try
            {
                File.Delete(tempPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best-effort cleanup; never mask the original write or rename failure.
                logger.LogWarning(ex, "Could not delete temporary file {TempPath}", tempPath);
            }
        }
    }

    // Never overwrite an existing report (e.g., same-minute restart or clock step-back).
    private string MoveToFreeName(string tempPath, string folder, DateTimeOffset localExtractTime)
    {
        for (var copy = 1; copy <= MaxDuplicateCopies; copy++)
        {
            var path = Path.Combine(folder, FileName(localExtractTime, copy));
            try
            {
                File.Move(tempPath, path, overwrite: false);
                if (copy > 1)
                {
                    logger.LogWarning("Report {OriginalName} already exists; saved duplicate copy as {Path}",
                        FileName(localExtractTime, copy: 1), path);
                }

                return path;
            }
            catch (IOException) when (File.Exists(path))
            {
            }
        }

        throw new IOException($"{MaxDuplicateCopies} reports for {localExtractTime:yyyy-MM-dd HH:mm} already exist in {folder}.");
    }

    // Second pass of the autumn DST repeated hour (01:00–01:59 GMT) gets "_GMT" so it is
    // clearly a scheduled post-transition extract rather than a same-minute duplicate (_2, _3).
    internal static string FileName(DateTimeOffset localExtractTime, int copy = 1)
    {
        var dstSuffix = TradingDay.London.IsAmbiguousTime(localExtractTime.DateTime)
            && !TradingDay.London.IsDaylightSavingTime(localExtractTime)
            ? "_GMT"
            : "";
        var copySuffix = copy > 1 ? $"_{copy}" : "";
        return string.Create(CultureInfo.InvariantCulture,
            $"PowerPosition_{localExtractTime:yyyyMMdd_HHmm}{dstSuffix}{copySuffix}.csv");
    }

    internal static string Format(IReadOnlyList<HourlyPosition> position)
    {
        var csv = new StringBuilder("Local Time,Volume\r\n");
        foreach (var row in position)
        {
            csv.Append(row.LocalTime.ToString("HH:mm", CultureInfo.InvariantCulture))
                .Append(',')
                .Append(FormatVolume(row.Volume))
                .Append("\r\n");
        }
        return csv.ToString();
    }

    // Plain decimal up to 10 fractional digits; normalise -0 to 0.
    internal static string FormatVolume(decimal volume)
    {
        var rounded = Math.Round(volume, 10);
        return (rounded == 0m ? 0m : rounded).ToString("0.##########", CultureInfo.InvariantCulture);
    }
}
