using ApexTrace.Core;

namespace ApexTrace.Analysis;

internal static class CornerZones
{
    private readonly record struct Turn(double Start, double End, int Direction);

    /// <summary>One set of non-overlapping intervals from a complete baseline, including brake approach.</summary>
    internal static IEnumerable<(double Start, double End)> Detect(LapDistanceSeries guide)
    {
        var turns = new List<Turn>();
        foreach (var s in guide.Samples)
        {
            if (!s.Quality.IsConsistentSnapshot || !s.Quality.IsPlayerResolved ||
                !double.IsFinite(s.SpeedMetersPerSecond) || s.SpeedMetersPerSecond < 8 ||
                !double.IsFinite(s.Steering) || Math.Abs(s.Steering) is < .075 or > 1) continue;
            var sign = Math.Sign(s.Steering);
            var distance = s.LapDistanceMeters;
            if (turns.Count == 0 || turns[^1].Direction != sign || distance - turns[^1].End > 32)
                turns.Add(new(distance, distance, sign));
            else turns[^1] = turns[^1] with { End = distance };
        }
        // A steering reversal alone is often just a correction. Combine close turns,
        // then split the complex before each distinct new braking phase. This keeps
        // the brake, speed minimum and throttle application from the same manoeuvre.
        var complexes = new List<Turn>();
        foreach (var turn in turns.Where(t => t.End - t.Start >= 15))
        {
            if (complexes.Count > 0 && turn.Start - complexes[^1].End <= 55)
                complexes[^1] = complexes[^1] with { End = turn.End };
            else complexes.Add(turn);
        }
        var brakes = CornerActions.Brakes(guide, 0, guide.Samples.Count)
            .Where(action => action.Start.HasValue).Select(action => action.Start!.Value).ToArray();
        double lastEnd = 0;
        for (var i = 0; i < complexes.Count; i++)
        {
            var c = complexes[i];
            var lower = i == 0 ? 0 : complexes[i - 1].End;
            var phases = brakes.Where(d => d >= Math.Max(lower, c.Start - 180) && d < c.End - 10).ToArray();
            var approach = phases.Length == 0 ? c.Start - 35 : Math.Min(c.Start - 35, phases[0] - 30);
            var entry = Math.Round(Math.Max(lastEnd, approach) * 2) / 2;
            var exit = Math.Min(guide.Length, Math.Ceiling(c.End + 60));
            if (i + 1 < complexes.Count)
            {
                var next = complexes[i + 1];
                var nextBrake = brakes.FirstOrDefault(d => d > c.End && d >= next.Start - 180 && d < next.End, next.Start);
                exit = Math.Min(exit, Math.Max(c.End, Math.Floor(Math.Min(next.Start - 35, nextBrake - 30))));
            }
            foreach (var brake in phases.Skip(1))
            {
                var split = Math.Floor(brake - 25);
                if (split - entry < 45 || exit - split < 45) continue;
                yield return (entry, split);
                entry = split;
            }
            if (exit > entry) yield return (entry, exit);
            lastEnd = exit;
        }
    }

    internal static IReadOnlyList<CornerAnalysisResult> Measure(LapComparisonResult comparison)
    {
        if (!comparison.IsAvailable || comparison.CurrentSeries is not { } a || comparison.ReferenceSeries is not { } b)
            return [];
        var results = new List<CornerAnalysisResult>();
        var number = 0;
        foreach (var interval in comparison.Intervals.Where(x => x.IsCorner))
        {
            number++;
            var current = CornerTelemetry.Measure(a, interval.Start, interval.End);
            var reference = CornerTelemetry.Measure(b, interval.Start, interval.End);
            if (current == null || reference == null) continue;
            var guide = comparison.ZoneSeries;
            var baseline = guide == a ? current : guide == b ? reference : guide == null ? null :
                CornerTelemetry.Measure(guide, interval.Start, interval.End);
            current = CornerTelemetry.AtCommonTurnIn(current, a, baseline?.TurnInMeters);
            reference = CornerTelemetry.AtCommonTurnIn(reference, b, baseline?.TurnInMeters);
            var first = CornerTelemetry.Bound(a.Samples, interval.Start, upper: false);
            var after = CornerTelemetry.Bound(a.Samples, interval.End, upper: true);
            var points = a.Samples.Skip(first).Take(after - first).Where(s => s.Quality.IsWorldPositionValid)
                .Select(TrackPoint.FromSample).ToArray();
            results.Add(new CornerAnalysisResult($"弯组 {number}", interval.Start, current.MinimumDistanceMeters,
                interval.End, current.EntrySpeedKph, current.MinimumSpeedKph, current.ExitSpeedKph,
                current.BrakeStartMeters, current.PeakBrake ?? 0, a.TimeAt(interval.End) - a.TimeAt(interval.Start),
                b.TimeAt(interval.End) - b.TimeAt(interval.Start), points)
            {
                CurrentMetrics = current, ReferenceMetrics = reference, Phases = PhaseTimes(a, b, interval, baseline),
                ReferenceBrakeStartMeters = reference.BrakeStartMeters, ThrottleStartMeters = current.ThrottleStartMeters,
                ReferenceThrottleStartMeters = reference.ThrottleStartMeters,
                ReferenceMinimumSpeedKph = reference.MinimumSpeedKph, ReferenceExitSpeedKph = reference.ExitSpeedKph
            });
        }
        return results;
    }

    // Both clocks are read at the SAME two physical stations. Moving the cuts
    // to each driver's own event positions would turn a later brake application
    // into an apparent gain even if both speed profiles were identical.
    private static IReadOnlyList<CornerPhase> PhaseTimes(LapDistanceSeries a, LapDistanceSeries b,
        ComparisonInterval zone, CornerLapMetrics? baseline)
    {
        if (baseline?.TurnInMeters is not { } turn) return [];
        var low = baseline.MinimumDistanceMeters;
        if (turn <= zone.Start || low <= turn || low >= zone.End) return [];
        CornerPhase At(double start, double end) =>
            new(start, end, a.TimeAt(end) - a.TimeAt(start), b.TimeAt(end) - b.TimeAt(start));
        CornerPhase[] phases = [At(zone.Start, turn), At(turn, low), At(low, zone.End)];
        return phases.All(p => p.CurrentSeconds > 0 && p.ReferenceSeconds > 0 && double.IsFinite(p.DeltaSeconds))
            ? phases : [];
    }
}
