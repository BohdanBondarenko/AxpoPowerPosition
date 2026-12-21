using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using PowerPosition.Worker.Configuration;
using PowerPosition.Worker.Domain;
using PowerPosition.Worker.Services;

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

        var written = await RunAsync(nextExtractDue: ExtractTime.AddMinutes(5));

        Assert.True(written);
        _writer.Verify(w => w.WriteAsync(ExtractTime,
            It.Is<IReadOnlyList<HourlyPosition>>(p => p.Count == 24 && p.All(row => row.Volume == 15m)),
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

        var written = await RunAsync(nextExtractDue: ExtractTime.AddMinutes(5));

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

        Assert.True(await RunAsync(nextExtractDue: ExtractTime.AddMinutes(5)));
    }

    [Fact]
    public async Task Retries_when_the_source_does_not_answer()
    {
        var extractor = new PositionExtractor(_source.Object, _writer.Object, _time,
            Options.Create(new RetryOptions { AttemptTimeout = TimeSpan.FromSeconds(1) }),
            NullLogger<PositionExtractor>.Instance);
        _source.SetupSequence(s => s.GetTradesAsync(TradingDate, It.IsAny<CancellationToken>()))
            .Returns(new TaskCompletionSource<IReadOnlyList<Trade>>().Task)
            .ReturnsAsync([Trade(TradingDate, 1)]);

        Assert.True(await RunAsync(nextExtractDue: ExtractTime.AddMinutes(5), extractor));
        _source.Verify(s => s.GetTradesAsync(TradingDate, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task Gives_up_when_the_next_retry_would_pass_the_next_extract()
    {
        _source.Setup(s => s.GetTradesAsync(TradingDate, It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("down"));

        // Delays 1 s and 2 s fit before the next extract is due; the next one (4 s, at 3 s) would not.
        var written = await RunAsync(nextExtractDue: ExtractTime.AddSeconds(5));

        Assert.False(written);
        _source.Verify(s => s.GetTradesAsync(TradingDate, It.IsAny<CancellationToken>()), Times.Exactly(3));
        _writer.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Gives_up_when_the_next_retry_would_pass_MaxRetryWindow()
    {
        _source.Setup(s => s.GetTradesAsync(TradingDate, It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("down"));
        var extractor = new PositionExtractor(_source.Object, _writer.Object, _time,
            Options.Create(new RetryOptions { MaxRetryWindow = TimeSpan.FromSeconds(5) }),
            NullLogger<PositionExtractor>.Instance);

        // Next extract is 60 min away, but MaxRetryWindow (5 s) caps retries to attempts at 0 s, 1 s, and 3 s.
        var written = await RunAsync(nextExtractDue: ExtractTime.AddMinutes(60), extractor);

        Assert.False(written);
        _source.Verify(s => s.GetTradesAsync(TradingDate, It.IsAny<CancellationToken>()), Times.Exactly(3));
        _writer.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Caps_the_retry_pause_at_MaxDelay()
    {
        var attemptTimes = new List<DateTimeOffset>();
        _source.SetupSequence(s => s.GetTradesAsync(TradingDate, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("down"))
            .ThrowsAsync(new InvalidOperationException("down"))
            .ThrowsAsync(new InvalidOperationException("down"))
            .ThrowsAsync(new InvalidOperationException("down"))
            .ReturnsAsync([Trade(TradingDate, 1)]);
        var extractor = new PositionExtractor(new RecordingSource(_source.Object, _time, attemptTimes), _writer.Object, _time,
            Options.Create(new RetryOptions { InitialDelay = TimeSpan.FromSeconds(1), MaxDelay = TimeSpan.FromSeconds(2) }),
            NullLogger<PositionExtractor>.Instance);

        Assert.True(await RunAsync(ExtractTime.AddMinutes(5), extractor));

        var pauses = attemptTimes.Zip(attemptTimes.Skip(1), (a, b) => (b - a).TotalSeconds);
        // The test advances the fake clock in 100 ms steps while the extract runs on the thread pool,
        // so an attempt can be recorded one step late; allow that, but no pause may reach 3 s.
        Assert.Collection(pauses,
            p => Assert.InRange(p, 1, 1.3),
            p => Assert.InRange(p, 1.7, 2.3),
            p => Assert.InRange(p, 1.7, 2.3),
            p => Assert.InRange(p, 1.7, 2.3));
    }

    [Fact]
    public async Task Does_not_retry_after_cancellation()
    {
        using var cancel = new CancellationTokenSource();
        _source.Setup(s => s.GetTradesAsync(TradingDate, It.IsAny<CancellationToken>()))
            .Returns(() => { cancel.Cancel(); return Task.FromCanceled<IReadOnlyList<Trade>>(cancel.Token); });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _extractor.RunAsync(ExtractTime, ExtractTime.AddMinutes(5), cancel.Token));

        _source.Verify(s => s.GetTradesAsync(TradingDate, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Stops_retrying_immediately_when_cancelled_during_backoff()
    {
        using var cancel = new CancellationTokenSource();
        _source.Setup(s => s.GetTradesAsync(TradingDate, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("down"));

        var run = _extractor.RunAsync(ExtractTime, ExtractTime.AddMinutes(5), cancel.Token);
        await Task.Delay(50); // now sleeping in retry backoff
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        _source.Verify(s => s.GetTradesAsync(TradingDate, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Keeps_the_trading_date_when_a_retry_passes_23_00()
    {
        var justBefore23 = new DateTimeOffset(2026, 12, 16, 22, 59, 59, TimeSpan.Zero);
        _source.SetupSequence(s => s.GetTradesAsync(It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("down"))
            .ReturnsAsync([Trade(TradingDate, 1)]);
        _time.SetUtcNow(justBefore23);

        Assert.True(await RunAsync(justBefore23.AddMinutes(5), extractTime: justBefore23));
        _source.Verify(s => s.GetTradesAsync(TradingDate, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    private async Task<bool> RunAsync(DateTimeOffset nextExtractDue, PositionExtractor? extractor = null, DateTimeOffset? extractTime = null)
    {
        var run = (extractor ?? _extractor).RunAsync(extractTime ?? ExtractTime, nextExtractDue, CancellationToken.None);
        for (var i = 0; i < 1000 && !run.IsCompleted; i++)
        {
            await Task.Delay(1);
            _time.Advance(TimeSpan.FromMilliseconds(100));
        }
        return await run;
    }

    private static Trade Trade(DateOnly date, double volume) =>
        new(date, Enumerable.Range(1, 24).Select(p => new TradePeriod(p, volume)).ToList());

    private sealed class RecordingSource(ITradeSource inner, TimeProvider time, List<DateTimeOffset> attemptTimes) : ITradeSource
    {
        public Task<IReadOnlyList<Trade>> GetTradesAsync(DateOnly tradingDate, CancellationToken cancellationToken)
        {
            attemptTimes.Add(time.GetUtcNow());
            return inner.GetTradesAsync(tradingDate, cancellationToken);
        }
    }
}
