using ApexTrace.Core;

namespace ApexTrace.Analysis;

/// <summary>All distances are shared scoring distances. The highlight is a subset
/// of the timed interval. The extra straight is never added to the corner total.</summary>
public sealed record CornerWindow(double StartMeters, double EndMeters, double DeltaSeconds);
public sealed record CornerContext(CornerWindow? Highlight, CornerWindow? FollowingStraight,
    IReadOnlyList<int> OtherLaps, IReadOnlyList<int> SlowerLaps, double? OtherMedianSeconds);

internal static class CornerContextBuilder
{
    public static IReadOnlyList<CornerAnalysisResult> Analyze(TelemetrySession session, LapComparisonResult comparison,
        IReadOnlyList<CornerAnalysisResult> zones)
    {
        if (zones.Count == 0 || comparison.CurrentSeries is not { } a || comparison.ReferenceSeries is not { } b)
            return zones;
        // A repeat is another observation, never the selected lap itself.
        var others = new List<LapDistanceSeries>();
        if (Usable(a.Lap) && Usable(b.Lap) && a.Lap.Stint == b.Lap.Stint)
        {
            // AlignLap can attach a timing record. Exclude by the original identity
            // even when an older session had no resolved lap timing yet.
            foreach (var lap in session.Laps.Where(l => l.Stint == b.Lap.Stint && l.LapNumber != a.Lap.LapNumber &&
                l.LapNumber != b.Lap.LapNumber && Usable(l)))
            {
                if (Math.Abs(lap.LapTimeSeconds - b.Lap.LapTimeSeconds) > b.Lap.LapTimeSeconds * .05) continue;
                var aligned = SessionAnalysisEngine.AlignLap(session, lap);
                if (Math.Abs(aligned.Length - b.Length) <= 2 && aligned.Samples.Count >= 3)
                    others.Add(aligned);
            }
        }
        return zones.Select(zone =>
        {
            double start = zone.StartDistanceMeters, end = zone.EndDistanceMeters;
            var highlight = StrongestChange(a, b, start, end);
            var straight = comparison.Intervals.FirstOrDefault(x => !x.IsCorner && Math.Abs(x.Start - end) < .001);
            double stop = Math.Min(end + 200, straight?.End ?? end);
            var following = stop >= end + 20 && Supported(a, end, stop) && Supported(b, end, stop)
                ? Window(a, b, end, stop) : null;
            var comparable = others.Where(o => Supported(o, start, end))
                .Select(o => (o.Lap.LapNumber, Seconds: Time(o, start, end)))
                .Where(item => double.IsFinite(item.Seconds) && item.Seconds > 0).ToArray();
            var times = comparable.Select(e => e.Seconds).Order().ToArray();
            double? median = times.Length == 0 ? null : (times[(times.Length - 1) / 2] + times[times.Length / 2]) * .5;
            var slower = comparable.Where(p => p.Seconds - zone.ReferenceTimeSeconds >= .05)
                .Select(p => p.LapNumber).ToArray();
            return zone with
            {
                Line = CornerLineComparison.Measure(comparison, start, end),
                Context = new(highlight, following, comparable.Select(o => o.LapNumber).ToArray(), slower, median)
            };
        }).ToArray();
    }

    private static bool Usable(LapRecord lap) => lap.IsComplete && lap.IsValid && lap.LapTimeSeconds > 0 &&
        lap.Timing is not ({ InPits: true } or { Unscored: true } or { ConflictingResultSeconds: not null });

    private static bool Supported(LapDistanceSeries series, double start, double end)
    {
        if (start < 0 || end > series.Length || !double.IsFinite(Time(series, start, end))) return false;
        for (var i = 1; i < series.Samples.Count; i++)
        {
            if (series.Samples[i - 1].LapDistanceMeters >= end) break;
            if (series.Gaps[i] && series.Samples[i].LapDistanceMeters > start) return false;
        }
        return true;
    }

    private static double Time(LapDistanceSeries s, double start, double end) => s.TimeAt(end) - s.TimeAt(start);

    private static CornerWindow? Window(LapDistanceSeries a, LapDistanceSeries b, double start, double end)
    {
        double delta = Time(a, start, end) - Time(b, start, end);
        return double.IsFinite(delta) ? new(start, end, delta) : null;
    }

    private static CornerWindow? StrongestChange(LapDistanceSeries a, LapDistanceSeries b, double start, double end)
    {
        if (!Supported(a, start, end) || !Supported(b, start, end)) return null;
        var width = Math.Min(40, end - start);
        CornerWindow? best = null;
        // Same window in both directions. Sub-metre interpolation does not imply
        // sub-metre precision in the event or world-position channels.
        for (double p = start; ; p += 1)
        {
            var right = Math.Min(end, p + width);
            var candidate = Window(a, b, right - width, right);
            if (candidate != null && (best == null || Math.Abs(candidate.DeltaSeconds) > Math.Abs(best.DeltaSeconds)))
                best = candidate;
            if (right >= end) return best;
        }
    }
}
