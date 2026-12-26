using ApexTrace.Core;

namespace ApexTrace.Track;

/// <summary>Validate the stored map against driven laps in native LMU metres.
/// A session may finish in a different garage or after an elapsed-time reset.</summary>
public static class LayoutRegistration
{
    public static bool Matches(TrackDefinition map, string label,
        IReadOnlyList<TelemetrySample> samples, IReadOnlyList<LapRecord> laps)
    {
        if (map.CenterLine.Count < 2 || map.Source is not
            (TrackGeometrySource.OfficialAiw or TrackGeometrySource.OfficialGeometry)) return false;
        var conflict = NameDiffers(map, label);
        var valid = laps.Where(RoadSurfaceReconstructor.Eligible)
            .DistinctBy(l => (l.LapNumber, l.StartedAtSeconds)).ToArray();
        if (valid.Length == 0)
            return !conflict && GpsTrackReconstructor.IsStoredGeometryCompatible(map, samples);
        if (conflict && valid.Length < 2) return false;

        var road = map.CenterLine;
        var arc = new double[road.Count + 1];
        for (int i = 0; i < road.Count; i++)
        {
            var p = road[i];
            var q = road[(i + 1) % road.Count];
            arc[i + 1] = arc[i] + double.Hypot(p.X - q.X, p.Y - q.Y);
        }
        if (!double.IsFinite(arc[^1]) || arc[^1] < 1) return false;
        // Include different stints without giving a long, stationary pit sample
        // range a vote. A conflicting name needs independent complete traversals.
        var representatives = new[] { valid[0], valid[valid.Length / 2], valid[^1] }.Distinct().ToArray();
        foreach (var lap in representatives)
        {
            var driven = LapSampleSelector.Select(samples, lap);
            if (!MatchesTraversal(road, arc, driven, lap.Timing?.TrackLengthMeters)) return false;
        }
        return true;
    }

    public static bool NameDiffers(TrackDefinition map, string label) =>
        !string.IsNullOrWhiteSpace(map.Name) && !string.IsNullOrWhiteSpace(label)
        && !string.Equals(map.Name.Trim(), label.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool MatchesTraversal(IReadOnlyList<TrackPoint> road, double[] arc,
        IReadOnlyList<TelemetrySample> driven, double? length)
    {
        if (driven.Count < 12) return false;
        var total = arc[^1];
        var scoringLength = length is > 0 ? length.Value : driven
            .Where(TelemetryPathBuilder.HasReliableTrackCoordinate).Select(s => s.LapDistanceMeters).DefaultIfEmpty().Max();
        if (scoringLength > 100 && Math.Abs(total - scoringLength) > 0.075 * scoringLength) return false;
        int count = 0, matched = 0;
        double? last = null;
        double progress = 0;
        var stride = Math.Max(1, driven.Count / 80);
        for (int i = 0; i + stride < driven.Count; i += stride)
        {
            var a = driven[i];
            var b = driven[i + stride];
            if (!a.Quality.IsWorldPositionValid || !b.Quality.IsWorldPositionValid || a.Scoring?.InPits == true) continue;
            double x = a.WorldPosition.X, y = -a.WorldPosition.Z;
            double dx = b.WorldPosition.X - x, dy = -b.WorldPosition.Z - y;
            double run = double.Hypot(dx, dy);
            if (run is not (> 0.1 and < 250)) continue;
            count++;
            var best = 18.0;
            double? station = null;
            for (int j = 0; j < road.Count; j++)
            {
                var p = road[j];
                var q = road[(j + 1) % road.Count];
                double step = arc[j + 1] - arc[j];
                if (step is not (> 0.001 and <= 35) || Math.Abs(p.X - x) > 55 || Math.Abs(p.Y - y) > 55) continue;
                double tx = (q.X - p.X) / step, ty = (q.Y - p.Y) / step;
                if (dx * tx + dy * ty < run * 0.42) continue;
                double along = Math.Clamp((x - p.X) * tx + (y - p.Y) * ty, 0, step);
                double offset = double.Hypot(x - p.X - along * tx, y - p.Y - along * ty);
                if (offset >= best) continue;
                var height = double.Lerp(p.ElevationMeters, q.ElevationMeters, along / step);
                if (a.Quality.HasElevation && Math.Abs(a.WorldPosition.Y - height) > 2.5 + 0.75 * offset) continue;
                best = offset;
                station = arc[j] + along;
            }
            if (station is not { } current) continue;
            if (last.HasValue) progress += Math.IEEERemainder(current - last.Value, total);
            last = current;
            matched++;
        }
        return count >= 10 && matched >= count * 0.88 && progress > total * 0.78 && progress < total * 1.12;
    }
}
