using System.IO;
using ApexTrace.Analysis;
using ApexTrace.Core;
using ApexTrace.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;

namespace ApexTrace.App;

public partial class MainViewModel
{
    private SetupGarageStore GarageStore => new(Path.Combine(_repository.RootDirectory, "Garage"));
    private SetupLapConditions? RecordedSetup =>
        Diagnosis.Screening.FirstOrDefault(s => Diagnosis.ComparableLaps.Contains(s.Lap));
    [ObservableProperty] private GarageEditor? _garage;
    public int ActionCount => Diagnosis.Findings.Count(f => f.Actionable);
    public bool HasAction => SelectedFinding?.Actionable == true;
    public bool HasFindingLocation => SelectedFinding is { FocusMeters: not null } or { EndMeters: > 0 };
    public string GarageStatus
    {
        get
        {
            if (Diagnosis.Garage?.FixedSetup == true) return Local("固定设置 · 仅复核信号", "Fixed setup · Observations only", "Festes Setup · Nur Beobachtungen");
            int count = Diagnosis.Garage?.Ranges.Count ?? 0;
            return count > 0
                ? Local($"已确认 {count} 项可调", $"{count} adjustable settings", $"{count} verstellbare Werte")
                : Local("待确认本场可调项", "Check this session’s settings", "Einstellbarkeit prüfen");
        }
    }

    [RelayCommand]
    private void ResetGarage()
    {
        if (!CanReport || CurrentSession == null) return;
        Garage = new GarageEditor(CurrentSession, recorded: RecordedSetup) { Dirty = true };
    }

    [RelayCommand]
    private async Task ApplyGarageAsync()
    {
        if (!CanReport || Garage is not { } editor || CurrentSession is not { } session) return;
        if (editor.Read(session) is not { } settings) return;
        var groups = TrialChoices.Where(c => c.Group.Length > 0).ToLookup(c => c.Sample.Lap, c => c.Group);
        var baseline = _baselineFindings;
        IsBusy = true;
        try
        {
            var (diagnosis, candidates) = await Task.Run(() =>
            {
                var info = _recommendationEngine.Diagnose(session, settings);
                var rows = BuildTrialSamples(session, info, baseline);
                if (!IsCapturingScreenshots) GarageStore.Save(session, settings);
                return (info, rows);
            });
            if (!ReferenceEquals(CurrentSession, session) || IsRecording) return;
            CurrentSession = session with { Recommendations = diagnosis.Recommendations };
            PublishSetup(diagnosis, candidates);
            _changingTrial = true;
            try
            {
                foreach (var choice in TrialChoices)
                    choice.Group = groups[choice.Sample.Lap].FirstOrDefault() ?? "";
            }
            finally { _changingTrial = false; }
            RefreshTrial();
            SetupSection = "Diagnosis";
            ReportMessage = Local("已更新本场诊断", "Analysis updated", "Diagnose aktualisiert");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not apply the recorded car's confirmed options");
            editor.Error = Local("无法保存可调项，请检查本地记录库的访问权限。",
                "Could not save settings. Check library access.", "Speichern fehlgeschlagen. Zugriff auf die Bibliothek prüfen.");
        }
        finally { IsBusy = false; }
    }

    private static SetupTrialLap[] BuildTrialSamples(TelemetrySession session, SetupDiagnosis info,
        IReadOnlyList<SetupFinding> baseline)
    {
        var windows = baseline.Concat(info.Findings).Where(f =>
                f.EndMeters > f.StartMeters || f.Parameter == SetupParameter.TireCompound)
            .DistinctBy(f => (f.Signal, f.StartMeters, f.WheelIndex)).ToArray();
        return info.Screening.Where(x => x.Eligible).Select(x => SetupTrialLap.Read(session, x, windows))
            .Where(x => x.Conditions.Eligible).ToArray();
    }
}
