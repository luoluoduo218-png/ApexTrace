using ApexTrace.Lmu;

namespace ApexTrace.Lmu.Tests;

public sealed class SamplePumpTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task PausedClock_EmitsNothingUntilResumeAndAcceptsSessionReset()
    {
        using var fixture = new PrivateTelemetryMap();
        fixture.Publish(42);
        await using var reader = new LmuSharedMemoryReader(fixture.Map);
        using var stop = new CancellationTokenSource(Timeout);
        await using var cursor = reader.ReadAllAsync(stop.Token).GetAsyncEnumerator();
        Assert.True(await cursor.MoveNextAsync());
        var first = cursor.Current;
        var waiting = cursor.MoveNextAsync().AsTask();
        fixture.Publish(42);
        await Task.Delay(300, stop.Token);
        Assert.False(waiting.IsCompleted);
        fixture.Publish(43);
        Assert.True(await waiting);
        Assert.Equal(first.Sequence + 1, cursor.Current.Sequence);
        Assert.Equal(.43, cursor.Current.SessionElapsedSeconds);
        fixture.Publish(0);
        Assert.True(await cursor.MoveNextAsync());
        Assert.Equal(0, cursor.Current.SessionElapsedSeconds);
        Assert.Equal(first.Sequence + 2, cursor.Current.Sequence);
        var paused = cursor.MoveNextAsync().AsTask();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => paused.WaitAsync(Timeout));
    }

    [Fact]
    public async Task Cancellation_DrainsAcceptedFramesWithTheirOriginalContexts()
    {
        using var fixture = new PrivateTelemetryMap();
        await using var reader = new LmuSharedMemoryReader(fixture.Map);
        using var stop = new CancellationTokenSource(Timeout);
        await using var cursor = reader.ReadAllAsync(stop.Token).GetAsyncEnumerator();
        Assert.True(await cursor.MoveNextAsync());
        var original = reader.CurrentContext;
        for (int i = 1; i <= 5; i++)
        {
            fixture.Publish(i);
            while (reader.PendingFrameCount < i) await Task.Delay(3, stop.Token);
        }
        Assert.Same(original, reader.CurrentContext);
        Assert.True(reader.TryReadConsistentSnapshot(out var observed, out _));
        Assert.Same(cursor.Current, observed);
        stop.Cancel();
        for (int i = 1; i <= 5; i++)
        {
            Assert.True(await cursor.MoveNextAsync());
            Assert.Equal(i, cursor.Current.LapNumber);
            Assert.Equal(i + 1L, cursor.Current.Sequence);
            Assert.Equal(i / 100d, reader.CurrentContext!.LapStartElapsedSeconds);
            Assert.Equal(cursor.Current.SessionElapsedSeconds, cursor.Current.Scoring!.LapStartSeconds);
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cursor.MoveNextAsync().AsTask());
    }

    [Fact]
    public async Task Dispose_StopsThePollBeforeClosingTheMapAndCompletesPendingMove()
    {
        using var fixture = new PrivateTelemetryMap();
        await using var reader = new LmuSharedMemoryReader(fixture.Map);
        using var stop = new CancellationTokenSource(Timeout);
        await using var cursor = reader.ReadAllAsync(stop.Token).GetAsyncEnumerator();
        Assert.True(await cursor.MoveNextAsync());
        var waiting = cursor.MoveNextAsync().AsTask();
        await reader.DisposeAsync();
        Assert.False(await waiting.WaitAsync(Timeout));
        Assert.Throws<ObjectDisposedException>(() => reader.TryReadConsistentSnapshot(out _, out _));
    }

    [Fact]
    public async Task EarlyExit_ReleasesTheProducerAndAllowsAnotherStream()
    {
        using var fixture = new PrivateTelemetryMap();
        await using var reader = new LmuSharedMemoryReader(fixture.Map);
        using var stop = new CancellationTokenSource(Timeout);
        await using (var active = reader.ReadAllAsync(stop.Token).GetAsyncEnumerator())
        {
            Assert.True(await active.MoveNextAsync());
            await using var competing = reader.ReadAllAsync(stop.Token).GetAsyncEnumerator();
            await Assert.ThrowsAsync<InvalidOperationException>(() => competing.MoveNextAsync().AsTask());
        }
        fixture.Publish(83);
        await using var restarted = reader.ReadAllAsync(stop.Token).GetAsyncEnumerator();
        Assert.True(await restarted.MoveNextAsync());
        Assert.Equal(83, restarted.Current.LapNumber);
    }

    [Fact]
    public async Task FullQueue_StopsBeforeNextReadAndCancellationPreservesBothSlots()
    {
        using var fixture = new PrivateTelemetryMap();
        await using var reader = new LmuSharedMemoryReader(fixture.Map);
        using var stop = new CancellationTokenSource(Timeout);
        int reads = 0;
        using var pump = new LmuSamplePump(_ =>
        {
            var n = Interlocked.Increment(ref reads);
            fixture.Publish(n);
            return Read(reader);
        }, stop.Token, capacity: 2);
        while (pump.Frames.Count < 2) await Task.Delay(3, stop.Token);
        await Task.Delay(35, stop.Token);
        Assert.Equal(2, Volatile.Read(ref reads));
        stop.Cancel();
        var numbers = new List<int>();
        await foreach (var frame in pump.Frames.ReadAllAsync()) numbers.Add(frame.Sample.LapNumber);
        Assert.Equal([1, 2], numbers);
    }

    [Fact]
    public async Task CancellationDuringCopy_StillDeliversTheAcceptedFrame()
    {
        using var fixture = new PrivateTelemetryMap();
        await using var reader = new LmuSharedMemoryReader(fixture.Map);
        using var stop = new CancellationTokenSource(Timeout);
        using var pump = new LmuSamplePump(_ =>
        {
            Assert.False(Thread.CurrentThread.IsThreadPoolThread);
            var frame = Read(reader);
            stop.Cancel();
            return frame;
        }, stop.Token);
        var result = await pump.Frames.ReadAsync().AsTask().WaitAsync(Timeout);
        Assert.Equal(1, result.Sample.Sequence);
        await pump.Frames.Completion.WaitAsync(Timeout);
    }

    [Fact]
    public async Task ProducerFault_FollowsEarlierFramesAndRetainsTheCause()
    {
        using var fixture = new PrivateTelemetryMap();
        await using var reader = new LmuSharedMemoryReader(fixture.Map);
        using var stop = new CancellationTokenSource(Timeout);
        var error = new IOException("private publisher unavailable");
        using var pump = new LmuSamplePump(previous => previous.HasValue ? throw error : Read(reader), stop.Token);
        var first = await pump.Frames.ReadAsync(stop.Token);
        Assert.Equal(1, first.Sample.Sequence);
        var failure = await Assert.ThrowsAsync<IOException>(() => pump.Frames.WaitToReadAsync(stop.Token).AsTask());
        Assert.Same(error, failure);
    }

    private static LmuCapturedFrame Read(LmuSharedMemoryReader reader)
    {
        Assert.True(reader.TryReadConsistentSnapshot(out var sample, out _));
        return new(sample!, reader.CurrentContext!);
    }
}
