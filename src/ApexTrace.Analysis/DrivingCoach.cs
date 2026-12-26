using ApexTrace.Core;

namespace ApexTrace.Analysis;

public enum CoachLevel { Insufficient, Observation, Repeated }

public sealed record CoachPlan(CoachLevel Level, string Summary, string NextStep,
    IReadOnlyList<LapRecord> PracticeLaps, IReadOnlyList<CoachCard> Cards);

/// <summary>LossSeconds is the median corner time of EvidenceLaps minus the
/// time of a real ReferenceLap. StraightDeltaSeconds is reported separately.
/// CurrentLap is one representative evidence lap for the replay.</summary>
public sealed record CoachCard(CoachLevel Level, string Zone, string Title, string Phase,
    double StartMeters, double EndMeters, double FocusMeters, LapRecord CurrentLap,
    LapRecord ReferenceLap, IReadOnlyList<LapRecord> EvidenceLaps, double LossSeconds,
    double? StraightDeltaSeconds, string Metric, IReadOnlyList<string> Evidence,
    string Practice, string Validation)
{
    public IReadOnlyList<LapRecord> ReferenceLaps { get; init; } = [];
}

public static partial class DrivingCoach
{
    private const double MinimumLoss = .05;
    private sealed record Zone(string Name, double Start, double End, double? Turn, double? Low, double? StraightEnd);
    private sealed record Pass(LapRecord Lap, double Time, CornerLapMetrics Metrics, double[] Phases, double? Straight);
    private sealed record Section(Zone Zone, Pass[] Passes);

    public static CoachPlan Analyze(TelemetrySession session, SetupDiagnosis diagnosis,
        LapComparisonResult comparison, IReadOnlyList<CornerAnalysisResult> zones)
    {
        if (!comparison.IsAvailable || zones.Count == 0) return Insufficient();
        var laps = diagnosis.ComparableLaps.ToArray();
        if (laps.Length < 2 && comparison is { CurrentLap: { } current, ReferenceLap: { } reference })
            laps = [current, reference];
        if (laps.Length < 2 || laps.Any(l => !Usable(l) || !session.Laps.Contains(l) || l.Stint != laps[0].Stint)
            || laps.DistinctBy(l => l.LapNumber).Count() != laps.Length)
            return Insufficient();

        var conditions = laps.Select(lap => diagnosis.Screening.FirstOrDefault(x => x.Lap == lap)
            ?? EvidenceRecommendationEngine.InspectLap(session, lap)).ToArray();
        var issue = EvidenceRecommendationEngine.CompareConditions(conditions);
        if (issue.Length > 0 && laps.Length != 2) return Insufficient();

        // A single projection per physical lap. No per-lap call to AnalyzeCorners,
        // which also inspects all other laps and builds map and line geometry.
        LapDistanceSeries Read(LapRecord lap) =>
            comparison.CurrentLap == lap && comparison.CurrentSeries != null ? comparison.CurrentSeries :
            comparison.ReferenceLap == lap && comparison.ReferenceSeries != null ? comparison.ReferenceSeries :
            comparison.ZoneSeries?.Lap == lap ? comparison.ZoneSeries : SessionAnalysisEngine.AlignLap(session, lap);
        var series = laps.Select(Read).ToArray();
        if (series.Any(s => s.Samples.Count < 3 || !double.IsFinite(s.Length) || s.Length < 100 ||
            Math.Abs(s.Length - series[0].Length) > 2)) return Insufficient();
        var intervals = Zones(session, comparison, zones, series);
        var sections = intervals.Select(zone => new Section(zone, series
            .Select((s, i) => Measure(s, laps[i], zone)).OfType<Pass>().OrderBy(p => p.Time).ToArray())).ToArray();

        if (laps.Length >= 4)
        {
            var cards = sections.Select(Repeated).OfType<CoachCard>()
                .OrderByDescending(c => c.LossSeconds).ThenByDescending(c => c.EvidenceLaps.Count)
                .ThenBy(c => c.StartMeters).Take(3).ToArray();
            if (cards.Length != 0) return RepeatedPlan(laps, cards);
        }

        // For an observation, keep one actual pair across all intervals.
        // Prefer similar overall pace, never the most extreme corner pair.
        var sorted = laps.OrderBy(l => l.LapTimeSeconds).ToArray();
        var pair = sorted.Zip(sorted.Skip(1), (fast, slow) => (fast, slow))
            .MinBy(p => p.slow.LapTimeSeconds - p.fast.LapTimeSeconds);
        var observed = sections.Select(section => Observe(section, pair.slow, pair.fast, issue))
            .OfType<CoachCard>().MaxBy(c => c.LossSeconds);
        return observed == null ? Insufficient() : ObservationPlan(observed, issue);
    }

    private static bool Usable(LapRecord lap) => lap.IsValid && lap.IsComplete &&
        lap.LapTimeSeconds > 0 && double.IsFinite(lap.LapTimeSeconds) &&
        lap.Timing is not ({ InPits: true } or { Unscored: true } or { ConflictingResultSeconds: not null });

    private static Zone[] Zones(TelemetrySession session, LapComparisonResult comparison,
        IReadOnlyList<CornerAnalysisResult> zones, LapDistanceSeries[] series)
    {
        // Reuse the exact clock cuts displayed by the two-lap comparison.
        // If its default pair belongs to a different stint, apply that view's
        // guide selection to the practice stint once, before measuring any lap.
        if (comparison.ZoneSeries is not { } guide || guide.Lap.Stint == series[0].Lap.Stint)
            return zones.Select(z =>
            {
                var straight = comparison.Intervals.FirstOrDefault(i => !i.IsCorner &&
                    Math.Abs(i.Start - z.EndDistanceMeters) < .001);
                var stop = Math.Min(z.EndDistanceMeters + 200,
                    straight?.End ?? z.Context?.FollowingStraight?.EndMeters ?? z.EndDistanceMeters);
                return new Zone(z.Name, z.StartDistanceMeters, z.EndDistanceMeters,
                    z.Phases.Count == 3 ? z.Phases[0].EndMeters : null,
                    z.Phases.Count == 3 ? z.Phases[1].EndMeters : null,
                    stop - z.EndDistanceMeters >= 20 ? stop : null);
            }).ToArray();

        var best = session.Laps.Where(l => Usable(l) && l.Stint == series[0].Lap.Stint)
            .MinBy(l => l.LapTimeSeconds)!;
        var basis = series.FirstOrDefault(s => s.Lap.LapNumber == best.LapNumber)
            ?? SessionAnalysisEngine.AlignLap(session, best);
        var bounds = CornerZones.Detect(basis).ToArray();
        return bounds.Select((z, i) =>
        {
            var metrics = CornerTelemetry.Measure(basis, z.Start, z.End);
            var stop = Math.Min(z.End + 200, i + 1 < bounds.Length ? bounds[i + 1].Start : basis.Length);
            return new Zone(ZoneName(i + 1), z.Start, z.End, metrics?.TurnInMeters,
                metrics?.MinimumDistanceMeters, stop - z.End >= 20 ? stop : null);
        }).ToArray();
    }

    private static Pass? Measure(LapDistanceSeries series, LapRecord lap, Zone zone)
    {
        var metrics = CornerTelemetry.Measure(series, zone.Start, zone.End);
        if (metrics == null || !Supported(series, zone.Start, zone.End)) return null;
        double Time(double start, double end) => series.TimeAt(end) - series.TimeAt(start);
        var phases = Array.Empty<double>();
        if (zone.Turn is { } turn && zone.Low is { } low && zone.Start < turn && turn < low && low < zone.End)
        {
            double[] parts = [Time(zone.Start, turn), Time(turn, low), Time(low, zone.End)];
            if (parts.All(t => double.IsFinite(t) && t > 0)) phases = parts;
        }
        double? straight = zone.StraightEnd is { } stop && Supported(series, zone.End, stop)
            ? Time(zone.End, stop) : null;
        return new(lap, Time(zone.Start, zone.End), metrics, phases, straight);
    }

    private static bool Supported(LapDistanceSeries series, double start, double end)
    {
        if (end > series.Length || !double.IsFinite(series.TimeAt(end) - series.TimeAt(start)) ||
            series.TimeAt(end) <= series.TimeAt(start)) return false;
        var samples = series.Samples;
        int first = CornerTelemetry.Bound(samples, start, false);
        if (first > 0 && samples[first].LapDistanceMeters > start) first--;
        int last = CornerTelemetry.Bound(samples, end, false);
        if (last >= samples.Count || last <= first) return false;
        for (int i = first; i <= last; i++)
        {
            var s = samples[i];
            if (!EvidenceRecommendationEngine.Clean(s) || s.SpeedMetersPerSecond < 3 ||
                i > first && (series.Gaps[i] || s.SessionElapsedSeconds - samples[i - 1].SessionElapsedSeconds > .25))
                return false;
        }
        return true;
    }
}
