using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using ApexTrace.Analysis;
using CommunityToolkit.Mvvm.Input;

namespace ApexTrace.App;

public sealed record PhaseReading(string Name, double Delta, string Text, string Hint, double Location);
public sealed record ComparisonReading(string Name, string Current, string Reference, string Difference,
    string Unit, double? Distance)
{
    public bool CanSeek => Distance.HasValue;
}

public partial class MainViewModel
{
    private void RefreshCornerDetails()
    {
        foreach (var name in new[] { nameof(CornerMetrics), nameof(CornerReviewHint), nameof(PhaseReadings),
            nameof(ActionReadings), nameof(OtherLapEvidence), nameof(LineSummary), nameof(SelectedLineOffset),
            nameof(FollowingText), nameof(CornerHighlightText), nameof(CanFocusHighlight), nameof(CanFocusFollowing),
            nameof(ReviewTitle), nameof(ReviewLapPair), nameof(BestReviewTitle), nameof(BestReviewSummary),
            nameof(HomeCoachPair), nameof(HomeCoachTitle), nameof(HomeCoachDetail),
            nameof(CanOpenReview), nameof(ReviewButtonText), nameof(CornerActionHint) })
            OnPropertyChanged(name);
    }

    private static string DeltaLabel(double seconds) => $"{seconds:+0.000;-0.000;0.000} s";
    private static string Spacing(double? meters) => meters is not { } value || !double.IsFinite(value) ? "—"
        : Math.Abs(value) < .005 ? "0.00 m" : value > 0
            ? Local($"右 {value:F2} m", $"R {value:F2} m", $"R {value:F2} m")
            : Local($"左 {-value:F2} m", $"L {-value:F2} m", $"L {-value:F2} m");

    public string SelectedLineOffset => Spacing(SelectedCorner?.Line?.OffsetAt(ComparisonDistanceMeters));
    public string ReviewLapPair => LapComparison is { IsAvailable: true, CurrentLap: { } a, ReferenceLap: { } b }
        ? a.Stint == b.Stint ? $"L{a.LapNumber}  /  L{b.LapNumber}" : $"#{a.Stint} L{a.LapNumber}  /  #{b.Stint} L{b.LapNumber}" : "";
    public bool CanOpenReview => !IsRecording && CurrentSession?.Samples.Count > 1;
    private bool SingleLapOnly => ComparisonLaps.Count < 2 && CanOpenReview;
    public string ReviewButtonText => SingleLapOnly ? Local("查看回放", "Watch replay", "Wiedergabe")
        : Local("查看双圈对比", "Compare laps", "Runden vergleichen");
    public string LineSummary
    {
        get
        {
            if (SelectedCorner?.Line is not { Coverage: > 0 } line)
                return Local("无法在同一位置匹配两条走线", "No matching positions", "Keine passenden Positionen");
            var distance = line.LengthDeltaMeters is { } d ? $"{d:+0.00;-0.00;0.00} m" : "—";
            return Local($"实走长度差 {distance}   ·   可配对 {line.Coverage:P0}",
                $"Path Δ {distance}   ·   Matched {line.Coverage:P0}", $"Weg Δ {distance}   ·   Zuordnung {line.Coverage:P0}");
        }
    }

    public string ReviewTitle => SelectedCorner == null ? Local("逐弯复盘", "Corner review", "Kurvenanalyse")
        : $"{LocalizationManager.Translate(SelectedCorner.Name)}   ·   {SelectedCorner.DistanceText}";
    public string BestReviewTitle => CornerAnalyses.FirstOrDefault(c => c.DeltaSeconds > .0005) is { } corner
        ? $"{LocalizationManager.Translate(corner.Name)}   {corner.DeltaText}"
        : SingleLapOnly ? Local("单圈回放", "Lap replay", "Rundenwiedergabe")
        : Local("双圈对比", "Compare laps", "Rundenvergleich");
    public string BestReviewSummary => CornerAnalyses.FirstOrDefault(c => c.DeltaSeconds > .0005) is { } corner
        ? $"{corner.DistanceText}   ·   {PhaseHint(corner)}"
        : LapComparison.IsAvailable ? Local("对照同一位置的驾驶动作", "Compare inputs at the same position", "Eingaben an derselben Stelle vergleichen")
        : CurrentSession == null ? LocalizationManager.Translate("先进入 LMU 赛道并启用 Enable Plugins，或从记录库打开之前的驾驶记录。")
        : SingleLapOnly ? Local("完整圈不足两圈，可以先回看已采集的驾驶动作。", "Review the available telemetry while waiting for a second lap.", "Für den Vergleich fehlt eine zweite Runde. Die Aufzeichnung lässt sich bereits abspielen.")
        : LapComparison.Diagnostic;

    private static string PhaseName(int i) => i switch { 0 => Local("入弯", "Entry", "Eingang"),
        1 => Local("弯中", "Mid", "Mitte"), _ => Local("出弯", "Exit", "Ausgang") };

    private static string PhaseHint(CornerAnalysisResult zone)
    {
        if (zone.Phases.Count != 3) return Local("阶段分界不足", "Phase markers unavailable", "Keine Phasengrenzen");
        var target = zone.Phases.Select((p,i) => (p,i)).MaxBy(x => zone.DeltaSeconds >= 0 ? x.p.DeltaSeconds : -x.p.DeltaSeconds);
        return $"{PhaseName(target.i)} {DeltaLabel(target.p.DeltaSeconds)}";
    }

    public IReadOnlyList<PhaseReading> PhaseReadings => SelectedCorner?.Phases.Select((p, i) =>
        new PhaseReading(PhaseName(i), p.DeltaSeconds, DeltaLabel(p.DeltaSeconds),
            $"{p.StartMeters:F1}–{p.EndMeters:F1} m   ·   {p.CurrentSeconds:F3} s  /  {p.ReferenceSeconds:F3} s",
            (p.StartMeters + p.EndMeters) / 2)).ToArray() ?? [];

    public IReadOnlyList<CornerMetric> CornerMetrics => SelectedCorner is not { } c ? [] :
    [
        CornerMetric.Pedal("制动起点 · m", c.BrakeStartMeters, c.ReferenceBrakeStartMeters, "—"),
        CornerMetric.Speed("入弯速度 · km/h", c.CurrentMetrics?.TurnInSpeedKph, c.ReferenceMetrics?.TurnInSpeedKph),
        CornerMetric.Speed("最低速度 · km/h", c.MinimumSpeedKph, c.ReferenceMinimumSpeedKph),
        CornerMetric.Pedal("补油起点 · m", c.ThrottleStartMeters, c.ReferenceThrottleStartMeters, "—"),
        CornerMetric.Speed("出弯速度 · km/h", c.ExitSpeedKph, c.ReferenceExitSpeedKph)
    ];

    public IReadOnlyList<ComparisonReading> ActionReadings
    {
        get
        {
            if (SelectedCorner is not { CurrentMetrics: { } a, ReferenceMetrics: { } b } c) return [];
            static ComparisonReading Row(string label, string unit, double? x, double? y, double? at, int precision = 1)
            {
                string Fmt(double? d) => d is { } n && double.IsFinite(n) ? n.ToString($"F{precision}") : "—";
                return new(label, Fmt(x), Fmt(y), (x - y) is { } diff && double.IsFinite(diff)
                    ? (Math.Round(diff,precision) > 0 ? "+" : "") + Fmt(diff) : "—", unit, at);
            }
            return
            [
                Row("接近速度","km/h",a.EntrySpeedKph,b.EntrySpeedKph,c.StartDistanceMeters),
                Row("制动起点","m",a.BrakeStartMeters,b.BrakeStartMeters,a.BrakeStartMeters ?? b.BrakeStartMeters),
                Row("峰值制动","%",a.PeakBrake*100,b.PeakBrake*100,a.PeakBrakeMeters ?? b.PeakBrakeMeters),
                Row("松开制动","m",a.BrakeReleaseMeters,b.BrakeReleaseMeters,a.BrakeReleaseMeters ?? b.BrakeReleaseMeters),
                Row("开始转向","m",a.TurnInMeters,b.TurnInMeters,a.TurnInMeters ?? b.TurnInMeters),
                Row("同位置入弯速度","km/h",a.TurnInSpeedKph,b.TurnInSpeedKph,a.CommonTurnInMeters),
                Row("最低速度","km/h",a.MinimumSpeedKph,b.MinimumSpeedKph,a.MinimumDistanceMeters),
                Row("最低速位置","m",a.MinimumDistanceMeters,b.MinimumDistanceMeters,a.MinimumDistanceMeters),
                Row("最低速挡位","",a.MinimumGear,b.MinimumGear,a.MinimumDistanceMeters,0),
                Row("开始补油","m",a.ThrottleStartMeters,b.ThrottleStartMeters,a.ThrottleStartMeters ?? b.ThrottleStartMeters),
                Row("全油门","m",a.FullThrottleMeters,b.FullThrottleMeters,a.FullThrottleMeters ?? b.FullThrottleMeters),
                Row("出弯速度","km/h",a.ExitSpeedKph,b.ExitSpeedKph,c.EndDistanceMeters),
                Row("实际走线长度","m",c.Line?.CurrentLengthMeters,c.Line?.ReferenceLengthMeters,c.EndDistanceMeters,2)
            ];
        }
    }

    public string OtherLapEvidence
    {
        get
        {
            if (SelectedCorner?.Context is not { OtherLaps.Count: > 0 } context)
                return Local("没有其他相近节奏的有效圈可复核。", "No other clean laps at a similar pace.", "Keine weiteren vergleichbaren Runden.");
            return Local($"同段另有 {context.OtherLaps.Count} 圈可复核，{context.SlowerLaps.Count} 圈比参考慢至少 0.05 s。",
                $"{context.SlowerLaps.Count} of {context.OtherLaps.Count} other laps lost ≥ 0.05 s here.",
                $"{context.SlowerLaps.Count} von {context.OtherLaps.Count} weiteren Runden verloren ≥ 0,05 s.");
        }
    }

    public bool CanFocusHighlight => SelectedCorner?.Context?.Highlight != null;
    public bool CanFocusFollowing => SelectedCorner?.Context?.FollowingStraight != null;
    public string CornerHighlightText => SelectedCorner?.Context?.Highlight is { } h ?
        Local($"变化最大  {h.StartMeters:F0}–{h.EndMeters:F0} m   {DeltaLabel(h.DeltaSeconds)}",
        $"Largest shift  {h.StartMeters:F0}–{h.EndMeters:F0} m   {DeltaLabel(h.DeltaSeconds)}",
        $"Größtes Δ  {h.StartMeters:F0}–{h.EndMeters:F0} m   {DeltaLabel(h.DeltaSeconds)}") : "—";
    public string FollowingText => SelectedCorner?.Context?.FollowingStraight is { } f
        ? Local($"后续 {f.EndMeters-f.StartMeters:F0} m   {DeltaLabel(f.DeltaSeconds)}",
                $"Next {f.EndMeters-f.StartMeters:F0} m   {DeltaLabel(f.DeltaSeconds)}",
                $"Weitere {f.EndMeters-f.StartMeters:F0} m   {DeltaLabel(f.DeltaSeconds)}")
        : Local("紧接下一弯或有缺口", "No clear straight", "Keine freie Gerade");

    [RelayCommand]
    private void JumpComparison(double? distance)
    {
        if (distance is not { } target) return;
        CompareAtSameDistance = true;
        SeekComparisonDistance(target);
    }

    [RelayCommand]
    private void JumpWindow(string? key)
    {
        var window = key == "Next" ? SelectedCorner?.Context?.FollowingStraight : SelectedCorner?.Context?.Highlight;
        if (window != null) JumpComparison((window.StartMeters + window.EndMeters) * .5);
    }

    [RelayCommand]
    private void ReviewBiggestLoss()
    {
        if (SingleLapOnly)
        {
            CurrentPage = PageKind.Replay;
            return;
        }
        SelectedCorner = CornerAnalyses.FirstOrDefault();
        CurrentPage = PageKind.Compare;
        FocusCorner(SelectedCorner);
    }

    public string CornerActionHint => SelectedCorner is { } c ? PhaseHint(c) : "—";
    public string CornerReviewHint
    {
        get
        {
            if (SelectedCorner is not { DeltaSeconds: { } delta } c || !double.IsFinite(delta))
                return "选择有两圈连续数据的区间，查看驾驶动作差异。";
            if (LapComparison.CurrentLap?.IsValid != true || LapComparison.ReferenceLap?.IsValid != true)
                return "包含非有效圈，仅供复盘。";
            if (delta < -.0005) return Local("本段更快，检查优势是否保留到下一制动点。", "Check if the gain lasts to the next braking zone.", "Zeitgewinn bis zur nächsten Bremszone prüfen.");
            if (delta < .0005) return "两圈在本段的用时相近，可对照出弯速度。";
            var phase = c.Phases.Count == 3 ? c.Phases.Select((p,i) => (p,i)).MaxBy(x=>x.p.DeltaSeconds).i : -1;
            var brake = c.BrakeStartMeters - c.ReferenceBrakeStartMeters;
            var gas = c.ThrottleStartMeters - c.ReferenceThrottleStartMeters;
            if (phase == 2 && gas > 1)
                return Local("先对照补油时机，再看出口速度和后续直道。","Check throttle timing, exit speed and the following straight.","Gasbeginn und Geschwindigkeit am Ausgang prüfen.");
            if (phase == 1 && c.MinimumSpeedKph - c.ReferenceMinimumSpeedKph < -1)
                return Local("弯中掉速较多，先对照松刹位置和最低速点的走线。","Check brake release and line at minimum speed.","Bremsende und Linie bei Minimaltempo prüfen.");
            if (brake is { } b && Math.Abs(b) >= 1)
                return Local("先只对照制动起点，再复核本段用时和出弯速度。","Check brake onset, then zone time and exit speed.","Bremspunkt, Abschnittszeit und Ausgangstempo prüfen.");
            if (phase == 2)
                return Local("检查补油到全油门的过程，核对出口速度。","Check throttle build-up and exit speed.","Gasaufbau und Ausgangstempo prüfen.");
            return "对照速度和转向曲线，查看时间差最先扩大的位置。";
        }
    }
}

public sealed record CornerMetric(string Label, string Difference, string Current, string Reference)
{
    public static CornerMetric Pedal(string label, double? current, double? reference, string missing) =>
        Create(label, current, reference, "m", "早", "晚", missing);

    public static CornerMetric Speed(string label, double? current, double? reference) =>
        Create(label, current, reference, "km/h", "慢", "快", "—");

    private static CornerMetric Create(string label, double? current, double? reference,
        string unit, string negative, string positive, string missing)
    {
        string Value(double? value) => value is { } number && double.IsFinite(number) ? $"{number:F1}" : missing;
        var difference = current - reference;
        var text = difference is not { } d || !double.IsFinite(d)
            ? "—"
            : Math.Abs(d) < 0.05 ? "相同" : $"{(d < 0 ? negative : positive)} {Math.Abs(d):F1} {unit}";
        return new(label, text, Value(current), Value(reference));
    }
}

public sealed class TimeDifferenceBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var seconds = value is LapComparisonResult comparison && int.TryParse(parameter?.ToString(), out var index)
            ? comparison.Sectors.ElementAtOrDefault(index)?.DeltaSeconds
            : value as double?;
        var key = seconds switch
        {
            double d when double.IsFinite(d) && d >= 0.0005 => "DangerRedBrush",
            double d when double.IsFinite(d) && d <= -0.0005 => "SuccessGreenBrush",
            _ => "TextPrimaryBrush"
        };
        return Application.Current?.TryFindResource(key) as Brush ?? Brushes.White;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        DependencyProperty.UnsetValue;
}

public sealed class CompareAtSameTimeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is false;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is false;
}
