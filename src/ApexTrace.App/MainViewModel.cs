using System.Collections.ObjectModel;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ApexTrace.Analysis;
using ApexTrace.Core;
using ApexTrace.Lmu;
using ApexTrace.Recording;
using ApexTrace.Setup;
using ApexTrace.Storage;
using ApexTrace.Track;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;
using Microsoft.VisualBasic.FileIO;

namespace ApexTrace.App;

public partial class MainViewModel : ObservableObject
{
    private static readonly string[] TelemetryPropertyNames =
    [
        nameof(SpeedText), nameof(SpeedValue), nameof(GearText), nameof(RpmText), nameof(RpmValue),
        nameof(ThrottleValue), nameof(BrakeValue), nameof(ThrottleText), nameof(BrakeText), nameof(SteeringText),
        nameof(SteeringDegrees), nameof(LateralGValue), nameof(LongitudinalGValue), nameof(LateralGText),
        nameof(LongitudinalGText), nameof(LapTimeText), nameof(BestDeltaText), nameof(AbsLevelText),
        nameof(TcLevelText), nameof(AbsStatusText), nameof(TcStatusText), nameof(IsErsAvailable), nameof(ErsBatteryText),
        nameof(ErsStateText), nameof(BrakeBiasText), nameof(BrakeBiasDetailText), nameof(FrontLeftTireTempText),
        nameof(FrontRightTireTempText), nameof(RearLeftTireTempText), nameof(RearRightTireTempText),
        nameof(FrontLeftBrakeTempText), nameof(FrontRightBrakeTempText), nameof(RearLeftBrakeTempText), nameof(RearRightBrakeTempText),
        nameof(FrontLeftTireWearText), nameof(FrontRightTireWearText), nameof(RearLeftTireWearText), nameof(RearRightTireWearText),
        nameof(FuelText), nameof(FuelRemainingLapsText), nameof(LapDistanceText), nameof(CurrentLapText),
        nameof(CurrentTireText), nameof(CurrentTireAccent), nameof(CurrentWeatherText), nameof(WeatherIconText),
        nameof(WeatherPrecipitationText), nameof(WeatherDetailText), nameof(AmbientText), nameof(TrackTemperatureText),
        nameof(ReplayLapText), nameof(ReplayElapsedText), nameof(ReplayTotalText), nameof(DurationText), nameof(SessionType)
    ];

    private readonly LmuInstallationProbe _probe;
    private readonly LmuDuckDbImporter _importer;
    private readonly ApexTracePackageService _packages;
    private readonly LocalSessionRepository _repository;
    private readonly DrivingEventDetector _eventDetector;
    private readonly EvidenceRecommendationEngine _recommendationEngine;
    private readonly SessionAnalysisEngine _sessionAnalysisEngine;
    private readonly LmuBroadcastTrackMapClient _broadcastTrackMapClient;
    private readonly AppPreferencesStore _preferencesStore;
    private AppPreferences _preferences;
    private readonly DispatcherTimer _connectionTimer;
    private long _lastReplayTickTimestamp;
    private double _replayAnchorProgress;
    private double _lastReplayAbsoluteProgress;
    private TimeSpan? _lastReplayRenderingTime;
    private bool _isReplayClockSubscribed;
    private bool _resumeReplayAfterScrub;
    private long _lastReplayTelemetryTimestamp;
    private bool _isInitializing = true;
    private bool _isInternalReplayProgressUpdate;
    private bool _isReplayTickUpdate;
    private CancellationTokenSource? _recordingCancellation;
    private Task? _captureTask;
    private SessionRecorder? _recorder;
    private readonly ConcurrentQueue<TelemetrySample> _liveSamples = new();
    private readonly List<TrackPoint> _liveTrackPoints = [];
    private IReadOnlyList<TrackPoint> _liveTrackPointsSnapshot = [];
    private IReadOnlyList<TrackPoint> _liveCurrentTraceSnapshot = [];
    private readonly List<TelemetrySample> _livePedalTraceSamples = [];
    private IReadOnlyList<TelemetrySample> _livePedalTraceSnapshot = [];
    private LmuSessionContext? _liveContext;
    private Exception? _captureException;
    private long _lastLiveTimestamp;
    private int? _liveTrackLapNumber;
    private IReadOnlyList<TelemetrySample> _replaySamples = [];
    private IReadOnlyList<TrackPoint> _replayTrackPoints = [];
    private IReadOnlyList<DrivingEvent> _replayEvents = [];
    private IReadOnlyList<TelemetrySample> _comparisonCurrentSamples = [];
    private IReadOnlyList<TelemetrySample> _comparisonReferenceSamples = [];
    private IReadOnlyList<LapRecord> _liveLaps = [];
    private IReadOnlyList<TrackPoint> _completedLiveTrackPoints = [];
    private IReadOnlyList<TrackPoint> _completedLiveRoadPoints = [];
    private TrackDefinition? _liveOfficialTrack;
    private IReadOnlyList<MultiLapRow> _multiLapRows = [];
    private IReadOnlyList<LapTrace> _multiLapTraces = [];
    private IReadOnlyList<TrackPoint> _fastestLapPoints = [];
    private IReadOnlyList<LapRecord> _trackCompleteLaps = [];
    private LapRecord? _fastestCompleteLap;
    private IReadOnlyList<LapHistogramBar> _lapHistogramBars = [];
    private readonly double?[] _liveSectorTimes = new double?[3];
    private double _currentLapStartedAtSeconds;
    private double _fuelPerLap;
    private bool _suppressComparisonSelection;

    public MainViewModel(
        LmuInstallationProbe probe,
        LmuDuckDbImporter importer,
        ApexTracePackageService packages,
        LocalSessionRepository repository,
        DrivingEventDetector eventDetector,
        EvidenceRecommendationEngine recommendationEngine,
        SessionAnalysisEngine sessionAnalysisEngine,
        LmuBroadcastTrackMapClient broadcastTrackMapClient,
        AppPreferencesStore preferencesStore)
    {
        _probe = probe;
        _importer = importer;
        _packages = packages;
        _repository = repository;
        _roads = repository.Roads ?? new RoadCatalog(Path.Combine(repository.RootDirectory, "Tracks"));
        _eventDetector = eventDetector;
        _recommendationEngine = recommendationEngine;
        _sessionAnalysisEngine = sessionAnalysisEngine;
        _broadcastTrackMapClient = broadcastTrackMapClient;
        _preferencesStore = preferencesStore;
        _preferences = _preferencesStore.Load();
        LocalizationManager.SetLanguage(_preferences.Language, notify: false);
        var configuredInstallationPath = string.IsNullOrWhiteSpace(_preferences.LmuInstallationPath)
            ? LmuInstallationProbe.DefaultInstallationPath
            : _preferences.LmuInstallationPath;
        _connection = _connection with { InstallationPath = configuredInstallationPath };
        _isAxisPedalDisplay = _preferences.UseAxisPedalDisplay;
        _useThreeDimensionalMaps = _preferences.UseThreeDimensionalMaps;
        _useExternalRoads = _preferences.UseExternalRoads;
        Navigation =
        [
            new("首页", PageKind.Home),
            new("实时采集", PageKind.Realtime),
            new("多圈总览", PageKind.MultiLap),
            new("单圈回放", PageKind.Replay),
            new("双圈对比", PageKind.Compare),
            new("驾驶教练", PageKind.Coach),
            new("调校建议", PageKind.Setup),
            new("记录库", PageKind.Library),
            new("设置", PageKind.Settings)
        ];
        _connectionTimer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, ConnectionTick, Dispatcher.CurrentDispatcher);
        _connectionTimer.Start();
        NavigateCommand = new RelayCommand<PageKind>(page => CurrentPage = page);
        ImportLatestCommand = new AsyncRelayCommand(ImportLatestAsync, () => !IsRecording && !IsBusy);
        RecoverLatestCommand = new AsyncRelayCommand(RecoverLatestAsync, () => RecoverableSessionCount > 0 && !IsRecording && !IsBusy);
        StartRecordingCommand = new AsyncRelayCommand(StartRecordingAsync, () => CanStartRecording);
        EndRecordingCommand = new AsyncRelayCommand(EndRecordingAsync, () => CanEndRecording);
        ToggleReplayCommand = new RelayCommand(ToggleReplay, CanControlPlayback);
        StepReplayCommand = new RelayCommand<string>(direction => StepReplay(int.TryParse(direction, out var value) ? value : 0),
            _ => CanUseReplayControls() && CurrentSession?.Samples.Count > 0);
        SeekReplayCommand = new RelayCommand<string>(seconds => SeekReplay(double.TryParse(seconds, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0),
            _ => CanControlPlayback());
        SetPlaybackRateCommand = new RelayCommand<string>(rate => PlaybackRate = double.TryParse(rate, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 1,
            _ => CanUseReplayControls() && ReplaySamples.Count > 1);
        JumpToEventCommand = new RelayCommand<string>(direction => JumpToEvent(int.TryParse(direction, out var value) ? value : 0),
            _ => CanUseReplayControls() && ReplayEvents.Count > 0);
        SaveSessionCommand = new AsyncRelayCommand(SaveSessionAsync, () => CanReport && CurrentSession?.Samples.Count > 0);
        ExportDefaultCommand = new AsyncRelayCommand(ExportDefaultAsync, () => CanReport && CurrentSession?.Samples.Count > 0);
        DiscardCommand = new AsyncRelayCommand(DiscardAsync, () => !IsBusy && !IsRecording);
        SelectSettingsSectionCommand = new RelayCommand<string>(section => SettingsSection = section ?? "Connection");
        OpenStorageFolderCommand = new RelayCommand(OpenStorageFolder);
        OpenSelectedSessionCommand = new AsyncRelayCommand(OpenSelectedSessionAsync, () => SelectedStoredSession is not null && !IsBusy && !IsRecording);
        ExportSelectedSessionCommand = new AsyncRelayCommand(ExportSelectedSessionAsync, () => SelectedStoredSession is not null && !IsBusy);
        DeleteSelectedSessionCommand = new AsyncRelayCommand(DeleteSelectedSessionAsync, () => SelectedStoredSession is not null && !IsBusy);
        RefreshLibraryCommand = new AsyncRelayCommand(() => RefreshLibraryAsync(), () => !IsBusy);
        SwapComparisonLapsCommand = new RelayCommand(SwapComparisonLaps);
        ResetLibraryFiltersCommand = new RelayCommand(ResetLibraryFilters);
    }

    public IReadOnlyList<NavigationItem> Navigation { get; }
    public IRelayCommand<PageKind> NavigateCommand { get; }
    public IAsyncRelayCommand ImportLatestCommand { get; }
    public IAsyncRelayCommand RecoverLatestCommand { get; }
    public IAsyncRelayCommand StartRecordingCommand { get; }
    public IAsyncRelayCommand EndRecordingCommand { get; }
    public IRelayCommand ToggleReplayCommand { get; }
    public IRelayCommand<string> StepReplayCommand { get; }
    public IRelayCommand<string> SeekReplayCommand { get; }
    public IRelayCommand<string> SetPlaybackRateCommand { get; }
    public IRelayCommand<string> JumpToEventCommand { get; }
    public IAsyncRelayCommand SaveSessionCommand { get; }
    public IAsyncRelayCommand ExportDefaultCommand { get; }
    public IAsyncRelayCommand DiscardCommand { get; }
    public IRelayCommand<string> SelectSettingsSectionCommand { get; }
    public IRelayCommand OpenStorageFolderCommand { get; }
    public IAsyncRelayCommand OpenSelectedSessionCommand { get; }
    public IAsyncRelayCommand ExportSelectedSessionCommand { get; }
    public IAsyncRelayCommand DeleteSelectedSessionCommand { get; }
    public IAsyncRelayCommand RefreshLibraryCommand { get; }
    public IRelayCommand SwapComparisonLapsCommand { get; }
    public IRelayCommand ResetLibraryFiltersCommand { get; }

    [ObservableProperty] private PageKind _currentPage = PageKind.Home;
    [ObservableProperty] private LmuConnectionStatus _connection = new(false, null, false, false, LmuInstallationProbe.DefaultInstallationPath, string.Empty, "Unknown", "正在检查 LMU…");
    [ObservableProperty] private TelemetrySession? _currentSession;
    [ObservableProperty] private TelemetrySample? _currentSample;
    [ObservableProperty] private SetupSnapshot _setupSnapshot = new(1, "Unavailable", string.Empty, [], "等待数据");
    [ObservableProperty] private bool _isBusy = true;
    [ObservableProperty] private bool _isRecording;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private bool _isReplayScrubbing;
    [ObservableProperty] private bool _isEndModalVisible;
    private double _replayProgress;
    [ObservableProperty] private int _cameraResetToken;
    [ObservableProperty] private double _playbackRate = 1;
    [ObservableProperty] private string _statusMessage = "正在初始化…";
    [ObservableProperty] private string _lastSavedPath = string.Empty;
    [ObservableProperty] private ObservableCollection<SessionMetadata> _sessionLibrary = [];
    [ObservableProperty] private ObservableCollection<StoredSessionInfo> _storedSessions = [];
    [ObservableProperty] private ObservableCollection<StoredSessionInfo> _filteredStoredSessions = [];
    [ObservableProperty] private StoredSessionInfo? _selectedStoredSession;
    [ObservableProperty] private int _recoverableSessionCount;
    [ObservableProperty] private string _settingsSection = "Connection";
    [ObservableProperty] private bool _isAxisPedalDisplay;
    [ObservableProperty] private bool _useThreeDimensionalMaps;
    [ObservableProperty] private LapComparisonResult _lapComparison = new(false, "等待完整圈", null, null, [], [], []);
    [ObservableProperty] private IReadOnlyList<CornerAnalysisResult> _cornerAnalyses = [];
    [ObservableProperty] private CornerAnalysisResult? _selectedCorner;
    [ObservableProperty] private LapRecord? _selectedReplayLap;
    [ObservableProperty] private MultiLapRow? _selectedMultiLapRow;
    [ObservableProperty] private LapRecord? _selectedComparisonCurrentLap;
    [ObservableProperty] private LapRecord? _selectedComparisonReferenceLap;
    [ObservableProperty] private string _librarySearchText = string.Empty;
    [ObservableProperty] private string _selectedLibraryTrackFilter = "全部赛道";
    [ObservableProperty] private string _selectedLibraryVehicleFilter = "全部车辆";
    [ObservableProperty] private string _selectedLibraryTimeFilter = "全部时间";
    [ObservableProperty] private string _selectedLibrarySessionFilter = "全部会话";
    [ObservableProperty] private string _selectedLibraryValidityFilter = "全部";
    [ObservableProperty] private ObservableCollection<string> _libraryTrackFilters = ["全部赛道"];
    [ObservableProperty] private ObservableCollection<string> _libraryVehicleFilters = ["全部车辆"];
    [ObservableProperty] private ObservableCollection<string> _librarySessionFilters = ["全部会话"];

    public double ReplayProgress
    {
        get => _replayProgress;
        set
        {
            if (!CanAcceptReplayProgressWrite(IsPlaying, IsReplayScrubbing, _isInternalReplayProgressUpdate)) return;
            var normalized = Math.Clamp(double.IsFinite(value) ? value : 0, 0, 1);
            if (SetProperty(ref _replayProgress, normalized)) OnReplayProgressChanged(normalized);
        }
    }

    public bool CanStartRecording => Connection.SharedMemoryAvailable && Connection.HeaderSupported && !IsRecording && !IsBusy;
    public bool CanEndRecording => IsRecording && !IsBusy;
    private bool HasDifferentLayoutLabel => CurrentSession is { } s && ReferenceEquals(s.Track, _reviewBasis)
        && LayoutRegistration.NameDiffers(s.Track, s.Metadata.TrackName);
    public string TrackName => HasDifferentLayoutLabel ? CurrentSession!.Track.Name
        : CurrentSession?.Metadata.TrackName ?? "等待 LMU";
    public string VehicleName => CurrentSession?.Metadata.VehicleName ?? "未识别车辆";
    public string SessionType => LocalizeSessionType(IsRecording
        ? _liveContext?.SessionType ?? CurrentSession?.Metadata.SessionType
        : CurrentSession?.Metadata.SessionType);
    public string DataSourceText => CurrentSession?.Metadata.DataSource switch
    {
        TelemetryDataSource.LmuNativeDuckDb => "LMU 官方 DuckDB（只读）",
        TelemetryDataSource.LmuSharedMemory => "LMU_Data（只读）",
        TelemetryDataSource.ApexTracePackage => ".apextrace 包",
        _ => "等待数据"
    };
    public string ConnectionText => Connection.SharedMemoryAvailable ? "LMU 已连接" : Connection.ProcessDetected ? "LMU 已检测 / 等待接口" : "LMU 未运行";
    public string HeaderHashShort => string.IsNullOrEmpty(Connection.HeaderSha256) ? "--" : Connection.HeaderSha256[..Math.Min(16, Connection.HeaderSha256.Length)] + "…";
    private TrackDefinition? _reviewBasis;
    private IReadOnlyList<TrackPoint> _reviewRoad = [];
    public IReadOnlyList<TrackPoint> TrackPoints => IsRecording ? _liveTrackPointsSnapshot
        : CurrentSession is null ? [] : ReferenceEquals(_reviewBasis, CurrentSession.Track)
            ? _reviewRoad : CurrentSession.Track.CenterLine;
    public IReadOnlyList<TrackPoint> HomeTrackPoints => IsRecording || ReplayTrackPoints.Count < 2 ? TrackPoints : ReplayTrackPoints;
    public IReadOnlyList<TrackPoint> RealtimeRoadPoints => IsRecording
        ? _completedLiveRoadPoints.Count > 1 ? _completedLiveRoadPoints : _liveOfficialTrack?.CenterLine ?? []
        : TrackPoints;
    public IReadOnlyList<IReadOnlyList<TrackPoint>> PitLanePaths => IsRecording
        ? _liveOfficialTrack?.PitLanePaths ?? []
        : CurrentSession?.Track.PitLanePaths ?? [];
    public string RealtimeRoadStatusText
    {
        get
        {
            var points = RealtimeRoadPoints;
            if (points.Count < 2) return "等待赛道参考与车辆轨迹";
            var left = points.Count(point => point.Surface?.LeftMeasured ?? point.LeftTrackEdgeMeters.HasValue);
            var right = points.Count(point => point.Surface?.RightMeasured ?? point.RightTrackEdgeMeters.HasValue);
            var curb = points.Count(point => point.HasLeftCurb || point.HasRightCurb);
            var source = (IsRecording && _liveOfficialTrack is not null)
                || (!IsRecording && CurrentSession?.Track.Source is TrackGeometrySource.OfficialAiw or TrackGeometrySource.OfficialGeometry)
                ? "LMU 当前布局中心线" : "遥测道路参考";
            var view = IsRecording ? _liveRoadView : ReviewView;
            var detail = view?.External == true ? "外部几何已匹配" : view?.Contributors > 0
                ? $"另有 {view.Contributors} 场补充" : "未观测宽度为估算";
            return $"{source} {points.Count:N0} 点 · 已观测左/右边界 {left:N0}/{right:N0} 点 · 路肩接触 {curb:N0} 点 · {detail}";
        }
    }
    public IReadOnlyList<TrackPoint> RealtimeTrackPoints => !IsRecording && ReplayTrackPoints.Count > 1
        ? ReplayTrackPoints
        : IsRecording
            ? _completedLiveTrackPoints.Count > 1 ? _completedLiveTrackPoints : Array.Empty<TrackPoint>()
            : TrackPoints;
    public IReadOnlyList<TrackPoint> RealtimeCurrentTracePoints => IsRecording ? _liveCurrentTraceSnapshot : [];
    public TrackPoint? RealtimeVehiclePoint => IsRecording && CurrentSample is { } sample
        && sample.Quality.IsWorldPositionValid
        && double.IsFinite(sample.WorldPosition.X)
        && double.IsFinite(sample.WorldPosition.Y)
        && double.IsFinite(sample.WorldPosition.Z)
            ? BuildLivePathPoint(sample, _liveTrackPoints.LastOrDefault())
            : null;
    public double RealtimeTrackProgress
    {
        get
        {
            if (!IsRecording && ReplayTrackPoints.Count > 1) return ReplayProgress;
            if (CurrentSample is null) return 0;
            var trackLength = _liveContext?.TrackLengthMeters > 0
                ? _liveContext.TrackLengthMeters
                : Math.Max(1, RealtimeTrackPoints.Count > 0 ? RealtimeTrackPoints.Max(point => point.DistanceMeters) : 1);
            var distance = TelemetryPathBuilder.HasReliableTrackCoordinate(CurrentSample)
                ? CurrentSample.LapDistanceMeters
                : _liveTrackPoints.LastOrDefault()?.DistanceMeters ?? 0;
            return Math.Clamp(distance / trackLength, 0, 1);
        }
    }
    public IReadOnlyList<LapRecord> Laps => CurrentSession?.Laps ?? [];
    public IReadOnlyList<MultiLapRow> MultiLapRows => _multiLapRows;
    public IReadOnlyList<LapTrace> MultiLapTraces => _multiLapTraces;
    public IReadOnlyList<TrackPoint> FastestLapPoints => _fastestLapPoints;
    public IReadOnlyList<LapHistogramBar> LapHistogramBars => _lapHistogramBars;
    public int SelectedMultiLapTraceId => SelectedMultiLapRow?.TraceId ?? -1;
    public double RealtimeFastestLapProgress
    {
        get
        {
            if (!IsRecording) return ReplayFastestLapProgress;
            var fastest = FastestCompleteLap;
            if (CurrentSample is null || fastest is null || fastest.LapTimeSeconds <= 0) return RealtimeTrackProgress;
            var elapsed = Math.Max(0, CurrentSample.SessionElapsedSeconds - _currentLapStartedAtSeconds);
            return Math.Clamp(elapsed / fastest.LapTimeSeconds, 0, 1);
        }
    }
    public double ReplayFastestLapProgress => SynchronizedLapProgress(ReplayProgress,
        SelectedReplayLap?.LapTimeSeconds, FastestCompleteLap?.LapTimeSeconds);
    public double MultiLapFastestLapProgress => SynchronizedLapProgress(ReplayProgress,
        SelectedMultiLapRow?.LapTimeSeconds, FastestCompleteLap?.LapTimeSeconds);
    public IReadOnlyList<LapRecord> DashboardLaps => (_trackCompleteLaps.Count > 0 ? _trackCompleteLaps : OverviewLaps)
        .Where(lap => lap.IsComplete)
        .OrderBy(lap => lap.LapNumber)
        .TakeLast(8)
        .ToArray();
    public IReadOnlyList<DrivingEvent> Events => CurrentSession?.Events ?? [];
    public IReadOnlyList<Recommendation> Recommendations => CurrentSession?.Recommendations ?? [];
    public string ComparisonCurrentLabel => LapComparison.CurrentLap is { } lap ? $"当前：圈 {lap.LapNumber} · {lap.LapTimeSeconds:F3}s" : "当前：不可用";
    public string ComparisonReferenceLabel => LapComparison.ReferenceLap is { } lap ? $"参考：圈 {lap.LapNumber} · {lap.LapTimeSeconds:F3}s" : "参考：不可用";
    public IReadOnlyList<LapRecord> ComparisonLaps => _trackCompleteLaps;
    public IReadOnlyList<TelemetrySample> ComparisonCurrentSamples => _comparisonCurrentSamples;
    public IReadOnlyList<TelemetrySample> ComparisonReferenceSamples => _comparisonReferenceSamples;
    public string LapDeltaText => LapComparison.IsAvailable ? $"{LapComparison.DeltaSeconds:+0.000;-0.000;0.000} s" : "--";
    public string Sector1DeltaText => LapComparison.Sectors.ElementAtOrDefault(0)?.DeltaText ?? "--";
    public string Sector2DeltaText => LapComparison.Sectors.ElementAtOrDefault(1)?.DeltaText ?? "--";
    public string Sector3DeltaText => LapComparison.Sectors.ElementAtOrDefault(2)?.DeltaText ?? "--";
    public string Sector1CurrentText => FormatSeconds(LapComparison.Sectors.ElementAtOrDefault(0)?.CurrentSeconds);
    public string Sector1ReferenceText => FormatSeconds(LapComparison.Sectors.ElementAtOrDefault(0)?.ReferenceSeconds);
    public string Sector2CurrentText => FormatSeconds(LapComparison.Sectors.ElementAtOrDefault(1)?.CurrentSeconds);
    public string Sector2ReferenceText => FormatSeconds(LapComparison.Sectors.ElementAtOrDefault(1)?.ReferenceSeconds);
    public string Sector3CurrentText => FormatSeconds(LapComparison.Sectors.ElementAtOrDefault(2)?.CurrentSeconds);
    public string Sector3ReferenceText => FormatSeconds(LapComparison.Sectors.ElementAtOrDefault(2)?.ReferenceSeconds);
    public string ComparisonMaxSpeedText
    {
        get
        {
            var maximum = ComparisonCurrentSamples.Concat(ComparisonReferenceSamples)
                .Select(sample => sample.SpeedMetersPerSecond * 3.6).DefaultIfEmpty(0).Max();
            return $"最大速度：{maximum:F0} km/h";
        }
    }
    public IReadOnlyList<TrackPoint> ComparisonCurrentPoints => LapComparison.CurrentPoints;
    public IReadOnlyList<TrackPoint> ComparisonReferencePoints => LapComparison.ReferencePoints;
    public IReadOnlyList<TrackPoint> SelectedCornerTrackPoints => SelectedCorner?.TrackPoints ?? [];
    public string SelectedCornerTitle => SelectedCorner is null ? "尚无可分析弯道" : $"{SelectedCorner.Name} · {SelectedCorner.DistanceText}";
    public string SelectedCornerLossText => SelectedCorner?.DeltaText ?? "--";
    public string SelectedCornerSpeedText => SelectedCorner?.SpeedText ?? "等待完整圈";
    public bool IsConnectionSettingsVisible => SettingsSection == "Connection";
    public bool IsDisplaySettingsVisible => SettingsSection == "Display";
    public bool IsStorageSettingsVisible => SettingsSection == "Storage";
    public bool IsAboutSettingsVisible => SettingsSection == "About";
    public bool IsChineseLanguage
    {
        get => LocalizationManager.CurrentLanguage == LocalizationManager.ChineseLanguage;
        set { if (value) SetLanguage(LocalizationManager.ChineseLanguage); }
    }
    public bool IsEnglishLanguage
    {
        get => LocalizationManager.CurrentLanguage == LocalizationManager.EnglishLanguage;
        set { if (value) SetLanguage(LocalizationManager.EnglishLanguage); }
    }
    public bool IsGermanLanguage
    {
        get => LocalizationManager.CurrentLanguage == LocalizationManager.GermanLanguage;
        set { if (value) SetLanguage(LocalizationManager.GermanLanguage); }
    }
    public IReadOnlyList<ILanguagePack> AvailableLanguages => LocalizationManager.AvailableLanguagePacks;
    public string SelectedLanguage
    {
        get => LocalizationManager.CurrentLanguage;
        set => SetLanguage(value);
    }
    public bool IsClassicPedalDisplay
    {
        get => !IsAxisPedalDisplay;
        set
        {
            if (value) IsAxisPedalDisplay = false;
        }
    }
    public bool UseTwoDimensionalMaps
    {
        get => !UseThreeDimensionalMaps;
        set
        {
            if (value) UseThreeDimensionalMaps = false;
        }
    }
    public IReadOnlyList<TelemetrySample> PedalTraceSamples => IsRecording ? _livePedalTraceSnapshot : ReplaySamples;
    public string FilteredStoredSessionCountText => $"共 {FilteredStoredSessions.Count} 个会话";
    public IReadOnlyList<string> LibraryTimeFilters { get; } = ["全部时间", "最近 7 天", "最近 30 天"];
    public IReadOnlyList<string> LibraryValidityFilters { get; } = ["全部", "有有效圈", "完整记录"];
    public string StoragePath => _repository.RootDirectory;
    public int StoredSessionCount => _repository.GetStorageStatistics().Count;
    public string StorageSizeText => FormatBytes(_repository.GetStorageStatistics().Bytes);
    public string AppVersionText => Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
        .InformationalVersion.Split('+')[0] ?? Assembly.GetExecutingAssembly().GetName().Version!.ToString(3);
    public double RealtimeTrackPanelRatio => Math.Clamp(_preferences.RealtimeTrackPanelRatio, 0.28, 0.72);
    public double ReplayTrackPanelRatio => Math.Clamp(_preferences.ReplayTrackPanelRatio, 0.28, 0.72);
    public int SampleCount => IsRecording ? _liveSamples.Count : CurrentSession?.Samples.Count ?? 0;
    private IReadOnlyList<LapRecord> OverviewLaps => IsRecording ? _liveLaps : CurrentSession?.Laps ?? [];
    private LapRecord? FastestCompleteLap => _fastestCompleteLap;
    public int CompleteLapCount => _trackCompleteLaps.Count;
    public int ValidCompleteLapCount => _trackCompleteLaps.Count(lap => lap.IsValid);
    public int TotalOverviewLapCount => OverviewLaps.Count;
    public string BestLapTimeText => FastestCompleteLap is { } best ? FormatTime(best.LapTimeSeconds) : "--:--.---";
    public string AverageLapTimeText
    {
        get
        {
            var laps = _trackCompleteLaps.Where(lap => lap.IsValid).ToArray();
            return laps.Length == 0 ? "--:--.---" : FormatTime(laps.Average(lap => lap.LapTimeSeconds));
        }
    }
    public string TheoreticalBestLapText
    {
        get
        {
            var valid = MultiLapRows.Where(row => row.IsComplete && row.IsValid).ToArray();
            if (valid.Length == 0) return "--:--.---";
            var bestSectors = new[]
            {
                valid.Where(row => row.Sector1Seconds > 0).Select(row => row.Sector1Seconds).DefaultIfEmpty().Min(),
                valid.Where(row => row.Sector2Seconds > 0).Select(row => row.Sector2Seconds).DefaultIfEmpty().Min(),
                valid.Where(row => row.Sector3Seconds > 0).Select(row => row.Sector3Seconds).DefaultIfEmpty().Min()
            };
            if (!bestSectors.All(value => value > 0)) return "--:--.---";
            return FormatTime(Math.Min(bestSectors.Sum(), valid.Min(row => row.LapTimeSeconds)));
        }
    }
    public string ValidLapRatioText => OverviewLaps.Count == 0 ? "0%" : $"{(double)ValidCompleteLapCount / OverviewLaps.Count:P0}";
    public string AllLapCountText => $"全部圈  {OverviewLaps.Count}";
    public string ValidLapCountText => $"有效圈  {ValidCompleteLapCount}";
    public string InvalidLapCountText => $"无效/片段  {OverviewLaps.Count - ValidCompleteLapCount}";
    public string LapSpreadText
    {
        get
        {
            var times = _trackCompleteLaps.Where(lap => lap.IsValid).Select(lap => lap.LapTimeSeconds).ToArray();
            return times.Length < 2 ? "需要至少 2 个有效圈" : $"最快与最慢相差 {times.Max() - times.Min():F3} s";
        }
    }
    public string TrackQualityText => RoadSourceLabel ?? OriginalTrackQuality;
    private string OriginalTrackQuality => HasDifferentLayoutLabel ? "布局已按完整圈匹配 · 与记录标签不同"
        : CurrentSession?.Track.Source switch
    {
        TrackGeometrySource.OfficialAiw => "官方 AIW 赛道几何",
        TrackGeometrySource.OfficialGeometry => "LMU 当前布局中心参考",
        _ => HasRecordedRoadReference
            ? "LMU 道路参考"
            : CompleteLapCount > 0 ? "旧记录 · 多圈估算" : "片段估算"
    };
    public string TrackDataStatusText => RoadSourceLabel is { } label
        ? $"{label} · {OriginalTrackQuality}。{ReviewView?.Diagnostic}" : OriginalTrackStatus;
    private string OriginalTrackStatus => CurrentSession is null
        ? "等待赛道数据"
        : HasDifferentLayoutLabel ? $"记录标签为 {CurrentSession.Metadata.TrackName}，完整圈轨迹匹配 {TrackName}。"
        : CurrentSession.Track.Source is TrackGeometrySource.OfficialAiw
            ? "道路与路肩来自官方赛道几何"
            : CurrentSession.Track.Source is TrackGeometrySource.OfficialGeometry
                ? "中心线来自 LMU 当前布局；道路宽度与路肩仅采用本次遥测观测"
            : HasRecordedRoadReference
                ? CurrentSession.Track.CenterLine.Any(point => point.HasLeftCurb || point.HasRightCurb)
                    ? "道路已按 LMU 横向参考校正；路肩为本次真实接触观测"
                    : "道路已按 LMU 横向参考校正；本次未观测到路肩接触"
                : "旧记录未采集道路边界与路肩；道路仅为多圈估算，路肩无法恢复";
    public string TrackDataDiagnostic => $"{CurrentSession?.Track.Diagnostic ?? "等待赛道数据"} {ReviewView?.Diagnostic}".Trim();
    public string ReplayLapText => CurrentSample is null ? "等待遥测" : SelectedReplayLap is { } lap
        ? $"圈 {lap.LapNumber} · {FormatTime(CurrentSample.SessionElapsedSeconds - lap.StartedAtSeconds)} / {FormatTime(lap.LapTimeSeconds)}"
        : $"圈 {CurrentSample.LapNumber} · {FormatTime(CurrentSample.SessionElapsedSeconds)}";
    public string ReplayAvailabilityText => CompleteLapCount > 0 ? $"{CompleteLapCount} 个完整圈可回放" : "仅可回放采集片段";
    private bool HasRecordedRoadReference => CurrentSession?.Track.CenterLine.Any(point =>
        point.PathLateralMeters is { } lateral && double.IsFinite(lateral)) == true;
    public IReadOnlyList<LapRecord> ReplayableLaps => _trackCompleteLaps;
    public IReadOnlyList<TelemetrySample> ReplaySamples => _replaySamples;
    public IReadOnlyList<TrackPoint> ReplayTrackPoints => _replayTrackPoints;
    public IReadOnlyList<DrivingEvent> ReplayEvents => _replayEvents;
    public IReadOnlyList<ReplayEventRow> ReplayEventRows => _replayEvents.Select(item => new ReplayEventRow(
        FormatTime(Math.Max(0, item.SessionElapsedSeconds - (SelectedReplayLap?.Timing?.StartSeconds ?? SelectedReplayLap?.StartedAtSeconds ?? 0))),
        EventDisplayName(item.Type),
        item.LapDistanceMeters >= 0 ? $"{item.LapDistanceMeters:F1} m" : "—",
        EventValueText(item),
        EventAccent(item.Type), item.SessionElapsedSeconds)).ToArray();
    public string DurationText
    {
        get
        {
            if (IsRecording && _liveSamples.TryPeek(out var first) && CurrentSample is { } current)
            {
                return FormatTime((current.CapturedAtUtc - first.CapturedAtUtc).TotalSeconds);
            }
            return FormatTime(CurrentSession?.DurationSeconds ?? 0);
        }
    }
    public string SpeedText => $"{(CurrentSample?.SpeedMetersPerSecond ?? 0) * 3.6:F0}";
    public double SpeedValue => (CurrentSample?.SpeedMetersPerSecond ?? 0) * 3.6;
    public string GearText => CurrentSample?.Gear switch { -1 => "R", 0 => "N", int gear => gear.ToString(), _ => "--" };
    public string RpmText => $"{CurrentSample?.EngineRpm ?? 0:F0}";
    public double RpmValue => CurrentSample?.EngineRpm ?? 0;
    public double ThrottleValue
    {
        get => CurrentSample?.Throttle ?? 0;
        set { }
    }
    public double BrakeValue
    {
        get => CurrentSample?.Brake ?? 0;
        set { }
    }
    public string ThrottleText => $"{ThrottleValue:P0}";
    public string BrakeText => $"{BrakeValue:P0}";
    public string SteeringText => CurrentSample is null ? "--°" : $"{SteeringDegrees:+0;-0;0}°";
    public double SteeringDegrees
    {
        get
        {
            if (CurrentSample is not { } sample) return 0;
            var fullRange = double.IsFinite(sample.SteeringWheelRangeDegrees) && sample.SteeringWheelRangeDegrees >= 180
                ? sample.SteeringWheelRangeDegrees
                : 1080;
            return Math.Clamp(sample.Steering, -1, 1) * fullRange / 2;
        }
    }
    public double LateralGValue => (CurrentSample?.LocalAcceleration.X ?? 0) / 9.80665;
    public double LongitudinalGValue => (CurrentSample?.LocalAcceleration.Z ?? 0) / 9.80665;
    public string LateralGText => $"{LateralGValue:+0.00;-0.00;0.00} G";
    public string LongitudinalGText => $"{LongitudinalGValue:+0.00;-0.00;0.00} G";
    public string LapTimeText
    {
        get
        {
            if (CurrentSample is null) return "--:--.---";
            var start = IsRecording
                ? _currentLapStartedAtSeconds
                : SelectedReplayLap?.StartedAtSeconds ?? CurrentSample.SessionElapsedSeconds;
            return FormatTime(Math.Max(0, CurrentSample.SessionElapsedSeconds - start));
        }
    }
    public string BestDeltaText
    {
        get
        {
            var laps = IsRecording ? _liveLaps : CurrentSession?.Laps ?? [];
            var valid = laps.Where(lap => lap.IsComplete && lap.IsValid).ToArray();
            if (valid.Length == 0) return "--";
            var displayed = IsRecording ? valid.LastOrDefault() : SelectedReplayLap;
            if (displayed is null || !displayed.IsComplete || !displayed.IsValid) return "--";
            var delta = displayed.LapTimeSeconds - valid.Min(lap => lap.LapTimeSeconds);
            return $"{delta:+0.000;-0.000;0.000}";
        }
    }
    public string AbsLevelText => CurrentSample is null ? "--" : CurrentSample.Controls.Abs.ToString();
    public string TcLevelText => CurrentSample is null ? "--" : CurrentSample.Controls.TractionControl.ToString();
    public string AbsStatusText => CurrentSample is null ? "NO DATA" : CurrentSample.AbsActive ? "ACTIVE" : "READY";
    public string TcStatusText => CurrentSample is null ? "NO DATA" : CurrentSample.TcActive ? "ACTIVE" : "READY";
    public bool IsErsAvailable => CurrentSample is { } sample
        && double.IsFinite(sample.ErsBatteryFraction)
        && sample.ErsBatteryFraction >= 0
        && (sample.ElectricMotorState > 0 || sample.ErsBatteryFraction > 0);
    public string ErsBatteryText => IsErsAvailable ? $"{Math.Clamp(CurrentSample!.ErsBatteryFraction, 0, 1):P0}" : "--";
    public string ErsStateText => CurrentSample?.ElectricMotorState switch
    {
        2 => "DEPLOY",
        3 => "REGEN",
        1 => "READY",
        0 when IsErsAvailable => "STANDBY",
        _ => "NO DATA"
    };
    public string BrakeBiasText => CurrentSample is null ? "--" : $"{1 - Math.Clamp(CurrentSample.BrakeBiasRear, 0, 1):P1}";
    public string BrakeBiasDetailText => CurrentSample is null
        ? "前 / 后"
        : $"前 {1 - Math.Clamp(CurrentSample.BrakeBiasRear, 0, 1):P0} · 后 {Math.Clamp(CurrentSample.BrakeBiasRear, 0, 1):P0}";
    public string FrontLeftTireTempText => TireTemperatureText(0);
    public string FrontRightTireTempText => TireTemperatureText(1);
    public string RearLeftTireTempText => TireTemperatureText(2);
    public string RearRightTireTempText => TireTemperatureText(3);
    public string FrontLeftBrakeTempText => BrakeTemperatureText(0);
    public string FrontRightBrakeTempText => BrakeTemperatureText(1);
    public string RearLeftBrakeTempText => BrakeTemperatureText(2);
    public string RearRightBrakeTempText => BrakeTemperatureText(3);
    public string FrontLeftTireWearText => TireWearText(0);
    public string FrontRightTireWearText => TireWearText(1);
    public string RearLeftTireWearText => TireWearText(2);
    public string RearRightTireWearText => TireWearText(3);
    public string FuelText => $"{CurrentSample?.FuelLiters ?? 0:F1} L";
    public string FuelRemainingLapsText => CurrentSample is not null && _fuelPerLap > 0.01
        ? $"{CurrentSample.FuelLiters / _fuelPerLap:F0} 圈"
        : "-- 圈";
    public string LapDistanceText => $"{CurrentSample?.LapDistanceMeters ?? 0:F1} m";
    public string CurrentLapText => CurrentPage == PageKind.Coach ? CoachCurrentLap?.LapNumber.ToString() ?? "--" : CurrentPage == PageKind.Compare
        ? SelectedComparisonCurrentLap?.LapNumber.ToString() ?? "--" : CurrentSample?.LapNumber.ToString() ?? "--";
    public string CurrentTireText => ResolveTireText(CurrentSample, SetupSnapshot);
    public string CurrentTireAccent => ResolveTireAccent(CurrentSample);
    public string CurrentWeatherText => WeatherText(CurrentSample?.Environment, CurrentSession?.Metadata.WeatherConditions);
    public string WeatherIconText => WeatherIcon(CurrentSample?.Environment, CurrentSession?.Metadata.WeatherConditions);
    public string WeatherPrecipitationText => CurrentSample?.Environment.RainFraction is { } rain && double.IsFinite(rain) && rain >= 0
        ? $"降水概率 {Math.Clamp(rain, 0, 1):P0}"
        : "降水概率 --";
    public string WeatherDetailText => $"{WeatherPrecipitationText} · {AmbientText}";
    public string AmbientText => CurrentSample is null ? "--°C" : $"{CurrentSample.Environment.AmbientTemperatureCelsius:F1}°C";
    public string TrackTemperatureText => $"{CurrentSample?.Environment.TrackTemperatureCelsius ?? 0:F1}°C";
    public string PlaybackRateText => $"{PlaybackRate:0.##}x";
    public string ReplayElapsedText => ReplaySamples.Count == 0
        ? "--:--.---"
        : FormatTime(ReplayProgress * (SelectedReplayLap?.LapTimeSeconds ?? ReplayDurationSeconds));
    public string ReplayTotalText => ReplaySamples.Count < 2
        ? "--:--.---"
        : FormatTime(SelectedReplayLap?.LapTimeSeconds ?? ReplayDurationSeconds);
    public string ComparisonReplayElapsedText => SelectedComparisonCurrentLap is { LapTimeSeconds: > 0 } lap
        ? FormatTime(ReplayProgress * lap.LapTimeSeconds)
        : "--:--.---";
    public string ComparisonReplayTotalText => SelectedComparisonCurrentLap is { LapTimeSeconds: > 0 } lap
        ? FormatTime(lap.LapTimeSeconds)
        : "--:--.---";
    public double ReplayStartSeconds => ReplaySamples.Count > 0 ? ReplaySamples[0].SessionElapsedSeconds : 0;
    public double ReplayDurationSeconds => ReplaySamples.Count > 1 ? Math.Max(0, ReplaySamples[^1].SessionElapsedSeconds - ReplaySamples[0].SessionElapsedSeconds) : 0;
    public string Sector1TimeText => SectorTimeText(0);
    public string Sector2TimeText => SectorTimeText(1);
    public string Sector3TimeText => SectorTimeText(2);
    public string CompletenessText => CurrentSession?.Metadata.CompletenessDiagnostic ?? "等待导入或实时采集";
    public string ImportSummary => CurrentSession is null ? "尚无遥测" : $"{SampleCount:N0} 样本 · {DurationText} · {CurrentSession.Track.CenterLine.Count:N0} 轨迹点";
    public string SamplingRateText => _cadence.RateHz > 0 ? $"{_cadence.RateHz:F1} Hz 实测" : "--";

    public async Task InitializeAsync(string? initialSession = null)
    {
        _isInitializing = true;
        IsBusy = true;
        try
        {
            Connection = _probe.Probe(Connection.InstallationPath);
            StatusMessage = Connection.Diagnostic;
            await Task.Run(_roads.ScanSources);
            if (!IsCapturingScreenshots) StartRoadMonitor();
            var (latestSaved, savedPath) = !string.IsNullOrEmpty(initialSession)
                ? (await _packages.OpenAsync(initialSession), initialSession)
                : await _repository.OpenLatestWithPathAsync();
            if (latestSaved is not null)
            {
                await LoadSessionAsync(latestSaved, savedPath);
                if (IsCapturingScreenshots && !string.IsNullOrEmpty(initialSession)) return;
                StatusMessage = $"已打开 {TrackName}，{ValidCompleteLapCount} 个有效完整圈。";
            }
            else if (!Connection.SharedMemoryAvailable) await ImportLatestAsync();
            RefreshRecoverableSessions();
            // The latest session is ready for review before the rest of the library is indexed.
            IsBusy = false;
            _isInitializing = false;
            RefreshCommands();
            await RefreshLibraryAsync();
        }
        catch (Exception exception)
        {
            Log.Error(exception, "ApexTrace initialization failed");
            if (IsCapturingScreenshots) throw;
            StatusMessage = $"初始化失败：{exception.Message}";
        }
        finally
        {
            _isInitializing = false;
            IsBusy = false;
            RefreshCommands();
        }
    }

    public async Task ImportPathAsync(string path)
    {
        if (IsRecording) return;
        IsBusy = true;
        StatusMessage = "正在只读导入 LMU 原生 DuckDB…";
        try
        {
            var session = await _importer.ImportAsync(path);
            await LoadSessionAsync(session);
            var nativeTableCount = session.NativeTelemetry?.Tables.Count(table =>
                !table.Name.Equals("metadata", StringComparison.OrdinalIgnoreCase)) ?? 0;
            var nativeRowCount = session.NativeTelemetry?.Tables.Sum(table => (long)table.RowCount) ?? 0;
            StatusMessage = $"已导入 LMU 遥测：{session.Samples.Count:N0} 个对齐样本；完整保留 {nativeTableCount} 个原生通道/事件表、{nativeRowCount:N0} 行。{session.Metadata.CompletenessDiagnostic}";
        }
        catch (Exception exception)
        {
            Log.Error(exception, "LMU DuckDB import failed for {Path}", path);
            StatusMessage = $"导入失败：{exception.Message}";
        }
        finally
        {
            IsBusy = false;
            RefreshAll();
        }
    }

    public async Task ExportToAsync(string path)
    {
        if (!CanReport || CurrentSession is null) return;
        IsBusy = true;
        try
        {
            LastSavedPath = await _packages.ExportComparisonAsync(CurrentSession, path, LapComparison, CornerAnalyses,
                practice: Practice, garage: Diagnosis.Garage);
            StatusMessage = $"已导出：{LastSavedPath}";
            if (IsEndModalVisible) CloseReview();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ImportLatestAsync()
    {
        var files = LmuInstallationProbe.FindNativeTelemetryFiles(Connection.InstallationPath);
        var usable = files.Select(path => new FileInfo(path)).Where(file => file.Length > 1_000_000).OrderByDescending(file => file.LastWriteTimeUtc).FirstOrDefault();
        if (usable is null)
        {
            StatusMessage = Connection.Diagnostic + " 未发现非空 LMU DuckDB 遥测。";
            return;
        }
        await ImportPathAsync(usable.FullName);
    }

    private async Task RecoverLatestAsync()
    {
        var directory = SessionRecorder.FindRecoverableSessions(TempRoot)
            .FirstOrDefault(path => !string.Equals(path, _recorder?.SessionDirectory, StringComparison.OrdinalIgnoreCase));
        if (directory is null)
        {
            RefreshRecoverableSessions();
            StatusMessage = "没有可恢复的临时记录。";
            return;
        }

        IsBusy = true;
        StatusMessage = "正在恢复中断的临时记录…";
        try
        {
            var recovered = await SessionRecorder.RecoverAsync(directory);
            var samples = recovered.Samples;
            var laps = TelemetryLapBuilder.Build(samples);
            var completeLaps = laps.Count(lap => lap.IsComplete);
            var validLaps = laps.Count(lap => lap.IsComplete && lap.IsValid);
            var diagnostic = $"{recovered.Metadata.CompletenessDiagnostic} 识别 {completeLaps} 个完整圈、{validLaps} 个有效圈。";
            var metadata = recovered.Metadata with { IsComplete = completeLaps > 0, CompletenessDiagnostic = diagnostic };
            var track = GpsTrackReconstructor.FromSamples(metadata.TrackName, samples, completeLaps > 0);
            var events = _eventDetector.Detect(samples);
            var session = new TelemetrySession(1, metadata, samples, laps, track, events, []);
            await LoadSessionAsync(session);
            StatusMessage = $"已恢复：{diagnostic}";
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Unable to recover temporary recording from {Directory}", directory);
            StatusMessage = $"恢复临时记录失败：{exception.Message}";
        }
        finally
        {
            IsBusy = false;
            RefreshAll();
        }
    }

    private async Task StartRecordingAsync()
    {
        if (!CanStartRecording) return;
        IsBusy = true;
        LmuSharedMemoryReader? reader = null;
        try
        {
            reader = new LmuSharedMemoryReader(Connection);
            if (!reader.TryReadConsistentSnapshot(out var initialSample, out _) || initialSample is null || reader.CurrentContext is null)
            {
                StatusMessage = "LMU_Data 已打开，但尚未解析到玩家车辆。请进入赛道并取得车辆控制后重试。";
                await reader.DisposeAsync();
                IsBusy = false;
                return;
            }

            while (_liveSamples.TryDequeue(out _)) { }
            _liveTrackPoints.Clear();
            _liveTrackPointsSnapshot = [];
            _liveCurrentTraceSnapshot = [];
            _livePedalTraceSamples.Clear();
            _livePedalTraceSamples.Add(initialSample);
            _livePedalTraceSnapshot = _livePedalTraceSamples.ToArray();
            _completedLiveTrackPoints = [];
            _completedLiveRoadPoints = [];
            _liveRoadView = null;
            _liveOfficialTrack = null;
            _liveLaps = [];
            UpdateRate(default);
            _multiLapRows = [];
            _multiLapTraces = [];
            _fastestLapPoints = [];
            _lapHistogramBars = [];
            _comparisonCurrentSamples = [];
            _comparisonReferenceSamples = [];
            SelectedMultiLapRow = null;
            Array.Clear(_liveSectorTimes);
            _fuelPerLap = 0;
            _liveTrackLapNumber = initialSample.LapNumber;
            _captureException = null;
            _liveContext = reader.CurrentContext;
            _currentLapStartedAtSeconds = _liveContext.LapStartElapsedSeconds > 0
                ? _liveContext.LapStartElapsedSeconds
                : initialSample.SessionElapsedSeconds;
            Interlocked.Exchange(ref _lastLiveTimestamp, Stopwatch.GetTimestamp());
            CurrentSample = initialSample;
            _recordingCancellation = new CancellationTokenSource();
            _recorder = new SessionRecorder();
            var metadata = CreateLiveMetadata(_liveContext, initialSample.CapturedAtUtc, initialSample.CapturedAtUtc,
                false, "实时记录尚未结束");
            var initialTrack = new TrackDefinition(1, metadata.TrackName, "runtime", TrackGeometrySource.RuntimeReconstructionPartial,
                    null, string.Empty, [], "正在从 LMU_Data 重建赛道轨迹。");
            CurrentSession = new TelemetrySession(1, metadata, [], [], initialTrack, [], []);
            _trackCompleteLaps = [];
            _suppressComparisonSelection = true;
            SelectedComparisonCurrentLap = SelectedComparisonReferenceLap = null;
            _suppressComparisonSelection = false;
            SelectedReplayLap = null;
            LapComparison = new(false, "等待采集结束", null, null, [], [], []);
            RefreshCorners([]);
            SetupSnapshot = new(1, "LMU_Data", string.Empty, [], "等待采集结束");
            PublishSetup(EmptyDiagnosis, []);
            _runs = [];
            _runNotes = [];
            ShowRuns();
            PublishPractice(PracticeReview.Empty);
            await _recorder.StartAsync(TempRoot, metadata, _recordingCancellation.Token);
            IsRecording = true;
            CurrentPage = PageKind.Realtime;
            StatusMessage = $"正在通过只读 LMU_Data 采集 {metadata.TrackName} / {metadata.VehicleName}，同时读取赛道布局。";

            var captureReader = reader;
            var recorder = _recorder;
            var token = _recordingCancellation.Token;
            reader = null;
            _captureTask = Task.Run(async () =>
            {
                var uiClock = Stopwatch.StartNew();
                Task uiFrame = Task.CompletedTask, lapRefresh = Task.CompletedTask;
                var cadence = new TelemetryCadence().Add(initialSample.SessionElapsedSeconds);
                var publishAfter = 0L;
                var nextTrace = 0L;
                var nextScene = 0L;
                var refreshLapAfter = long.MaxValue;
                try
                {
                    await using var ownedReader = captureReader;
                    _liveSamples.Enqueue(initialSample);
                    await recorder.EnqueueAsync(initialSample);
                    bool first = true;
                    await foreach (var sample in ownedReader.ReadAllAsync(token))
                    {
                        if (first)
                        {
                            first = false;
                            if (sample.SessionElapsedSeconds == initialSample.SessionElapsedSeconds &&
                                sample.LapNumber == initialSample.LapNumber) continue;
                        }
                        _liveSamples.Enqueue(sample);
                        var context = _liveContext = ownedReader.CurrentContext ?? _liveContext;
                        Interlocked.Exchange(ref _lastLiveTimestamp, Stopwatch.GetTimestamp());
                        // Stopping the reader drains frames already accepted by its producer.
                        // Do not cancel writes of those frames along with the polling loop.
                        await recorder.EnqueueAsync(sample);
                        cadence = cadence.Add(sample.SessionElapsedSeconds);
                        // Never stall the next LMU read on a mesh rebuild. Only one UI frame can
                        // be outstanding. The recorder above always receives every captured sample.
                        var now = uiClock.ElapsedMilliseconds;
                        if (now >= publishAfter && uiFrame.IsCompleted)
                        {
                            if (uiFrame.IsFaulted) Log.Warning(uiFrame.Exception, "Live dashboard update failed");
                            var metrics = cadence;
                            publishAfter = now + 100;
                            uiFrame = App.Current.Dispatcher.InvokeAsync(() =>
                            {
                                if (token.IsCancellationRequested || !IsRecording) return;
                                if (_liveTrackLapNumber != sample.LapNumber)
                                {
                                    CompleteLiveLap(sample, context);
                                    refreshLapAfter = now + 500;
                                }
                                if (now >= refreshLapAfter && lapRefresh.IsCompleted)
                                {
                                    refreshLapAfter = long.MaxValue;
                                    lapRefresh = RefreshCompletedLiveLapsAsync(context, token);
                                }
                                var publishScene = now >= nextScene;
                                if (publishScene)
                                {
                                    nextScene = now + 1000;
                                    UpdateRate(metrics);
                                }
                                if (_livePedalTraceSamples.Count > 0 && _livePedalTraceSamples[^1].LapNumber != sample.LapNumber)
                                {
                                    _livePedalTraceSamples.Clear();
                                }
                                _livePedalTraceSamples.Add(sample);
                                if (_livePedalTraceSamples.Count > 500)
                                {
                                    _livePedalTraceSamples.RemoveRange(0, _livePedalTraceSamples.Count - 500);
                                }
                                _livePedalTraceSnapshot = _livePedalTraceSamples.ToArray();
                                CurrentSample = sample;
                                if (sample.Quality.IsWorldPositionValid
                                    && double.IsFinite(sample.WorldPosition.X)
                                    && double.IsFinite(sample.WorldPosition.Y)
                                    && double.IsFinite(sample.WorldPosition.Z))
                                {
                                    _liveTrackPoints.Add(BuildLivePathPoint(sample, _liveTrackPoints.LastOrDefault()));
                                    if (now >= nextTrace)
                                    {
                                        nextTrace = now + 500;
                                        _liveCurrentTraceSnapshot = _liveTrackPoints.ToArray();
                                        OnPropertyChanged(nameof(RealtimeCurrentTracePoints));
                                    }
                                    // Preserve the 10 Hz geometry samples, but publish a new immutable
                                    // scene snapshot only once per second so 3-D mesh rebuilding cannot
                                    // compete with the live dashboard and camera updates.
                                    if (publishScene)
                                    {
                                        _liveTrackPointsSnapshot = _liveTrackPoints.ToArray();
                                        OnPropertyChanged(nameof(TrackPoints));
                                        OnPropertyChanged(nameof(HomeTrackPoints));
                                        OnPropertyChanged(nameof(RealtimeRoadPoints));
                                        OnPropertyChanged(nameof(RealtimeTrackPoints));
                                    }
                                }
                                OnPropertyChanged(nameof(PedalTraceSamples));
                                OnPropertyChanged(nameof(SampleCount));
                                OnPropertyChanged(nameof(DurationText));
                                OnPropertyChanged(nameof(ImportSummary));
                                if (StatusMessage.StartsWith("LMU_Data 已连接", StringComparison.Ordinal))
                                {
                                    StatusMessage = $"正在通过只读 LMU_Data 采集：{_liveContext?.TrackName} / {_liveContext?.VehicleName}";
                                }
                            }, DispatcherPriority.Background).Task;
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception exception)
                {
                    _captureException = exception;
                    Log.Error(exception, "Live LMU capture failed");
                    await App.Current.Dispatcher.InvokeAsync(() =>
                        StatusMessage = $"实时采集发生错误：{exception.Message}。请结束记录以保存已采集数据。");
                }
            });
            _ = RequestLiveLayoutAsync(_liveContext, token);
            IsBusy = false;
            RefreshAll();
        }
        catch (Exception exception)
        {
            if (reader is not null) await reader.DisposeAsync();
            Log.Error(exception, "Unable to start live LMU capture");
            StatusMessage = $"无法开始实时采集：{exception.Message}";
            IsRecording = false;
            IsBusy = false;
            RefreshAll();
        }
    }

    private async Task EndRecordingAsync()
    {
        if (!IsRecording) return;
        IsBusy = true;
        IsRecording = false;
        try
        {
            _recordingCancellation?.Cancel();
            if (_captureTask is not null) await _captureTask;
            if (_recorder is not null)
            {
                await _recorder.FinishAsync();
                await _recorder.DisposeAsync();
            }
            var samples = _liveSamples.ToArray();
            if (samples.Length > 0)
            {
                var now = DateTimeOffset.UtcNow;
                var (laps, observedRate, missingRate, observedTrack) = await Task.Run(() =>
                {
                    var records = TelemetryLapBuilder.Build(samples);
                    return (records, TelemetryCadence.Measure(samples).RateHz, CalculateMissingRate(samples),
                        GpsTrackReconstructor.FromSamples(_liveContext?.TrackName ?? "Unknown track", samples,
                            records.Any(l => l.IsComplete)));
                });
                var completeLaps = laps.Count(lap => lap.IsComplete);
                var validLaps = laps.Count(lap => lap.IsComplete && lap.IsValid);
                var diagnostic = $"实时记录完成：{samples.Length:N0} 个样本，平均 {observedRate:F1} Hz，估算缺失率 {missingRate:P3}；{completeLaps} 个完整圈，其中 {validLaps} 个有效；首尾采集片段保守标记为不完整。";
                if (_captureException is not null) diagnostic += $" 采集提前结束：{_captureException.Message}";
                var metadata = CreateLiveMetadata(_liveContext, samples[0].CapturedAtUtc, now, completeLaps > 0, diagnostic,
                    CurrentSession?.Metadata.SessionId);
                _liveOfficialTrack ??= await _broadcastTrackMapClient.TryReadCurrentLayoutAsync(
                    metadata.TrackName, _liveContext?.TrackLengthMeters ?? 0);
                var track = _liveOfficialTrack is null
                    ? observedTrack
                    : LmuBroadcastTrackMapClient.FuseObservedRoadDetails(_liveOfficialTrack, observedTrack);
                await LoadSessionAsync(new TelemetrySession(1, metadata, samples, laps, track, [], []));
                // FinishAsync has flushed the draft. Only confirmed saves enter the library.
                LastSavedPath = string.Empty;
                StatusMessage = $"{diagnostic} {Diagnosis.Summary}";
            }
            else StatusMessage = "记录结束，但未收到新的 LMU 遥测样本。";
            ReviewError = "";
            IsEndModalVisible = samples.Length > 0;
            if (samples.Length == 0) CloseReview();
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Unable to finalize live LMU capture");
            StatusMessage = $"结束记录时发生错误：{exception.Message}";
        }
        finally
        {
            IsBusy = false;
            RefreshAll();
        }
    }

    private void ToggleReplay()
    {
        if (!CanControlPlayback())
        {
            IsPlaying = false;
            return;
        }
        IsPlaying = !IsPlaying;
        if (IsPlaying)
        {
            AnchorReplayClock(ReplayProgress);
            _lastReplayTelemetryTimestamp = 0;
            StartReplayClock();
        }
        else
        {
            StopReplayClock();
            _lastReplayTickTimestamp = 0;
            RefreshPlaybackSample(ReplayProgress);
        }
    }

    private void StepReplay(int direction)
    {
        if (ReplaySamples.Count <= 1) return;
        SetReplayProgress(ReplayProgress + direction / (double)(ReplaySamples.Count - 1));
    }

    private void SeekReplay(double seconds)
    {
        var duration = ActivePlaybackDurationSeconds();
        if (duration <= 0) return;
        SetReplayProgress(ReplayProgress + seconds / duration);
    }

    public void SeekReplayEvent(ReplayEventRow row)
    {
        if (ReplayDurationSeconds <= 0) return;
        if (IsPlaying) ToggleReplay();
        SetReplayProgress((row.SessionElapsedSeconds - ReplayStartSeconds) / ReplayDurationSeconds);
    }

    private void JumpToEvent(int direction)
    {
        if (ReplaySamples.Count <= 1 || ReplayEvents.Count == 0 || direction == 0) return;
        var start = ReplaySamples[0].SessionElapsedSeconds;
        var duration = ReplaySamples[^1].SessionElapsedSeconds - start;
        if (duration <= 0) return;
        var currentTime = start + ReplayProgress * duration;
        var target = direction < 0
            ? ReplayEvents.LastOrDefault(item => item.SessionElapsedSeconds < currentTime - 0.01)
            : ReplayEvents.FirstOrDefault(item => item.SessionElapsedSeconds > currentTime + 0.01);
        if (target is null) return;
        SetReplayProgress((target.SessionElapsedSeconds - start) / duration);
    }

    private void ReplayTick(object? sender, EventArgs e)
    {
        if (!IsPlaying || IsReplayScrubbing) return;
        if (e is not RenderingEventArgs rendering
            || !CanProcessReplayFrame(_lastReplayRenderingTime, rendering.RenderingTime)) return;
        _lastReplayRenderingTime = rendering.RenderingTime;
        if (!CanControlPlayback())
        {
            IsPlaying = false;
            StopReplayClock();
            _lastReplayTickTimestamp = 0;
            _lastReplayTelemetryTimestamp = 0;
            _resumeReplayAfterScrub = false;
            return;
        }

        var now = Stopwatch.GetTimestamp();
        if (_lastReplayTickTimestamp == 0) AnchorReplayClock(ReplayProgress);
        var elapsedSeconds = (now - _lastReplayTickTimestamp) / (double)Stopwatch.Frequency;
        if (!double.IsFinite(elapsedSeconds) || elapsedSeconds <= 0) return;
        var duration = ActivePlaybackDurationSeconds();
        if (!double.IsFinite(duration) || duration <= 0) return;

        var absoluteProgress = CalculateAbsoluteReplayProgress(_replayAnchorProgress, elapsedSeconds, PlaybackRate, duration);
        if (!double.IsFinite(absoluteProgress)) return;
        var next = absoluteProgress >= 1 ? absoluteProgress - Math.Floor(absoluteProgress) : Math.Max(0, absoluteProgress);
        if (!CanPublishReplayProgress(ReplayProgress, next, _lastReplayAbsoluteProgress, absoluteProgress)) return;
        _lastReplayAbsoluteProgress = absoluteProgress;
        SetReplayProgress(next, isClockUpdate: true);
    }

    private void SetReplayProgress(double value, bool isClockUpdate = false)
    {
        var wasInternalUpdate = _isInternalReplayProgressUpdate;
        var wasTickUpdate = _isReplayTickUpdate;
        _isInternalReplayProgressUpdate = true;
        _isReplayTickUpdate = isClockUpdate;
        try
        {
            ReplayProgress = value;
        }
        finally
        {
            _isInternalReplayProgressUpdate = wasInternalUpdate;
            _isReplayTickUpdate = wasTickUpdate;
        }
    }

    private static bool CanAcceptReplayProgressWrite(bool isPlaying, bool isScrubbing, bool isInternalUpdate) =>
        !isPlaying || isScrubbing || isInternalUpdate;

    private static double CalculateAbsoluteReplayProgress(
        double anchorProgress,
        double elapsedSeconds,
        double playbackRate,
        double durationSeconds) =>
        anchorProgress + elapsedSeconds * Math.Max(0, playbackRate) / durationSeconds;

    private static bool CanProcessReplayFrame(TimeSpan? previous, TimeSpan current) =>
        previous is null || current > previous.Value;

    private static bool CanPublishReplayProgress(
        double previous,
        double next,
        double previousAbsoluteProgress,
        double absoluteProgress) =>
        double.IsFinite(next)
        && double.IsFinite(previousAbsoluteProgress)
        && double.IsFinite(absoluteProgress)
        && absoluteProgress >= previousAbsoluteProgress
        && (next >= previous || Math.Floor(absoluteProgress) > Math.Floor(previousAbsoluteProgress));

    private void AnchorReplayClock(double progress)
    {
        _replayAnchorProgress = Math.Clamp(double.IsFinite(progress) ? progress : 0, 0, 1);
        _lastReplayAbsoluteProgress = _replayAnchorProgress;
        _lastReplayTickTimestamp = Stopwatch.GetTimestamp();
    }

    private void StartReplayClock()
    {
        if (_isReplayClockSubscribed) return;
        _lastReplayRenderingTime = null;
        CompositionTarget.Rendering += ReplayTick;
        _isReplayClockSubscribed = true;
    }

    private void StopReplayClock()
    {
        if (!_isReplayClockSubscribed) return;
        CompositionTarget.Rendering -= ReplayTick;
        _isReplayClockSubscribed = false;
        _lastReplayRenderingTime = null;
    }

    private bool CanUseReplayControls() => !_isInitializing && !IsBusy;

    private bool CanControlPlayback() => CanUseReplayControls() && !IsRecording
        && CurrentPage is PageKind.Realtime or PageKind.Replay or PageKind.Compare or PageKind.MultiLap
        && ActivePlaybackDurationSeconds() > 0;

    private double ActivePlaybackDurationSeconds() => CurrentPage switch
    {
        PageKind.Compare => LapComparison.IsAvailable
            && ComparisonCurrentPoints.Count > 1
            && ComparisonReferencePoints.Count > 1
                ? SelectedComparisonCurrentLap?.LapTimeSeconds ?? 0
                : 0,
        PageKind.MultiLap => SelectedMultiLapRow is { } row
            && MultiLapTraces.Any(trace => trace.TraceId == row.TraceId && trace.Points.Count > 1)
                ? row.LapTimeSeconds
                : 0,
        PageKind.Realtime or PageKind.Replay => ReplaySamples.Count > 1
            ? Math.Max(0, ReplaySamples[^1].SessionElapsedSeconds - ReplaySamples[0].SessionElapsedSeconds)
            : 0,
        _ => 0
    };

    private static TelemetrySample? SampleAtProgress(IReadOnlyList<TelemetrySample> samples, double progress)
    {
        if (samples.Count == 0) return null;
        if (samples.Count == 1) return samples[0];
        var normalized = Math.Clamp(double.IsFinite(progress) ? progress : 0, 0, 1);
        var start = samples[0].SessionElapsedSeconds;
        var end = samples[^1].SessionElapsedSeconds;
        if (end <= start) return samples[Math.Clamp((int)Math.Round(normalized * (samples.Count - 1)), 0, samples.Count - 1)];
        var target = start + normalized * (end - start);
        var low = 0;
        var high = samples.Count - 1;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (samples[middle].SessionElapsedSeconds < target) low = middle + 1;
            else high = middle;
        }
        if (low == 0) return samples[0];
        var before = samples[low - 1];
        var after = samples[low];
        var span = after.SessionElapsedSeconds - before.SessionElapsedSeconds;
        if (!double.IsFinite(span) || span <= 0) return before with { SessionElapsedSeconds = target };
        var fraction = Math.Clamp((target - before.SessionElapsedSeconds) / span, 0, 1);
        var capturedSpan = after.CapturedAtUtc - before.CapturedAtUtc;
        var period = Math.Min(0.25, (end - start) / (samples.Count - 1));
        if (TelemetryPathBuilder.IsMotionGap(span, double.Hypot(after.WorldPosition.X - before.WorldPosition.X,
            after.WorldPosition.Z - before.WorldPosition.Z), period))
        {
            var heldSample = fraction >= 0.999999 ? after : before;
            return heldSample with
            {
                CapturedAtUtc = before.CapturedAtUtc + TimeSpan.FromTicks((long)(capturedSpan.Ticks * fraction)),
                SessionElapsedSeconds = target
            };
        }
        var discreteSample = fraction >= 0.999999 ? after : before;
        return discreteSample with
        {
            CapturedAtUtc = before.CapturedAtUtc + TimeSpan.FromTicks((long)(capturedSpan.Ticks * fraction)),
            SessionElapsedSeconds = target,
            LapDistanceMeters = InterpolateDiscontinuous(before.LapDistanceMeters, after.LapDistanceMeters, fraction, 250),
            WorldPosition = InterpolateVector(before.WorldPosition, after.WorldPosition, fraction),
            LocalVelocity = InterpolateVector(before.LocalVelocity, after.LocalVelocity, fraction),
            LocalAcceleration = InterpolateVector(before.LocalAcceleration, after.LocalAcceleration, fraction),
            SpeedMetersPerSecond = Interpolate(before.SpeedMetersPerSecond, after.SpeedMetersPerSecond, fraction),
            EngineRpm = Interpolate(before.EngineRpm, after.EngineRpm, fraction),
            Throttle = Interpolate(before.Throttle, after.Throttle, fraction),
            Brake = Interpolate(before.Brake, after.Brake, fraction),
            Steering = Interpolate(before.Steering, after.Steering, fraction),
            Clutch = Interpolate(before.Clutch, after.Clutch, fraction),
            FuelLiters = Interpolate(before.FuelLiters, after.FuelLiters, fraction),
            BrakeBiasRear = Interpolate(before.BrakeBiasRear, after.BrakeBiasRear, fraction),
            ErsBatteryFraction = InterpolateDiscontinuous(before.ErsBatteryFraction, after.ErsBatteryFraction, fraction, 0.5),
            PathLateralMeters = InterpolateNullable(before.PathLateralMeters, after.PathLateralMeters, fraction),
            TrackEdgeMeters = InterpolateNullable(before.TrackEdgeMeters, after.TrackEdgeMeters, fraction),
            Environment = new EnvironmentSample(
                Interpolate(before.Environment.AmbientTemperatureCelsius, after.Environment.AmbientTemperatureCelsius, fraction),
                Interpolate(before.Environment.TrackTemperatureCelsius, after.Environment.TrackTemperatureCelsius, fraction),
                Interpolate(before.Environment.RainFraction, after.Environment.RainFraction, fraction),
                Interpolate(before.Environment.PathWetnessFraction, after.Environment.PathWetnessFraction, fraction),
                InterpolateVector(before.Environment.WindMetersPerSecond, after.Environment.WindMetersPerSecond, fraction),
                discreteSample.Environment.TrackGripLevel,
                Interpolate(before.Environment.CloudDarknessFraction, after.Environment.CloudDarknessFraction, fraction))
        };
    }

    private static double Interpolate(double before, double after, double fraction) =>
        double.IsFinite(before) && double.IsFinite(after) ? before + (after - before) * fraction
        : double.IsFinite(before) ? before : after;

    private static double InterpolateDiscontinuous(
        double before,
        double after,
        double fraction,
        double maximumStep) =>
        double.IsFinite(before) && double.IsFinite(after) && Math.Abs(after - before) <= maximumStep
            ? before + (after - before) * fraction
            : fraction < 1 ? before : after;

    private static double? InterpolateNullable(double? before, double? after, double fraction)
    {
        if (before is { } first && double.IsFinite(first) && after is { } second && double.IsFinite(second))
            return first + (second - first) * fraction;
        return before is { } validBefore && double.IsFinite(validBefore) ? validBefore
            : after is { } validAfter && double.IsFinite(validAfter) ? validAfter : null;
    }

    private static Vector3D InterpolateVector(Vector3D before, Vector3D after, double fraction) => new(
        Interpolate(before.X, after.X, fraction),
        Interpolate(before.Y, after.Y, fraction),
        Interpolate(before.Z, after.Z, fraction));

    private void OnReplayProgressChanged(double value)
    {
        if (!_isReplayTickUpdate && IsPlaying) AnchorReplayClock(value);
        OnPropertyChanged(nameof(ReplayElapsedText));

        if (CurrentPage is PageKind.Replay or PageKind.Realtime)
        {
            var now = Stopwatch.GetTimestamp();
            var refreshTelemetry = !IsPlaying || IsReplayScrubbing || _lastReplayTelemetryTimestamp == 0
                || now - _lastReplayTelemetryTimestamp >= Stopwatch.Frequency / 30
                || value is <= 0.001 or >= 0.999;
            if (refreshTelemetry)
            {
                _lastReplayTelemetryTimestamp = now;
                RefreshPlaybackSample(value);
            }
        }
        switch (CurrentPage)
        {
            case PageKind.Realtime:
                OnPropertyChanged(nameof(RealtimeTrackProgress));
                OnPropertyChanged(nameof(RealtimeFastestLapProgress));
                break;
            case PageKind.Replay:
                OnPropertyChanged(nameof(ReplayFastestLapProgress));
                break;
            case PageKind.Compare:
                NotifyComparisonPosition();
                break;
            case PageKind.MultiLap:
                OnPropertyChanged(nameof(MultiLapFastestLapProgress));
                break;
        }
    }

    private void RefreshPlaybackSample(double progress)
    {
        var playbackSamples = CurrentPage is PageKind.Replay or PageKind.Realtime ? ReplaySamples
            : Array.Empty<TelemetrySample>();
        if (playbackSamples.Count > 0) CurrentSample = SampleAtProgress(playbackSamples, progress);
    }

    private void AdvanceCameraResetToken() => CameraResetToken = CameraResetToken == int.MaxValue
        ? 0
        : CameraResetToken + 1;

    partial void OnCurrentSampleChanged(TelemetrySample? value)
    {
        RefreshTelemetry();
        OnPropertyChanged(nameof(RealtimeVehiclePoint));
        if (!IsRecording) return;
        OnPropertyChanged(nameof(RealtimeTrackProgress));
        OnPropertyChanged(nameof(RealtimeFastestLapProgress));
    }
    partial void OnCurrentPageChanged(PageKind value)
    {
        OnPropertyChanged(nameof(CurrentLapText));
        AdvanceCameraResetToken();
        if (value == PageKind.Compare) FocusCorner(SelectedCorner);
        if (value == PageKind.Coach) PreparePracticeView();
        if (!IsRecording && value is PageKind.Replay or PageKind.Realtime) RefreshPlaybackSample(ReplayProgress);
        if (!CanControlPlayback() && IsPlaying)
        {
            IsPlaying = false;
            StopReplayClock();
            _lastReplayTickTimestamp = 0;
            _lastReplayTelemetryTimestamp = 0;
        }
        else if (IsPlaying)
        {
            AnchorReplayClock(ReplayProgress);
        }
        ToggleReplayCommand.NotifyCanExecuteChanged();
        SeekReplayCommand.NotifyCanExecuteChanged();
    }
    partial void OnCurrentSessionChanged(TelemetrySession? value) => RefreshAll();
    partial void OnConnectionChanged(LmuConnectionStatus value) => RefreshAll();
    partial void OnIsRecordingChanged(bool value)
    {
        RefreshAll();
        RefreshCornerDetails();
    }
    partial void OnIsAxisPedalDisplayChanged(bool value)
    {
        OnPropertyChanged(nameof(IsClassicPedalDisplay));
        _preferences = _preferences with { UseAxisPedalDisplay = value };
        SavePreferences();
    }
    partial void OnUseThreeDimensionalMapsChanged(bool value)
    {
        OnPropertyChanged(nameof(UseTwoDimensionalMaps));
        _preferences = _preferences with { UseThreeDimensionalMaps = value };
        SavePreferences();
    }
    partial void OnIsBusyChanged(bool value)
    {
        RefreshCommands();
        OnPropertyChanged(nameof(CanReport));
    }
    partial void OnIsReplayScrubbingChanged(bool value)
    {
        if (value)
        {
            _resumeReplayAfterScrub = IsPlaying && _isReplayClockSubscribed;
            if (_resumeReplayAfterScrub) StopReplayClock();
            return;
        }

        if (_resumeReplayAfterScrub && IsPlaying && CanControlPlayback())
        {
            AnchorReplayClock(ReplayProgress);
            StartReplayClock();
        }
        _resumeReplayAfterScrub = false;
    }
    partial void OnPlaybackRateChanged(double value)
    {
        if (IsPlaying) AnchorReplayClock(ReplayProgress);
        OnPropertyChanged(nameof(PlaybackRateText));
    }
    partial void OnRecoverableSessionCountChanged(int value) => RecoverLatestCommand.NotifyCanExecuteChanged();
    partial void OnSelectedCornerChanged(CornerAnalysisResult? value)
    {
        OnPropertyChanged(nameof(SelectedCornerTrackPoints));
        OnPropertyChanged(nameof(SelectedCornerTitle));
        OnPropertyChanged(nameof(SelectedCornerLossText));
        OnPropertyChanged(nameof(SelectedCornerSpeedText));
        RefreshCornerDetails();
        FocusCorner(value);
    }
    partial void OnSelectedReplayLapChanged(LapRecord? value)
    {
        PrepareReplay(value);
        AdvanceCameraResetToken();
        OnPropertyChanged(nameof(ReplayFastestLapProgress));
    }
    partial void OnSelectedMultiLapRowChanged(MultiLapRow? value)
    {
        OnPropertyChanged(nameof(SelectedMultiLapTraceId));
        OnPropertyChanged(nameof(MultiLapFastestLapProgress));
        if (CurrentPage == PageKind.MultiLap)
        {
            SetReplayProgress(0);
            if (IsPlaying) AnchorReplayClock(0);
            AdvanceCameraResetToken();
        }
        ToggleReplayCommand.NotifyCanExecuteChanged();
        SeekReplayCommand.NotifyCanExecuteChanged();
    }
    partial void OnSelectedComparisonCurrentLapChanged(LapRecord? value)
    {
        OnPropertyChanged(nameof(CurrentLapText));
        RefreshSelectedComparison();
        AdvanceCameraResetToken();
    }
    partial void OnSelectedComparisonReferenceLapChanged(LapRecord? value)
    {
        RefreshSelectedComparison();
        AdvanceCameraResetToken();
    }
    partial void OnLibrarySearchTextChanged(string value) => ApplyLibraryFilters();
    partial void OnSelectedLibraryTrackFilterChanged(string value) => ApplyLibraryFilters();
    partial void OnSelectedLibraryVehicleFilterChanged(string value) => ApplyLibraryFilters();
    partial void OnSelectedLibraryTimeFilterChanged(string value) => ApplyLibraryFilters();
    partial void OnSelectedLibrarySessionFilterChanged(string value) => ApplyLibraryFilters();
    partial void OnSelectedLibraryValidityFilterChanged(string value) => ApplyLibraryFilters();
    partial void OnFilteredStoredSessionsChanged(ObservableCollection<StoredSessionInfo> value) => OnPropertyChanged(nameof(FilteredStoredSessionCountText));
    partial void OnSelectedStoredSessionChanged(StoredSessionInfo? value)
    {
        OpenSelectedSessionCommand.NotifyCanExecuteChanged();
        ExportSelectedSessionCommand.NotifyCanExecuteChanged();
        DeleteSelectedSessionCommand.NotifyCanExecuteChanged();
        RefreshLibraryCommand.NotifyCanExecuteChanged();
    }
    partial void OnSettingsSectionChanged(string value)
    {
        OnPropertyChanged(nameof(IsTrackSettingsVisible));
        OnPropertyChanged(nameof(IsConnectionSettingsVisible));
        OnPropertyChanged(nameof(IsDisplaySettingsVisible));
        OnPropertyChanged(nameof(IsStorageSettingsVisible));
        OnPropertyChanged(nameof(IsAboutSettingsVisible));
        OnPropertyChanged(nameof(StoredSessionCount));
        OnPropertyChanged(nameof(StorageSizeText));
    }
    partial void OnLapComparisonChanged(LapComparisonResult value)
    {
        OnPropertyChanged(nameof(ComparisonQualityText));
        OnPropertyChanged(nameof(ComparisonQualityDetail));
        OnPropertyChanged(nameof(ComparisonCurrentLabel));
        OnPropertyChanged(nameof(ComparisonReferenceLabel));
        OnPropertyChanged(nameof(LapDeltaText));
        OnPropertyChanged(nameof(Sector1DeltaText));
        OnPropertyChanged(nameof(Sector2DeltaText));
        OnPropertyChanged(nameof(Sector3DeltaText));
        OnPropertyChanged(nameof(Sector1CurrentText));
        OnPropertyChanged(nameof(Sector1ReferenceText));
        OnPropertyChanged(nameof(Sector2CurrentText));
        OnPropertyChanged(nameof(Sector2ReferenceText));
        OnPropertyChanged(nameof(Sector3CurrentText));
        OnPropertyChanged(nameof(Sector3ReferenceText));
        OnPropertyChanged(nameof(ComparisonCurrentPoints));
        OnPropertyChanged(nameof(ComparisonReferencePoints));
        OnPropertyChanged(nameof(ComparisonCurrentSamples));
        OnPropertyChanged(nameof(ComparisonReferenceSamples));
        NotifyComparisonPosition();
        OnPropertyChanged(nameof(ComparisonReplayTotalText));
        OnPropertyChanged(nameof(ComparisonMaxSpeedText));
        ToggleReplayCommand.NotifyCanExecuteChanged();
        SeekReplayCommand.NotifyCanExecuteChanged();
    }

    public void SaveRealtimeTrackPanelRatio(double ratio)
    {
        _preferences = _preferences with { RealtimeTrackPanelRatio = Math.Clamp(ratio, 0.28, 0.72) };
        OnPropertyChanged(nameof(RealtimeTrackPanelRatio));
        SavePreferences();
    }

    public void SaveReplayTrackPanelRatio(double ratio)
    {
        _preferences = _preferences with { ReplayTrackPanelRatio = Math.Clamp(ratio, 0.28, 0.72) };
        OnPropertyChanged(nameof(ReplayTrackPanelRatio));
        SavePreferences();
    }

    public void SetLmuInstallationPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        var normalizedPath = Path.GetFullPath(path.Trim());
        _preferences = _preferences with { LmuInstallationPath = normalizedPath };
        SavePreferences();
        Connection = _probe.Probe(normalizedPath);
        StatusMessage = Connection.Diagnostic;
    }

    public void SetLanguage(string language)
    {
        var normalized = LanguagePackRegistry.Resolve(language).LanguageCode;
        if (LocalizationManager.CurrentLanguage == normalized) return;

        _preferences = _preferences with { Language = normalized };
        LocalizationManager.SetLanguage(normalized);
        OnPropertyChanged(nameof(IsChineseLanguage));
        OnPropertyChanged(nameof(IsEnglishLanguage));
        OnPropertyChanged(nameof(IsGermanLanguage));
        OnPropertyChanged(nameof(SelectedLanguage));
        RefreshLayoutChoices(SelectedLayout?.Name);
        RefreshCornerDetails();
        RefreshPracticeLabels();
        OnPropertyChanged(nameof(GarageStatus));
        ShowRuns(SelectedRun?.Run.Number);
        RefreshAll();
        SavePreferences();
    }

    internal bool IsCapturingScreenshots { get; set; }

    private void SavePreferences()
    {
        if (IsCapturingScreenshots) return;
        try
        {
            _preferencesStore.Save(_preferences);
        }
        catch (IOException exception)
        {
            Log.Warning(exception, "Unable to save display preferences");
        }
        catch (UnauthorizedAccessException exception)
        {
            Log.Warning(exception, "Unable to save display preferences");
        }
    }

    private bool _checkingConnection;

    private async void ConnectionTick(object? sender, EventArgs e)
    {
        if (IsRecording)
        {
            if (_captureException is null && Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastLiveTimestamp)) > TimeSpan.FromSeconds(2))
            {
                StatusMessage = "LMU_Data 已连接，但遥测暂未推进；请确认游戏未暂停且车辆已进入可驾驶状态。";
            }
            return;
        }
        if (IsBusy || _checkingConnection) return;
        _checkingConnection = true;
        try
        {
            // Reading three headers and looking up the game process must
            // never block a replay frame. Ignore stale results after a switch.
            var initial = Connection;
            var updated = await Task.Run(() => _probe.Probe(initial.InstallationPath));
            if (IsBusy || IsRecording || !_connectionTimer.IsEnabled ||
                !ReferenceEquals(initial, Connection) || updated == initial) return;
            Connection = updated;
            StatusMessage = updated.Diagnostic;
        }
        catch (Exception exception)
        {
            Log.Debug(exception, "Periodic LMU connection probe failed");
        }
        finally { _checkingConnection = false; }
    }

    private void CompleteLiveLap(TelemetrySample nextLapSample, LmuSessionContext? context)
    {
        if (_liveTrackPoints.Count > 20)
        {
            _completedLiveTrackPoints = _liveTrackPoints.ToArray();
        }
        _liveTrackPoints.Clear();
        _liveTrackPointsSnapshot = [];
        _liveCurrentTraceSnapshot = [];
        _liveTrackLapNumber = nextLapSample.LapNumber;
        _currentLapStartedAtSeconds = context?.LapStartElapsedSeconds > 0
            ? context.LapStartElapsedSeconds
            : nextLapSample.SessionElapsedSeconds;
    }

    private async Task PrepareLiveRoadAsync(TrackDefinition basis, IReadOnlyList<TelemetrySample> samples, IReadOnlyList<LapRecord> laps)
    {
        try
        {
            if (CurrentSession is not { } current) return;
            var external = UseExternalRoads;
            var view = await Task.Run(() =>
            {
                var aligned = TrackTimingLine.Align(basis, samples, laps);
                var input = RoadLearning.Capture(current with { Track = aligned, Samples = samples, Laps = laps });
                return _roads.Compose(new RoadRecord(aligned, input), external);
            });
            if (!IsRecording || !ReferenceEquals(laps, _liveLaps)) return;
            _liveRoadView = view;
            _completedLiveRoadPoints = view.Points;
            OnPropertyChanged(nameof(RealtimeScenery));
            OnPropertyChanged(nameof(RealtimeRoadPoints));
            OnPropertyChanged(nameof(RealtimeRoadStatusText));
        }
        catch (Exception ex)
        {
            // A failed background preview must never interrupt the recorder.
            Log.Warning(ex, "Could not refresh the live road preview");
        }
    }

    private SessionMetadata CreateLiveMetadata(
        LmuSessionContext? context,
        DateTimeOffset startedAtUtc,
        DateTimeOffset endedAtUtc,
        bool isComplete,
        string diagnostic,
        Guid? sessionId = null) => new(
            1,
            sessionId ?? Guid.NewGuid(),
            string.IsNullOrWhiteSpace(context?.TrackName) ? "Unknown track" : context.TrackName,
            string.IsNullOrWhiteSpace(context?.TrackName) ? "Unknown layout" : context.TrackName,
            string.IsNullOrWhiteSpace(context?.VehicleName) ? "Unknown vehicle" : context.VehicleName,
            context?.VehicleClass ?? string.Empty,
            context?.SessionType ?? "Unknown session",
            startedAtUtc,
            endedAtUtc,
            TelemetryDataSource.LmuSharedMemory,
            "LMU_Data",
            null,
            Connection.HeaderSha256,
            isComplete,
            diagnostic,
            null);

    private async Task LoadSessionAsync(TelemetrySession session, string? sourcePath = null)
    {
        var results = Path.Combine(Connection.InstallationPath, "UserData", "Log", "Results");
        // Only publish the completed pair on the dispatcher. The raw aligned route stays
        // in the session for exports and package saves, separate from the display surface.
        var external = UseExternalRoads;
        var targets = _baselineFindings;
        var (normalized, record, view, diagnosis, candidates, comparison, zones, practice, overview, setup, cadence, fuel, runs, notes) = await Task.Run(() =>
        {
            var indexed = session with { Samples = LapSampleSelector.IndexForReview(session.Samples) };
            var prepared = _sessionAnalysisEngine.Prepare(indexed, results);
            var rec = _roads.Resolve(prepared, sourcePath, results);
            var reviewed = prepared with { Track = rec.Basis };
            var info = _recommendationEngine.Diagnose(reviewed, GarageStore.Load(reviewed));
            var rows = BuildTrialSamples(reviewed, info, targets);
            var pair = _sessionAnalysisEngine.Compare(reviewed);
            var measured = _sessionAnalysisEngine.AnalyzeCorners(reviewed, pair);
            var mesh = _roads.Compose(rec, external);
            var snapshot = SetupSnapshotProbe.FromSession(reviewed);
            return (reviewed with { Recommendations = info.Recommendations }, rec, mesh,
                info, rows, pair, measured, PracticeReview.Build(reviewed, info, pair, measured, mesh.Points),
                BuildOverview(reviewed.Laps, reviewed.Samples, reviewed.Track, snapshot), snapshot,
                TelemetryCadence.Measure(reviewed.Samples), CalculateFuelPerLap(reviewed.Samples, reviewed.Laps),
                PitHistory.Build(reviewed), SetupNotes.Load(_repository.RootDirectory, reviewed.Metadata));
        });
        _activeRoad = record;
        _roadView = view;
        _reviewBasis = normalized.Track;
        _reviewRoad = view.Points;
        UpdateRate(cadence);
        CurrentSession = normalized;
        PublishSetup(diagnosis, candidates);
        _runs = runs;
        _runNotes = notes;
        ShowRuns();
        _fuelPerLap = fuel;
        CurrentSample = normalized.Samples.LastOrDefault();
        SetupSnapshot = setup;
        PublishOverview(overview);
        _suppressComparisonSelection = true;
        SelectedComparisonCurrentLap = comparison.CurrentLap;
        SelectedComparisonReferenceLap = comparison.ReferenceLap;
        _suppressComparisonSelection = false;
        LapComparison = comparison;
        RefreshComparisonSamples();
        SelectedCorner = null;
        RefreshCorners(zones);
        PublishPractice(practice);
        OnPropertyChanged(nameof(ReplayableLaps));
        OnPropertyChanged(nameof(ComparisonLaps));
        var replayLap = comparison.CurrentLap ?? ReplayableLaps.LastOrDefault(l => l.IsValid) ?? ReplayableLaps.LastOrDefault();
        var replaySelectionChanged = !EqualityComparer<LapRecord?>.Default.Equals(SelectedReplayLap, replayLap);
        SelectedReplayLap = replayLap;
        if (!replaySelectionChanged) PrepareReplay(replayLap);
        FocusCorner(SelectedCorner);
        RefreshLayoutChoices(record.Basis.Name);
    }

    private void PrepareReplay(LapRecord? lap)
    {
        if (CurrentSession is null)
        {
            _replaySamples = [];
            _replayTrackPoints = [];
            _replayEvents = [];
        }
        else
        {
            var series = lap is null ? null : SessionAnalysisEngine.AlignLap(CurrentSession, lap);
            var selectedSamples = series?.Samples ?? CurrentSession.Samples;
            _replaySamples = NormalizePlaybackSamples(selectedSamples);
            _replayTrackPoints = BuildReplayPath(_replaySamples);
            _replayEvents = (lap is null ? CurrentSession.Events : CurrentSession.Events.Where(item =>
                item.LapNumber == lap.LapNumber
                && item.SessionElapsedSeconds >= lap.StartedAtSeconds - 0.01
                && item.SessionElapsedSeconds <= lap.EndedAtSeconds + 0.01)
                .Select(item => item with { LapDistanceMeters = series!.DistanceAt(
                    item.SessionElapsedSeconds - (lap.Timing?.StartSeconds ?? lap.StartedAtSeconds)) }).ToArray())
                .OrderBy(item => item.SessionElapsedSeconds)
                .ToArray();
        }
        SetReplayProgress(0);
        if (IsPlaying) AnchorReplayClock(0);
        CurrentSample = _replaySamples.FirstOrDefault();
        OnPropertyChanged(nameof(ReplaySamples));
        OnPropertyChanged(nameof(PedalTraceSamples));
        OnPropertyChanged(nameof(ReplayTrackPoints));
        OnPropertyChanged(nameof(HomeTrackPoints));
        OnPropertyChanged(nameof(RealtimeTrackPoints));
        OnPropertyChanged(nameof(RealtimeTrackProgress));
        OnPropertyChanged(nameof(RealtimeFastestLapProgress));
        OnPropertyChanged(nameof(ReplayEvents));
        OnPropertyChanged(nameof(ReplayEventRows));
        OnPropertyChanged(nameof(ReplayLapText));
        OnPropertyChanged(nameof(ReplayElapsedText));
        OnPropertyChanged(nameof(ReplayTotalText));
        OnPropertyChanged(nameof(ReplayStartSeconds));
        OnPropertyChanged(nameof(ReplayDurationSeconds));
        OnPropertyChanged(nameof(Sector1TimeText));
        OnPropertyChanged(nameof(Sector2TimeText));
        OnPropertyChanged(nameof(Sector3TimeText));
        OnPropertyChanged(nameof(BestDeltaText));
        RefreshCommands();
    }

    private static IReadOnlyList<TelemetrySample> NormalizePlaybackSamples(IEnumerable<TelemetrySample> source) =>
        source.Where(sample => double.IsFinite(sample.SessionElapsedSeconds))
            .OrderBy(sample => sample.SessionElapsedSeconds)
            .ThenBy(sample => sample.Sequence)
            .ToArray();

    private static IReadOnlyList<TrackPoint> BuildReplayPath(IReadOnlyList<TelemetrySample> samples) =>
        TelemetryPathBuilder.BuildActualPath(samples);

    private static TrackPoint BuildLivePathPoint(TelemetrySample sample, TrackPoint? previous)
    {
        var point = TrackPoint.FromSample(sample);
        if (TelemetryPathBuilder.HasReliableTrackCoordinate(sample)) return point;

        var distance = previous?.DistanceMeters ?? 0;
        if (previous is not null)
        {
            var deltaX = point.X - previous.X;
            var deltaY = point.Y - previous.Y;
            var step = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
            if (double.IsFinite(step)) distance += step;
        }
        return point with
        {
            DistanceMeters = Math.Max(0, distance),
            PathLateralMeters = null,
            TrackEdgeMeters = null,
            HasLeftCurb = false,
            HasRightCurb = false,
            LeftTrackEdgeMeters = null,
            RightTrackEdgeMeters = null
        };
    }

    private void RefreshSelectedComparison()
    {
        if (_suppressComparisonSelection || CurrentSession is null) return;
        LapComparison = _sessionAnalysisEngine.Compare(CurrentSession, SelectedComparisonCurrentLap, SelectedComparisonReferenceLap);
        RefreshComparisonSamples();
        RefreshCorners();
        ToggleReplayCommand.NotifyCanExecuteChanged();
        SeekReplayCommand.NotifyCanExecuteChanged();
    }

    private void RefreshComparisonSamples()
    {
        _comparisonCurrentSamples = LapComparison.CurrentSeries?.Samples ?? [];
        _comparisonReferenceSamples = LapComparison.ReferenceSeries?.Samples ?? [];
        OnPropertyChanged(nameof(ComparisonMaxSpeedText));
        OnPropertyChanged(nameof(ComparisonCurrentSamples));
        OnPropertyChanged(nameof(ComparisonReferenceSamples));
    }

    private void SwapComparisonLaps()
    {
        if (SelectedComparisonCurrentLap is null || SelectedComparisonReferenceLap is null) return;
        var distance = ComparisonDistanceMeters;
        var sameDistance = CompareAtSameDistance;
        var current = SelectedComparisonCurrentLap;
        _suppressComparisonSelection = true;
        SelectedComparisonCurrentLap = SelectedComparisonReferenceLap;
        SelectedComparisonReferenceLap = current;
        _suppressComparisonSelection = false;
        RefreshSelectedComparison();
        CompareAtSameDistance = sameDistance;
        SeekComparisonDistance(distance);
    }

    private sealed record OverviewData(IReadOnlyList<LapRecord> Complete, LapRecord? Best,
        IReadOnlyList<MultiLapRow> Rows, IReadOnlyList<LapTrace> Traces);

    // This work scales with an entire stint. Only immutable results are sent
    // to WPF, both during a recording and while opening a previous one.
    private static OverviewData BuildOverview(IReadOnlyList<LapRecord> source, IReadOnlyList<TelemetrySample> samples,
        TrackDefinition track, SetupSnapshot setup, double liveLength = 0)
    {
        var laps = source.ToArray();
        var trackLength = ResolveTrackLength(samples, track, liveLength);
        var complete = SessionAnalysisEngine.SelectTrackCompleteLaps(laps, samples, trackLength);
        var trackCompleteSet = complete.ToHashSet();
        var bestLap = complete.Where(lap => lap.IsValid).MinBy(lap => lap.LapTimeSeconds);
        var bestTime = bestLap?.LapTimeSeconds;
        var rows = new List<MultiLapRow>(laps.Length);
        var traces = new List<LapTrace>(laps.Length);

        for (var traceId = 0; traceId < laps.Length; traceId++)
        {
            var lap = laps[traceId];
            var lapSamples = LapSampleSelector.Select(samples, lap)
                .OrderBy(sample => sample.SessionElapsedSeconds)
                .ToArray();
            var sectors = CalculateSectorOverview(lapSamples, lap);
            var lastSample = lapSamples.LastOrDefault();
            var isTrackComplete = trackCompleteSet.Contains(lap);
            var isDisplayComplete = lap.IsComplete && isTrackComplete;
            var isDisplayValid = isDisplayComplete && lap.IsValid;
            double? delta = bestTime is null || lap.LapTimeSeconds <= 0 || !isDisplayValid
                ? null : lap.LapTimeSeconds - bestTime.Value;
            var validityText = !isDisplayComplete ? "— 片段" : isDisplayValid ? "✓ 有效" : $"× {lap.StatusText}";
            var validityColor = !isDisplayComplete ? "#F5B942" : isDisplayValid ? "#20C76F" : "#F04444";
            rows.Add(new MultiLapRow(
                traceId,
                lap.LapNumber,
                lap.LapTimeSeconds,
                lap.LapTimeSeconds > 0 ? FormatTime(lap.LapTimeSeconds) : "--:--.---",
                delta is null ? "--" : Math.Abs(delta.Value) < 0.0005 ? "BEST" : $"{delta.Value:+0.000;-0.000;0.000}",
                delta is null || delta.Value <= 0.0005 ? "#20C76F" : "#F04444",
                SectorSpeedText(sectors[0].AverageSpeedKph),
                SectorSpeedText(sectors[1].AverageSpeedKph),
                SectorSpeedText(sectors[2].AverageSpeedKph),
                sectors[0].Seconds,
                sectors[1].Seconds,
                sectors[2].Seconds,
                isDisplayValid,
                isDisplayComplete,
                validityText,
                validityColor,
                ResolveTireText(lastSample, setup),
                lastSample is null ? "--" : $"{lastSample.FuelLiters:F1} L",
                WeatherText(lastSample?.Environment),
                lastSample is null ? "--" : $"{lastSample.Environment.AmbientTemperatureCelsius:F1}°",
                lastSample is null ? "--" : $"{lastSample.Environment.TrackTemperatureCelsius:F1}°"));

            var lapPoints = SessionAnalysisEngine.BuildLapPoints(lapSamples, trackLength);
            if (lapPoints.Count > 1)
            {
                var stride = Math.Max(1, lapPoints.Count / 800);
                var points = lapPoints.Where((_, index) => index % stride == 0 || index == lapPoints.Count - 1)
                    .ToArray();
                traces.Add(new LapTrace(traceId, lap.LapNumber, isDisplayValid, isDisplayComplete, lap == bestLap, points));
            }
        }

        return new(complete, bestLap, rows, traces);
    }

    private void PublishOverview(OverviewData data)
    {
        var (complete, bestLap, rows, traces) = data;
        _trackCompleteLaps = complete;
        _fastestCompleteLap = bestLap;
        var selectedTraceId = SelectedMultiLapRow?.TraceId;
        _multiLapRows = rows;
        _multiLapTraces = traces;
        _fastestLapPoints = traces.FirstOrDefault(trace => trace.IsBest)?.Points ?? [];
        _lapHistogramBars = BuildLapHistogram(rows);
        SelectedMultiLapRow = rows.FirstOrDefault(row => row.TraceId == selectedTraceId)
            ?? rows.FirstOrDefault(row => bestLap is not null
                && row.LapNumber == bestLap.LapNumber
                && Math.Abs(row.LapTimeSeconds - bestLap.LapTimeSeconds) < 0.001)
            ?? rows.LastOrDefault(row => row.IsComplete)
            ?? rows.LastOrDefault();
        OnPropertyChanged(nameof(MultiLapRows));
        OnPropertyChanged(nameof(MultiLapTraces));
        OnPropertyChanged(nameof(FastestLapPoints));
        OnPropertyChanged(nameof(ReplayableLaps));
        OnPropertyChanged(nameof(ComparisonLaps));
        OnPropertyChanged(nameof(RealtimeFastestLapProgress));
        OnPropertyChanged(nameof(ReplayFastestLapProgress));
        OnPropertyChanged(nameof(MultiLapFastestLapProgress));
        OnPropertyChanged(nameof(LapHistogramBars));
        OnPropertyChanged(nameof(CompleteLapCount));
        OnPropertyChanged(nameof(ValidCompleteLapCount));
        OnPropertyChanged(nameof(TotalOverviewLapCount));
        OnPropertyChanged(nameof(BestLapTimeText));
        OnPropertyChanged(nameof(LapSpreadText));
        OnPropertyChanged(nameof(AverageLapTimeText));
        OnPropertyChanged(nameof(TheoreticalBestLapText));
        OnPropertyChanged(nameof(ValidLapRatioText));
        OnPropertyChanged(nameof(AllLapCountText));
        OnPropertyChanged(nameof(ValidLapCountText));
        OnPropertyChanged(nameof(InvalidLapCountText));
    }

    private static double ResolveTrackLength(IReadOnlyList<TelemetrySample> samples, TrackDefinition track, double liveLength)
    {
        var sessionLength = track.CenterLine.Count > 1 ? track.CenterLine.Max(point => point.DistanceMeters) : 0;
        var sampledLength = samples.Count > 0 ? samples.Max(sample => sample.LapDistanceMeters) : 0;
        return Math.Max(1, Math.Max(Math.Max(sessionLength, liveLength), sampledLength));
    }

    private static SectorOverview[] CalculateSectorOverview(IReadOnlyList<TelemetrySample> samples, LapRecord lap)
    {
        var times = LapTimingResolver.FromTelemetry(lap, samples).Timing?.Splits ?? [null, null, null];
        return Enumerable.Range(0, 3).Select(i =>
        {
            var average = samples.Where(s => s.CurrentSector == i)
                .Select(s => s.SpeedMetersPerSecond * 3.6).Where(v => double.IsFinite(v) && v >= 0)
                .DefaultIfEmpty().Average();
            return new SectorOverview(times[i] ?? 0, average);
        }).ToArray();
    }

    private IReadOnlyList<LapHistogramBar> BuildLapHistogram(IReadOnlyList<MultiLapRow> rows)
    {
        const int binCount = 14;
        var times = rows.Where(row => row.IsComplete && row.IsValid && row.LapTimeSeconds > 0)
            .Select(row => row.LapTimeSeconds).ToArray();
        if (times.Length == 0) return Enumerable.Range(0, binCount)
            .Select(_ => new LapHistogramBar(5, "#172638", "暂无完整有效圈")).ToArray();

        var min = times.Min();
        var max = times.Max();
        var spread = Math.Max(0.2, max - min);
        var padding = spread * 0.12;
        var lower = min - padding;
        var upper = max + padding;
        var width = Math.Max(0.001, (upper - lower) / binCount);
        var counts = new int[binCount];
        foreach (var time in times)
        {
            var index = Math.Clamp((int)((time - lower) / width), 0, binCount - 1);
            counts[index]++;
        }
        var peak = Math.Max(1, counts.Max());
        return counts.Select((count, index) => new LapHistogramBar(
            count == 0 ? 5 : 12 + 54d * count / peak,
            count == 0 ? "#172638" : "#2B8CFF",
            $"{FormatTime(lower + (index + 0.5) * width)} · {count} 圈")).ToArray();
    }

    private static string ResolveTireText(TelemetrySample? sample, SetupSnapshot setup)
    {
        var front = sample?.FrontTireCompound?.Trim() ?? string.Empty;
        var rear = sample?.RearTireCompound?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(front) || !string.IsNullOrWhiteSpace(rear))
        {
            if (string.Equals(front, rear, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(rear))
                return NormalizeCompound(front);
            if (string.IsNullOrWhiteSpace(front)) return NormalizeCompound(rear);
            return $"前 {NormalizeCompound(front)} / 后 {NormalizeCompound(rear)}";
        }

        var setupCompound = setup.Values.FirstOrDefault(value => value.Available
            && value.Key.Contains("TIRE", StringComparison.OrdinalIgnoreCase)
            && value.Key.Contains("COMPOUND", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(value.DisplayValue));
        if (setupCompound is not null) return NormalizeCompound(setupCompound.DisplayValue);

        return "配方未知";
    }

    private static string NormalizeCompound(string value)
    {
        var compact = value.Trim();
        if (compact.Contains("soft", StringComparison.OrdinalIgnoreCase) || compact.Contains('软')) return "红胎 · 软胎";
        if (compact.Contains("medium", StringComparison.OrdinalIgnoreCase) || compact.Contains("中性", StringComparison.OrdinalIgnoreCase)) return "黄胎 · 中性胎";
        if (compact.Contains("hard", StringComparison.OrdinalIgnoreCase) || compact.Contains('硬')) return "白胎 · 硬胎";
        if (compact.Contains("wet", StringComparison.OrdinalIgnoreCase) || compact.Contains("rain", StringComparison.OrdinalIgnoreCase) || compact.Contains('雨')) return "蓝胎 · 雨胎";
        return string.IsNullOrWhiteSpace(compact) ? "配方未知" : compact;
    }

    private string ResolveTireAccent(TelemetrySample? sample)
    {
        var front = sample?.FrontTireCompound?.Trim() ?? string.Empty;
        var rear = sample?.RearTireCompound?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(front) && !string.IsNullOrWhiteSpace(rear)
            && !string.Equals(NormalizeCompound(front), NormalizeCompound(rear), StringComparison.OrdinalIgnoreCase)) return "#7B8794";
        var compound = !string.IsNullOrWhiteSpace(front) ? front : !string.IsNullOrWhiteSpace(rear) ? rear : ResolveTireText(sample, SetupSnapshot);
        if (compound.Contains("soft", StringComparison.OrdinalIgnoreCase) || compound.Contains('软') || compound.Contains("红胎", StringComparison.Ordinal)) return "#F04444";
        if (compound.Contains("medium", StringComparison.OrdinalIgnoreCase) || compound.Contains("中性", StringComparison.OrdinalIgnoreCase) || compound.Contains("黄胎", StringComparison.Ordinal)) return "#F2C94C";
        if (compound.Contains("hard", StringComparison.OrdinalIgnoreCase) || compound.Contains('硬') || compound.Contains("白胎", StringComparison.Ordinal)) return "#E9EEF5";
        if (compound.Contains("wet", StringComparison.OrdinalIgnoreCase) || compound.Contains("rain", StringComparison.OrdinalIgnoreCase) || compound.Contains('雨')) return "#3296FF";
        return "#7B8794";
    }

    private static string WeatherText(EnvironmentSample? environment, string? metadataWeather = null)
    {
        if (environment is null) return "--";
        if (double.IsFinite(environment.RainFraction) && environment.RainFraction >= 0.67) return "大雨";
        if (double.IsFinite(environment.RainFraction) && environment.RainFraction >= 0.34) return "中雨";
        if (double.IsFinite(environment.RainFraction) && environment.RainFraction >= 0.05) return "小雨";
        if (!string.IsNullOrWhiteSpace(metadataWeather)
            && (metadataWeather.Contains('雨') || metadataWeather.Contains("rain", StringComparison.OrdinalIgnoreCase))) return "雨天";
        return (double.IsFinite(environment.CloudDarknessFraction) && environment.CloudDarknessFraction >= 0.35)
            || (!string.IsNullOrWhiteSpace(metadataWeather)
                && (metadataWeather.Contains('云') || metadataWeather.Contains('阴') || metadataWeather.Contains("cloud", StringComparison.OrdinalIgnoreCase)))
            ? "阴天" : "晴天";
    }

    private static string WeatherIcon(EnvironmentSample? environment, string? metadataWeather)
    {
        if (environment is null) return "--";
        if (double.IsFinite(environment.RainFraction) && environment.RainFraction >= 0.05)
        {
            var count = environment.RainFraction >= 0.67 ? 3 : environment.RainFraction >= 0.34 ? 2 : 1;
            return string.Concat(Enumerable.Repeat("💧", count));
        }
        if (!string.IsNullOrWhiteSpace(metadataWeather)
            && (metadataWeather.Contains('雨') || metadataWeather.Contains("rain", StringComparison.OrdinalIgnoreCase))) return "💧";
        if ((double.IsFinite(environment.CloudDarknessFraction) && environment.CloudDarknessFraction >= 0.35)
            || (!string.IsNullOrWhiteSpace(metadataWeather)
                && (metadataWeather.Contains('云') || metadataWeather.Contains('阴') || metadataWeather.Contains("cloud", StringComparison.OrdinalIgnoreCase)))) return "☁";
        return "☀";
    }

    private static string LocalizeSessionType(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "--";
        var compact = value.Trim();
        if (compact.Contains("练习", StringComparison.Ordinal) || compact.Contains("排位", StringComparison.Ordinal)
            || compact.Contains("正赛", StringComparison.Ordinal) || compact.Contains("热身", StringComparison.Ordinal)
            || compact.Contains("测试", StringComparison.Ordinal)) return compact;
        var suffix = new string(compact.Where(char.IsDigit).ToArray());
        var numberedSuffix = string.IsNullOrWhiteSpace(suffix) ? string.Empty : $" {suffix}";
        if (compact.Contains("practice", StringComparison.OrdinalIgnoreCase)) return $"练习赛{numberedSuffix}";
        if (compact.Contains("qual", StringComparison.OrdinalIgnoreCase)) return $"排位赛{numberedSuffix}";
        if (compact.Contains("race", StringComparison.OrdinalIgnoreCase)) return $"正赛{numberedSuffix}";
        if (compact.Contains("warm", StringComparison.OrdinalIgnoreCase)) return "热身赛";
        if (compact.Contains("test", StringComparison.OrdinalIgnoreCase)) return "测试日";
        return compact;
    }

    private static string SectorSpeedText(double speedKph) => speedKph > 0 ? $"{speedKph:F0} km/h" : "--";

    private static double SynchronizedLapProgress(double sourceProgress, double? sourceLapTime, double? targetLapTime)
    {
        var normalized = Math.Clamp(double.IsFinite(sourceProgress) ? sourceProgress : 0, 0, 1);
        if (sourceLapTime is not > 0 || targetLapTime is not > 0) return normalized;
        return Math.Clamp(normalized * sourceLapTime.Value / targetLapTime.Value, 0, 1);
    }

    private void ResetLibraryFilters()
    {
        LibrarySearchText = string.Empty;
        SelectedLibraryTrackFilter = "全部赛道";
        SelectedLibraryVehicleFilter = "全部车辆";
        SelectedLibraryTimeFilter = "全部时间";
        SelectedLibrarySessionFilter = "全部会话";
        SelectedLibraryValidityFilter = "全部";
        ApplyLibraryFilters();
    }

    private void ApplyLibraryFilters(bool preserveSelection = true)
    {
        var selectedPath = preserveSelection ? SelectedStoredSession?.Path : null;
        var query = StoredSessions.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(LibrarySearchText))
        {
            var search = LibrarySearchText.Trim();
            query = query.Where(entry => entry.Metadata.TrackName.Contains(search, StringComparison.OrdinalIgnoreCase)
                || entry.DisplayTrackName.Contains(search, StringComparison.OrdinalIgnoreCase)
                || entry.Metadata.VehicleName.Contains(search, StringComparison.OrdinalIgnoreCase)
                || entry.Metadata.SessionType.Contains(search, StringComparison.OrdinalIgnoreCase)
                || Path.GetFileNameWithoutExtension(entry.Path).Contains(search, StringComparison.OrdinalIgnoreCase));
        }
        if (SelectedLibraryTrackFilter != "全部赛道") query = query.Where(entry => entry.DisplayTrackName == SelectedLibraryTrackFilter);
        if (SelectedLibraryVehicleFilter != "全部车辆") query = query.Where(entry => entry.Metadata.VehicleName == SelectedLibraryVehicleFilter);
        if (SelectedLibrarySessionFilter != "全部会话") query = query.Where(entry => entry.Metadata.SessionType == SelectedLibrarySessionFilter);
        query = SelectedLibraryTimeFilter switch
        {
            "最近 7 天" => query.Where(entry => entry.Metadata.StartedAtUtc >= DateTimeOffset.Now.AddDays(-7)),
            "最近 30 天" => query.Where(entry => entry.Metadata.StartedAtUtc >= DateTimeOffset.Now.AddDays(-30)),
            _ => query
        };
        query = SelectedLibraryValidityFilter switch
        {
            "有有效圈" => query.Where(entry => entry.ValidLapCount > 0),
            "完整记录" => query.Where(entry => entry.Metadata.IsComplete),
            _ => query
        };

        FilteredStoredSessions = new ObservableCollection<StoredSessionInfo>(query);
        SelectedStoredSession = FilteredStoredSessions.FirstOrDefault(entry => string.Equals(entry.Path, selectedPath, StringComparison.OrdinalIgnoreCase))
            ?? FilteredStoredSessions.FirstOrDefault();
    }

    private void OpenStorageFolder()
    {
        Directory.CreateDirectory(StoragePath);
        Process.Start(new ProcessStartInfo(StoragePath) { UseShellExecute = true });
    }

    private async Task RefreshLibraryAsync(string? preferredPath = null)
    {
        await _libraryGate.WaitAsync();
        try
        {
            await IndexLibraryAsync(preferredPath ?? SelectedStoredSession?.Path);
            await RefreshRoadCatalogAsync();
        }
        finally { _libraryGate.Release(); }
    }

    private async Task IndexLibraryAsync(string? preferredPath)
    {
        var directory = Path.Combine(Connection.InstallationPath, "UserData", "Log", "Results");
        var entries = await Task.Run(() => _repository.ListEntriesAsync(directory));
        StoredSessions = new ObservableCollection<StoredSessionInfo>(entries);
        LibraryTrackFilters = new ObservableCollection<string>(new[] { "全部赛道" }.Concat(entries.Select(entry => entry.DisplayTrackName).Distinct().OrderBy(value => value)));
        LibraryVehicleFilters = new ObservableCollection<string>(new[] { "全部车辆" }.Concat(entries.Select(entry => entry.Metadata.VehicleName).Distinct().OrderBy(value => value)));
        LibrarySessionFilters = new ObservableCollection<string>(new[] { "全部会话" }.Concat(entries.Select(entry => entry.Metadata.SessionType).Distinct().OrderBy(value => value)));
        if (!LibraryTrackFilters.Contains(SelectedLibraryTrackFilter)) SelectedLibraryTrackFilter = "全部赛道";
        if (!LibraryVehicleFilters.Contains(SelectedLibraryVehicleFilter)) SelectedLibraryVehicleFilter = "全部车辆";
        if (!LibrarySessionFilters.Contains(SelectedLibrarySessionFilter)) SelectedLibrarySessionFilter = "全部会话";
        ApplyLibraryFilters(false);
        SessionLibrary = new ObservableCollection<SessionMetadata>(entries.Select(entry => entry.Metadata));
        SelectedStoredSession = FilteredStoredSessions.FirstOrDefault(entry => string.Equals(entry.Path, preferredPath, StringComparison.OrdinalIgnoreCase))
            ?? FilteredStoredSessions.FirstOrDefault();
        OnPropertyChanged(nameof(StoredSessionCount));
        OnPropertyChanged(nameof(StorageSizeText));
    }

    private async Task OpenSelectedSessionAsync()
    {
        if (SelectedStoredSession is null) return;
        IsBusy = true;
        try
        {
            var path = SelectedStoredSession.Path;
            var session = await _repository.OpenAsync(path);
            await LoadSessionAsync(session, path);
            if (HasBaseline) OpenSetup("Trial");
            else CurrentPage = PageKind.MultiLap;
            StatusMessage = $"已载入记录：{TrackName}。{TrackDataStatusText}";
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Unable to open stored session {Path}", SelectedStoredSession.Path);
            StatusMessage = $"打开记录失败：{exception.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExportSelectedSessionAsync()
    {
        if (SelectedStoredSession is null) return;
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ApexTrace", "Exports");
        Directory.CreateDirectory(directory);
        var source = SelectedStoredSession.Path;
        var destination = Path.Combine(directory, Path.GetFileName(source));
        if (File.Exists(destination))
        {
            destination = Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(source)}_{DateTime.Now:yyyyMMdd_HHmmss}.apextrace");
        }
        File.Copy(source, destination, false);
        StatusMessage = $"已导出记录：{destination}";
        await Task.CompletedTask;
    }

    private async Task DeleteSelectedSessionAsync()
    {
        if (SelectedStoredSession is null) return;
        var target = SelectedStoredSession;
        var answer = MessageBox.Show($"将这条记录移到回收站？\n\n{target.Metadata.TrackName}\n{target.Metadata.StartedAtUtc:yyyy-MM-dd HH:mm}",
            "删除记录", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        FileSystem.DeleteFile(target.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        await RefreshLibraryAsync();
        StatusMessage = "记录已移到回收站，可以从 Windows 回收站恢复。";
    }

    [ObservableProperty] private string _reviewError = "";
    public string ReviewDescription => Local(
        "保存到记录库后，这场数据才能参与赛道学习。仅导出会把文件写入文档下的 ApexTrace 目录。",
        "Save to the library to include this run in track learning. Export only writes a file under Documents/ApexTrace.",
        "Für die Streckenberechnung in der Bibliothek speichern. Export legt nur eine Datei unter Dokumente/ApexTrace ab.");

    private async Task SaveSessionAsync()
    {
        if (!CanReport || CurrentSession is null) return;
        ReviewError = "";
        IsBusy = true;
        try
        {
            LastSavedPath = await _repository.SaveAndIndexAsync(CurrentSession,
                Path.Combine(Connection.InstallationPath, "UserData", "Log", "Results"));
            StatusMessage = $"已保存到本地记录库：{LastSavedPath}";
            CloseReview();
            await RefreshLibraryAsync(LastSavedPath);
            if (HasBaseline) OpenSetup("Trial");
            else CurrentPage = PageKind.Home;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not save or refresh the session library");
            if (IsEndModalVisible) ReviewError = ex.Message;
            else StatusMessage = ex.Message;
        }
        finally { IsBusy = false; }
    }

    private async Task ExportDefaultAsync()
    {
        ReviewError = "";
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ApexTrace", "Exports");
        var path = Path.Combine(directory, $"ApexTrace_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.apextrace");
        try { await ExportToAsync(path); }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not export the pending session");
            ReviewError = ex.Message;
        }
    }

    private bool CloseReview()
    {
        IsEndModalVisible = false;
        bool cleared = true;
        try
        {
            if (_recorder != null && CurrentSession is { } session &&
                !_recorder.RetirePending(TempRoot, session.Metadata.SessionId))
            {
                cleared = false;
                Log.Warning("Temporary recording retained because its location or contents have changed");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            cleared = false;
            Log.Warning(ex, "Unable to clear the temporary recording");
        }
        _recorder = null;
        RefreshRecoverableSessions();
        return cleared;
    }

    private Task DiscardAsync()
    {
        if (!IsEndModalVisible || IsBusy || IsRecording) return Task.CompletedTask;
        StatusMessage = CloseReview() ? "本次临时记录已丢弃。"
            : Local("未入库，临时文件未能清理。", "Not saved. Temporary files retained.", "Nicht gespeichert. Temporäre Dateien bleiben erhalten.");
        return Task.CompletedTask;
    }

    private void RefreshAll()
    {
        OnPropertyChanged(nameof(ReviewScenery));
        OnPropertyChanged(nameof(RealtimeScenery));
        OnPropertyChanged(nameof(CanStartRecording));
        OnPropertyChanged(nameof(CanEndRecording));
        OnPropertyChanged(nameof(TrackName));
        OnPropertyChanged(nameof(VehicleName));
        OnPropertyChanged(nameof(SessionType));
        OnPropertyChanged(nameof(DataSourceText));
        OnPropertyChanged(nameof(ConnectionText));
        OnPropertyChanged(nameof(HeaderHashShort));
        OnPropertyChanged(nameof(TrackPoints));
        OnPropertyChanged(nameof(HomeTrackPoints));
        OnPropertyChanged(nameof(RealtimeRoadPoints));
        OnPropertyChanged(nameof(RealtimeRoadStatusText));
        OnPropertyChanged(nameof(PitLanePaths));
        OnPropertyChanged(nameof(RealtimeTrackPoints));
        OnPropertyChanged(nameof(RealtimeCurrentTracePoints));
        OnPropertyChanged(nameof(RealtimeVehiclePoint));
        OnPropertyChanged(nameof(RealtimeTrackProgress));
        OnPropertyChanged(nameof(RealtimeFastestLapProgress));
        OnPropertyChanged(nameof(PedalTraceSamples));
        OnPropertyChanged(nameof(Laps));
        OnPropertyChanged(nameof(MultiLapRows));
        OnPropertyChanged(nameof(MultiLapTraces));
        OnPropertyChanged(nameof(FastestLapPoints));
        OnPropertyChanged(nameof(LapHistogramBars));
        OnPropertyChanged(nameof(SelectedMultiLapTraceId));
        OnPropertyChanged(nameof(DashboardLaps));
        OnPropertyChanged(nameof(Events));
        OnPropertyChanged(nameof(Recommendations));
        OnPropertyChanged(nameof(CanReport));
        OnPropertyChanged(nameof(ComparisonCurrentLabel));
        OnPropertyChanged(nameof(ComparisonReferenceLabel));
        OnPropertyChanged(nameof(LapDeltaText));
        OnPropertyChanged(nameof(Sector1DeltaText));
        OnPropertyChanged(nameof(Sector2DeltaText));
        OnPropertyChanged(nameof(Sector3DeltaText));
        OnPropertyChanged(nameof(ComparisonCurrentPoints));
        OnPropertyChanged(nameof(ComparisonReferencePoints));
        OnPropertyChanged(nameof(ReplayFastestLapProgress));
        NotifyComparisonPosition();
        OnPropertyChanged(nameof(ComparisonReplayTotalText));
        OnPropertyChanged(nameof(MultiLapFastestLapProgress));
        OnPropertyChanged(nameof(SampleCount));
        OnPropertyChanged(nameof(CompleteLapCount));
        OnPropertyChanged(nameof(ValidCompleteLapCount));
        OnPropertyChanged(nameof(TotalOverviewLapCount));
        OnPropertyChanged(nameof(BestLapTimeText));
        OnPropertyChanged(nameof(AverageLapTimeText));
        OnPropertyChanged(nameof(TheoreticalBestLapText));
        OnPropertyChanged(nameof(ValidLapRatioText));
        OnPropertyChanged(nameof(AllLapCountText));
        OnPropertyChanged(nameof(ValidLapCountText));
        OnPropertyChanged(nameof(InvalidLapCountText));
        OnPropertyChanged(nameof(LapSpreadText));
        OnPropertyChanged(nameof(TrackQualityText));
        OnPropertyChanged(nameof(TrackDataStatusText));
        OnPropertyChanged(nameof(TrackDataDiagnostic));
        OnPropertyChanged(nameof(ReplayAvailabilityText));
        OnPropertyChanged(nameof(ReplayableLaps));
        OnPropertyChanged(nameof(ReplayEventRows));
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(CompletenessText));
        OnPropertyChanged(nameof(ImportSummary));
        OnPropertyChanged(nameof(SamplingRateText));
        OnPropertyChanged(nameof(CaptureHealthText));
        OnPropertyChanged(nameof(ComparisonQualityText));
        OnPropertyChanged(nameof(ComparisonQualityDetail));
        RefreshTelemetry();
        RefreshCommands();
    }

    private void RefreshTelemetry()
    {
        foreach (var property in TelemetryPropertyNames)
        {
            OnPropertyChanged(property);
        }
    }

    private void RefreshCommands()
    {
        ImportLatestCommand.NotifyCanExecuteChanged();
        StartRecordingCommand.NotifyCanExecuteChanged();
        EndRecordingCommand.NotifyCanExecuteChanged();
        ToggleReplayCommand.NotifyCanExecuteChanged();
        StepReplayCommand.NotifyCanExecuteChanged();
        SeekReplayCommand.NotifyCanExecuteChanged();
        SetPlaybackRateCommand.NotifyCanExecuteChanged();
        JumpToEventCommand.NotifyCanExecuteChanged();
        SaveSessionCommand.NotifyCanExecuteChanged();
        ExportDefaultCommand.NotifyCanExecuteChanged();
        DiscardCommand.NotifyCanExecuteChanged();
        RecoverLatestCommand.NotifyCanExecuteChanged();
        OpenSelectedSessionCommand.NotifyCanExecuteChanged();
        ExportSelectedSessionCommand.NotifyCanExecuteChanged();
        DeleteSelectedSessionCommand.NotifyCanExecuteChanged();
    }

    private void RefreshRecoverableSessions()
    {
        RecoverableSessionCount = SessionRecorder.FindRecoverableSessions(TempRoot)
            .Count(path => !string.Equals(path, _recorder?.SessionDirectory, StringComparison.OrdinalIgnoreCase));
    }

    private string TireTemperatureText(int wheelIndex)
    {
        if (CurrentSample?.Wheels is not { Length: > 0 } wheels || wheelIndex < 0 || wheelIndex >= wheels.Length) return "--";
        var wheel = wheels[wheelIndex];
        var surfaces = new[] { wheel.SurfaceLeftCelsius, wheel.SurfaceCenterCelsius, wheel.SurfaceRightCelsius }
            .Where(value => value > 0).ToArray();
        var temperature = surfaces.Length > 0 ? surfaces.Average() : wheel.CarcassTemperatureCelsius;
        return temperature > 0 ? $"{temperature:F0}" : "--";
    }

    private string BrakeTemperatureText(int wheelIndex)
    {
        if (CurrentSample?.Wheels is not { Length: > 0 } wheels || wheelIndex < 0 || wheelIndex >= wheels.Length) return "--";
        var temperature = wheels[wheelIndex].BrakeTemperatureCelsius;
        return double.IsFinite(temperature) && temperature > 0 ? $"{temperature:F0}" : "--";
    }

    private string TireWearText(int wheelIndex)
    {
        if (CurrentSample?.Wheels is not { Length: > 0 } wheels || wheelIndex < 0 || wheelIndex >= wheels.Length) return "--";
        var integrity = wheels[wheelIndex].WearFraction;
        return double.IsFinite(integrity) ? $"{Math.Clamp(integrity, 0, 1):P0}" : "--";
    }

    private string SectorTimeText(int index)
    {
        double? value;
        if (IsRecording)
        {
            value = index >= 0 && index < _liveSectorTimes.Length ? _liveSectorTimes[index] : null;
        }
        else
        {
            var sectors = SelectedReplayLap?.Timing?.Splits ?? [null, null, null];
            value = index >= 0 && index < sectors.Length ? sectors[index] : null;
        }
        return value is > 0 ? FormatTime(value.Value) : "--:--.---";
    }

    private static double CalculateFuelPerLap(IReadOnlyList<TelemetrySample> samples, IReadOnlyList<LapRecord> laps)
    {
        var consumption = new List<double>();
        foreach (var lap in laps.Where(item => item.IsComplete && item.IsValid))
        {
            var lapSamples = LapSampleSelector.Select(samples, lap)
                .Where(sample => sample.FuelLiters > 0)
                .OrderBy(sample => sample.SessionElapsedSeconds).ToArray();
            if (lapSamples.Length < 2) continue;
            var used = lapSamples[0].FuelLiters - lapSamples[^1].FuelLiters;
            if (used > 0.01) consumption.Add(used);
        }
        return consumption.Count > 0 ? consumption.Average() : 0;
    }

    private static string EventDisplayName(DrivingEventType type) => type switch
    {
        DrivingEventType.LapStarted => "开始圈",
        DrivingEventType.LapCompleted => "完成圈",
        DrivingEventType.BrakeStarted => "刹车点",
        DrivingEventType.PeakBrake => "制动峰值",
        DrivingEventType.BrakeReleased => "松刹车",
        DrivingEventType.TurnIn => "入弯",
        DrivingEventType.Apex => "弯心",
        DrivingEventType.ThrottleStarted => "补油点",
        DrivingEventType.FullThrottle => "全油门",
        DrivingEventType.GearShift => "换挡",
        DrivingEventType.AbsActivation => "ABS 介入",
        DrivingEventType.TcActivation => "TC 介入",
        DrivingEventType.OffTrack => "出界",
        DrivingEventType.LapInvalidated => "圈无效",
        DrivingEventType.PitEntry => "进站",
        DrivingEventType.PitExit => "出站",
        DrivingEventType.Impact => "碰撞",
        _ => type.ToString()
    };

    private static string EventAccent(DrivingEventType type) => type switch
    {
        DrivingEventType.BrakeStarted or DrivingEventType.PeakBrake or DrivingEventType.OffTrack or DrivingEventType.Impact => "#F04444",
        DrivingEventType.Apex or DrivingEventType.TurnIn => "#F5B942",
        DrivingEventType.ThrottleStarted or DrivingEventType.FullThrottle => "#20C76F",
        _ => "#2B8CFF"
    };

    private static string EventValueText(DrivingEvent item) => item.Type switch
    {
        DrivingEventType.BrakeStarted or DrivingEventType.PeakBrake or DrivingEventType.BrakeReleased or DrivingEventType.ThrottleStarted or DrivingEventType.FullThrottle => $"{item.Value:P0}",
        DrivingEventType.GearShift => $"{item.Value:F0} 挡",
        DrivingEventType.AbsActivation or DrivingEventType.TcActivation => "ACTIVE",
        _ => "—"
    };

    private static string TempRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ApexTrace", "Temp");

    internal static string FormatTime(double seconds) => TimeSpan.FromMilliseconds(Math.Round(Math.Max(0, seconds) * 1000, MidpointRounding.AwayFromZero)).ToString(seconds >= 3600 ? @"hh\:mm\:ss\.fff" : @"mm\:ss\.fff");

    private static string FormatSeconds(double? seconds) => seconds is { } value && double.IsFinite(value) ? FormatTime(value) : "--:--.---";

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1_073_741_824 => $"{bytes / 1_073_741_824d:F2} GB",
        >= 1_048_576 => $"{bytes / 1_048_576d:F1} MB",
        >= 1024 => $"{bytes / 1024d:F1} KB",
        _ => $"{bytes} B"
    };

    private static double CalculateMissingRate(IReadOnlyList<TelemetrySample> samples)
    {
        var expectedIntervals = 0L;
        var missingIntervals = 0L;
        var intervals = samples.Zip(samples.Skip(1), (a, b) => b.SessionElapsedSeconds - a.SessionElapsedSeconds)
            .Where(dt => dt is > 0 and <= 1).Order().ToArray();
        if (intervals.Length == 0) return 0;
        var expectedDelta = intervals[intervals.Length / 2];
        for (var index = 1; index < samples.Count; index++)
        {
            var delta = samples[index].SessionElapsedSeconds - samples[index - 1].SessionElapsedSeconds;
            if (delta <= 0 || delta > 1) continue;
            var steps = Math.Max(1L, (long)Math.Round(delta / expectedDelta));
            expectedIntervals += steps;
            missingIntervals += steps - 1;
        }
        return expectedIntervals > 0 ? missingIntervals / (double)expectedIntervals : 0;
    }
}

public sealed record ReplayEventRow(string TimeText, string EventText, string PositionText, string ValueText, string Accent,
    double SessionElapsedSeconds);

public sealed record MultiLapRow(
    int TraceId,
    int LapNumber,
    double LapTimeSeconds,
    string LapTimeText,
    string DeltaText,
    string DeltaColor,
    string Sector1SpeedText,
    string Sector2SpeedText,
    string Sector3SpeedText,
    double Sector1Seconds,
    double Sector2Seconds,
    double Sector3Seconds,
    bool IsValid,
    bool IsComplete,
    string ValidityText,
    string ValidityColor,
    string TireText,
    string FuelText,
    string WeatherText,
    string AirTemperatureText,
    string TrackTemperatureText);

public sealed record LapHistogramBar(double Height, string Fill, string ToolTip);

internal readonly record struct SectorOverview(double Seconds, double AverageSpeedKph);
