using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using ApexTrace.Analysis;
using ApexTrace.Core;
using ApexTrace.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Serilog;

namespace ApexTrace.App;

public sealed record TrackReferenceChoice(RoadRecord Record, string Label);

public partial class MainViewModel : IDisposable
{
    private readonly RoadCatalog _roads;
    private readonly SemaphoreSlim _libraryGate = new(1);
    private RoadDirectoryMonitor? _monitor;
    private RoadRecord? _activeRoad;
    private RoadView? _roadView, _liveRoadView;
    private int _refreshId, _previewId;
    private bool _updatingChoices;
    private RoadView? ReviewView => CurrentSession != null && ReferenceEquals(_reviewBasis, CurrentSession.Track) ? _roadView : null;
    public TrackScenery? ReviewScenery => ReviewView?.Scenery;
    public TrackScenery? RealtimeScenery => IsRecording ? _liveRoadView?.Scenery : ReviewScenery;
    public bool IsTrackSettingsVisible => SettingsSection == "Tracks";
    public string TrackSourceDirectory => _roads.SourceDirectory;
    internal Task PendingTrackPreview { get; private set; } = Task.CompletedTask;

    [ObservableProperty] private bool _useExternalRoads;
    [ObservableProperty] private IReadOnlyList<LayoutChoice> _trackLayouts = [];
    [ObservableProperty] private LayoutChoice? _selectedLayout;
    [ObservableProperty] private IReadOnlyList<TrackReferenceChoice> _trackReferences = [];
    [ObservableProperty] private TrackReferenceChoice? _selectedTrackReference;
    [ObservableProperty] private bool _showTrackReferences;
    [ObservableProperty] private IReadOnlyList<TrackPoint> _previewRoad = [];
    [ObservableProperty] private IReadOnlyList<IReadOnlyList<TrackPoint>> _previewPitPaths = [];
    [ObservableProperty] private TrackScenery? _previewScenery;
    [ObservableProperty] private string _previewStatus = "";
    [ObservableProperty] private string _previewSource = "—";
    [ObservableProperty] private string _previewBank = "—";
    [ObservableProperty] private string _previewHeight = "—";
    [ObservableProperty] private string _previewCoverage = "—";
    [ObservableProperty] private string _previewLength = "—";
    [ObservableProperty] private string _previewHistory = "—";
    [ObservableProperty] private string _catalogStatus = "";
    [ObservableProperty] private string _trackOperation = "";
    [ObservableProperty] private bool _hasTrackPreview;
    [ObservableProperty] private bool _canManageRoads = true;

    private static string Local(string cn, string en, string de) =>
        LocalizationManager.IsGerman ? de : LocalizationManager.IsEnglish ? en : cn;

    private static string? SourceLabel(RoadView? view) => view switch
    {
        { ModelFile: not null, SurveyFile: not null } => Local("CSV 边界 + OBJ 场景", "CSV edges + OBJ scene", "CSV-Ränder + OBJ-Szene"),
        { ModelFile: not null } => Local("OBJ 路面", "OBJ road", "OBJ-Fahrbahn"),
        { SurveyFile: not null } => Local("CSV 边界", "CSV edges", "CSV-Ränder"),
        { Contributors: 1 } => Local("另有 1 场补充", "1 supporting session", "1 weitere Sitzung"),
        { Contributors: > 1 } v => Local($"另有 {v.Contributors} 场补充", $"{v.Contributors} supporting sessions", $"{v.Contributors} weitere Sitzungen"),
        _ => null
    };

    private string? RoadSourceLabel => SourceLabel(ReviewView);

    private void StartRoadMonitor()
    {
        if (_monitor != null) return;
        var dispatcher = Dispatcher.CurrentDispatcher;
        try
        {
            _monitor = new RoadDirectoryMonitor(_repository.RootDirectory, _roads.SourceDirectory, sessions =>
            {
                if (!dispatcher.HasShutdownStarted)
                    dispatcher.InvokeAsync(() => HandleDirectoryChangeAsync(sessions), DispatcherPriority.Background);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log.Warning(ex, "Unable to monitor track sources");
            TrackOperation = $"目录监听不可用，请手动刷新。{ex.Message}";
        }
    }

    internal void StopRoadMonitor()
    {
        _monitor?.Dispose();
        _monitor = null;
    }

    public void Dispose()
    {
        StopRoadMonitor();
        _connectionTimer.Stop();
        StopReplayClock();
        GC.SuppressFinalize(this);
    }

    private bool _reloadScheduled, _reloadSessions, _reloadAgain;
    private async Task HandleDirectoryChangeAsync(bool sessions)
    {
        _reloadSessions |= sessions;
        if (_reloadScheduled) { _reloadAgain = true; return; }
        _reloadScheduled = true;
        try
        {
            do
            {
                while (_monitor != null && (IsBusy || IsRecording || _libraryGate.CurrentCount == 0))
                    await Task.Delay(1000);
                if (_monitor == null) return;
                _reloadAgain = false;
                var full = _reloadSessions;
                _reloadSessions = false;
                if (full) await RefreshLibraryAsync();
                else await RefreshRoadCatalogAsync();
            } while (_reloadAgain);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Cannot refresh changed track data");
            TrackOperation = ex.Message;
        }
        finally { _reloadScheduled = false; }
    }

    private async Task RefreshRoadCatalogAsync(string? prefer = null)
    {
        var id = ++_refreshId;
        var active = _activeRoad;
        var external = UseExternalRoads;
        var previousRoad = _reviewRoad;
        var session = CurrentSession;
        var practice = Practice;
        var diagnosis = Diagnosis;
        try
        {
            // Build the matching target before publishing a new surface. A change
            // of session or a newer refresh supersedes both results together.
            var (view, updated) = await Task.Run(() =>
            {
                _roads.ScanSources();
                var next = active == null ? null : _roads.Compose(active, external);
                var review = next != null && !ReferenceEquals(previousRoad, next.Points)
                    && session != null && session.Metadata.SessionId == practice.SessionId
                    ? PracticeReview.ForTarget(session, practice.Coach,
                        PersonalTarget.Build(session, road: next.Points, diagnosis: diagnosis)) : null;
                return (next, review);
            });
            if (id != _refreshId) return;
            if (view != null && ReferenceEquals(active, _activeRoad) && ReferenceEquals(session, CurrentSession) && !IsRecording)
            {
                _roadView = view;
                if (!ReferenceEquals(_reviewRoad, view.Points))
                {
                    _reviewRoad = view.Points;
                    OnPropertyChanged(nameof(TrackPoints));
                    OnPropertyChanged(nameof(RealtimeRoadPoints));
                    OnPropertyChanged(nameof(HomeTrackPoints));
                    if (updated != null) ReplaceTarget(updated);
                }
                OnPropertyChanged(nameof(ReviewScenery));
                OnPropertyChanged(nameof(RealtimeScenery));
                OnPropertyChanged(nameof(RealtimeRoadStatusText));
                OnPropertyChanged(nameof(TrackQualityText));
                OnPropertyChanged(nameof(TrackDataStatusText));
                OnPropertyChanged(nameof(TrackDataDiagnostic));
            }
            RefreshLayoutChoices(prefer ?? SelectedLayout?.Name ?? _activeRoad?.Basis.Name);
            await PendingTrackPreview;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Cannot update track preview");
            TrackOperation = ex.Message;
        }
    }

    private void RefreshLayoutChoices(string? prefer)
    {
        var active = _activeRoad;
        if (active?.Entry is { } entry && (!File.Exists(entry.Path) || _roads.Records.Any(r =>
                string.Equals(r.Entry?.Path, entry.Path, StringComparison.OrdinalIgnoreCase)
                && r.Learning.SessionId != active.Learning.SessionId))) active = null;
        var choices = _roads.Layouts(active);
        _updatingChoices = true;
        try
        {
            TrackLayouts = choices;
            SelectedLayout = choices.FirstOrDefault(c => c.Name.Equals(prefer, StringComparison.OrdinalIgnoreCase))
                ?? choices.FirstOrDefault();
        }
        finally { _updatingChoices = false; }
        OnPropertyChanged(nameof(HasSelectedLayout));
        int sessions = _roads.Records.Count;
        CatalogStatus = Local($"{choices.Count} 个布局  /  {sessions} 份记录", $"{choices.Count} layouts  /  {sessions} sessions",
            $"{choices.Count} Layouts  /  {sessions} Sitzungen");
        RefreshTrackReferences(SelectedTrackReference?.Record.Learning.SessionId);
    }

    partial void OnSelectedLayoutChanged(LayoutChoice? value)
    {
        OnPropertyChanged(nameof(HasSelectedLayout));
        if (!_updatingChoices)
        {
            TrackOperation = "";
            RefreshTrackReferences();
        }
    }

    public bool HasSelectedLayout => SelectedLayout != null;

    private void RefreshTrackReferences(Guid? prefer = null)
    {
        var selected = SelectedLayout;
        _updatingChoices = true;
        try
        {
            var entries = new List<TrackReferenceChoice>();
            if (selected?.Anchor is { } best)
            {
                var records = _roads.Records.Where(r => string.Equals(r.Basis.Name.Trim(), selected.Name, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(r => r.Entry?.Metadata.StartedAtUtc).Prepend(best).DistinctBy(r => r.Learning.SessionId);
                foreach (var record in records)
                {
                    var stamp = record.Entry?.Metadata.StartedAtUtc.ToLocalTime().ToString("MM-dd HH:mm:ss")
                        ?? Local("当前记录", "Current", "Aktuell");
                    var label = entries.Count == 0 ? Local("推荐", "Best", "Empfohlen") + " · " + stamp : stamp;
                    entries.Add(new(record, label));
                }
            }
            TrackReferences = entries;
            ShowTrackReferences = entries.Count > 1;
            SelectedTrackReference = entries.FirstOrDefault(r => r.Record.Learning.SessionId == prefer)
                ?? entries.FirstOrDefault(r => r.Record.Learning.SessionId == _activeRoad?.Learning.SessionId)
                ?? entries.FirstOrDefault();
        }
        finally { _updatingChoices = false; }
        PendingTrackPreview = PreviewAsync(PreviewLayout);
    }

    private LayoutChoice? PreviewLayout => SelectedLayout is { } choice && SelectedTrackReference != null
        ? choice with { Anchor = SelectedTrackReference.Record } : SelectedLayout;

    partial void OnSelectedTrackReferenceChanged(TrackReferenceChoice? value)
    {
        if (!_updatingChoices) PendingTrackPreview = PreviewAsync(PreviewLayout);
    }

    partial void OnUseExternalRoadsChanged(bool value)
    {
        _preferences = _preferences with { UseExternalRoads = value };
        SavePreferences();
        _ = RefreshRoadCatalogAsync();
    }

    private async Task PreviewAsync(LayoutChoice? choice)
    {
        int ticket = ++_previewId;
        var external = UseExternalRoads;
        var warning = _roads.SourceWarning ?? _roads.CacheWarning;
        var current = ReferenceEquals(choice?.Anchor, _activeRoad) && choice?.Anchor != null ? _roadView : null;
        var label = Local("正在核对赛道数据…", "Checking track data…", "Streckendaten werden geprüft…");
        PreviewStatus = label;
        try
        {
            var view = choice == null ? null : current ?? await Task.Run(() => _roads.Preview(choice, external));
            if (ticket != _previewId) return;
            PreviewRoad = view?.Points ?? [];
            PreviewScenery = view?.Scenery;
            PreviewPitPaths = choice?.Anchor?.Basis.PitLanePaths ?? [];
            HasTrackPreview = PreviewRoad.Count > 1;
            if (!HasTrackPreview)
            {
                PreviewSource = PreviewBank = PreviewHeight = PreviewLength = PreviewCoverage = PreviewHistory = "—";
                PreviewStatus = warning ?? (view?.Diagnostic.Length > 0 ? view.Diagnostic :
                    Local("保存一份赛道记录，或导入完整的左右边界 CSV。", "Save a session or import a complete edge CSV.",
                        "Sitzung speichern oder vollständige CSV mit Streckenrändern importieren."));
                return;
            }
            var stats = RoadSurfaceSummary.Measure(PreviewRoad);
            var heights = PreviewRoad.Where(p => p.Surface?.HasElevation == true).Select(p => p.ElevationMeters).ToArray();
            var length = 0d;
            for (int i = PreviewRoad[0].Surface?.AllowClosure == true ? 0 : 1; i < PreviewRoad.Count; i++)
            {
                var a = i == 0 ? PreviewRoad[^1] : PreviewRoad[i - 1];
                var b = PreviewRoad[i];
                double step = double.Hypot(b.X - a.X, b.Y - a.Y);
                if (b.Surface?.BreakBefore != true && step <= 35) length += step;
            }
            PreviewLength = length > 0 ? $"{length / 1000:F3} km" : "—";
            PreviewHeight = heights.Length > 1 ? $"{heights.Max() - heights.Min():F1} m" : "—";
            PreviewBank = $"{stats.BankCoverage * 100:0.#}%";
            if (choice?.Anchor is { } basis && (view?.Contributors > 0 || view?.External == true))
            {
                double original = RoadSurfaceSummary.Measure(basis.Learning.Road).BankCoverage;
                if (Math.Abs(original - stats.BankCoverage) > 0.0005)
                    PreviewBank = $"{original * 100:0.#}% → {PreviewBank}";
            }
            PreviewCoverage = choice?.Anchor == null ? "—" : $"{stats.LeftCoverage * 100:0.#}%  /  {stats.RightCoverage * 100:0.#}%";
            PreviewSource = SourceLabel(view) ?? (choice?.Anchor?.Learning.IsOfficial == true
                ? Local("LMU 中心线 + 遥测", "LMU line + telemetry", "LMU-Linie + Telemetrie")
                : Local("遥测重建", "Telemetry", "Telemetrie"));
            PreviewHistory = $"{choice?.Sessions ?? 0}  /  {view!.Contributors}  /  {view.ImprovedStations:N0}";
            string detail = view.Diagnostic;
            if (detail.Length == 0)
                detail = !external ? Local("外部几何已停用。", "External geometry is disabled.", "Externe Geometrie ist deaktiviert.")
                    : PreviewRoad[0].Surface?.AllowClosure == true && stats.GapCount == 0
                        ? Local("闭环完整", "Closed loop", "Geschlossene Strecke")
                        : stats.GapCount > 0 ? Local($"保留原始断口 · {stats.GapCount} 处缺口", $"Open route · {stats.GapCount} gaps", $"Offene Strecke · {stats.GapCount} Lücken")
                        : Local("首尾未闭合", "Open route", "Offene Strecke");
            string surroundings = view.Scenery?.ContainsTerrain == true
                ? Local("外部地形", "Imported terrain", "Importiertes Gelände")
                : Local("周边地形为示意", "Surrounding terrain is illustrative", "Gelände ist schematisch");
            PreviewStatus = $"{detail}  ·  {surroundings}" + (warning == null ? "" : $"  ·  {warning}");
        }
        catch (Exception ex)
        {
            if (ticket != _previewId) return;
            HasTrackPreview = false;
            PreviewRoad = []; PreviewPitPaths = []; PreviewScenery = null;
            PreviewStatus = ex.Message;
            Log.Warning(ex, "Unable to preview the selected layout");
        }
    }

    [RelayCommand]
    private async Task ImportTrackAsync(string? mode)
    {
        bool standalone = mode == "New";
        var choice = standalone ? null : SelectedLayout;
        if (!standalone && choice == null) return;
        var dialog = new OpenFileDialog
        {
            Filter = standalone ? "CSV|*.csv" : "CSV / OBJ|*.csv;*.obj",
            Title = standalone ? "新赛道 CSV" : $"CSV / OBJ · {choice!.Name}"
        };
        if (dialog.ShowDialog() != true) return;
        CanManageRoads = false;
        TrackOperation = Local("正在核对赛道数据…", "Checking track data…", "Streckendaten werden geprüft…");
        try
        {
            var file = dialog.FileName;
            var name = await Task.Run(() => _roads.Import(file, choice));
            await RefreshRoadCatalogAsync(name);
            TrackOperation = Local("已保存", "Saved", "Gespeichert") + $" · {name}";
        }
        catch (Exception ex) { TrackOperation = ex.Message; }
        finally { CanManageRoads = true; }
    }

    [RelayCommand]
    private void OpenTrackFolder()
    {
        try
        {
            Directory.CreateDirectory(TrackSourceDirectory);
            Process.Start(new ProcessStartInfo(TrackSourceDirectory) { UseShellExecute = true });
        }
        catch (Exception ex) { TrackOperation = ex.Message; }
    }

    [RelayCommand]
    private async Task ExportTrackTemplateAsync()
    {
        if (PreviewLayout is not { } choice) return;
        var name = string.Concat(choice.Name.Where(c => !Path.GetInvalidFileNameChars().Contains(c)));
        var dialog = new SaveFileDialog { Filter = "CSV|*.csv", FileName = $"{name}-template.csv" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            string template = RoadCatalog.Template(choice.Name, choice.Anchor?.Learning.Road ?? PreviewRoad);
            await File.WriteAllTextAsync(dialog.FileName, template);
            TrackOperation = Local("已导出估算模板。请用实测断面替换示例行。",
                "Template saved. Replace sample rows with surveyed edges.",
                "Vorlage gespeichert. Beispieldaten durch Messwerte ersetzen.");
        }
        catch (Exception ex) { TrackOperation = ex.Message; }
    }
}
