using ApexTrace.Core;

namespace ApexTrace.Track;

public static partial class RoadSurfaceReconstructor
{
    // A native recording can contain more than one vehicle reference height
    // even after subtracting the suspension travel. Comparing lap-average
    // heights would remove real banking when the driven lines also differ.
    private static void AlignStintHeights(LapRecord[] laps, int holdout, List<Observation>[] observations,
        double[] arc, List<(int Lap, RoadLearningLap Data)>? captured)
    {
        const double block = 12;
        if (holdout < 2 || arc[^1] < 12 * block) return;
        var groups = laps.Take(holdout).Where(l => l.Stint > 0).GroupBy(l => l.Stint)
            .OrderByDescending(g => g.Count()).ToArray();
        if (groups.Length < 2) return;
        var anchor = groups[0].Key;
        var matches = groups.Skip(1).ToDictionary(g => g.Key,
            _ => new Dictionary<int, (double Separation, double Height)>());

        // One co-located pair per block, always against the same reference
        // stint. No transitive corrections. Exclude the entire validation lap.
        for (var i = 0; i < observations.Length; i++)
        {
            int key = (int)(arc[i] / block);
            foreach (var a in observations[i])
            {
                if (!a.Grounded || a.Lap == holdout || laps[a.Lap].Stint != anchor) continue;
                foreach (var b in observations[i])
                {
                    if (!b.Grounded || b.Lap == holdout || !matches.TryGetValue(laps[b.Lap].Stint, out var group))
                        continue;
                    var dx = Math.Abs(a.Offset - b.Offset);
                    if (dx > 0.015 || group.TryGetValue(key, out var old) && old.Separation <= dx) continue;
                    group[key] = (dx, b.Height - a.Height);
                }
            }
        }

        var corrections = new Dictionary<int, double>();
        foreach (var (stint, group) in matches)
        {
            // Even the steepest accepted bank can account for 12 mm across
            // 15 mm of lateral travel. Leave small or spatially local shifts alone.
            if (group.Count < 12 || Median(group.Values.Select(v => v.Height)) is not { } shift
                || Math.Abs(shift) is < 0.015 or > 0.35) continue;
            var inliers = group.Where(p => Math.Abs(p.Value.Height - shift) <= 0.008).ToArray();
            if (inliers.Length < 12 || inliers.Length < 0.8 * group.Count
                || inliers.Select(p => (int)(4 * p.Key * block / arc[^1])).Distinct().Count() < 3) continue;
            corrections[stint] = shift;
        }
        if (corrections.Count == 0) return;
        foreach (var station in observations)
        for (int i = 0; i < station.Count; i++)
        {
            var o = station[i];
            if (corrections.TryGetValue(laps[o.Lap].Stint, out var shift))
                station[i] = o with { Height = o.Height - shift };
        }
        // Keep the bounded cross-session sample cache in exactly the same
        // vertical frame as this fit. Original telemetry and lap keys are untouched.
        if (captured == null) return;
        foreach (var (lap, data) in captured)
        {
            if (!corrections.TryGetValue(laps[lap].Stint, out var shift)) continue;
            for (int i = 0; i < data.Samples.Length; i++)
            {
                var sample = data.Samples[i];
                data.Samples[i] = sample with { Elevation = (float)(sample.Elevation - shift) };
            }
        }
    }
}
