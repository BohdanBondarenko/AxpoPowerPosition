using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;
using PowerPosition.Core.Abstractions;
using PowerPosition.Core.Domain;

namespace PowerPosition.Worker;

public sealed class CsvPositionWriter(IOptions<ExtractOptions> options) : IPositionWriter
{
    private const int MaxNameAttempts = 100;

    public async Task<string> WriteAsync(DateTimeOffset extractTime, IReadOnlyList<HourlyPosition> position, CancellationToken cancellationToken)
    {
        var folder = options.Value.OutputFolder;
        Directory.CreateDirectory(folder);
        DeleteOrphanTempFiles(folder);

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
            File.Delete(tempPath);
        }
    }

    // Never overwrite: the same local minute repeats on the clocks-back day (01:00–01:59 twice),
    // after a restart or when the clock is set back. A later report gets a _2, _3 … suffix.
    private static string MoveToFreeName(string tempPath, string folder, DateTimeOffset localExtractTime)
    {
        for (var copy = 1; copy <= MaxNameAttempts; copy++)
        {
            var path = Path.Combine(folder, FileName(localExtractTime, copy));
            try
            {
                File.Move(tempPath, path, overwrite: false);
                return path;
            }
            catch (IOException) when (File.Exists(path))
            {
            }
        }

        throw new IOException($"{MaxNameAttempts} reports for {localExtractTime:yyyy-MM-dd HH:mm} already exist in {folder}.");
    }

    internal static string FileName(DateTimeOffset localExtractTime, int copy = 1) =>
        string.Create(CultureInfo.InvariantCulture,
            $"PowerPosition_{localExtractTime:yyyyMMdd_HHmm}{(copy > 1 ? $"_{copy}" : "")}.csv");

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

    // Fixed-point with up to 10 decimals: no exponent (1E-14), no float noise (0.30000000000000004)
    // and no "-0" when volumes cancel out. Adding 0.0 turns -0.0 into 0.0.
    internal static string FormatVolume(double volume) =>
        (Math.Round(volume, 10) + 0.0).ToString("0.##########", CultureInfo.InvariantCulture);

    // A process killed while writing leaves its temp file behind. A write takes milliseconds,
    // so a temp file older than an hour is an orphan.
    private static void DeleteOrphanTempFiles(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "PowerPosition_*.tmp"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddHours(-1))
                    File.Delete(file);
            }
            catch (IOException)
            {
                // Still in use or already gone: try again on the next write.
            }
        }
    }
}
