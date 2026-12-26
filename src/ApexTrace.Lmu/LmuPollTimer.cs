using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ApexTrace.Lmu;

/// <summary>Interruptible deadlines on a private timer. No global timer
/// resolution change, spin loop or wait on LMU's own event handles.</summary>
internal sealed class LmuPollTimer : IDisposable
{
    private readonly CancellationToken _stop;
    private readonly long _period;
    private readonly WaitHandle[]? _handles;
    private long _deadline;

    public LmuPollTimer(TimeSpan interval, CancellationToken stop)
    {
        _stop = stop;
        _period = Math.Max(1, (long)(Stopwatch.Frequency * interval.TotalSeconds));
        var timer = CreateWaitableTimerExW(0, 0, HighResolution, Synchronize | ModifyState);
        if (timer.IsInvalid)
        {
            // Windows before high-resolution waitable timers.
            timer.Dispose();
            timer = CreateWaitableTimerExW(0, 0, 0, Synchronize | ModifyState);
        }
        if (timer.IsInvalid) timer.Dispose();
        else _handles = [stop.WaitHandle, new TimerHandle(timer)];
        _deadline = Stopwatch.GetTimestamp();
    }

    public bool WaitNext(bool idle = false)
    {
        if (_stop.IsCancellationRequested) return false;
        var now = Stopwatch.GetTimestamp();
        _deadline += idle ? 2 * _period : _period;
        // A suspension or scheduler delay must not result in a burst of reads.
        if (_deadline <= now) _deadline += ((now - _deadline) / _period + 1) * _period;
        var remaining = _deadline - now;
        if (_handles != null)
        {
            // Negative relative due times use 100 ns units and ignore wall-clock adjustments.
            long due = -Math.Max(1, remaining * TimeSpan.TicksPerSecond / Stopwatch.Frequency);
            if (SetWaitableTimer(_handles[1].SafeWaitHandle, ref due, 0, 0, 0, false))
                return WaitHandle.WaitAny(_handles) == 1;
        }
        var ms = Math.Max(1, (int)Math.Ceiling(remaining * 1000d / Stopwatch.Frequency));
        return !_stop.WaitHandle.WaitOne(ms);
    }

    public void Dispose() => _handles?[1].Dispose();

    private sealed class TimerHandle : WaitHandle
    {
        public TimerHandle(SafeWaitHandle timer) => SafeWaitHandle = timer;
    }

    private const uint HighResolution = 2, Synchronize = 0x100000, ModifyState = 2;

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period,
        nint callback, nint argument, [MarshalAs(UnmanagedType.Bool)] bool resume);
}
