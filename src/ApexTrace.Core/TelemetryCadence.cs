namespace ApexTrace.Core;

/// <summary>Counts elapsed-game-time intervals. A long interval can be a
/// pause or a session change, so it is reported separately from sampling Hz.</summary>
public readonly record struct TelemetryCadence
{
    private double Last { get; init; }
    private bool Initialized { get; init; }
    private double ActiveTime { get; init; }
    private int IntervalCount { get; init; }
    public int Interruptions { get; private init; }
    public double LongestIntervalSeconds { get; private init; }
    public double RateHz => ActiveTime > 0 ? IntervalCount / ActiveTime : 0;

    public TelemetryCadence Add(double elapsed)
    {
        if (!double.IsFinite(elapsed)) return this with { Initialized = false };
        var dt = elapsed - Last;
        if (!Initialized || !double.IsFinite(dt) || dt <= 0)
            return this with { Last = elapsed, Initialized = true };
        return this with
        {
            Last = elapsed,
            ActiveTime = dt <= 1 ? ActiveTime + dt : ActiveTime,
            IntervalCount = dt <= 1 ? IntervalCount + 1 : IntervalCount,
            Interruptions = dt > .250001 ? Interruptions + 1 : Interruptions,
            LongestIntervalSeconds = Math.Max(LongestIntervalSeconds, dt)
        };
    }

    public static TelemetryCadence Measure(IReadOnlyList<TelemetrySample> samples)
    {
        var result = new TelemetryCadence();
        for (int i = 0; i < samples.Count; i++) result = result.Add(samples[i].SessionElapsedSeconds);
        return result;
    }
}
