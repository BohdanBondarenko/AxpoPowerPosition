using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using PowerPosition.Core;
using PowerPosition.Core.Abstractions;
using PowerPosition.Core.Domain;

namespace PowerPosition.Tests;

public sealed class PositionExtractorTests
{
    // 10:00 London in winter.
    private static readonly DateTimeOffset ExtractTime = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly TradingDate = new(2026, 12, 16);

    private readonly FakeTimeProvider _time = new(ExtractTime);
    private readonly Mock<ITradeSource> _source = new();
    private readonly Mock<IPositionWriter> _writer = new();
    private readonly PositionExtractor _extractor;

    public PositionExtractorTests()
    {
        _writer.Setup(w => w.WriteAsync(It.IsAny<DateTimeOffset>(), It.IsAny<IReadOnlyList<HourlyPosition>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("report.csv");
        _extractor = new PositionExtractor(_source.Object, _writer.Object, _time, Options.Create(new RetryOptions()),
            NullLogger<PositionExtractor>.Instance);
    }

    [Fact]
    public async Task Writes_aggregated_position_for_the_trading_date()
    {
        _source.Setup(s => s.GetTradesAsync(TradingDate, It.IsAny<CancellationToken>())).ReturnsAsync([Trade(TradingDate, 10), Trade(TradingDate, 5)]);

        var written = await RunAsync(deadline: ExtractTime.AddMinutes(5));

        Assert.True(written);
        _writer.Verify(w => w.WriteAsync(ExtractTime,
            It.Is<IReadOnlyList<HourlyPosition>>(p => p.Count == 24 && p.All(row => row.Volume == 15)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task After_23_00_London_requests_the_next_date()
    {
        var lateExtract = new DateTimeOffset(2026, 12, 16, 23, 30, 0, TimeSpan.Zero);
        var nextDate = TradingDate.AddDays(1);
        _source.Setup(s => s.GetTradesAsync(nextDate, It.IsAny<CancellationToken>())).ReturnsAsync([Trade(nextDate, 1)]);

        Assert.True(await _extractor.RunAsync(lateExtract, lateExtract.AddMinutes(5), CancellationToken.None));
    }

    [Fact]
    public async Task Retries_until_the_source_succeeds()
    {
        _source.SetupSequence(s => s.GetTradesAsync(TradingDate, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("down"))
            .ThrowsAsync(new InvalidOperationException("down"))
            .ReturnsAsync([Trade(TradingDate, 1)]);

        var written = await RunAsync(deadline: ExtractTime.AddMinutes(5));

        Assert.True(written);
        _source.Verify(s => s.GetTradesAsync(TradingDate, It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [Fact]
    public async Task Retries_when_writing_fails()
    {
        _source.Setup(s => s.GetTradesAsync(TradingDate, It.IsAny<CancellationToken>())).ReturnsAsync([Trade(TradingDate, 1)]);
        _writer.SetupSequence(w => w.WriteAsync(It.IsAny<DateTimeOffset>(), It.IsAny<IReadOnlyList<HourlyPosition>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("disk full"))
            .ReturnsAsync("report.csv");

        Assert.True(await RunAsync(deadline: ExtractTime.AddMinutes(5)));
    }

    [Fact]
    public async Task Gives_up_when_the_next_retry_would_pass_the_deadline()
    {
        _source.Setup(s => s.GetTradesAsync(TradingDate, It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("down"));

        // Delays 1 s and 2 s fit before the deadline; the next one (4 s, at 3 s) would not.
        var written = await RunAsync(deadline: ExtractTime.AddSeconds(5));

        Assert.False(written);
        _source.Verify(s => s.GetTradesAsync(TradingDate, It.IsAny<CancellationToken>()), Times.Exactly(3));
        _writer.VerifyNoOtherCalls();
    }

    private async Task<bool> RunAsync(DateTimeOffset deadline)
    {
        var run = _extractor.RunAsync(ExtractTime, deadline, CancellationToken.None);
        for (var i = 0; i < 1000 && !run.IsCompleted; i++)
        {
            await Task.Delay(1);
            _time.Advance(TimeSpan.FromMilliseconds(100));
        }
        return await run;
    }

    private static Trade Trade(DateOnly date, double volume) =>
        new(date, Enumerable.Range(1, 24).Select(p => new TradePeriod(p, volume)).ToList());
}
