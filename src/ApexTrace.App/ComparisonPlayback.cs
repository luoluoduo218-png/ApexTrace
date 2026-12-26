using ApexTrace.Analysis;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ApexTrace.App;

public partial class MainViewModel
{
    [ObservableProperty] private bool _compareAtSameDistance = true;

    public string ComparisonQualityText
    {
        get
        {
            if (LapComparison.CurrentSeries is not { } a || LapComparison.ReferenceSeries is not { } b)
                return LapComparison.Diagnostic;
            if (a.MissingTelemetrySeconds + b.MissingTelemetrySeconds > 0)
                return Local("采样断档", "Sampling gaps", "Messlücken") +
                    $"  L{a.Lap.LapNumber} {a.MissingTelemetrySeconds:F3} s  /  L{b.Lap.LapNumber} {b.MissingTelemetrySeconds:F3} s";
            return a.HasDistanceGaps || b.HasDistanceGaps
                ? Local("部分距离无法定位，已留空", "Unlocated distances left blank", "Fehlende Positionen bleiben leer")
                : LapComparison.Diagnostic;
        }
    }

    public string ComparisonQualityDetail
    {
        get
        {
            if (LapComparison.CurrentSeries is not { } a || LapComparison.ReferenceSeries is not { } b)
                return LapComparison.Diagnostic;
            static string Line(LapDistanceSeries s) => $"L{s.Lap.LapNumber}  " +
                Local($"采样断档 {s.MissingTelemetrySeconds:F3} s · 计分错位 {s.DelayedScoringSamples} 帧 · 边界排除 {s.ExcludedBoundarySamples} 帧",
                    $"Gaps {s.MissingTelemetrySeconds:F3} s · Scoring offsets {s.DelayedScoringSamples} · Boundary exclusions {s.ExcludedBoundarySamples}",
                    $"Lücken {s.MissingTelemetrySeconds:F3} s · Zeitversatz {s.DelayedScoringSamples} · Randkorrekturen {s.ExcludedBoundarySamples}");
            return $"{LapComparison.Diagnostic}\n{Line(a)}\n{Line(b)}";
        }
    }

    [RelayCommand]
    private void CompareReplay()
    {
        var selected = SelectedReplayLap;
        var reference = ComparisonLaps.Where(l => l.IsValid && l != selected && l.Stint == selected?.Stint)
            .MinBy(l => l.LapTimeSeconds);
        if (selected != null)
        {
            var distance = CurrentSample?.LapDistanceMeters;
            _suppressComparisonSelection = true;
            SelectedComparisonCurrentLap = selected;
            SelectedComparisonReferenceLap = reference;
            _suppressComparisonSelection = false;
            RefreshSelectedComparison();
            SelectedCorner = CornerAnalyses.FirstOrDefault(c =>
                distance >= c.StartDistanceMeters && distance < c.EndDistanceMeters) ?? CornerAnalyses.FirstOrDefault();
        }
        CurrentPage = PageKind.Compare;
    }

    private double ComparisonElapsed => ReplayProgress * (SelectedComparisonCurrentLap?.LapTimeSeconds ?? 0);
    public double ComparisonDistanceMeters => LapComparison.CurrentSeries?.DistanceAt(ComparisonElapsed) ?? 0;
    private double ReferenceElapsed => CompareAtSameDistance
        ? LapComparison.ReferenceSeries?.TimeAt(ComparisonDistanceMeters) ?? double.NaN : ComparisonElapsed;
    public double ComparisonCurrentProgress => LapComparison.CurrentSeries?.MapProgress(ComparisonElapsed) ?? 0;
    public double ComparisonReferenceProgress => LapComparison.ReferenceSeries?.MapProgress(ReferenceElapsed) ?? double.NaN;

    internal (Core.TelemetrySample? Current, Core.TelemetrySample? Reference) ComparisonInputs()
    {
        var current = LapComparison.CurrentSeries?.InputAt(ComparisonElapsed);
        var reference = current == null && CompareAtSameDistance
            ? null : LapComparison.ReferenceSeries?.InputAt(ReferenceElapsed);
        return (current, reference);
    }

    public void SeekComparisonDistance(double distanceMeters)
    {
        if (LapComparison.CurrentSeries is not { } series || !double.IsFinite(distanceMeters)) return;
        var time = series.TimeAt(distanceMeters);
        if (!double.IsFinite(time) || series.Lap.LapTimeSeconds <= 0) return;
        if (IsPlaying)
        {
            IsPlaying = false;
            StopReplayClock();
        }
        SetReplayProgress(time / series.Lap.LapTimeSeconds);
        NotifyComparisonPosition();
    }

    partial void OnCompareAtSameDistanceChanged(bool value) => NotifyComparisonPosition();

    private void NotifyComparisonPosition()
    {
        OnPropertyChanged(nameof(ComparisonCurrentProgress));
        OnPropertyChanged(nameof(ComparisonReferenceProgress));
        OnPropertyChanged(nameof(ComparisonDistanceMeters));
        OnPropertyChanged(nameof(SelectedLineOffset));
        OnPropertyChanged(nameof(ComparisonReplayElapsedText));
    }

    private void FocusCorner(CornerAnalysisResult? corner)
    {
        if (corner is null || CurrentPage != PageKind.Compare) return;
        CompareAtSameDistance = true;
        SeekComparisonDistance(corner.ApexDistanceMeters);
    }

    private void RefreshCorners(IReadOnlyList<CornerAnalysisResult>? precomputed = null)
    {
        var previous = SelectedCorner?.Name;
        var analyses = precomputed ?? _sessionAnalysisEngine.AnalyzeCorners(CurrentSession, LapComparison);
        CornerAnalyses = analyses.OrderByDescending(c => c.DeltaSeconds).ToArray();
        SelectedCorner = CornerAnalyses.FirstOrDefault(c => c.Name == previous) ?? CornerAnalyses.FirstOrDefault();
        RefreshCornerDetails();
    }
}
