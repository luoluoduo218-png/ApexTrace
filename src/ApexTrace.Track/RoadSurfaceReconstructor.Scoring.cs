using ApexTrace.Core;

namespace ApexTrace.Track;

public static partial class RoadSurfaceReconstructor
{
    private static double PairLimit(IReadOnlyList<TelemetrySample> path)
    {
        // A fixed quarter-second limit spans up to 25 lost frames at 100 Hz.
        var stride = Math.Max(1, path.Count / 128);
        var intervals = new List<double>();
        for (int i = 1; i < path.Count; i += stride)
        {
            var dt = path[i].SessionElapsedSeconds - path[i - 1].SessionElapsedSeconds;
            if (dt is > 0 and <= 0.25) intervals.Add(dt);
        }
        return Math.Clamp((Median(intervals) ?? 0.02) * 2.5, 0.04, 0.25);
    }

    private static bool Continuous(TelemetrySample a, TelemetrySample b, double limit)
    {
        var dt = b.SessionElapsedSeconds - a.SessionElapsedSeconds;
        if (dt is not > 0 || dt > limit) return false;
        var travel = double.Hypot(b.WorldPosition.X - a.WorldPosition.X, b.WorldPosition.Z - a.WorldPosition.Z);
        return travel < 12 && travel <= 0.3 + 1.35 * dt * Math.Max(a.SpeedMetersPerSecond, b.SpeedMetersPerSecond)
            && Math.Abs(b.WorldPosition.Y - a.WorldPosition.Y) < 0.25 + 0.45 * travel
            && (a.Scoring == null || b.Scoring == null || a.Scoring.VehicleId == b.Scoring.VehicleId);
    }

    // The signed edge and lateral position are one scoring packet (typically
    // 5 Hz). Subtracting that stale position from a fresh world crossing adds
    // the car's lateral motion since the previous packet to the road width.
    private static (double? Lateral, double? Edge) BoundaryReading(IReadOnlyList<TelemetrySample> path,
        int k, TelemetrySample nearest, Station station, double fraction, double pairLimit)
    {
        static bool Same(TelemetrySample a, TelemetrySample b) => a.LapDistanceMeters == b.LapDistanceMeters
            && a.PathLateralMeters == b.PathLateralMeters && a.TrackEdgeMeters == b.TrackEdgeMeters;
        static double? Edge(double? e) => e is (>= -32 and <= -0.25) or (>= 0.25 and <= 32) ? e : null;
        (double? Lateral, double? Edge) raw = (nearest.PathLateralMeters is >= -28 and <= 28 ? nearest.PathLateralMeters : null,
            Edge(nearest.TrackEdgeMeters));
        if (k == 0 || raw.Lateral == null) return raw;

        // Only use an uninterrupted bracket from this lap, without extrapolating
        // a packet across a scoring reset or a missing telemetry interval.
        int i = k - 1, j = k;
        while (i > 0 && Same(path[i - 1], path[i]))
        {
            if (!Usable(path[i - 1]) || !Continuous(path[i - 1], path[i], pairLimit)
                || path[k].SessionElapsedSeconds - path[i - 1].SessionElapsedSeconds > 0.25)
            {
                // The old value may have been held through a dropout. Only
                // a fresh reading at the crossing can still support this side.
                return Same(path[i], nearest) ? (null, null) : raw;
            }
            i--;
        }
        while (j < path.Count && Same(path[i], path[j]))
        {
            j++;
            if (j == path.Count || !Usable(path[j]) || !Continuous(path[j - 1], path[j], pairLimit)
                || path[j].SessionElapsedSeconds - path[i].SessionElapsedSeconds > 0.25) return raw;
        }
        var a = path[i];
        var b = path[j];
        var dt = b.SessionElapsedSeconds - a.SessionElapsedSeconds;
        if (dt is not (> 0 and <= 0.25) || b.LapDistanceMeters - a.LapDistanceMeters is not (> 0 and <= 28)
            || a.PathLateralMeters is not (>= -28 and <= 28) || b.PathLateralMeters is not (>= -28 and <= 28)
            || Math.Abs(a.PathLateralMeters.Value - b.PathLateralMeters.Value) > 0.2 + dt * 20) return raw;
        double time = double.Lerp(path[k - 1].SessionElapsedSeconds, path[k].SessionElapsedSeconds, fraction);
        double t = (time - a.SessionElapsedSeconds) / dt;
        if (a.Scoring?.Position is { } p && b.Scoring?.Position is { } q)
        {
            var run = (q.X - p.X) * station.Tx + (p.Z - q.Z) * station.Ty;
            var along = (station.X - p.X) * station.Tx + (station.Y + p.Z) * station.Ty;
            if (run is not (> 0.01 and <= 28) || !(along >= 0 && along <= run)
                || double.Hypot(p.X - a.WorldPosition.X, p.Z - a.WorldPosition.Z) > 3
                || double.Hypot(q.X - b.WorldPosition.X, q.Z - b.WorldPosition.Z) > 3) return raw;
            t = along / run;
        }
        // A change in sign is a change of side, never a width passing through
        // zero. Keep the original observed side and never infer the other one.
        double? edge = raw.Edge;
        if (Edge(a.TrackEdgeMeters) is { } ea && Edge(b.TrackEdgeMeters) is { } eb && ea * eb > 0)
            edge = double.Lerp(ea, eb, t);
        return (double.Lerp(a.PathLateralMeters.Value, b.PathLateralMeters.Value, t), edge);
    }
}
