using ApexTrace.Core;

namespace ApexTrace.Analysis;

/// <summary>Locations are distances along the scoring lap. PeakBrake is the
/// input in [0,1], and MinimumGear is the gear engaged at minimum speed.</summary>
public sealed record CornerLapMetrics(
    double EntrySpeedKph, double MinimumSpeedKph, double MinimumDistanceMeters, double ExitSpeedKph,
    double? BrakeStartMeters, double? BrakeReleaseMeters, double? PeakBrake, double? PeakBrakeMeters,
    double? ThrottleStartMeters, double? FullThrottleMeters, double? TurnInMeters, int? MinimumGear)
{
    // Each lap has its own TurnInMeters. These two fields are populated for a
    // paired comparison and use one common, independently measured turn-in.
    public double? CommonTurnInMeters { get; init; }
    public double? TurnInSpeedKph { get; init; }
}

public sealed record CornerPhase(double StartMeters, double EndMeters, double CurrentSeconds, double ReferenceSeconds)
{
    public double DeltaSeconds => CurrentSeconds - ReferenceSeconds;
}

public static class CornerTelemetry
{
    /// <summary>Inspect a fixed scoring interval, never extrapolating across gaps.</summary>
    public static CornerLapMetrics? Measure(LapDistanceSeries series, double startMeters, double endMeters)
    {
        var samples = series.Samples;
        if (samples.Count < 3 || !(startMeters >= 0 && endMeters > startMeters && endMeters <= series.Length))
            return null;
        var first = Bound(samples, startMeters, upper: false);
        var after = Bound(samples, endMeters, upper: true);
        if (after - first < 3) return null;
        var start = samples[first].LapDistanceMeters == startMeters ? first : first - 1;
        var end = samples[after - 1].LapDistanceMeters == endMeters ? after - 1 : after;
        if (start < 0 || end >= samples.Count) return null;
        var elapsed = series.TimeAt(endMeters) - series.TimeAt(startMeters);
        if (!double.IsFinite(elapsed) || elapsed <= 0) return null;
        var min = first;
        bool validBrake = true, validThrottle = true, validSteering = true;
        for (int i = start; i <= end; i++)
        {
            var s = samples[i];
            if ((i > start && series.Gaps[i]) || !s.Quality.IsConsistentSnapshot || !s.Quality.IsPlayerResolved ||
                !double.IsFinite(s.LapDistanceMeters) || !double.IsFinite(s.SpeedMetersPerSecond)
                || s.SpeedMetersPerSecond < 0) return null;
            if (i < first || i >= after) continue;
            // A failed pedal channel must not erase an independent speed trace.
            validBrake &= s.Brake is >= 0 and <= 1;
            validThrottle &= s.Throttle is >= 0 and <= 1;
            validSteering &= s.Steering is >= -1 and <= 1;
            if (s.SpeedMetersPerSecond < samples[min].SpeedMetersPerSecond) min = i;
        }
        var entry = SpeedAt(samples[start], samples[first], startMeters);
        var exit = SpeedAt(samples[after - 1], samples[end], endMeters);
        var minimumSpeed = samples[min].SpeedMetersPerSecond * 3.6;
        var minimumDistance = samples[min].LapDistanceMeters;
        var gear = samples[min].Gear;
        if (entry < minimumSpeed)
            (minimumSpeed, minimumDistance, gear, min) = (entry, startMeters, samples[start].Gear, first);
        if (exit < minimumSpeed)
            (minimumSpeed, minimumDistance, gear, min) = (exit, endMeters, samples[after - 1].Gear, after - 1);

        var brake = validBrake ? CornerActions.MainBrake(series, first, after, min) : null;
        var throttle = validThrottle ? CornerActions.Throttle(series, first, after, min, brake) : default;
        var turn = validSteering ? CornerActions.TurnIn(series, first, after, min) : null;
        return new(entry, minimumSpeed, minimumDistance, exit, brake?.Start, brake?.Release,
            brake?.Peak, brake?.PeakMeters, throttle.Onset, throttle.Full, turn, gear > 0 ? gear : null);
    }

    internal static CornerLapMetrics AtCommonTurnIn(CornerLapMetrics metrics, LapDistanceSeries series, double? d)
    {
        if (!d.HasValue) return metrics;
        var i = Bound(series.Samples, d.Value, upper: false);
        if (i <= 0 || i >= series.Samples.Count || series.Gaps[i]) return metrics;
        return metrics with
        {
            CommonTurnInMeters = d,
            TurnInSpeedKph = SpeedAt(series.Samples[i - 1], series.Samples[i], d.Value)
        };
    }

    private static double SpeedAt(TelemetrySample a, TelemetrySample b, double d)
    {
        var span = b.LapDistanceMeters - a.LapDistanceMeters;
        var f = span > 0 ? (d - a.LapDistanceMeters) / span : 0;
        return double.Lerp(a.SpeedMetersPerSecond, b.SpeedMetersPerSecond, f) * 3.6;
    }

    internal static int Bound(IReadOnlyList<TelemetrySample> samples, double target, bool upper)
    {
        int lo = 0, hi = samples.Count;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            var d = samples[mid].LapDistanceMeters;
            if (d < target || upper && d == target) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }
}
