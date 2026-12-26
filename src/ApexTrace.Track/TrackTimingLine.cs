using ApexTrace.Core;

namespace ApexTrace.Track;

/// <summary>
/// An LMU Broadcast waypoint sequence can begin anywhere on the circuit. Locate
/// the line on the main route without rotating its geometry or changing its origin.
/// </summary>
public static class TrackTimingLine
{
    private const double MaxCrossingGapSeconds = 0.25;
    private const double AgreementMeters = 4;

    public static TrackDefinition Align(TrackDefinition track,
        IReadOnlyList<TelemetrySample> samples, IReadOnlyList<LapRecord> laps)
    {
        var road = track.CenterLine;
        if (road.Count < 2 || track.Source is TrackGeometrySource.RuntimeReconstructionPartial
            or TrackGeometrySource.ProtectedContent) return track;

        // Use the original lap transition, not the first non-negative scoring distance.
        // mLapDist can still belong to the preceding lap for multiple telemetry frames.
        var starts = new Dictionary<(int Lap, double Time), int>();
        for (var i = 1; i < samples.Count; i++)
        {
            var first = samples[i];
            if (first.LapNumber != samples[i - 1].LapNumber + 1) continue;
            var key = (first.LapNumber, first.SessionElapsedSeconds);
            if (!starts.TryAdd(key, i)) starts[key] = -1; // Ambiguous after a session reset.
        }

        var arc = new double[road.Count + 1];
        for (var i = 0; i < road.Count; i++)
        {
            var a = road[i];
            var b = road[(i + 1) % road.Count];
            arc[i + 1] = arc[i] + double.Hypot(b.X - a.X, b.Y - a.Y);
        }
        if (!double.IsFinite(arc[^1])) return track;
        // Only use the seam if short, directionally continuous and on one level.
        // A discontinuity at either end of a reconstructed lap is not a closure.
        var closed = arc[^2] > 100 && arc[^1] - arc[^2] <= 25
            && Math.Abs(road[^1].ElevationMeters - road[0].ElevationMeters) <= 3
            && arc[1] <= 35 && arc[^2] - arc[^3] <= 35
            && IsForward(road[^2], road[^1], road[0]) && IsForward(road[^1], road[0], road[1]);
        var stations = new List<double>();
        foreach (var lap in laps)
        {
            if (!RoadSurfaceReconstructor.Eligible(lap)
                || !starts.Remove((lap.LapNumber, lap.StartedAtSeconds), out var index) || index < 1) continue;
            var time = lap.Timing?.StartSeconds ?? lap.StartedAtSeconds;
            var crossing = LocateCrossing(samples, index, time);
            if (crossing is null) continue;
            var projected = Project(crossing.Value, road, closed);
            if (projected is not { Offset: <= 12 } hit) continue;
            if (track.PitLanePaths.Any(path => Project(crossing.Value, path, false) is { } pit
                    && pit.Offset + 1 < hit.Offset)) continue;
            stations.Add(arc[hit.Segment] + hit.Along);
        }

        if (stations.Count < 2) return track;
        // Unwrap the cluster around the most strongly supported observation. A
        // split vote (for example two equally likely branches) cannot locate a line.
        double Gap(double a, double b) => closed ? Math.IEEERemainder(a - b, arc[^1]) : a - b;
        var seed = stations.MaxBy(a => stations.Count(b => Math.Abs(Gap(a, b)) <= AgreementMeters));
        var nearby = stations.Select(value => Gap(value, seed))
            .Where(delta => Math.Abs(delta) <= AgreementMeters).Order().ToArray();
        if (nearby.Length <= stations.Count / 2) return track;
        var station = seed + (nearby[(nearby.Length - 1) / 2] + nearby[nearby.Length / 2]) * 0.5;
        if (closed) station = (station + arc[^1]) % arc[^1];
        return track with { CenterLine = Mark(road, arc, station) };
    }

    private static bool IsForward(TrackPoint a, TrackPoint b, TrackPoint c) =>
        (b.X - a.X) * (c.X - b.X) + (b.Y - a.Y) * (c.Y - b.Y) > 0;

    private static Crossing? LocateCrossing(IReadOnlyList<TelemetrySample> samples, int index, double time)
    {
        var start = samples[index];
        if (!double.IsFinite(time) || Math.Abs(time - start.SessionElapsedSeconds) > MaxCrossingGapSeconds
            || !IsUsablePair(samples[index - 1], start)) return null;

        // A confirmed scoring time can precede the first frame with the new lap
        // number by several samples. Interpolate only between measured positions.
        while (index > 1 && samples[index - 1].SessionElapsedSeconds > time)
        {
            index--;
            if (!IsUsablePair(samples[index - 1], samples[index])) return null;
        }
        while (index + 1 < samples.Count && samples[index].SessionElapsedSeconds < time)
        {
            index++;
            if (!IsUsablePair(samples[index - 1], samples[index])) return null;
        }
        var first = samples[index - 1];
        var last = samples[index];
        var fraction = (time - first.SessionElapsedSeconds) / (last.SessionElapsedSeconds - first.SessionElapsedSeconds);
        if (fraction is < 0 or > 1) return null;
        var a = first.WorldPosition;
        var b = last.WorldPosition;
        var dx = b.X - a.X;
        var dy = a.Z - b.Z;
        var length = double.Hypot(dx, dy);
        if (length < 0.01) return null;
        return new Crossing(a.X + fraction * dx, -a.Z + fraction * dy, a.Y + fraction * (b.Y - a.Y),
            dx / length, dy / length);
    }

    private static bool IsUsablePair(TelemetrySample a, TelemetrySample b)
    {
        static bool Usable(TelemetrySample s) => s.Quality.IsConsistentSnapshot && s.Quality.IsPlayerResolved
            && s.Quality.IsWorldPositionValid && s.Scoring?.InPits != true
            && double.IsFinite(s.WorldPosition.X) && double.IsFinite(s.WorldPosition.Y) && double.IsFinite(s.WorldPosition.Z);
        var dt = b.SessionElapsedSeconds - a.SessionElapsedSeconds;
        return dt is > 0 and <= MaxCrossingGapSeconds && Usable(a) && Usable(b)
            && Math.Abs(b.WorldPosition.Y - a.WorldPosition.Y) <= 2
            && double.Hypot(b.WorldPosition.X - a.WorldPosition.X, b.WorldPosition.Z - a.WorldPosition.Z) <= 125 * dt;
    }

    private static Projection? Project(Crossing car, IReadOnlyList<TrackPoint> road, bool closed)
    {
        Projection? best = null;
        for (var i = 0; i < (closed ? road.Count : road.Count - 1); i++)
        {
            var a = road[i];
            var b = road[(i + 1) % road.Count];
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var length = double.Hypot(dx, dy);
            if (length is not (> 0.01 and <= 35)) continue;
            // Reject the opposite direction or another level of a crossing.
            if ((dx * car.ForwardX + dy * car.ForwardY) / length < 0.7) continue;
            var along = ((car.X - a.X) * dx + (car.Y - a.Y) * dy) / length;
            if (along < -0.2 || along > length + 0.2) continue;
            along = Math.Clamp(along, 0, length);
            var t = along / length;
            var elevation = a.ElevationMeters + t * (b.ElevationMeters - a.ElevationMeters);
            if (!double.IsFinite(elevation) || Math.Abs(elevation - car.Elevation) > 4) continue;
            var offset = double.Hypot(car.X - a.X - t * dx, car.Y - a.Y - t * dy);
            if (best is null || offset < best.Value.Offset) best = new(i, along, offset);
        }
        return best;
    }

    private static IReadOnlyList<TrackPoint> Mark(IReadOnlyList<TrackPoint> road, double[] arc, double station)
    {
        var marked = road.Select(point => point.IsTimingLine ? point with { IsTimingLine = false } : point).ToList();
        var next = Array.FindIndex(arc, distance => distance >= station);
        if (next < 0) return road;
        var nearest = next == 0 || arc[next] - station <= station - arc[next - 1] ? next : next - 1;
        if (Math.Abs(arc[nearest] - station) <= 0.05)
        {
            nearest %= marked.Count;
            marked[nearest] = marked[nearest] with { IsTimingLine = true };
            return marked;
        }

        // Insert an annotation on the existing segment. Keep all original points,
        // preserve interpolated widths only where supported on both sides.
        var a = marked[next - 1];
        var b = marked[next % marked.Count];
        var length = arc[next] - arc[next - 1];
        var t = (station - arc[next - 1]) / length;
        double Mix(double left, double right) => left + (right - left) * t;
        double? MixKnown(double? left, double? right) => left is { } l && right is { } r ? Mix(l, r) : null;
        // The seam has no next scoring station. Keep the last available one
        // rather than extending the lap's distance domain with a geometric offset.
        marked.Insert(next, new TrackPoint(
            next == marked.Count ? a.DistanceMeters : Mix(a.DistanceMeters, b.DistanceMeters),
            Mix(a.X, b.X), Mix(a.Y, b.Y), Mix(a.ElevationMeters, b.ElevationMeters),
            PathLateralMeters: MixKnown(a.PathLateralMeters, b.PathLateralMeters),
            HasLeftCurb: a.HasLeftCurb && b.HasLeftCurb, HasRightCurb: a.HasRightCurb && b.HasRightCurb,
            LeftTrackEdgeMeters: MixKnown(a.LeftTrackEdgeMeters, b.LeftTrackEdgeMeters),
            RightTrackEdgeMeters: MixKnown(a.RightTrackEdgeMeters, b.RightTrackEdgeMeters)) { IsTimingLine = true });
        return marked;
    }

    private readonly record struct Crossing(double X, double Y, double Elevation, double ForwardX, double ForwardY);
    private readonly record struct Projection(int Segment, double Along, double Offset);
}
