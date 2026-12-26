using ApexTrace.Core;

namespace ApexTrace.Analysis;

/// <summary>A single review snapshot shared by the overview, instructor, and exports.
/// Sector arithmetic is kept separate from measured and blended trajectories.</summary>
public sealed record PracticeReview(Guid SessionId, CoachPlan Coach, PersonalTarget Target,
    IReadOnlyList<LapRecord> Run, double? SectorSumSeconds)
{
    public static PracticeReview Empty { get; } = new(Guid.Empty,
        new(CoachLevel.Insufficient, "等待完整记录", "打开记录或完成采集后查看练习。", [], []),
        PersonalTarget.Empty, [], null);
    public LapRecord? Fastest => Run.MinBy(l => l.LapTimeSeconds);

    // The fastest lap in a stint can be outside the comparable window. Name a
    // mismatch only if the conditions on both sides were actually inspected.
    public string FastestExclusion(SetupDiagnosis diagnosis)
    {
        if (Fastest is not { } lap || Target.Laps.Contains(lap)) return "";
        var candidate = diagnosis.Screening.FirstOrDefault(c => c.Lap == lap);
        var group = diagnosis.Screening.Where(c => Target.Laps.Contains(c.Lap)).ToArray();
        if (candidate == null || group.Length != Target.Laps.Count) return "其他条件组";
        var issue = EvidenceRecommendationEngine.CompareConditions([.. group, candidate]);
        return string.IsNullOrEmpty(issue) ? "其他条件组" : issue;
    }

    public void Validate(TelemetrySession session)
    {
        if (SessionId != session.Metadata.SessionId || Target.Laps.Concat(Run).Concat(Coach.PracticeLaps)
            .Concat(Coach.Cards.SelectMany(c => c.EvidenceLaps.Concat(c.ReferenceLaps).Append(c.CurrentLap).Append(c.ReferenceLap)))
            .Any(lap => !session.Laps.Contains(lap)))
            throw new InvalidDataException("练习和目标线必须来自正在导出的同一场记录。");
    }

    public static PracticeReview Build(TelemetrySession session, SetupDiagnosis diagnosis,
        LapComparisonResult comparison, IReadOnlyList<CornerAnalysisResult> zones, IReadOnlyList<TrackPoint>? road = null)
    {
        var coach = DrivingCoach.Analyze(session, diagnosis, comparison, zones);
        var target = PersonalTarget.Build(session, road: road ?? session.Track.CenterLine, diagnosis: diagnosis);
        return ForTarget(session, coach, target);
    }

    public static PracticeReview ForTarget(TelemetrySession session, CoachPlan coach, PersonalTarget target)
    {
        var laps = session.Laps.Where(l => l.Stint == target.AnchorLap?.Stint && l.IsComplete && l.IsValid &&
            double.IsFinite(l.LapTimeSeconds) && l.LapTimeSeconds > 0 &&
            l.Timing is not ({ InPits: true } or { Unscored: true } or { ConflictingResultSeconds: not null })).ToArray();
        return new(session.Metadata.SessionId, coach, target, laps, SectorSum(laps));
    }

    public static double? SectorSum(IEnumerable<LapRecord> candidates)
    {
        // Never invent a missing split or combine partial timing sources from
        // unrelated laps. A three-way sum is a statistic, not a route.
        var best = new[] { double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity };
        foreach (var lap in candidates)
        {
            if (!lap.IsValid || !lap.IsComplete || lap.Timing is not
                { InPits: false, Unscored: false, ConflictingResultSeconds: null } timing) continue;
            var splits = timing.Splits;
            if (!double.IsFinite(lap.LapTimeSeconds) || splits.Any(s => s is not > 0 || !double.IsFinite(s.Value))
                || Math.Abs(splits.Sum(s => s!.Value) - lap.LapTimeSeconds) > .025) continue;
            for (int i = 0; i < 3; i++) best[i] = Math.Min(best[i], splits[i]!.Value);
        }
        var sum = best.Sum();
        return double.IsFinite(sum) ? sum : null;
    }
}
