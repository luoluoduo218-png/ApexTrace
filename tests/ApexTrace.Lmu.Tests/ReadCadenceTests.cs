using System.Diagnostics;
using ApexTrace.Lmu;
using Xunit.Abstractions;

namespace ApexTrace.Lmu.Tests;

public sealed class ReadCadenceTests(ITestOutputHelper log)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PrivateMap_ReportsObservedFramesAt100Hz(bool slowConsumer)
    {
        const int updates = 180;
        using var fixture = new PrivateTelemetryMap();
        await using var reader = new LmuSharedMemoryReader(fixture.Map);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var stream = reader.ReadAllAsync(timeout.Token).GetAsyncEnumerator();
        Assert.True(await stream.MoveNextAsync());
        var clock = Stopwatch.StartNew();
        var publisher = Task.Factory.StartNew(() =>
        {
            using var tick = new LmuPollTimer(TimeSpan.FromMilliseconds(10), timeout.Token);
            for (int i = 1; i <= updates && tick.WaitNext(); i++)
                fixture.Publish(i);
            return clock.Elapsed.TotalSeconds;
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        int count = 0, last = 0, maxStep = 0, stalls = 0;
        try
        {
            while (last < updates && await stream.MoveNextAsync())
            {
                var sample = stream.Current;
                var number = sample.LapNumber;
                Assert.InRange(number, last + 1, updates);
                Assert.Equal(sample.SessionElapsedSeconds, reader.CurrentContext!.LapStartElapsedSeconds);
                maxStep = Math.Max(maxStep, number - last);
                count++;
                last = number;
                if (slowConsumer && stalls < 4 && last >= (stalls + 1) * 35)
                {
                    stalls++;
                    await Task.Delay(80, timeout.Token);
                }
            }
        }
        finally
        {
            timeout.Cancel();
            var seconds = await publisher;
            log.WriteLine($"LMU private fixture: received {count}/{updates} updates, publisher {seconds:F3}s, " +
                $"observed {count / seconds:F1} Hz, largest ET step {maxStep * 10} ms, consumer stalls {stalls}.");
        }
        // This is an observed throughput report, not a scheduling guarantee on CI.
        Assert.Equal(updates, last);
    }
}
