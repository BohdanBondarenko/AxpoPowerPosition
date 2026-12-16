using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using PowerPosition.Core;
using PowerPosition.Core.Abstractions;
using PowerPosition.Core.Domain;
using PowerPosition.Worker;

namespace PowerPosition.Tests;

public sealed class ExtractSchedulerTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    private readonly FakeTimeProvider _time = new(Start);
    private readonly Mock<ITradeSource> _source = new();
    private readonly Mock<IPositionWriter> _writer = new();
    private readonly List<DateTimeOffset> _written = [];
    private readonly ExtractScheduler _scheduler;

    public ExtractSchedulerTests()
    {
        _writer.Setup(w => w.WriteAsync(It.IsAny<DateTimeOffset>(), It.IsAny<IReadOnlyList<HourlyPosition>>(), It.IsAny<CancellationToken>()))
            .Callback((DateTimeOffset extractTime, IReadOnlyList<HourlyPosition> _, CancellationToken _) => { lock (_written) _written.Add(extractTime); })
            .ReturnsAsync("report.csv");

        var extractor = new PositionExtractor(_source.Object, _writer.Object, _time, Options.Create(new RetryOptions()),
            NullLogger<PositionExtractor>.Instance);
        _scheduler = new ExtractScheduler(extractor, _time,
            Options.Create(new ExtractOptions { OutputFolder = "unused", IntervalMinutes = (int)Interval.TotalMinutes }),
            NullLogger<ExtractScheduler>.Instance);
    }

    [Fact]
    public async Task Extracts_on_start_and_then_every_interval()
    {
        _source.Setup(s => s.GetTradesAsync(It.IsAny<DateOnly>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);

        await _scheduler.StartAsync(CancellationToken.None);
        await WaitUntil(() => _written.Count == 1);
        _time.Advance(Interval);
        await WaitUntil(() => _written.Count == 2);
        _time.Advance(Interval);
        await WaitUntil(() => _written.Count == 3);
        await _scheduler.StopAsync(CancellationToken.None);

        Assert.Equal([Start, Start + Interval, Start + 2 * Interval], _written.Order());
    }

    [Fact]
    public async Task A_slow_extract_does_not_delay_the_next_one()
    {
        var firstCall = new TaskCompletionSource<IReadOnlyList<Trade>>();
        _source.SetupSequence(s => s.GetTradesAsync(It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .Returns(firstCall.Task)
            .ReturnsAsync([]);

        await _scheduler.StartAsync(CancellationToken.None);
        await WaitUntil(() => _source.Invocations.Count == 1);
        _time.Advance(Interval);
        await WaitUntil(() => _written.Count == 1);

        Assert.Equal(Start + Interval, _written[0]);
        firstCall.SetResult([]);
        await WaitUntil(() => _written.Count == 2);
        await _scheduler.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Keeps_extracting_while_an_earlier_extract_keeps_failing()
    {
        _source.Setup(s => s.GetTradesAsync(It.IsAny<DateOnly>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        // Every attempt of the first extract fails, so it is still retrying when the next tick comes.
        _writer.Setup(w => w.WriteAsync(Start, It.IsAny<IReadOnlyList<HourlyPosition>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("disk full"));

        await _scheduler.StartAsync(CancellationToken.None);
        await WaitUntil(() => _writer.Invocations.Count == 1);
        _time.Advance(Interval);
        await WaitUntil(() => _written.Count == 1);
        await _scheduler.StopAsync(new CancellationToken(canceled: true)); // first extract is still retrying

        Assert.Equal([Start + Interval], _written);
    }

    [Fact]
    public async Task Stop_lets_a_running_extract_finish()
    {
        var trades = new TaskCompletionSource<IReadOnlyList<Trade>>();
        _source.Setup(s => s.GetTradesAsync(It.IsAny<DateOnly>(), It.IsAny<CancellationToken>())).Returns(trades.Task);

        await _scheduler.StartAsync(CancellationToken.None);
        await WaitUntil(() => _source.Invocations.Count == 1);
        var stop = _scheduler.StopAsync(CancellationToken.None);
        await Task.Delay(50);
        Assert.False(stop.IsCompleted);

        trades.SetResult([]);
        await stop;

        Assert.Equal([Start], _written);
    }

    [Fact]
    public async Task Stop_aborts_a_running_extract_when_the_shutdown_timeout_runs_out()
    {
        _source.Setup(s => s.GetTradesAsync(It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .Returns((DateOnly _, CancellationToken ct) => Task.Delay(Timeout.Infinite, ct).ContinueWith<IReadOnlyList<Trade>>(_ => [], ct));

        await _scheduler.StartAsync(CancellationToken.None);
        await WaitUntil(() => _source.Invocations.Count == 1);
        using var shutdownTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await _scheduler.StopAsync(shutdownTimeout.Token);
        await _scheduler.ExecuteTask!;

        Assert.Empty(_written);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
            await Task.Delay(10);
        Assert.True(condition(), "Condition not met within 5 s.");
    }
}
