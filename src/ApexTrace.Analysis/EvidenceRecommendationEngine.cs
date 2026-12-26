using ApexTrace.Core;

namespace ApexTrace.Analysis;

public sealed record SetupDiagnosis(int ValidLapCount, IReadOnlyList<LapRecord> ComparableLaps,
    double? MedianLapSeconds, double? SpreadSeconds, string Summary, string Conditions, string NextStep,
    IReadOnlyList<SetupFinding> Findings, IReadOnlyList<Recommendation> Recommendations)
{
    public IReadOnlyList<SetupLapConditions> Screening { get; init; } = [];
    public SetupGarage? Garage { get; init; }
}

public sealed record SetupFinding(string Signal, string Title, string Scope, double StartMeters,
    double EndMeters, IReadOnlyList<LapRecord> Laps, string Metric, IReadOnlyList<string> Evidence,
    string DrivingCheck, string Experiment, string Risk, string Validation, string Rollback)
{
    public double? FocusMeters { get; init; }
    public int? WheelIndex { get; init; }
    public SetupParameter? Parameter { get; init; }
    public bool? Increase { get; init; }
    public string? Alternative { get; init; }
    public bool Paired { get; init; }
    internal Guid EvidenceSessionId { get; init; }
    public bool Actionable => Parameter.HasValue && Increase.HasValue;
}

public sealed record SetupLapConditions(LapRecord Lap, string Exclusion, double FuelLiters, double TrackCelsius,
    double Rain, double Wetness, string FrontCompound, string RearCompound, VehicleControlSettings? Controls,
    double BrakeBiasRear)
{
    public bool Eligible => Exclusion.Length == 0;
    public byte TrackGrip { get; init; }
    public double? LengthMeters { get; init; }
    public IReadOnlyList<double>? TireWear { get; init; }
    public IReadOnlyList<double>? CarcassCelsius { get; init; }
    internal int? VehicleId { get; init; }
}

public sealed partial class EvidenceRecommendationEngine
{
    public IReadOnlyList<Recommendation> Analyze(TelemetrySession session) => Diagnose(session).Recommendations;
    public IReadOnlyList<Recommendation> Analyze(TelemetrySession session, SetupGarage? garage) =>
        Diagnose(session, garage).Recommendations;

    public SetupDiagnosis Diagnose(TelemetrySession session, SetupGarage? garage = null)
    {
        garage = SetupGarage.Resolve(session, garage);
        var screening = session.Laps.Select(lap => InspectLap(session, lap)).ToArray();
        int valid = screening.Count(x => UsableLap(x.Lap));
        var group = SelectGroup(screening);
        var laps = group.Select(x => x.Lap).ToArray();
        var times = laps.Select(x => x.LapTimeSeconds).Order().ToArray();
        double? median = times.Length == 0 ? null : Median(times);
        double? spread = times.Length < 2 ? null : times[^1] - times[0];
        var enough = group.Length >= MinimumLaps;
        var findings = new List<SetupFinding>();
        if (enough) FindSignals(session, laps, findings, garage);
        // An observation has no B setup to undo. Keep its exported guidance
        // as conservative as the read-only on-screen review.
        for (var i = 0; i < findings.Count; i++)
            if (!findings[i].Actionable)
                findings[i] = findings[i] with { Rollback = "保持当前设置，无需回退。" };
        string summary = !enough ? "可比圈不足 3 圈，暂缓调校"
            : findings.Count == 0 ? "未检出稳定复现的信号" : $"有 {findings.Count} 项重复现象可复核";
        string next = !enough ? CollectionAdvice(screening)
            : findings.Count == 0 ? "先保持当前设置。若有明确症状，在同一弯道重复操作并记录。"
            : "先在相同弯道复核驾驶动作。只有重复现象仍存在且车辆允许调整时，才做单变量对照。";
        string conditions = Describe(group);
        var recommendations = findings.Select(f => new Recommendation(1, Guid.NewGuid(), f.Actionable ? "Setup" : "Observation", f.Scope, f.Title,
            f.Evidence, null, null, "", null, null, null, [f.DrivingCheck, f.Experiment, f.Risk, f.Validation, f.Rollback])).ToArray();
        return new(valid, laps, median, spread, summary, conditions, next, findings, recommendations)
            { Screening = screening, Garage = garage };
    }

    private static string CollectionAdvice(SetupLapConditions[] screening)
    {
        var recent = screening.Where(s => UsableLap(s.Lap)).TakeLast(MinimumLaps).ToArray();
        var issue = recent.LastOrDefault(s => !s.Eligible)?.Exclusion;
        if (issue is null && recent.Length == MinimumLaps) issue = CompareConditions(recent);
        var context = string.IsNullOrEmpty(issue) ? "" : $"{issue}，近期有效圈暂时无法合并比较。";
        var capture = issue?.StartsWith("缺少", StringComparison.Ordinal) == true ? "开启 LMU 实时采集。" : "";
        return context + capture + "保持车载设置、轮胎和天气一致，在同一驾驶段连续完成至少 3 个节奏相近的有效圈。";
    }

    private static string Describe(SetupLapConditions[] group)
    {
        if (group.Length == 0) return "缺少满足筛选条件的记录。";
        string Span(Func<SetupLapConditions, double> value)
        {
            var low = group.Min(value).ToString("F1");
            var high = group.Max(value).ToString("F1");
            return low == high ? low : $"{low}–{high}";
        }
        var tires = Same(group[0].FrontCompound, group[0].RearCompound) ? group[0].FrontCompound :
            $"{group[0].FrontCompound}/{group[0].RearCompound}";
        return $"{tires} · 油量 {Span(x => x.FuelLiters)} L · 赛道 {Span(x => x.TrackCelsius)} °C";
    }

    private static double Median(double[] ordered) =>
        (ordered[(ordered.Length - 1) / 2] + ordered[ordered.Length / 2]) / 2;

    private static bool UsableLap(LapRecord l) => l.IsComplete && l.IsValid &&
        double.IsFinite(l.StartedAtSeconds) && double.IsFinite(l.EndedAtSeconds) && l.EndedAtSeconds > l.StartedAtSeconds &&
        l.LapTimeSeconds > 0 && double.IsFinite(l.LapTimeSeconds) &&
        l.Timing is not ({ InPits: true } or { Unscored: true } or { ConflictingResultSeconds: not null });

    // Prefer the most recent set with sufficient support. Never concatenate
    // disjoint runs merely because their clocks or lap numbers happen to match.
    private static SetupLapConditions[] SelectGroup(SetupLapConditions[] all)
    {
        SetupLapConditions[] best = [];
        for (int end = all.Length - 1; end >= 0; end--)
        {
            if (!all[end].Eligible) continue;
            // A/B takes place over short runs. Bound the number of aligned laps
            // in memory for longer races with very little fuel consumption.
            for (int start = end; start >= Math.Max(0, end - 7); start--)
            {
                if (start < end && (all[start].Lap.LapNumber + 1 != all[start + 1].Lap.LapNumber ||
                    all[start + 1].Lap.StartedAtSeconds - all[start].Lap.EndedAtSeconds is < -.05 or > 2)) break;
                var group = all[start..(end + 1)];
                if (CompareConditions(group).Length != 0) break;
                if (group.Length > best.Length) best = group;
            }
            if (best.Length >= MinimumLaps) break;
        }
        return best;
    }
}
