using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using PowerPosition.Worker.Configuration;
using PowerPosition.Worker.Domain;
using PowerPosition.Worker.Services;

namespace PowerPosition.Tests;

public sealed class CsvPositionWriterTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "PowerPositionTests", Guid.NewGuid().ToString("N"));
    private readonly CsvPositionWriter _writer;

    public CsvPositionWriterTests() =>
        _writer = new CsvPositionWriter(
            Options.Create(new ExtractOptions { OutputFolder = _folder, IntervalMinutes = 5 }),
            NullLogger<CsvPositionWriter>.Instance);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData("2026-07-01T17:37:00Z", "PowerPosition_20260701_1837.csv")] // BST = UTC+1
    [InlineData("2026-12-20T18:37:00Z", "PowerPosition_20261220_1837.csv")] // GMT = UTC
    [InlineData("2026-12-31T23:59:00+02:00", "PowerPosition_20261231_2159.csv")] // input offset is irrelevant
    public async Task Names_the_file_after_the_London_local_extract_time(string extractTime, string expected)
    {
        var path = await _writer.WriteAsync(DateTimeOffset.Parse(extractTime), [], CancellationToken.None);

        Assert.Equal(Path.Combine(_folder, expected), path);
        Assert.Equal([expected], Directory.GetFiles(_folder).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Keeps_both_reports_of_the_repeated_hour_on_the_clocks_back_day()
    {
        // 00:30 UTC is 01:30 BST (first pass) and 01:30 UTC is 01:30 GMT (second pass after rollback).
        var first = await _writer.WriteAsync(new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero), [], CancellationToken.None);
        var second = await _writer.WriteAsync(new DateTimeOffset(2026, 10, 25, 1, 30, 0, TimeSpan.Zero), [], CancellationToken.None);
        var secondRestart = await _writer.WriteAsync(new DateTimeOffset(2026, 10, 25, 1, 30, 0, TimeSpan.Zero), [], CancellationToken.None);

        Assert.Equal("PowerPosition_20261025_0130.csv", Path.GetFileName(first));
        Assert.Equal("PowerPosition_20261025_0130_GMT.csv", Path.GetFileName(second));
        Assert.Equal("PowerPosition_20261025_0130_GMT_2.csv", Path.GetFileName(secondRestart));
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

    [Theory]
    [InlineData("uk-UA")] // comma decimal separator, space group separator
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    [InlineData("ar-SA")] // different digits and minus sign
    public void Formats_rows_the_same_under_any_culture(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo(culture);
        try
        {
            var csv = CsvPositionWriter.Format(
            [
                new HourlyPosition(new DateTimeOffset(2026, 12, 15, 23, 0, 0, TimeSpan.Zero), 1234567.5m),
                new HourlyPosition(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero), -20.25m),
            ]);

            Assert.Equal("Local Time,Volume\r\n23:00,1234567.5\r\n00:00,-20.25\r\n", csv);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("0.3000", "0.3")]
    [InlineData("-0.00000000001", "0")] // rounds to zero without "-0"
    [InlineData("-0.0", "0")]
    [InlineData("1000000000000000", "1000000000000000")]
    [InlineData("5797.806536149493", "5797.8065361495")] // rounded to 10 decimals
    [InlineData("-80", "-80")]
    public void Formats_volumes_as_plain_decimals(string volume, string expected) =>
        Assert.Equal(expected, CsvPositionWriter.FormatVolume(decimal.Parse(volume, CultureInfo.InvariantCulture)));

    [Fact]
    public async Task Never_overwrites_an_existing_report()
    {
        var extractTime = new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);
        var row = new HourlyPosition(extractTime, 1m);

        var first = await _writer.WriteAsync(extractTime, [row], CancellationToken.None);
        var second = await _writer.WriteAsync(extractTime, [row with { Volume = 2m }], CancellationToken.None);
        var third = await _writer.WriteAsync(extractTime, [row with { Volume = 3m }], CancellationToken.None);

        Assert.EndsWith(",1", (await File.ReadAllLinesAsync(first))[1]);
        Assert.EndsWith("_1000_2.csv", second);
        Assert.EndsWith("_1000_3.csv", third);
        Assert.Equal(3, Directory.GetFiles(_folder).Length); // no temp files left behind
    }

    [Fact]
    public async Task Fails_after_10_duplicate_copies_for_the_same_minute()
    {
        var extractTime = new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);
        var row = new HourlyPosition(extractTime, 1m);

        for (var i = 0; i < 10; i++)
            await _writer.WriteAsync(extractTime, [row], CancellationToken.None);

        var error = await Assert.ThrowsAsync<IOException>(() => _writer.WriteAsync(extractTime, [row], CancellationToken.None));

        Assert.Contains("10 reports", error.Message);
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }

    [Fact]
    public async Task Logs_warning_only_when_saving_a_duplicate_copy()
    {
        var logger = new Mock<ILogger<CsvPositionWriter>>();
        var writer = new CsvPositionWriter(
            Options.Create(new ExtractOptions { OutputFolder = _folder, IntervalMinutes = 5 }),
            logger.Object);
        var extractTime = new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);
        var row = new HourlyPosition(extractTime, 1m);

        await writer.WriteAsync(extractTime, [row], CancellationToken.None);
        await writer.WriteAsync(extractTime, [row], CancellationToken.None);

        logger.Verify(
            l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) => v.ToString()!.Contains("PowerPosition_20261216_1000.csv") && v.ToString()!.Contains("_1000_2.csv")),
                null,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }
}
