using System.IO;
using ApexTrace.Analysis;
using ApexTrace.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;

namespace ApexTrace.App;

public sealed record LapCheck(SetupLapConditions Conditions, bool Included, string Reason)
{
    public string Number => Conditions.Lap.Stint == 0 ? $"{Conditions.Lap.LapNumber}" : $"{Conditions.Lap.Stint} / {Conditions.Lap.LapNumber}";
    public string Time => MainViewModel.FormatTime(Conditions.Lap.LapTimeSeconds);
}

public sealed partial class TrialChoice(SetupTrialLap sample, Action refresh) : ObservableObject
{
    public SetupTrialLap Sample => sample;
    public string Number => sample.Lap.Stint == 0 ? $"{sample.Lap.LapNumber}" : $"{sample.Lap.Stint} / {sample.Lap.LapNumber}";
    public string Time => MainViewModel.FormatTime(sample.Lap.LapTimeSeconds);
    public string Fuel => $"{sample.Conditions.FuelLiters:F1} L";
    public string Controls => $"{sample.Conditions.Controls?.Abs} / {sample.Conditions.Controls?.TractionControl}";
    public string Conditions => $"{sample.Conditions.FrontCompound} / {sample.Conditions.RearCompound} · {sample.Conditions.TrackCelsius:F1} °C";
    [ObservableProperty] private string _group = "";
    [ObservableProperty] private bool _canJoinA = true;
    [ObservableProperty] private bool _canJoinB = true;
    public bool IsA => Group == "A";
    public bool IsB => Group == "B";
    [RelayCommand]
    private void Toggle(string? group)
    {
        if (group == "A" && CanJoinA || group == "B" && CanJoinB)
            Group = group == Group ? "" : group;
    }
    partial void OnGroupChanged(string value)
    {
        OnPropertyChanged(nameof(IsA));
        OnPropertyChanged(nameof(IsB));
        refresh();
    }
}

public partial class MainViewModel
{
    private static readonly SetupDiagnosis EmptyDiagnosis = new(0, [], null, null,
        "等待已完成的记录", "尚未选择记录", "打开记录或完成采集后，查看可比圈。", [], []);
    private SetupTrialLap[] _baseline = [];
    private IReadOnlyList<SetupFinding> _baselineFindings = [];
    private bool _changingTrial;
    [ObservableProperty] private SetupDiagnosis _diagnosis = EmptyDiagnosis;
    [ObservableProperty] private SetupFinding? _selectedFinding;
    [ObservableProperty] private IReadOnlyList<LapCheck> _lapChecks = [];
    [ObservableProperty] private IReadOnlyList<TrialChoice> _trialChoices = [];
    [ObservableProperty] private SetupTrialResult _trial = SetupTrialResult.Compare([], []);
    [ObservableProperty] private string _trialMessage = "";
    [ObservableProperty] private string _reportMessage = "";
    [ObservableProperty] private string _guideFilter = "";
    [ObservableProperty] private IReadOnlyList<Recommendation> _guideEntries = SetupAdviceCatalog.Create(0);
    [ObservableProperty] private Recommendation? _selectedGuide;
    [ObservableProperty] private string _setupSection = "Diagnosis";
    [ObservableProperty] private LapRecord? _findingLap;
    public bool HasFindings => Diagnosis.Findings.Count > 0;
    public bool CanReport => !IsRecording && CurrentSession != null && !IsBusy;
    public bool HasTrialChoices => TrialChoices.Count > 0;
    public bool HasBaseline => _baseline.Length > 0;
    public bool CanSelectBaseline => !HasBaseline;
    public bool HasGuide => SelectedGuide != null;
    public bool HasSelectedFinding => SelectedFinding != null;
    public string DiagnosisMedian => Diagnosis.MedianLapSeconds is { } median && Diagnosis.ComparableLaps.Count >= 3
        ? FormatTime(median) : "—";
    public string DiagnosisSpread => Diagnosis.SpreadSeconds is { } span ? $"{span:F3} s" : "—";
    public string SetupStatus => HasFindings ? Diagnosis.Findings[0].Title : Diagnosis.Summary;
    public string SetupStatusDetail => HasFindings ? $"{Diagnosis.Findings[0].Scope}   ·   {Diagnosis.Findings[0].Metric}" : Diagnosis.NextStep;
    public string SetupCount => $"{Diagnosis.ComparableLaps.Count} / {Diagnosis.ValidLapCount}";
    public string BaselineLabel => HasBaseline ? $"{_baseline[0].Track}  ·  {_baseline[0].Vehicle}  ·  {_baseline[0].RecordedAt.ToLocalTime():MM-dd HH:mm}"
        : Local("可锁定 A 组，再打开同车同布局的另一份记录。", "Lock A before opening another session for this car and layout.", "A vor dem Wechsel zur gleichen Strecke und zum gleichen Fahrzeug fixieren.");

    private SetupTrialLap[] GroupA => HasBaseline ? _baseline : TrialChoices.Where(x => x.IsA).Select(x => x.Sample).ToArray();
    private SetupTrialLap[] GroupB => TrialChoices.Where(x => x.IsB).Select(x => x.Sample).ToArray();
    public string TrialALabel => $"A   {GroupA.Length}   /   {LapNumbers(GroupA)}";
    public string TrialBLabel => $"B   {GroupB.Length}   /   {LapNumbers(GroupB)}";

    private static string LapNumbers(IEnumerable<SetupTrialLap> laps)
    {
        var text = string.Join(", ", laps.Select(l => l.Lap.Stint > 0 ? $"{l.Lap.Stint}·{l.Lap.LapNumber}" : $"{l.Lap.LapNumber}"));
        return text.Length == 0 ? "—" : text;
    }

    private void PublishSetup(SetupDiagnosis diagnosis, IReadOnlyList<SetupTrialLap> candidates)
    {
        ReportMessage = TrialMessage = "";
        Diagnosis = diagnosis;
        Garage = CurrentSession is { Samples.Count: > 0 } session ? new GarageEditor(session, diagnosis.Garage, RecordedSetup) : null;
        SelectedFinding = diagnosis.Findings.FirstOrDefault();
        SelectedGuide ??= GuideEntries.FirstOrDefault();
        LapChecks = diagnosis.Screening.Where(s => s.Lap.IsComplete && s.Lap.LapTimeSeconds is > 0 and < 36000)
            .Select(s =>
            {
                bool included = diagnosis.ComparableLaps.Contains(s.Lap);
                var reason = !s.Eligible ? s.Exclusion : included ? Local("纳入", "Included", "Enthalten")
                    : Local("其他条件组", "Other group", "Andere Gruppe");
                return new LapCheck(s, included, reason);
            }).OrderByDescending(c => c.Included).ThenByDescending(c => c.Conditions.Lap.IsValid)
              .ThenBy(c => c.Conditions.Lap.Stint).ThenBy(c => c.Conditions.Lap.LapNumber).ToArray();
        TrialChoices = candidates.OrderByDescending(c => diagnosis.ComparableLaps.Contains(c.Lap))
            .Select(c => new TrialChoice(c, RefreshTrial)).ToArray();
        RefreshTrial();
        foreach (var name in new[]{nameof(HasFindings),nameof(HasTrialChoices),nameof(DiagnosisMedian),
            nameof(ActionCount), nameof(GarageStatus),
            nameof(DiagnosisSpread),nameof(SetupCount), nameof(SetupStatus),nameof(SetupStatusDetail),nameof(CanReport)})
            OnPropertyChanged(name);
    }

    partial void OnSelectedFindingChanged(SetupFinding? value)
    {
        FindingLap = value?.Laps.FirstOrDefault();
        OnPropertyChanged(nameof(HasSelectedFinding));
        OnPropertyChanged(nameof(HasAction));
        OnPropertyChanged(nameof(HasFindingLocation));
    }

    partial void OnSelectedGuideChanged(Recommendation? value) => OnPropertyChanged(nameof(HasGuide));
    partial void OnGuideFilterChanged(string value)
    {
        var search = value.Trim();
        GuideEntries = SetupAdviceCatalog.Create(Diagnosis.ValidLapCount).Where(e => search.Length == 0 ||
            e.Scope.Contains(search, StringComparison.OrdinalIgnoreCase) ||
            e.ValidationSteps[0].Contains(search, StringComparison.OrdinalIgnoreCase) ||
            LocalizationManager.Translate(e.Scope).Contains(search, StringComparison.OrdinalIgnoreCase) ||
            LocalizationManager.Translate(e.ValidationSteps[0]).Contains(search, StringComparison.OrdinalIgnoreCase)).ToArray();
        SelectedGuide = GuideEntries.FirstOrDefault();
    }

    private void RefreshTrial()
    {
        if (_changingTrial) return;
        TrialMessage = "";
        foreach (var c in TrialChoices)
        {
            c.CanJoinA = !HasBaseline;
            c.CanJoinB = !_baseline.Any(a => SetupTrialResult.SameLap(a, c.Sample));
        }
        Trial = SetupTrialResult.Compare(GroupA, GroupB);
        foreach (var name in new[] {nameof(TrialALabel),nameof(TrialBLabel),nameof(HasBaseline),nameof(CanSelectBaseline),nameof(BaselineLabel)})
            OnPropertyChanged(name);
    }

    [RelayCommand]
    private void FillTrial(string? group)
    {
        _changingTrial = true;
        foreach (var choice in TrialChoices)
        {
            if (group == "Clear") choice.Group = "";
            else if (group is "A" or "B" && (group != "A" || !HasBaseline)
                && Diagnosis.ComparableLaps.Contains(choice.Sample.Lap)
                && !_baseline.Any(x => SetupTrialResult.SameLap(x, choice.Sample))) choice.Group = group;
        }
        _changingTrial = false;
        RefreshTrial();
    }

    [RelayCommand]
    private void PinBaseline()
    {
        if (IsBusy) return;
        if (HasBaseline)
        {
            _baseline = [];
            _baselineFindings = [];
            RefreshTrial();
            return;
        }
        var selected = GroupA;
        var problem = SetupTrialResult.CheckGroup(selected);
        if (problem.Length != 0) { TrialMessage = problem; return; }
        _baseline = selected;
        _baselineFindings = Diagnosis.Findings;
        _changingTrial = true;
        foreach (var c in TrialChoices.Where(c => c.IsA)) c.Group = "";
        _changingTrial = false;
        RefreshTrial();
        TrialMessage = Local("A 组已锁定至本次退出应用。", "A stays locked until you exit.", "A bleibt bis zum Beenden fixiert.");
    }

    [RelayCommand]
    private void ReviewFinding()
    {
        if (IsRecording || !HasFindingLocation || SelectedFinding is not { } f || FindingLap is not { } lap ||
            CurrentSession is not { } session || !f.Laps.Contains(lap) || !ReplayableLaps.Contains(lap)) return;
        var series = SessionAnalysisEngine.AlignLap(session, lap);
        double time = series.TimeAt(f.FocusMeters ?? (f.StartMeters + f.EndMeters) / 2);
        if (!double.IsFinite(time))
        {
            ReportMessage = Local("该位置有缺口，请改选证据圈。","Gap at this position. Select another lap.","Datenlücke. Andere Runde wählen.");
            return;
        }
        if (IsPlaying) ToggleReplay();
        SelectedReplayLap = lap;
        CurrentPage = PageKind.Replay;
        if (ReplayDurationSeconds > 0)
            SetReplayProgress(((series.Lap.Timing?.StartSeconds ?? lap.StartedAtSeconds) + time - ReplayStartSeconds) / ReplayDurationSeconds);
    }

    [RelayCommand]
    private void CompareFinding()
    {
        if (IsRecording || IsBusy || !HasFindingLocation || SelectedFinding is not { } f || FindingLap is not { } lap ||
            !f.Laps.Contains(lap) || !ComparisonLaps.Contains(lap) || CurrentSession == null) return;
        var position = f.FocusMeters ?? (f.StartMeters + f.EndMeters) / 2;
        // Prefer a comparable lap without this signal. A finding may recur on
        // every lap, in which case the quickest other lap is the reference.
        var reference = Diagnosis.ComparableLaps.Where(l => l != lap && ComparisonLaps.Contains(l))
            .OrderBy(l => f.Laps.Contains(l)).ThenBy(l => l.LapTimeSeconds)
            .FirstOrDefault(l => double.IsFinite(SessionAnalysisEngine.AlignLap(CurrentSession, l).TimeAt(position)));
        if (reference == null)
        {
            ReportMessage = Local("该位置没有可比圈。", "No matching lap at this position.", "Keine passende Runde an der Stelle.");
            return;
        }
        _suppressComparisonSelection = true;
        SelectedComparisonCurrentLap = lap;
        SelectedComparisonReferenceLap = reference;
        _suppressComparisonSelection = false;
        RefreshSelectedComparison();
        SelectedCorner = CornerAnalyses.FirstOrDefault(c => position >= c.StartDistanceMeters && position < c.EndDistanceMeters);
        CurrentPage = PageKind.Compare;
        JumpComparison(position);
    }

    [RelayCommand]
    private void OpenTrialLibrary() => CurrentPage = PageKind.Library;

    [RelayCommand]
    private void OpenTrackLibrary()
    {
        SettingsSection = "Tracks";
        CurrentPage = PageKind.Settings;
    }

    [RelayCommand]
    private void OpenSetup(string? tab)
    {
        SetupSection = tab ?? "Diagnosis";
        CurrentPage = PageKind.Setup;
    }

    [RelayCommand]
    private async Task ExportReportAsync()
    {
        if (!CanReport || CurrentSession is not { } session) return;
        var dialog = new SaveFileDialog { FileName = $"ApexTrace-{session.Metadata.StartedAtUtc.ToLocalTime():yyyyMMdd-HHmmss}",
            Filter = Local("复盘报告，含所选 A/B 圈 (*.md)|*.md|单场遥测包，含所选圈对 (*.apextrace)|*.apextrace",
                "Review with selected A/B laps (*.md)|*.md|Session with selected lap pair (*.apextrace)|*.apextrace",
                "Bericht mit A/B-Auswahl (*.md)|*.md|Sitzung mit Rundenpaar (*.apextrace)|*.apextrace"),
            AddExtension = true, OverwritePrompt = true };
        if (dialog.ShowDialog() != true) return;
        try
        {
            if (dialog.FileName.EndsWith(".apextrace", StringComparison.OrdinalIgnoreCase))
                await ExportToAsync(dialog.FileName);
            else if (dialog.FileName.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                var text = ReviewReport.Write(session, LapComparison, CornerAnalyses, Diagnosis, GroupA, GroupB, Practice);
                await File.WriteAllTextAsync(dialog.FileName, text);
            }
            else
            {
                ReportMessage = Local("请选择 .md 或 .apextrace。", "Choose .md or .apextrace.", ".md oder .apextrace wählen.");
                return;
            }
            ReportMessage = Local("已导出","Exported","Exportiert") + " · " + Path.GetFileName(dialog.FileName);
        }
        catch (Exception ex) { ReportMessage = ex.Message; }
    }
}
