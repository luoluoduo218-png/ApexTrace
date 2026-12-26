using System.Globalization;
using System.Text;
using ApexTrace.Core;

namespace ApexTrace.Analysis;

/// <summary>A snapshot of the supplied selections. Never silently changes the lap pair.</summary>
public static class ReviewReport
{
    public static string Write(TelemetrySession session, LapComparisonResult comparison,
        IReadOnlyList<CornerAnalysisResult> zones, SetupDiagnosis diagnosis,
        IReadOnlyList<SetupTrialLap> baseline, IReadOnlyList<SetupTrialLap> test, PracticeReview? practice = null)
    {
        var report = new StringBuilder();
        var meta = session.Metadata;
        report.AppendLine($"# ApexTrace 复盘 · {Text(session.Track.Name)}").AppendLine()
            .AppendLine($"{Text(meta.VehicleName)} · {Text(meta.SessionType)} · {meta.StartedAtUtc.UtcDateTime:u}").AppendLine()
            .AppendLine($"记录 {meta.SessionId}").AppendLine();
        if (!meta.IsComplete) report.AppendLine($"记录不完整 · {Text(meta.CompletenessDiagnostic)}").AppendLine();

        if (practice != null)
        {
            practice.Validate(session);
            WritePractice(report, practice, diagnosis);
        }
        WriteComparison(report, comparison, zones.OrderBy(z => z.StartDistanceMeters).ToArray());
        WriteDiagnosis(report, diagnosis);
        if (baseline.Count > 0 || test.Count > 0) WriteTrial(report, baseline, test);
        return report.ToString();
    }

    private static void WritePractice(StringBuilder report, PracticeReview practice, SetupDiagnosis diagnosis)
    {
        var coach = practice.Coach;
        report.AppendLine("## 驾驶教练").AppendLine()
            .AppendLine(Text(coach.Summary)).AppendLine()
            .AppendLine(Text(coach.NextStep)).AppendLine();
        foreach (var card in coach.Cards)
        {
            bool repeated = card.Level == CoachLevel.Repeated;
            report.AppendLine($"### {Text(card.Zone)} · {Text(card.Phase)} · {(repeated ? "多圈复现" : "双圈观察")}").AppendLine()
                .AppendLine($"**{Text(card.Title)}** · {Span(card.StartMeters, card.EndMeters)} · 动作位置 {Value(card.FocusMeters, "F1")} m").AppendLine()
                .AppendLine($"- 回放 {Number(card.CurrentLap)} 对 {Number(card.ReferenceLap)}")
                .AppendLine($"- 证据圈 {string.Join("、", card.EvidenceLaps.Select(Number))}")
                .AppendLine($"- {(repeated ? "典型损失（证据圈中位数减参考圈）" : "该圈差值")} {Delta(card.LossSeconds)} s");
            foreach (var line in card.Evidence) report.AppendLine($"- {Text(line)}");
            report.AppendLine().AppendLine($"**{(repeated ? "下一圈" : "观察方法")}**　{Text(card.Practice)}").AppendLine()
                .AppendLine($"**验证**　{Text(card.Validation)}").AppendLine();
        }

        var target = practice.Target;
        report.AppendLine("## 个人目标线").AppendLine().AppendLine(Text(target.Diagnostic)).AppendLine();
        if (!target.Available) return;
        report.AppendLine($"- {(target.IsComposite ? "组合估算" : "实跑参考")} {Value(target.LapSeconds)} s · 基准 {Lap(target.AnchorLap)}")
            .AppendLine($"- 本驾驶段实跑最快 {Lap(practice.Fastest)}")
            .AppendLine($"- 分段理论值 {Value(practice.SectorSumSeconds)} s，仅作统计参考。").AppendLine();
        if (practice.FastestExclusion(diagnosis) is { Length: > 0 } issue)
            report.AppendLine($"本段最快圈未进入目标组 · {Text(issue)}。").AppendLine();
        if (target.IsComposite) report.AppendLine("箭头表示估算的衔接段。组合目标需要实跑验证。").AppendLine();
        if (target.HasGaps)
        {
            var ranges = target.GapRanges().Select(r => Span(r.Start, r.End)).ToArray();
            report.AppendLine($"轨迹缺口共 {ranges.Length} 处 · {string.Join("、", ranges.Take(8))}{(ranges.Length > 8 ? " 等" : "")}。").AppendLine();
        }
        report.AppendLine("| 走线来源 | 位置 | 用时 (s) |").AppendLine("|---|---|---:|");
        foreach (var part in target.Segments)
        {
            var next = part.BlendTo == null ? "" : $" → {Number(part.BlendTo)}";
            report.AppendLine($"| {Number(part.Lap)}{next} | {Span(part.StartMeters, part.EndMeters)} | {Value(part.DurationSeconds)} |");
        }
        report.AppendLine();
    }

    private static void WriteComparison(StringBuilder report, LapComparisonResult comparison, IReadOnlyList<CornerAnalysisResult> zones)
    {
        report.AppendLine("## 所选圈对比").AppendLine()
            .AppendLine($"- 当前圈 {Lap(comparison.CurrentLap)}")
            .AppendLine($"- 参考圈 {Lap(comparison.ReferenceLap)}")
            .AppendLine($"- {Text(comparison.Diagnostic)}").AppendLine();
        if (!comparison.IsAvailable || comparison.CurrentLap == null || comparison.ReferenceLap == null)
        {
            report.AppendLine("无法进行双圈对比，跳过分段计时和走线分析。").AppendLine();
            return;
        }

        report.AppendLine($"**整圈差 {Delta(comparison.DeltaSeconds)} s**。双圈对比取当前圈减参考圈，时间为正表示当前圈较慢。缺测或无法确认的项目用 — 表示。").AppendLine();
        if (comparison.IntervalSummary.Length > 0) report.AppendLine(Text(comparison.IntervalSummary)).AppendLine();
        if (comparison.CurrentSeries is { } current && comparison.ReferenceSeries is { } reference &&
            (NeedsNote(current) || NeedsNote(reference)))
        {
            report.AppendLine("| 圈次 | 采样断档 (s) | 计分错位 (帧) | 边界排除 (帧) | 距离缺口 |")
                .AppendLine("| --- | ---: | ---: | ---: | --- |");
            foreach (var lap in new[] { current, reference })
                report.AppendLine($"| L{lap.Lap.LapNumber} | {Value(lap.MissingTelemetrySeconds)} | {lap.DelayedScoringSamples} | {lap.ExcludedBoundarySamples} | {(lap.HasDistanceGaps ? "有" : "无")} |");
            report.AppendLine().AppendLine("采样断档按缺口两端的时间间隔累计。边界排除只影响本次对齐，原始遥测保留。缺少依据的区间不计入逐弯分析。").AppendLine();
        }
        static bool NeedsNote(LapDistanceSeries s) => s.HasDistanceGaps || s.MissingTelemetrySeconds > 0 ||
            s.DelayedScoringSamples > 0 || s.ExcludedBoundarySamples > 0;
        var loss = zones.Where(z => z.DeltaSeconds >= .0005).MaxBy(z => z.DeltaSeconds);
        var gain = zones.Where(z => z.DeltaSeconds <= -.0005).MinBy(z => z.DeltaSeconds);
        if (loss != null)
            report.AppendLine($"在可测弯组中，{Text(loss.Name)} 损失最多，较参考圈慢 {Value(loss.DeltaSeconds)} s。").AppendLine();
        if (gain != null)
            report.AppendLine($"{Text(gain.Name)} 的时间优势最大，较参考圈快 {Value(-gain.DeltaSeconds)} s。").AppendLine();

        Headings(report, "区间");
        Pair(report, "整圈 (s)", comparison.CurrentLap.LapTimeSeconds, comparison.ReferenceLap.LapTimeSeconds);
        foreach (var s in comparison.Sectors) Pair(report, $"{Text(s.Name)} (s)", s.CurrentSeconds, s.ReferenceSeconds);
        foreach (var z in zones) Pair(report, $"{Text(z.Name)} (s)", z.TimeSeconds, z.ReferenceTimeSeconds);
        report.AppendLine();

        Gaps(report, "计时", comparison.DeltaCurve, p => p.DistanceMeters, p => !double.IsFinite(p.DeltaSeconds));
        int number = 0;
        foreach (var interval in comparison.Intervals.Where(i => i.IsCorner))
        {
            number++;
            if (!zones.Any(z => z.StartDistanceMeters == interval.Start && z.EndDistanceMeters == interval.End))
                report.AppendLine($"弯组 {number} · {Span(interval.Start, interval.End)} 的连续遥测不足，已跳过弯组指标。").AppendLine();
        }
        if (zones.Count == 0)
        {
            report.AppendLine("没有可测弯组。").AppendLine();
            return;
        }

        report.AppendLine("## 逐弯复盘").AppendLine();
        if (comparison.ZoneSeries is { } guide)
            report.AppendLine($"弯组和三段计时沿用 {Number(guide.Lap)} 的共同界线。动作位置取各圈实测值，正的位置差表示当前圈的动作点更靠近弯组出口。").AppendLine();
        report.AppendLine("走线按两圈实测轨迹的共同横截面估算。横向差为正表示当前圈靠右，为负表示靠左。峰值保留方向，长度按水平投影计算，遇到缺口不补线。").AppendLine();
        foreach (var zone in zones) WriteZone(report, zone);
    }

    private static void WriteZone(StringBuilder report, CornerAnalysisResult z)
    {
        report.AppendLine($"### {Text(z.Name)} · {Span(z.StartDistanceMeters, z.EndDistanceMeters)} · {Delta(z.DeltaSeconds)} s").AppendLine();
        var a = z.CurrentMetrics;
        var b = z.ReferenceMetrics;
        Headings(report, "指标");
        Pair(report, "全弯组 (s)", z.TimeSeconds, z.ReferenceTimeSeconds);
        if (z.Phases.Count == 3)
        {
            string[] labels = ["入口至转向", "转向至低速点", "低速点至出口"];
            for (int i = 0; i < labels.Length; i++)
            {
                var p = z.Phases[i];
                Pair(report, $"{labels[i]} (s) · {Span(p.StartMeters, p.EndMeters)}", p.CurrentSeconds, p.ReferenceSeconds);
            }
        }
        Pair(report, "入口速度 (km/h)", a?.EntrySpeedKph ?? z.EntrySpeedKph, b?.EntrySpeedKph, 1);
        Pair(report, "制动起点 (m)", a?.BrakeStartMeters ?? z.BrakeStartMeters, b?.BrakeStartMeters ?? z.ReferenceBrakeStartMeters, 1);
        Pair(report, "制动峰值 (%)", a?.PeakBrake * 100, b?.PeakBrake * 100, 1);
        Pair(report, "制动峰值位置 (m)", a?.PeakBrakeMeters, b?.PeakBrakeMeters, 1);
        Pair(report, "松刹点 (m)", a?.BrakeReleaseMeters, b?.BrakeReleaseMeters, 1);
        Pair(report, "转向起点 (m)", a?.TurnInMeters, b?.TurnInMeters, 1);
        Pair(report, $"共同转向点速度 (km/h) · {Value(a?.CommonTurnInMeters ?? b?.CommonTurnInMeters, "F1")} m", a?.TurnInSpeedKph, b?.TurnInSpeedKph, 1);
        Pair(report, "低速点位置 (m)", a?.MinimumDistanceMeters ?? z.ApexDistanceMeters, b?.MinimumDistanceMeters, 1);
        Pair(report, "最低速度 (km/h)", a?.MinimumSpeedKph ?? z.MinimumSpeedKph, b?.MinimumSpeedKph ?? z.ReferenceMinimumSpeedKph, 1);
        Pair(report, "低速点挡位", a?.MinimumGear, b?.MinimumGear, 0);
        Pair(report, "开油点 (m)", a?.ThrottleStartMeters ?? z.ThrottleStartMeters, b?.ThrottleStartMeters ?? z.ReferenceThrottleStartMeters, 1);
        Pair(report, "全油门点 (m)", a?.FullThrottleMeters, b?.FullThrottleMeters, 1);
        Pair(report, "出口速度 (km/h)", a?.ExitSpeedKph ?? z.ExitSpeedKph, b?.ExitSpeedKph ?? z.ReferenceExitSpeedKph, 1);
        Pair(report, "走线长度 (m)", z.Line?.CurrentLengthMeters, z.Line?.ReferenceLengthMeters, 2);
        report.AppendLine();
        if (z.Phases.Count != 3) report.AppendLine("缺少可靠的共同分界或计时，三段用时留空。").AppendLine();

        if (z.Context?.Highlight is { } highlight)
            report.AppendLine($"- 弯内时间差变化最大的一段为 {Span(highlight.StartMeters, highlight.EndMeters)}，差 {Delta(highlight.DeltaSeconds)} s，已计入弯组。");
        if (z.Context?.FollowingStraight is { } straight)
            report.AppendLine($"- 后续直道 {Span(straight.StartMeters, straight.EndMeters)} 差 {Delta(straight.DeltaSeconds)} s，单独计时。");
        if (z.Context is { OtherLaps.Count: > 0 } context)
        {
            static string Laps(IReadOnlyList<int> laps) => laps.Count == 0 ? "无" : string.Join("、", laps.Select(n => $"L{n}"));
            report.AppendLine($"- 同驾驶段其他圈 {Laps(context.OtherLaps)} 的弯组用时中位数为 {Value(context.OtherMedianSeconds)} s。慢于参考圈至少 0.050 s 的圈次为 {Laps(context.SlowerLaps)}。");
        }
        if (z.Line is not { Coverage: > 0 } line)
        {
            report.AppendLine("- 走线缺少可配对的连续世界坐标。").AppendLine();
            return;
        }
        string Offset(double? station) => Value(station.HasValue ? line.OffsetAt(station.Value) : null, "+0.00;-0.00;0.00");
        report.AppendLine($"- 走线覆盖 {Value(line.Coverage * 100, "F1")}%，横向偏移峰值 {Value(line.PeakOffsetMeters, "+0.00;-0.00;0.00")} m。")
            .AppendLine($"- 以当前圈各点定位，制动起点横向差 {Offset(z.BrakeStartMeters)} m，低速点 {Offset(z.ApexDistanceMeters)} m，出口 {Offset(z.EndDistanceMeters)} m。").AppendLine();
        if (line.Coverage < 1) Gaps(report, "走线", line.Points, p => p.DistanceMeters, p => p.OffsetMeters == null);
    }

    private static void Gaps<T>(StringBuilder report, string source, IReadOnlyList<T> points, Func<T, double> distance, Func<T, bool> missing)
    {
        var examples = new List<string>();
        int gaps = 0;
        for (int i = 0; i < points.Count; i++)
        {
            if (!missing(points[i])) continue;
            int start = i;
            while (i + 1 < points.Count && missing(points[i + 1])) i++;
            gaps++;
            if (gaps <= 6) examples.Add(i == start ? $"{Value(distance(points[i]), "F1")} m" : Span(distance(points[start]), distance(points[i])));
        }
        if (gaps > 0)
            report.AppendLine($"{source}网格共 {gaps} 处缺口，位于 {string.Join("、", examples)}{(gaps > examples.Count ? " 等处" : "")}。").AppendLine();
    }

    private static void Headings(StringBuilder report, string label) =>
        report.AppendLine($"| {label} | 当前圈 | 参考圈 | 差值 |").AppendLine("|---|---:|---:|---:|");

    private static void Pair(StringBuilder report, string label, double? a, double? b, int precision = 3)
    {
        var format = "F" + precision;
        var delta = Value(a - b, precision switch { 0 => "+0;-0;0", 1 => "+0.0;-0.0;0.0", 2 => "+0.00;-0.00;0.00", _ => "+0.000;-0.000;0.000" });
        report.AppendLine($"| {label} | {Value(a, format)} | {Value(b, format)} | {delta} |");
    }

    private static string Span(double start, double end) => $"{Value(start, "F1")}–{Value(end, "F1")} m";

    private static void WriteDiagnosis(StringBuilder report, SetupDiagnosis diagnosis)
    {
        report.AppendLine("## 调校复核").AppendLine()
            .AppendLine($"**{Text(diagnosis.Summary)}**。{Text(diagnosis.NextStep)}").AppendLine()
            .AppendLine($"调校复核独立筛选连续圈。共 {diagnosis.ValidLapCount} 个有效圈，其中 {diagnosis.ComparableLaps.Count} 圈进入可比组。{Text(diagnosis.Conditions)}").AppendLine();
        var actionable = diagnosis.Findings.Count(f => f.Actionable);
        string rule = diagnosis.Garage switch
        {
            { FixedSetup: true } => "本场固定设置",
            { Ranges.Count: > 0 } set => $"已确认 {set.Ranges.Count} 项可调" + (set.Symmetric ? "，左右联动" : ""),
            _ => "未确认可调方向"
        };
        report.AppendLine($"{rule}。可试调 {actionable} 项，仅观察 {diagnosis.Findings.Count - actionable} 项。每次只验证一项改动。").AppendLine();
        if (diagnosis.ComparableLaps.Count > 0)
        {
            report.Append($"入组 {string.Join("、", diagnosis.ComparableLaps.Select(Number))}");
            if (diagnosis.ComparableLaps.Count >= 3)
                report.Append($" · 圈时中位数 {Value(diagnosis.MedianLapSeconds)} s · 最快与最慢相差 {Value(diagnosis.SpreadSeconds)} s");
            report.AppendLine().AppendLine();
        }
        if (diagnosis.Screening.Count > 0)
        {
            var group = diagnosis.Screening.Where(s => diagnosis.ComparableLaps.Contains(s.Lap)).ToArray();
            report.AppendLine("| 圈次 | 圈时 (s) | 调校筛选 |").AppendLine("|---|---:|---|");
            foreach (var row in diagnosis.Screening)
            {
                var status = row.Exclusion;
                if (row.Eligible)
                {
                    status = group.Contains(row) ? "入组" : EvidenceRecommendationEngine.CompareConditions([.. group, row]);
                    if (status.Length == 0) status = "单圈合格，未进入本次连续组";
                }
                report.AppendLine($"| {Number(row.Lap)} | {Value(row.Lap.LapTimeSeconds)} | {Text(status)} |");
            }
            report.AppendLine();
        }
        if (diagnosis.Findings.Count > 0)
            report.AppendLine("以下信号在多圈重复出现，仍需验证它们与调校、驾驶动作和圈时的关系。").AppendLine();
        foreach (var finding in diagnosis.Findings)
        {
            report.AppendLine($"### {(finding.Actionable ? "可试调" : "仅观察")} · {Text(finding.Title)} · {Text(finding.Scope)}").AppendLine()
                .Append($"{Text(finding.Metric)} · 证据圈 {string.Join("、", finding.Laps.Select(Number))}");
            if (finding.FocusMeters.HasValue) report.Append($" · 回放位置 {Value(finding.FocusMeters, "F1")} m");
            report.AppendLine().AppendLine();
            foreach (var item in finding.Evidence) report.AppendLine($"- {Text(item)}");
            report.AppendLine()
                .AppendLine($"- **驾驶复核**　{Text(finding.DrivingCheck)}")
                .AppendLine($"- **{(finding.Actionable ? "对照试验" : "复核条件")}**　{Text(finding.Experiment)}")
                .AppendLine($"- **风险**　{Text(finding.Risk)}")
                .AppendLine($"- **验证**　{Text(finding.Validation)}")
                .AppendLine($"- **回退**　{Text(finding.Rollback)}").AppendLine();
        }
    }

    private static void WriteTrial(StringBuilder report, IReadOnlyList<SetupTrialLap> baseline, IReadOnlyList<SetupTrialLap> test)
    {
        var trial = SetupTrialResult.Compare(baseline, test);
        report.AppendLine("## A/B 调校对照").AppendLine();
        void Sources(string label, IReadOnlyList<SetupTrialLap> group)
        {
            if (group.Count == 0) report.AppendLine($"- {label} 未选圈");
            foreach (var source in group.GroupBy(x => (x.SessionId, x.Track, x.Vehicle)))
                report.AppendLine($"- {label} · {Text(source.Key.Track)} · {Text(source.Key.Vehicle)} · {source.First().RecordedAt.UtcDateTime:u} · 记录 {source.Key.SessionId} · {string.Join("、", source.Select(x => Number(x.Lap)))}");
        }
        Sources("A 组", baseline);
        Sources("B 组", test);
        report.AppendLine().AppendLine(Text(trial.Status)).AppendLine();
        if (trial.Controls.Length > 0) report.AppendLine(Text(trial.Controls)).AppendLine();
        if (!trial.Comparable) return;
        report.AppendLine("除圈时跨度外，数值均为组内中位数。组间差异不能单独证明调校效果。").AppendLine()
            .AppendLine("| 指标 | A | B | B − A |").AppendLine("|---|---:|---:|---:|");
        foreach (var metric in trial.Metrics)
            report.AppendLine($"| {Text(metric.Label)} ({Text(metric.Unit)}) | {Value(metric.Baseline)} | {Value(metric.Test)} | {Delta(metric.Change)} |");
        report.AppendLine();
    }

    private static string Lap(LapRecord? lap) => lap == null ? "—"
        : $"{Number(lap)} · {Value(lap.LapTimeSeconds)} s";

    private static string Number(LapRecord lap) => (lap.Stint > 0 ? $"驾驶段 {lap.Stint} · " : "") + $"L{lap.LapNumber}";

    private static string Delta(double? value) => Value(value, "+0.000;-0.000;0.000");

    private static string Value(double? value, string format = "F3") => value is { } n && double.IsFinite(n)
        ? n.ToString(format, CultureInfo.InvariantCulture) : "—";

    // External labels and pasted notes must stay inside one Markdown cell.
    private static string Text(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "—";
        var result = new StringBuilder();
        foreach (char c in value.Trim())
        {
            if (char.IsControl(c) || c is '\u2028' or '\u2029' or >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069') result.Append(' ');
            else if ("&<>|\\[]*_~#`:@".Contains(c)) result.Append("&#").Append((int)c).Append(';');
            else result.Append(c);
        }
        return result.ToString();
    }
}
