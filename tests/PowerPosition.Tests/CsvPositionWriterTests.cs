using System.Globalization;
using Microsoft.Extensions.Options;
using PowerPosition.Core.Domain;
using PowerPosition.Worker;

namespace PowerPosition.Tests;

public sealed class CsvPositionWriterTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "PowerPositionTests", Guid.NewGuid().ToString("N"));
    private readonly CsvPositionWriter _writer;

    public CsvPositionWriterTests() =>
        _writer = new CsvPositionWriter(Options.Create(new ExtractOptions { OutputFolder = _folder, IntervalMinutes = 5 }));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task Names_the_file_after_the_London_local_extract_time()
    {
        // 17:37 UTC is 18:37 BST.
        var path = await _writer.WriteAsync(new DateTimeOffset(2026, 7, 1, 17, 37, 0, TimeSpan.Zero), [], CancellationToken.None);

        Assert.Equal(Path.Combine(_folder, "PowerPosition_20260701_1837.csv"), path);
        Assert.Equal([Path.GetFileName(path)], Directory.GetFiles(_folder).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Writes_header_and_one_row_per_period()
    {
        var date = new DateOnly(2026, 12, 16);
        var position = PositionAggregator.Aggregate(date, [new Trade(date, [new TradePeriod(1, 150), new TradePeriod(2, -20.5)])]);

        var path = await _writer.WriteAsync(new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero), position, CancellationToken.None);

        var lines = await File.ReadAllLinesAsync(path);
        Assert.Equal(25, lines.Length);
        Assert.Equal(["Local Time,Volume", "23:00,150", "00:00,-20.5", "01:00,0"], lines.Take(4));
        Assert.Equal("22:00,0", lines[^1]);
    }

    [Fact]
    public void Formats_numbers_the_same_under_any_culture()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("uk-UA");
        try
        {
            var csv = CsvPositionWriter.Format([new HourlyPosition(new DateTimeOffset(2026, 12, 15, 23, 0, 0, TimeSpan.Zero), 1234.5)]);

            Assert.Equal("Local Time,Volume\r\n23:00,1234.5\r\n", csv);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public async Task Replaces_an_existing_report_for_the_same_minute()
    {
        var extractTime = new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);
        var row = new HourlyPosition(extractTime, 1);

        await _writer.WriteAsync(extractTime, [row], CancellationToken.None);
        var path = await _writer.WriteAsync(extractTime, [row with { Volume = 2 }], CancellationToken.None);

        Assert.EndsWith(",2", (await File.ReadAllLinesAsync(path))[1]);
        Assert.Single(Directory.GetFiles(_folder));
    }
}
