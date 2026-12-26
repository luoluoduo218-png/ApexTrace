using ApexTrace.Core;

namespace ApexTrace.Analysis;

public enum PersonalTargetKind { None, SingleLap, Measured, Comparable, Composite }

/// <summary>Distances are scoring distances. Times are cumulative, starting at zero.
/// A transition blends two measured paths, and is explicitly timed as an estimate.</summary>
public sealed record PersonalTargetSegment(double StartMeters, double EndMeters,
    double StartSeconds, double EndSeconds, LapRecord Lap, LapRecord? BlendTo = null)
{
    public double DurationSeconds => EndSeconds - StartSeconds;
    public bool IsTransition => BlendTo != null;
}

public sealed partial class PersonalTarget
{
    private PersonalTarget() { }

    public static PersonalTarget Empty { get; } = new();
    public PersonalTargetKind Kind { get; private init; }
    public bool Available => Kind != PersonalTargetKind.None;
    public bool IsComposite => Kind == PersonalTargetKind.Composite;
    public LapRecord? AnchorLap { get; private init; }
    public IReadOnlyList<LapRecord> Laps { get; private init; } = [];
    public IReadOnlyList<PersonalTargetSegment> Segments { get; private init; } = [];
    public IReadOnlyList<TrackPoint> Points { get; private init; } = [];
    public double LapSeconds { get; private init; } = double.NaN;
    public double LengthMeters => Points.Count == 0 ? double.NaN : Points[^1].DistanceMeters;
    public string Diagnostic { get; private init; } = "尚无完整有效圈。";

    private bool[] BreakBefore { get; init; } = [];
    public bool HasGaps => BreakBefore.Contains(true);
    public bool GapBefore(int index) => index > 0 && index < BreakBefore.Length && BreakBefore[index];

    public IEnumerable<(double Start, double End)> GapRanges()
    {
        for (int i = 1; i < BreakBefore.Length; i++)
        {
            if (!BreakBefore[i]) continue;
            var start = Points[i - 1].DistanceMeters;
            while (GapBefore(i + 1)) i++;
            yield return (start, Points[i].DistanceMeters);
        }
    }

    public static PersonalTarget Build(TelemetrySession session, LapRecord? basis = null,
        IReadOnlyList<TrackPoint>? road = null, SetupDiagnosis? diagnosis = null)
    {
        var valid = session.Laps.Where(Usable).ToArray();
        if (basis != null && !valid.Contains(basis))
            return new() { Diagnostic = "所选圈不属于本场完整有效圈，无法作为练习基准。" };
        if (valid.Length == 0) return Empty;

        session = session with { Samples = LapSampleSelector.IndexForReview(session.Samples) };
        diagnosis ??= new EvidenceRecommendationEngine().Diagnose(session);
        var preferred = diagnosis.ComparableLaps.Where(valid.Contains).OrderBy(l => l.LapTimeSeconds).ToArray();
        var candidates = basis != null ? [basis] : preferred.Concat(valid.OrderByDescending(l => l.Stint)
            .ThenBy(l => l.LapTimeSeconds)).Distinct();
        foreach (var seed in candidates)
        {
            if (Trace.Read(session, seed) is not { } first) continue;
            var run = valid.Where(l => l.Stint == seed.Stint).ToArray();
            // The diagnosis is a hint for group selection, never evidence that
            // belongs to a lap in another (possibly identically numbered) file.
            var control = EvidenceRecommendationEngine.InspectLap(session, seed);
            var group = new List<SetupLapConditions> { control };
            var traces = new List<Trace> { first };
            string problem = control.Exclusion;
            if (control.Eligible)
            {
                var pool = basis == null && preferred.Length >= 2 && preferred.Contains(seed) ? preferred : run;
                foreach (var lap in pool.Where(l => l != seed && l.Stint == seed.Stint)
                             .OrderBy(l => l.LapTimeSeconds))
                {
                    var next = EvidenceRecommendationEngine.InspectLap(session, lap);
                    var mismatch = EvidenceRecommendationEngine.CompareConditions([.. group, next]);
                    if (mismatch.Length != 0)
                    {
                        if (problem.Length == 0) problem = $"L{lap.LapNumber} {mismatch}";
                        continue;
                    }
                    if (Trace.Read(session, lap) is not { } trace ||
                        trace.Length != first.Length)
                    {
                        if (problem.Length == 0) problem = $"L{lap.LapNumber} 圈内距离或定位不一致";
                        continue;
                    }
                    group.Add(next);
                    traces.Add(trace);
                    if (traces.Count == 8) break;
                }
            }
            var lines = traces.OrderBy(t => t.Lap.LapTimeSeconds).ToArray();
            var anchor = lines[0];
            var kind = run.Length == 1 ? PersonalTargetKind.SingleLap :
                lines.Length == 1 ? PersonalTargetKind.Measured : PersonalTargetKind.Comparable;
            if (lines.Length > 1)
            {
                var combined = Combine(lines, road ?? session.Track.CenterLine, out problem);
                if (combined != null) return combined;
            }

            var reason = kind switch
            {
                PersonalTargetKind.SingleLap => "本驾驶段仅一个有效整圈。",
                PersonalTargetKind.Measured => problem.Length > 0
                    ? $"缺少同条件圈。{problem}。" : "没有独立的同条件圈。",
                _ => $"{lines.Length} 个可比圈。{problem}。"
            };
            var gaps = anchor.Gaps.Contains(true) ? "缺口处不推算时间和位置。" : "";
            var timing = Official(anchor.Lap) ? "" : "圈时取遥测估算。";
            return new()
            {
                Kind = kind, AnchorLap = anchor.Lap, Laps = lines.Select(t => t.Lap).ToArray(),
                Segments = [new(0, anchor.Length, 0, anchor.Lap.LapTimeSeconds, anchor.Lap)],
                Points = anchor.Points, BreakBefore = anchor.Gaps, LapSeconds = anchor.Lap.LapTimeSeconds,
                Diagnostic = $"{reason}保留实跑 L{anchor.Lap.LapNumber}。{timing}{gaps}"
            };
        }
        return new() { Diagnostic = "没有时间和世界位置覆盖整圈的可靠轨迹。" };
    }

    private static bool Usable(LapRecord lap) => lap.IsComplete && lap.IsValid && lap.SampleCount >= 20 &&
        lap.LapTimeSeconds > 0 && double.IsFinite(lap.LapTimeSeconds) &&
        lap.Timing is not ({ InPits: true } or { Unscored: true } or { ConflictingResultSeconds: not null });

    private static bool Official(LapRecord lap) => lap.Timing?.Source is
        TimingSource.SharedMemory or TimingSource.ResultXml or TimingSource.NativeDuckDb;

    public double TimeAt(double meters)
    {
        if (!Available || !double.IsFinite(meters) || meters < 0 || meters > LengthMeters) return double.NaN;
        var i = LowerBound(Points, meters);
        var end = Points[i];
        if (end.DistanceMeters == meters) return end.TimeSeconds;
        if (i == 0 || BreakBefore.Length > 0 && BreakBefore[i]) return double.NaN;
        var start = Points[i - 1];
        return double.Lerp(start.TimeSeconds, end.TimeSeconds,
            (meters - start.DistanceMeters) / (end.DistanceMeters - start.DistanceMeters));
    }

    public double MapProgress(double meters) => TimeAt(meters) / LapSeconds;

    private static int LowerBound(IReadOnlyList<TrackPoint> points, double distance)
    {
        int lo = 0, hi = points.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (points[mid].DistanceMeters < distance) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }
}
