using System.Threading.Channels;
using ApexTrace.Core;

namespace ApexTrace.Lmu;

internal sealed record LmuCapturedFrame(TelemetrySample Sample, LmuSessionContext Context);

/// <summary>One reader owns the map buffers. Consumers may briefly stall
/// without stopping the reader or running their work on its polling thread.</summary>
internal sealed class LmuSamplePump : IDisposable
{
    private readonly CancellationTokenSource _stop;
    private readonly Thread _thread;
    private readonly Channel<LmuCapturedFrame> _frames;
    public ChannelReader<LmuCapturedFrame> Frames => _frames.Reader;

    public LmuSamplePump(Func<long?, LmuCapturedFrame?> read, CancellationToken stop, int capacity = 1024)
    {
        _frames = Channel.CreateBounded<LmuCapturedFrame>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleWriter = true,
            SingleReader = true,
            AllowSynchronousContinuations = false
        });
        _stop = CancellationTokenSource.CreateLinkedTokenSource(stop);
        _thread = new Thread(() => Poll(read, capacity)) { IsBackground = true, Name = "ApexTrace LMU reader" };
        try { _thread.Start(); }
        catch
        {
            _stop.Dispose();
            throw;
        }
    }

    private void Poll(Func<long?, LmuCapturedFrame?> read, int capacity)
    {
        var stop = _stop.Token;
        Exception? error = null;
        try
        {
            // The SDK's DataEvent is auto-reset. Consuming it without the
            // HoldEvent protocol interferes with other readers. Poll only.
            using var timer = new LmuPollTimer(TimeSpan.FromMilliseconds(2.5), stop);
            long? previous = null;
            int unchanged = 0;
            while (!stop.IsCancellationRequested)
            {
                // Reserve room *before* touching the map. Even if stop arrives
                // while verifying the two copies, the frame still has a slot.
                // Only this producer writes or completes the channel.
                if (_frames.Reader.Count == capacity)
                    _frames.Writer.WaitToWriteAsync().AsTask().Wait(stop);
                if (stop.IsCancellationRequested) break;
                var frame = read(previous);
                if (frame != null)
                {
                    unchanged = 0;
                    previous = BitConverter.DoubleToInt64Bits(frame.Sample.SessionElapsedSeconds);
                    if (!_frames.Writer.TryWrite(frame))
                        throw new InvalidOperationException("The LMU reader lost its reserved queue slot.");
                }
                else if (unchanged < 100) unchanged++;
                // After a quarter-second pause halve the wakeups. The 5 ms
                // idle interval still checks twice per normal 100 Hz update.
                if (!timer.WaitNext(idle: unchanged == 100)) break;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { error = ex; }
        finally { _frames.Writer.TryComplete(error); }
    }

    // Only the owning reader stops this producer, under its lifetime lock.
    public void Dispose()
    {
        _stop.Cancel();
        _thread.Join();
        _stop.Dispose();
    }
}
