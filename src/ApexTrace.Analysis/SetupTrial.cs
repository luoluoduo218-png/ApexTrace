using ApexTrace.Core;

namespace ApexTrace.Analysis;

// Only matching target, wheel, interval and unit may be combined. Labels
// remain presentation text so an A target can be measured after it disappears.
internal readonly record struct TrialWindowMetric(string Signal, int? Wheel, double Start, double End,
    string Name, string Unit)
{
    public string Label => $"{Start:F0}–{End:F0} m · {Name}";
}

/// <summary>Small, detached measurements. Keeping a baseline never pins the
/// previous application's recording, map, or full telemetry in memory.</summary>
public sealed record SetupTrialLap(Guid SessionId, string Track, string Vehicle, SetupLapConditions Conditions,
    DateTimeOffset RecordedAt, double? AbsSeconds, double? TcSeconds)
{
    public LapRecord Lap => Conditions.Lap;
    public double? BrakeSeconds { get; init; }
    public double? ThrottleSeconds { get; init; }
    internal string Layout { get; init; } = "";
    internal string? CompoundTarget { get; init; }
    internal IReadOnlyDictionary<TrialWindowMetric, double> WindowValues { get; init; } =
        new Dictionary<TrialWindowMetric, double>();

    public static SetupTrialLap Read(TelemetrySession session, SetupLapConditions conditions,
        IReadOnlyList<SetupFinding>? targets = null)
    {
        // One aligned series per lap, shared across all targets. The returned
        // baseline only owns scalar readings, never the aligned samples.
        var series = conditions.Eligible && targets is { Count: > 0 }
            ? SessionAnalysisEngine.AlignLap(session, conditions.Lap) : null;
        var samples = series?.Samples ?? LapSampleSelector.Select(session.Samples, conditions.Lap);
        var first = samples.FirstOrDefault()?.CapturedAtUtc ?? session.Metadata.StartedAtUtc;
        double abs = 0, tc = 0, braking = 0, accelerating = 0, measured = 0;
        for (var i = 1; i < samples.Count; i++)
        {
            var a = samples[i - 1];
            var b = samples[i];
            var dt = b.SessionElapsedSeconds - a.SessionElapsedSeconds;
            if (dt is not (> 0 and <= .25) ||
                !EvidenceRecommendationEngine.Clean(a) || !EvidenceRecommendationEngine.Clean(b)) continue;
            measured += dt;
            if (EvidenceRecommendationEngine.Braking(a))
            {
                braking += dt;
                if (a.AbsActive) abs += dt;
            }
            if (EvidenceRecommendationEngine.Accelerating(a))
            {
                accelerating += dt;
                if (a.TcActive) tc += dt;
            }
        }
        if (conditions.Eligible && (!session.Laps.Contains(conditions.Lap) ||
            measured / conditions.Lap.LapTimeSeconds is not (>= .97 and <= 1.03)))
            conditions = conditions with { Exclusion = "无法复核有效遥测时长" };
        var metadata = session.Metadata;
        bool available = conditions.Eligible && metadata.DataSource == TelemetryDataSource.LmuSharedMemory;
        bool hasAbs = available && braking > 0 && EvidenceRecommendationEngine.ChannelAvailable(samples, true);
        bool hasTc = available && accelerating > 0 && EvidenceRecommendationEngine.ChannelAvailable(samples, false);
        // The reconstructed track may have a corrected name. A duplicate of
        // the original label carries no additional layout information.
        string layout = metadata.TrackLayout?.Trim() ?? "";
        string track = session.Track.Name?.Trim() ?? "";
        return new(metadata.SessionId, track, metadata.VehicleName?.Trim() ?? "", conditions,
            first, hasAbs ? abs : null, hasTc ? tc : null)
        {
            BrakeSeconds = conditions.Eligible ? braking : null,
            ThrottleSeconds = conditions.Eligible ? accelerating : null,
            WindowValues = conditions.Eligible && series != null
                ? EvidenceRecommendationEngine.TrialWindows(series, targets!, hasAbs, hasTc)
                : new Dictionary<TrialWindowMetric, double>(),
            Layout = layout.Equals(metadata.TrackName?.Trim(), StringComparison.OrdinalIgnoreCase) ||
                layout.Equals(track, StringComparison.OrdinalIgnoreCase) ? "" : layout,
            CompoundTarget = targets?.FirstOrDefault(f => f is { Parameter: SetupParameter.TireCompound,
                Increase: true, Alternative.Length: > 0 } && f.EvidenceSessionId == metadata.SessionId
                && f.Laps.Contains(conditions.Lap))?.Alternative
        };
    }
}

public sealed record TrialMetric(string Label, string Unit, double Baseline, double Test)
{
    public double Change => Test - Baseline;
    public string A => Baseline.ToString("F3");
    public string B => Test.ToString("F3");
    public string Difference => Change.ToString("+0.000;-0.000;0.000");
}

public sealed record SetupTrialResult(bool Comparable, string Status, string Controls,
    IReadOnlyList<TrialMetric> Metrics)
{
    public static SetupTrialResult Compare(IReadOnlyList<SetupTrialLap> a, IReadOnlyList<SetupTrialLap> b)
    {
        static SetupTrialResult Reject(string status) => new(false, status, "", []);
        if (a.Count < 3 || b.Count < 3) return Reject($"至少各选 3 个有效圈。A 还差 {Math.Max(0,3-a.Count)} 圈，B 还差 {Math.Max(0,3-b.Count)} 圈。");
        var issue = CheckGroup(a);
        if (issue.Length != 0) return Reject($"A 组 · {issue}");
        issue = CheckGroup(b);
        if (issue.Length != 0) return Reject($"B 组 · {issue}");
        if (!SameVehicleAndTrack(a[0], b[0])) return Reject("车辆或赛道布局不一致。请更换基线。");
        if (a.Any(one => b.Any(two => SameLap(one, two)))) return Reject("两组含有同一圈，无法独立比较。");
        var changes = ControlChanges(a[0].Conditions, b[0].Conditions);
        var joint = a.Concat(b).Select(l => l.Conditions).ToArray();
        // Only the exact dry compound named by a confirmed, locked A target
        // can differ. Keep every other condition and the single-change rule.
        if (a[0].CompoundTarget is { Length: > 0 } target && a.Count == b.Count &&
            a.All(x => x.CompoundTarget == target) && joint.All(x => x.Wetness <= .01 && x.Rain <= .01) &&
            b.All(x => SetupGarage.CompoundName(x.Conditions.FrontCompound) == SetupGarage.CompoundName(target) &&
                SetupGarage.CompoundName(x.Conditions.RearCompound) == SetupGarage.CompoundName(target)) &&
            SetupGarage.MoreDurable(a[0].Conditions.FrontCompound, target))
        {
            changes.Add($"轮胎配方  {a[0].Conditions.FrontCompound} → {target}");
            joint = joint.Select(x => x with { FrontCompound = target, RearCompound = target }).ToArray();
        }
        issue = EvidenceRecommendationEngine.CompareConditions(joint, false, false, false);
        if (issue.Length != 0) return Reject($"两组条件不匹配 · {issue}");
        string controls = changes.Count == 0 ? "可读取的车载设置未变，车库改动需自行核实。" : string.Join("   /   ", changes);
        if (changes.Count > 1)
            return new(false, "多个车载参数同时变化。请保持其余参数一致再比较。", controls, []);

        var metrics = new List<TrialMetric>();
        void Add(string label, Func<SetupTrialLap, double?> value, string unit = "s")
        {
            var x = a.Select(value).ToArray();
            var y = b.Select(value).ToArray();
            if (x.Concat(y).Any(d => d is not { } n || !double.IsFinite(n))) return;
            metrics.Add(new(label, unit, Median(x.Select(t => t!.Value)), Median(y.Select(t => t!.Value))));
        }
        Add("圈时中位数", x => x.Lap.LapTimeSeconds);
        metrics.Add(new("圈时跨度", "s", Range(a), Range(b)));
        if (a[0].CompoundTarget != null)
        {
            static double Drift(IReadOnlyList<SetupTrialLap> laps) =>
                laps.MaxBy(x => x.Lap.LapNumber)!.Lap.LapTimeSeconds - laps.MinBy(x => x.Lap.LapNumber)!.Lap.LapTimeSeconds;
            metrics.Add(new("末圈相对首圈", "s", Drift(a), Drift(b)));
            Add("平均磨耗读数", x => x.Conditions.TireWear is { Count: 4 } wear ? 100 * wear.Average() : null, "%");
        }
        for (int i = 0; i < 3; i++)
            Add($"S{i+1}", x => x.Lap.Timing?.Splits[i] is > 0 and var sector && sector < x.Lap.LapTimeSeconds ? sector : null);
        foreach (var key in a[0].WindowValues.Keys)
            Add(key.Label, x => x.WindowValues.TryGetValue(key, out var value) ? value : null, key.Unit);
        Add("制动 ≥15% 时长", x => x.BrakeSeconds is >= 0 ? x.BrakeSeconds : null);
        Add("制动时 ABS 介入", x => x.Conditions.Controls is { Abs: > 0 }
            ? InterventionTime(x.AbsSeconds, x.BrakeSeconds ?? x.Lap.LapTimeSeconds) : null);
        Add("高油门 ≥65% 时长", x => x.ThrottleSeconds is >= 0 ? x.ThrottleSeconds : null);
        Add("高油门 TC 介入", x => x.Conditions.Controls is { TractionControl: > 0 }
            ? InterventionTime(x.TcSeconds, x.ThrottleSeconds ?? x.Lap.LapTimeSeconds) : null);
        Add("圈中油量", x => x.Conditions.FuelLiters, "L");
        Add("赛道温度", x => x.Conditions.TrackCelsius, "°C");
        var lo = a.Min(x => x.Lap.LapTimeSeconds);
        var hi = a.Max(x => x.Lap.LapTimeSeconds);
        bool overlap = b.Any(x => x.Lap.LapTimeSeconds >= lo && x.Lap.LapTimeSeconds <= hi)
            || b.Min(x => x.Lap.LapTimeSeconds) < lo && b.Max(x => x.Lap.LapTimeSeconds) > hi;
        string status = overlap ? "两组圈时范围有重叠。恢复 A 组设置后复测，检查差异能否复现。"
            : "两组圈时范围分离。仍需恢复 A 组复测，排除熟练度、胎耗和赛道变化。";
        return new(true, status, controls, metrics);
    }

    public static string CheckGroup(IReadOnlyList<SetupTrialLap> group)
    {
        if (group.Count < 3) return "至少需要 3 个有效圈。";
        if (group.Any(l => l.SessionId == Guid.Empty || Unknown(l.Track) || Unknown(l.Vehicle)))
            return "缺少记录标识、车辆或赛道名称。";
        if (group.Any(l => l.SessionId != group[0].SessionId || !SameVehicleAndTrack(l, group[0])))
            return "同组应来自同一条记录、车辆和布局。";
        for (int i = 0; i < group.Count; i++)
            for (int j = 0; j < i; j++)
                if (SameLap(group[i], group[j])) return "同组含有重复圈次。";
        return EvidenceRecommendationEngine.CompareConditions(group.Select(l => l.Conditions).ToArray());
    }

    public static bool SameLap(SetupTrialLap a, SetupTrialLap b) =>
        a.SessionId == b.SessionId && a.Lap.Stint == b.Lap.Stint && a.Lap.LapNumber == b.Lap.LapNumber ||
        // A re-import can acquire a new id, lap number, or sample count.
        a.RecordedAt != default && a.RecordedAt == b.RecordedAt &&
        a.Lap.StartedAtSeconds == b.Lap.StartedAtSeconds &&
        (a.Lap.EndedAtSeconds == b.Lap.EndedAtSeconds || a.Lap.SampleCount == b.Lap.SampleCount);

    private static bool Unknown(string? value) => string.IsNullOrWhiteSpace(value) ||
        value.Trim().ToUpperInvariant() is "UNKNOWN" or "UNKNOWN TRACK" or "UNKNOWN VEHICLE" or "N/A" or "-" or "未知";

    private static bool SameVehicleAndTrack(SetupTrialLap a, SetupTrialLap b) =>
        a.Track.Equals(b.Track, StringComparison.OrdinalIgnoreCase) &&
        a.Layout.Equals(b.Layout, StringComparison.OrdinalIgnoreCase) &&
        a.Vehicle.Equals(b.Vehicle, StringComparison.OrdinalIgnoreCase);

    private static List<string> ControlChanges(SetupLapConditions a, SetupLapConditions b)
    {
        var changes = new List<string>();
        if (a.Controls is not { } first || b.Controls is not { } second) return changes;
        void Add(string name, int before, int after)
        {
            if (before != after) changes.Add($"{name}  {before} → {after}");
        }
        Add("ABS", first.Abs, second.Abs);
        Add("TC", first.TractionControl, second.TractionControl);
        Add("TC slip", first.TractionControlSlip, second.TractionControlSlip);
        Add("TC cut", first.TractionControlCut, second.TractionControlCut);
        Add("发动机映射", first.MotorMap, second.MotorMap);
        Add("制动迁移", first.Migration, second.Migration);
        Add("前防倾杆", first.FrontAntiRollBar, second.FrontAntiRollBar);
        Add("后防倾杆", first.RearAntiRollBar, second.RearAntiRollBar);
        if (Math.Abs(a.BrakeBiasRear - b.BrakeBiasRear) > .0005)
            changes.Add($"后制动偏置  {a.BrakeBiasRear:P1} → {b.BrakeBiasRear:P1}");
        return changes;
    }

    private static double Range(IReadOnlyList<SetupTrialLap> laps) =>
        laps.Max(l => l.Lap.LapTimeSeconds) - laps.Min(l => l.Lap.LapTimeSeconds);

    private static double? InterventionTime(double? active, double phase) =>
        phase > 0 && active is >= 0 && active <= phase ? active : null;

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) * .5;
    }
}
