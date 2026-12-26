using ApexTrace.Analysis;
using ApexTrace.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ApexTrace.App;

public sealed record DrillRow(int Rank, CoachCard Card)
{
    public string Number => Rank.ToString("00");
    public string Zone => $"{LocalizationManager.Translate(Card.Zone)}   ·   {LocalizationManager.Translate(Card.Phase)}";
    public string Loss => $"+{Card.LossSeconds:F3} s";
    public string Range => $"{Card.StartMeters:F0}–{Card.EndMeters:F0} m";
}

public sealed record LinePart(PersonalTargetSegment Segment)
{
    public string Label => Segment.BlendTo is { } second
        ? $"L{Segment.Lap.LapNumber} → L{second.LapNumber}" : $"L{Segment.Lap.LapNumber}";
    public string Span => $"{Segment.StartMeters:F0}–{Segment.EndMeters:F0} m";
    public string Time => $"{Segment.DurationSeconds:F3} s";
}

public partial class MainViewModel
{
    [ObservableProperty] private PracticeReview _practice = PracticeReview.Empty;
    [ObservableProperty] private IReadOnlyList<DrillRow> _drills = [];
    [ObservableProperty] private DrillRow? _selectedDrill;
    [ObservableProperty] private IReadOnlyList<LinePart> _lineParts = [];
    [ObservableProperty] private IReadOnlyList<LapRecord> _coachLapChoices = [];
    [ObservableProperty] private LapRecord? _coachCurrentLap;
    [ObservableProperty] private bool _isTargetMode;
    [ObservableProperty] private PracticeTrace? _practicePlot;
    [ObservableProperty] private double _practiceMeters;
    private TraceValue _reading;
    private bool _selectingPractice;
    private LapRecord? _targetCurrent;
    private CoachCard? Drill => SelectedDrill?.Card;
    public bool IsDrillMode { get => !IsTargetMode; set { if (value) IsTargetMode = false; } }
    public bool HasDrills => Drills.Count != 0;
    public bool HasPractice => PracticePlot != null;
    public bool HasPair => PracticePlot?.HasPair == true;
    public bool HasTarget => Practice.Target.Available;
    public bool HasRepeatedEvidence => Drill?.Level == CoachLevel.Repeated;
    public bool ShowPracticePrompt => !HasPractice;
    public string PracticePrompt => IsRecording ? Local("采集结束后生成练习。", "Practice is available after recording.", "Training nach der Aufzeichnung verfügbar.")
        : IsTargetMode ? Practice.Target.Diagnostic : Practice.Coach.NextStep;
    public string CoachBadge => Practice.Coach.Level switch
    {
        CoachLevel.Repeated => Local("多圈复现", "Repeated", "Wiederholt"),
        CoachLevel.Observation => Local("双圈观察", "Two-lap check", "Zwei Runden"),
        _ => Local("等待有效圈", "Awaiting laps", "Runden fehlen")
    };
    public string TargetBadge => Practice.Target.Kind switch
    {
        PersonalTargetKind.Composite => Local("组合估算", "Blended estimate", "Schätzung"),
        PersonalTargetKind.Comparable => Local("可比组实跑", "Matched lap", "Vergleichsrunde"),
        PersonalTargetKind.SingleLap => Local("单圈实跑", "Single lap", "Einzelrunde"),
        PersonalTargetKind.Measured => Local("实跑参考", "Recorded lap", "Reale Runde"),
        _ => Local("数据不足", "Insufficient data", "Zu wenig Daten")
    };
    public string HomeCoachPair => Drills.FirstOrDefault()?.Card is { } top
        ? $"{LapCode(top.CurrentLap)}  /  {LapCode(top.ReferenceLap)}" : ReviewLapPair;
    public string HomeCoachTitle => Drills.FirstOrDefault() is { } top
        ? $"{LocalizationManager.Translate(top.Card.Zone)}   {top.Loss}" : BestReviewTitle;
    public string HomeCoachDetail => Drills.FirstOrDefault() is { } top
        ? $"{CoachBadge}   ·   {LocalizationManager.Translate(top.Card.Title)}" : BestReviewSummary;
    public string TargetLapTime => HasTarget ? FormatTime(Practice.Target.LapSeconds) : "—";
    public string RunFastestTime => Practice.Fastest is { } lap ? $"L{lap.LapNumber}  {FormatTime(lap.LapTimeSeconds)}" : "—";
    public string FastestNote => Practice.FastestExclusion(Diagnosis) is { Length: > 0 } issue
        ? Local("本段最快圈未进入目标组", "Stint best excluded", "Stintbestzeit ausgeschlossen") +
            " · " + LocalizationManager.Translate(issue) : "";
    public string RunTheoryTime => Practice.SectorSumSeconds is { } t ? FormatTime(t) : "—";
    public string TargetAnchorText => Practice.Target.AnchorLap is { } lap
        ? $"{LapCode(lap)}   ·   {FormatTime(lap.LapTimeSeconds)}" : "—";
    public string TargetLapList => string.Join("  ", Practice.Target.Laps.Select(l => $"L{l.LapNumber}"));
    public string TargetNote
    {
        get
        {
            var target = Practice.Target;
            if (target.IsComposite)
                return Local("点击区段定位。金色过渡段没有实测车速和踏板数据。",
                    "Click a section to seek. Gold transitions have no measured speed or pedals.",
                    "Abschnitt anklicken. Goldene Übergänge haben keine gemessenen Tempo- und Pedalwerte.");
            if (!target.HasGaps) return Local("整圈来自实际驾驶。分段理论值仅供参考。",
                "One recorded lap. The sector sum is for context.", "Reale Runde. Sektorsumme nur zur Orientierung.");
            var ranges = target.GapRanges().Take(4).ToArray();
            return Local("轨迹缺口", "Path gaps", "Lücken") + "  " +
                string.Join(" · ", ranges.Take(3).Select(r => $"{r.Start:F1}–{r.End:F1} m")) +
                (ranges.Length > 3 ? " …" : "");
        }
    }
    public string TargetComparisonNote => CoachCurrentLap is not { } c || !HasTarget ? ""
        : !Practice.Target.IsComposite && c == Practice.Target.AnchorLap
            ? Local("当前即为参考圈，显示实跑踏板。", "Reference lap selected. Showing measured inputs.", "Referenzrunde ausgewählt. Reale Pedaleingaben.")
        : !Practice.Target.Laps.Contains(c)
            ? Local("当前圈不在目标条件组内，差异仅供观察。", "This lap is outside the matched group.", "Runde außerhalb der Vergleichsgruppe.")
            : Local("按同一距离对齐，正值表示当前圈较慢。", "Aligned by distance. Positive means slower.", "Gleiche Distanz. Positiv bedeutet langsamer.");
    public string PracticeReferenceLabel => IsTargetMode
        ? Practice.Target.IsComposite ? Local("个人目标", "Target", "Ziel") : LapCode(Practice.Target.AnchorLap)
        : LapCode(Drill?.ReferenceLap);
    public string DrillDelta => Drill is { } card ? $"+{card.LossSeconds:F3} s" : "";
    public string DrillLossLabel => HasRepeatedEvidence ? Local("典型损失", "Median loss", "Medianverlust") :
        Local("该圈差值", "Lap gap", "Differenz");
    public string PracticeDistance => $"{PracticeMeters:F1} m";
    private string MeasuredInputs(double value, double reference, string unit)
    {
        static string Display(double v) => double.IsFinite(v) ? $"{v:F0}" : "—";
        return (HasPair ? $"{Display(value)} / {Display(reference)}" : Display(value)) + unit;
    }
    public string PracticeSpeed => MeasuredInputs(_reading.SpeedKph, _reading.ReferenceSpeedKph, " km/h");
    public string PracticeBrake => MeasuredInputs(_reading.Brake * 100, _reading.ReferenceBrake * 100, "%");
    public string PracticeThrottle => MeasuredInputs(_reading.Throttle * 100, _reading.ReferenceThrottle * 100, "%");
    public string PracticeChartHint => HasPair
        ? Local("当前圈 / 参考圈（虚线）。正值表示当前圈慢。拖动定位，方向键微调，空格播放。",
                "Current / reference (dashed). Positive means slower. Drag or use arrows to seek. Space plays.",
                "Aktuell / Referenz (gestrichelt). Plus heißt langsamer. Ziehen oder Pfeiltasten, Leertaste zum Start.")
        : Local("拖动定位，方向键微调，空格播放。", "Drag or use arrows to seek. Space plays.",
                "Ziehen oder Pfeiltasten, Leertaste zum Start.");
    public double PracticeDelta => _reading.Delta;
    public string PracticeDeltaText => double.IsFinite(_reading.Delta) ? DeltaLabel(_reading.Delta) : "—";
    public double PracticeProgress => PracticePlot?.Progress(PracticeMeters) ?? 0;
    public double PracticeReferenceProgress => PracticePlot?.ReferenceProgress(PracticeMeters) ?? double.NaN;
    public bool IsPracticeGap => HasPractice && (!_reading.Available || HasPair && !double.IsFinite(_reading.Delta)
        || IsTargetMode && !double.IsFinite(Practice.Target.TimeAt(PracticeMeters)));
    public LinePart? CurrentPart => IsTargetMode && HasPractice
        ? LineParts.FirstOrDefault(row => PracticeMeters < row.Segment.EndMeters) ?? LineParts.LastOrDefault() : null;
    public bool CanReplaySource => HasPractice && !IsPracticeGap && PracticeSource != null;
    public bool CanCompareDrill => CanReplaySource && CoachCurrentLap != null && CoachCurrentLap != PracticeSource;
    private LapRecord? PracticeSource => !IsTargetMode ? Drill?.ReferenceLap :
        CurrentPart?.Segment is { IsTransition: false } section ? section.Lap : null;
    private static string LapCode(LapRecord? lap) => lap == null ? "—" :
        lap.Stint > 0 ? $"#{lap.Stint} L{lap.LapNumber}" : $"L{lap.LapNumber}";

    private void PublishPractice(PracticeReview review)
    {
        _selectingPractice = true;
        Practice = review;
        Drills = review.Coach.Cards.Select((card, index) => new DrillRow(index + 1, card)).ToArray();
        SelectedDrill = Drills.FirstOrDefault();
        LineParts = review.Target.Segments.Select(s => new LinePart(s)).ToArray();
        _targetCurrent = DefaultPracticeLap(review);
        IsTargetMode = !HasDrills && HasTarget;
        PracticePlot = null;
        CoachLapChoices = [];
        CoachCurrentLap = null;
        _selectingPractice = false;
        RefreshPracticeLabels();
        if (CurrentPage == PageKind.Coach) PreparePracticeView();
    }

    private static LapRecord? DefaultPracticeLap(PracticeReview review) =>
        review.Target.Laps.LastOrDefault(l => l != review.Target.AnchorLap)
        ?? (review.Target.IsComposite ? review.Target.AnchorLap : review.Run.LastOrDefault(l => l != review.Target.AnchorLap))
        ?? review.Target.AnchorLap;

    private void RefreshPracticeLabels()
    {
        foreach (var property in new[]
        {
            nameof(HasDrills), nameof(HasTarget), nameof(IsDrillMode), nameof(HomeCoachTitle), nameof(HomeCoachPair), nameof(HomeCoachDetail),
            nameof(CoachBadge), nameof(TargetBadge), nameof(TargetLapTime), nameof(RunFastestTime), nameof(FastestNote), nameof(RunTheoryTime),
            nameof(TargetAnchorText), nameof(TargetLapList), nameof(TargetNote), nameof(PracticePrompt),
            nameof(HasRepeatedEvidence), nameof(DrillLossLabel), nameof(DrillDelta),
            nameof(PracticeReferenceLabel), nameof(TargetComparisonNote),
            nameof(HasPractice), nameof(ShowPracticePrompt), nameof(HasPair), nameof(PracticeChartHint), nameof(CurrentLapText)
        }) OnPropertyChanged(property);
    }

    partial void OnIsTargetModeChanged(bool value)
    {
        OnPropertyChanged(nameof(IsDrillMode));
        if (!_selectingPractice && CurrentPage == PageKind.Coach) PreparePracticeView();
    }

    partial void OnSelectedDrillChanged(DrillRow? value)
    {
        if (!_selectingPractice && !IsTargetMode && CurrentPage == PageKind.Coach) PreparePracticeView();
    }

    partial void OnCoachCurrentLapChanged(LapRecord? value)
    {
        if (_selectingPractice || value == null || !CoachLapChoices.Contains(value)) return;
        if (IsTargetMode) _targetCurrent = value;
        LoadPracticeTrace(value, PracticeMeters);
    }

    private void PreparePracticeView()
    {
        _selectingPractice = true;
        CoachLapChoices = IsTargetMode ? Practice.Run : Drill?.EvidenceLaps ?? [];
        var preferred = IsTargetMode ? _targetCurrent : Drill?.CurrentLap;
        CoachCurrentLap = preferred != null && CoachLapChoices.Contains(preferred) ? preferred : CoachLapChoices.FirstOrDefault();
        _selectingPractice = false;
        LoadPracticeTrace(CoachCurrentLap, null);
    }

    private void LoadPracticeTrace(LapRecord? lap, double? at)
    {
        PracticePlot = lap != null && CurrentSession != null && !IsRecording
            ? PracticeTrace.Create(CurrentSession, lap, IsTargetMode ? null : Drill, IsTargetMode ? Practice.Target : null)
            : null;
        var plot = PracticePlot;
        PracticeMeters = plot == null ? 0 : Math.Clamp(at ?? plot.Focus, plot.Start, plot.End);
        UpdatePracticeCursor();
        RefreshPracticeLabels();
        AdvanceCameraResetToken();
    }

    partial void OnPracticeMetersChanged(double value) => UpdatePracticeCursor();
    private void UpdatePracticeCursor()
    {
        _reading = PracticePlot?.Read(PracticeMeters) ?? default;
        OnPropertyChanged(nameof(PracticeDistance));
        OnPropertyChanged(nameof(PracticeProgress));
        OnPropertyChanged(nameof(PracticeReferenceProgress));
        OnPropertyChanged(nameof(PracticeDelta));
        OnPropertyChanged(nameof(PracticeDeltaText));
        OnPropertyChanged(nameof(PracticeSpeed));
        OnPropertyChanged(nameof(PracticeBrake));
        OnPropertyChanged(nameof(PracticeThrottle));
        OnPropertyChanged(nameof(IsPracticeGap));
        OnPropertyChanged(nameof(CurrentPart));
        OnPropertyChanged(nameof(CanCompareDrill));
        OnPropertyChanged(nameof(CanReplaySource));
    }

    [RelayCommand]
    private void SelectStintBest()
    {
        if (IsTargetMode && Practice.Fastest is { } lap && CoachLapChoices.Contains(lap)) CoachCurrentLap = lap;
    }

    [RelayCommand]
    private void OpenCoach(string? tab)
    {
        if (tab == null && HasDrills) SelectedDrill = Drills[0];
        IsTargetMode = tab == "Target" || tab == null && !HasDrills && HasTarget;
        CurrentPage = PageKind.Coach;
    }

    [RelayCommand]
    private void OpenHomeComparison()
    {
        if (Drills.FirstOrDefault()?.Card is { } card)
            OpenMeasuredPair(card.CurrentLap, card.ReferenceLap, card.FocusMeters);
        else ReviewBiggestLoss();
    }

    [RelayCommand]
    private void CompareDrill()
    {
        if (CanCompareDrill && CoachCurrentLap is { } lap && PracticeSource is { } other)
            OpenMeasuredPair(lap, other, PracticeMeters);
    }

    private void OpenMeasuredPair(LapRecord lap, LapRecord other, double position)
    {
        if (IsRecording || IsBusy || !ComparisonLaps.Contains(lap) || !ComparisonLaps.Contains(other)) return;
        _suppressComparisonSelection = true;
        SelectedComparisonCurrentLap = lap;
        SelectedComparisonReferenceLap = other;
        _suppressComparisonSelection = false;
        RefreshSelectedComparison();
        SelectedCorner = CornerAnalyses.FirstOrDefault(c => position >= c.StartDistanceMeters && position < c.EndDistanceMeters);
        CurrentPage = PageKind.Compare;
        JumpComparison(position);
    }

    [RelayCommand]
    private void ReplayPractice(string? source)
    {
        if (source == "Source" && !CanReplaySource) return;
        var lap = source == "Source" ? PracticeSource : CoachCurrentLap;
        if (lap == null || CurrentSession == null || IsRecording || IsBusy || !ReplayableLaps.Contains(lap)) return;
        var series = SessionAnalysisEngine.AlignLap(CurrentSession, lap);
        var time = series.TimeAt(PracticeMeters);
        if (!double.IsFinite(time))
        {
            ReportMessage = Local("该位置有缺口，请选择其他位置。", "Missing data here. Choose another point.", "Datenlücke. Andere Stelle wählen.");
            return;
        }
        SelectedReplayLap = lap;
        CurrentPage = PageKind.Replay;
        if (ReplayDurationSeconds > 0)
            SetReplayProgress(((series.Lap.Timing?.StartSeconds ?? lap.StartedAtSeconds) + time - ReplayStartSeconds) / ReplayDurationSeconds);
    }

    private void ReplaceTarget(PracticeReview review)
    {
        Practice = review;
        LineParts = review.Target.Segments.Select(s => new LinePart(s)).ToArray();
        if (_targetCurrent == null || !review.Run.Contains(_targetCurrent)) _targetCurrent = DefaultPracticeLap(review);
        RefreshPracticeLabels();
        if (IsTargetMode && CurrentPage == PageKind.Coach) PreparePracticeView();
    }
}
