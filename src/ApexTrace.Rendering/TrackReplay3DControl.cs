using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using ApexTrace.Core;
using MediaVector3D = System.Windows.Media.Media3D.Vector3D;

namespace ApexTrace.Rendering;

/// <summary>
/// Hardware-accelerated WPF 3-D replay surface. Track geometry is rebuilt only when
/// its data changes; progress updates mutate the vehicle transforms and camera only.
/// </summary>
public sealed partial class TrackReplay3DControl : Grid
{
    public static readonly DependencyProperty TrackPointsProperty = RegisterSceneProperty(
        nameof(TrackPoints), typeof(IReadOnlyList<TrackPoint>), Array.Empty<TrackPoint>());
    public static readonly DependencyProperty ShowEnvironmentProperty = RegisterSceneProperty(
        nameof(ShowEnvironment), typeof(bool), true);

    public bool ShowEnvironment
    {
        get => (bool)GetValue(ShowEnvironmentProperty);
        set => SetValue(ShowEnvironmentProperty, value);
    }
    public static readonly DependencyProperty RoadPointsProperty = RegisterSceneProperty(
        nameof(RoadPoints), typeof(IReadOnlyList<TrackPoint>), Array.Empty<TrackPoint>());
    public static readonly DependencyProperty FocusPointsProperty = DependencyProperty.Register(
        nameof(FocusPoints), typeof(IReadOnlyList<TrackPoint>), typeof(TrackReplay3DControl),
        new FrameworkPropertyMetadata(Array.Empty<TrackPoint>(), (control, _) => ((TrackReplay3DControl)control).UpdateFocus()));
    public static readonly DependencyProperty PitLanePathsProperty = RegisterSceneProperty(
        nameof(PitLanePaths), typeof(IReadOnlyList<IReadOnlyList<TrackPoint>>),
        Array.Empty<IReadOnlyList<TrackPoint>>());
    public static readonly DependencyProperty DynamicTrackPointsProperty = DependencyProperty.Register(
        nameof(DynamicTrackPoints), typeof(IReadOnlyList<TrackPoint>), typeof(TrackReplay3DControl),
        new FrameworkPropertyMetadata(Array.Empty<TrackPoint>(),
            (dependencyObject, _) => ((TrackReplay3DControl)dependencyObject).ScheduleDynamicTraceRebuild()));
    public static readonly DependencyProperty ReferencePointsProperty = RegisterSceneProperty(
        nameof(ReferencePoints), typeof(IReadOnlyList<TrackPoint>), Array.Empty<TrackPoint>());
    public static readonly DependencyProperty FastestLapPointsProperty = RegisterSceneProperty(
        nameof(FastestLapPoints), typeof(IReadOnlyList<TrackPoint>), Array.Empty<TrackPoint>());
    public static readonly DependencyProperty CurrentPointProperty = DependencyProperty.Register(
        nameof(CurrentPoint), typeof(TrackPoint), typeof(TrackReplay3DControl),
        new FrameworkPropertyMetadata(null,
            (dependencyObject, args) => ((TrackReplay3DControl)dependencyObject).OnCurrentPointChanged(
                args.OldValue as TrackPoint, args.NewValue as TrackPoint)));
    public static readonly DependencyProperty LapTracesProperty = RegisterSceneProperty(
        nameof(LapTraces), typeof(IReadOnlyList<LapTrace>), Array.Empty<LapTrace>());
    public static readonly DependencyProperty SelectedLapTraceIdProperty = RegisterSceneProperty(
        nameof(SelectedLapTraceId), typeof(int), -1);
    public static readonly DependencyProperty CurrentProgressProperty = RegisterProgressProperty(nameof(CurrentProgress), 0d);
    public static readonly DependencyProperty ReferenceProgressProperty = RegisterProgressProperty(nameof(ReferenceProgress), double.NaN);
    public static readonly DependencyProperty FastestLapProgressProperty = RegisterProgressProperty(nameof(FastestLapProgress), double.NaN);
    public static readonly DependencyProperty AlwaysShowFastestLapProperty = RegisterSceneProperty(
        nameof(AlwaysShowFastestLap), typeof(bool), false);
    public static readonly DependencyProperty CameraModeProperty = DependencyProperty.Register(
        nameof(CameraMode), typeof(Track3DCameraMode), typeof(TrackReplay3DControl),
        new FrameworkPropertyMetadata(Track3DCameraMode.Chase,
            (dependencyObject, _) => ((TrackReplay3DControl)dependencyObject).FitToView()));
    public static readonly DependencyProperty CameraResetTokenProperty = DependencyProperty.Register(
        nameof(CameraResetToken), typeof(int), typeof(TrackReplay3DControl),
        new FrameworkPropertyMetadata(0,
            (dependencyObject, _) => ((TrackReplay3DControl)dependencyObject).FitToView()));

    private readonly PerspectiveCamera _camera;
    private RoadSurfaceIndex? _surfaceIndex;

    private readonly Model3DGroup _scene = new();
    private readonly Model3DGroup _dynamicTraceScene = new();
    private readonly List<VehicleBinding> _vehicles = [];
    private readonly Viewport3D _viewport;
    private readonly ModelVisual3D _world;
    private readonly Border _inputLegend = CreateInputLegend();
    private static readonly Color ComparisonBlue = Color.FromRgb(80, 172, 255);
    private static readonly Color ComparisonOrange = Color.FromRgb(255, 173, 74);
    private readonly Border _currentMarker = CreateMarker(ComparisonBlue, outer: false);
    private readonly Border _referenceMarker = CreateMarker(ComparisonOrange, outer: true);
    private bool IsComparison => ReferencePoints.Count > 1 && FastestLapPoints.Count < 2 && LapTraces.Count == 0;
    private PreparedPath _cameraPath = new([], false, double.NaN, double.NaN, double.NaN, double.NaN);
    private bool _rebuildPending;
    private bool _dynamicTraceRebuildPending;
    private bool _poseDirty;
    private bool _renderingSubscribed;
    private bool _cameraSmoothingReady;
    private Point3D _smoothedCameraPosition;
    private Point3D _smoothedCameraTarget;
    private long _lastCameraTimestamp;
    private double _lastCameraProgress = double.NaN;
    private double _originX;
    private double _originY;
    private double _originElevation;
    private double _sceneSpan = 100;
    private double _overviewCenterX;
    private double _overviewCenterZ;
    private Rect3D _focusBounds = Rect3D.Empty;
    private bool _isGrowingDynamicScene;
    private ScenePose? _smoothedCurrentPose;
    private long _lastCurrentPoseTimestamp;
    private MediaVector3D _currentPointDirection;
    private bool _hasCurrentPointDirection;
    private bool _hasCurrentPointOverride;

    public TrackReplay3DControl()
    {
        ClipToBounds = true;
        Focusable = true;
        Background = ReplayBackdrop.Dark;

        _camera = new PerspectiveCamera
        {
            FieldOfView = 52,
            NearPlaneDistance = 0.65,
            FarPlaneDistance = 12_000,
            Position = new Point3D(0, 22, -38),
            LookDirection = new MediaVector3D(0, -12, 38),
            UpDirection = new MediaVector3D(0, 1, 0)
        };
        _viewport = new Viewport3D { Camera = _camera, ClipToBounds = true };
        _world = new ModelVisual3D { Content = _scene };
        _viewport.Children.Add(_world);
        _viewport.Children.Add(_atmosphere);
        Children.Add(_viewport);
        Children.Add(_overviewInk);
        Children.Add(_inputLegend);
        Children.Add(new Canvas { IsHitTestVisible = false, Children = { _referenceMarker, _currentMarker } });

        Loaded += (_, _) =>
        {
            EnsureRenderingSubscription();
            ScheduleRebuild();
        };
        Unloaded += (_, _) => RemoveRenderingSubscription();
        IsVisibleChanged += (_, args) =>
        {
            if (args.NewValue is true)
            {
                EnsureRenderingSubscription();
                ScheduleRebuild();
            }
            else RemoveRenderingSubscription();
        };
        SizeChanged += (_, _) =>
        {
            if (IsVisible) SchedulePoseUpdate(resetCamera: true);
        };
        InitializeNavigation();
    }

    public IReadOnlyList<TrackPoint> TrackPoints
    {
        get => GetPoints(TrackPointsProperty);
        set => SetValue(TrackPointsProperty, value);
    }

    public IReadOnlyList<TrackPoint> RoadPoints
    {
        get => GetPoints(RoadPointsProperty);
        set => SetValue(RoadPointsProperty, value);
    }

    public IReadOnlyList<TrackPoint> FocusPoints
    {
        get => GetPoints(FocusPointsProperty);
        set => SetValue(FocusPointsProperty, value);
    }

    public IReadOnlyList<IReadOnlyList<TrackPoint>> PitLanePaths
    {
        get => GetValue(PitLanePathsProperty) as IReadOnlyList<IReadOnlyList<TrackPoint>> ?? [];
        set => SetValue(PitLanePathsProperty, value);
    }

    public IReadOnlyList<TrackPoint> DynamicTrackPoints
    {
        get => GetPoints(DynamicTrackPointsProperty);
        set => SetValue(DynamicTrackPointsProperty, value);
    }

    public IReadOnlyList<TrackPoint> ReferencePoints
    {
        get => GetPoints(ReferencePointsProperty);
        set => SetValue(ReferencePointsProperty, value);
    }

    public IReadOnlyList<TrackPoint> FastestLapPoints
    {
        get => GetPoints(FastestLapPointsProperty);
        set => SetValue(FastestLapPointsProperty, value);
    }

    public TrackPoint? CurrentPoint
    {
        get => GetValue(CurrentPointProperty) as TrackPoint;
        set => SetValue(CurrentPointProperty, value);
    }

    public IReadOnlyList<LapTrace> LapTraces
    {
        get => GetValue(LapTracesProperty) as IReadOnlyList<LapTrace> ?? [];
        set => SetValue(LapTracesProperty, value);
    }

    public int SelectedLapTraceId
    {
        get => (int)GetValue(SelectedLapTraceIdProperty);
        set => SetValue(SelectedLapTraceIdProperty, value);
    }

    public double CurrentProgress
    {
        get => (double)GetValue(CurrentProgressProperty);
        set => SetValue(CurrentProgressProperty, value);
    }

    public double ReferenceProgress
    {
        get => (double)GetValue(ReferenceProgressProperty);
        set => SetValue(ReferenceProgressProperty, value);
    }

    public double FastestLapProgress
    {
        get => (double)GetValue(FastestLapProgressProperty);
        set => SetValue(FastestLapProgressProperty, value);
    }

    public bool AlwaysShowFastestLap
    {
        get => (bool)GetValue(AlwaysShowFastestLapProperty);
        set => SetValue(AlwaysShowFastestLapProperty, value);
    }

    public Track3DCameraMode CameraMode
    {
        get => (Track3DCameraMode)GetValue(CameraModeProperty);
        set => SetValue(CameraModeProperty, value);
    }

    public int CameraResetToken
    {
        get => (int)GetValue(CameraResetTokenProperty);
        set => SetValue(CameraResetTokenProperty, value);
    }

    public void FitToView()
    {
        _cornerAnchor = null;
        ResetNavigation();
        SchedulePoseUpdate(resetCamera: true);
    }

    private void UpdateFocus()
    {
        // Store world bounds independently of the scene origin so selecting a
        // different corner only moves the overview camera, never rebuilds the road.
        _focusBounds = Rect3D.Empty;
        var valid = 0;
        foreach (var point in FocusPoints)
        {
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y) || !double.IsFinite(point.ElevationMeters)) continue;
            _focusBounds.Union(new Point3D(point.X, point.ElevationMeters, point.Y));
            valid++;
        }
        if (valid < 2) _focusBounds = Rect3D.Empty;
        if (_manual == null) FitToView();
        else SchedulePoseUpdate();
    }

    private static DependencyProperty RegisterSceneProperty(string name, Type type, object defaultValue) =>
        DependencyProperty.Register(name, type, typeof(TrackReplay3DControl),
            new FrameworkPropertyMetadata(defaultValue, OnSceneDataChanged));

    private static DependencyProperty RegisterProgressProperty(string name, double defaultValue) =>
        DependencyProperty.Register(name, typeof(double), typeof(TrackReplay3DControl),
            new FrameworkPropertyMetadata(defaultValue, OnProgressChanged));

    private static void OnSceneDataChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs _) =>
        ((TrackReplay3DControl)dependencyObject).ScheduleRebuild();

    private static void OnProgressChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs _)
    {
        var control = (TrackReplay3DControl)dependencyObject;
        if (control.IsVisible) control.SchedulePoseUpdate();
    }

    private IReadOnlyList<TrackPoint> GetPoints(DependencyProperty property) =>
        GetValue(property) as IReadOnlyList<TrackPoint> ?? [];

    private void ScheduleRebuild()
    {
        if (!IsVisible || _rebuildPending) return;
        _rebuildPending = true;
        Dispatcher.BeginInvoke(() =>
        {
            _rebuildPending = false;
            if (IsVisible) RebuildScene();
        }, DispatcherPriority.Render);
    }

    private void ScheduleDynamicTraceRebuild()
    {
        if (!IsVisible || _dynamicTraceRebuildPending) return;
        _dynamicTraceRebuildPending = true;
        Dispatcher.BeginInvoke(() =>
        {
            _dynamicTraceRebuildPending = false;
            if (!IsVisible || _rebuildPending) return;
            var points = Sanitize(DynamicTrackPoints);
            if (points.Count > 1 && !_vehicles.Any(vehicle => vehicle.ProgressKind == ProgressKind.Current))
            {
                ScheduleRebuild();
                return;
            }
            RebuildDynamicTrace(points);
        }, DispatcherPriority.Render);
    }

    private void SchedulePoseUpdate(bool resetCamera = false)
    {
        if (resetCamera) ResetCameraSmoothing();
        _poseDirty = true;
        EnsureRenderingSubscription();
    }

    private void OnCurrentPointChanged(TrackPoint? previous, TrackPoint? current)
    {
        if (previous is not null && current is not null)
        {
            var direction = new MediaVector3D(
                current.X - previous.X,
                current.ElevationMeters - previous.ElevationMeters,
                current.Y - previous.Y);
            var planarDistance = Math.Sqrt(direction.X * direction.X + direction.Z * direction.Z);
            if (double.IsFinite(planarDistance) && planarDistance is >= 0.05 and <= 50)
            {
                _currentPointDirection = direction;
                _hasCurrentPointDirection = true;
            }
        }

        if (current is not null)
        {
            _hasCurrentPointOverride = true;
        }
        else if (_smoothedCurrentPose is not null)
        {
            _lastCurrentPoseTimestamp = Stopwatch.GetTimestamp();
        }
        SchedulePoseUpdate();
    }

    private void EnsureRenderingSubscription()
    {
        if (_renderingSubscribed || !IsLoaded || !IsVisible) return;
        CompositionTarget.Rendering += OnCompositionRendering;
        _renderingSubscribed = true;
    }

    private void RemoveRenderingSubscription()
    {
        if (!_renderingSubscribed) return;
        CompositionTarget.Rendering -= OnCompositionRendering;
        _renderingSubscribed = false;
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (!_poseDirty || _rebuildPending || !IsVisible) return;
        _poseDirty = false;
        UpdateVehiclesAndCamera();
    }

    private void ResetCameraSmoothing()
    {
        _cameraSmoothingReady = false;
        _lastCameraTimestamp = 0;
        _lastCameraProgress = double.NaN;
    }

    private void RebuildScene()
    {
        if (CurrentPoint is null)
        {
            _smoothedCurrentPose = null;
            _lastCurrentPoseTimestamp = 0;
            _hasCurrentPointDirection = false;
            _hasCurrentPointOverride = false;
        }
        var track = Sanitize(TrackPoints);
        var fitted = RoadPoints.Count > 1 && RoadPoints[0].Surface is not null;
        var suppliedRoad = fitted ? RoadPoints : Sanitize(RoadPoints);
        _surfaceIndex = fitted ? new RoadSurfaceIndex(suppliedRoad) : null;
        var pitLanePaths = PitLanePaths.Select(Sanitize).Where(path => path.Count > 1).ToArray();
        var dynamicTrack = Sanitize(DynamicTrackPoints);
        var reference = Sanitize(ReferencePoints);
        var fastest = Sanitize(FastestLapPoints);
        var traces = LapTraces.Where(trace => trace.Points is { Count: > 1 })
            .Select(trace => (Trace: trace, Points: Sanitize(trace.Points)))
            .Where(item => item.Points.Count > 1)
            .ToArray();
        var selectedTrace = traces.FirstOrDefault(item => item.Trace.TraceId == SelectedLapTraceId);
        var hasExplicitTraceSelection = SelectedLapTraceId >= 0;
        if (!hasExplicitTraceSelection && (selectedTrace.Points is null || selectedTrace.Points.Count < 2))
            selectedTrace = traces.FirstOrDefault(item => item.Trace.IsBest);
        if (!hasExplicitTraceSelection && (selectedTrace.Points is null || selectedTrace.Points.Count < 2))
            selectedTrace = traces.FirstOrDefault();

        var pointSets = new List<IReadOnlyList<TrackPoint>> { track, suppliedRoad, dynamicTrack, reference, fastest };
        pointSets.AddRange(pitLanePaths);
        pointSets.AddRange(traces.Select(item => item.Points));
        var allPoints = pointSets.SelectMany(points => RenderableSections(points).SelectMany(section => section)).ToArray();
        if (allPoints.Length < 2) allPoints = pointSets.SelectMany(points => points).ToArray();
        var oldOrigin = SceneOrigin;
        ResolveOrigin(allPoints);
        _pivot += oldOrigin - SceneOrigin;
        _overviewFit = null;
        _overviewInk.Reset();
        _overviewPath = allPoints.Where((_, index) => index % Math.Max(1, allPoints.Length / 3500) == 0)
            .Select(ToScene).ToArray();
        _scene.Children.Clear();
        _terrainGround = null;
        _vehicles.Clear();

        // One oblique key and a soft sky fill reveal changes in banking and
        // grade. Keep enough ambient light on the reverse side of an oval.
        _scene.Children.Add(new AmbientLight(Color.FromRgb(89, 103, 121)));
        _scene.Children.Add(new DirectionalLight(Color.FromRgb(255, 241, 212), SunDirection));
        _scene.Children.Add(new DirectionalLight(Color.FromRgb(115, 137, 168), new MediaVector3D(0.46, -0.43, 0.75)));
        _isGrowingDynamicScene = dynamicTrack.Count > 1 && suppliedRoad.Count < 2 && track.Count < 2;

        var roadPoints = suppliedRoad.Count > 1 ? suppliedRoad
            : track.Count > 1 ? track
            : selectedTrace.Points is { Count: > 1 } roadSelectedPoints ? roadSelectedPoints
            : reference.Count > 1 ? reference : fastest;
        Background = ShowEnvironment && roadPoints.Count > 1 ? ReplayBackdrop.Sky : ReplayBackdrop.Dark;
        if (ShowEnvironment && (_isGrowingDynamicScene || roadPoints.Count < 2 || HasExternalScene))
            AddGround(allPoints, _isGrowingDynamicScene);
        var pitPanels = AddPitLanes(pitLanePaths);
        AddScenery();
        if (roadPoints.Count > 1) AddRoad(roadPoints, pitPanels);
        if (ShowBankCoverage && fitted) AddBankCoverage(roadPoints);

        var renderedLines = new List<IReadOnlyList<TrackPoint>>();
        _inputLegend.Visibility = IsComparison || (track.Count < 2 && dynamicTrack.Count < 2 && traces.Length == 0)
            ? Visibility.Collapsed : Visibility.Visible;
        if (traces.Length > 0)
        {
            var ordered = traces.OrderByDescending(item => item.Trace.TraceId == SelectedLapTraceId)
                .ThenByDescending(item => item.Trace.IsBest).Take(18).ToArray();
            var lineIndex = 0;
            foreach (var item in ordered)
            {
                if (renderedLines.Any(line => AreEquivalent(line, item.Points))) continue;
                var isSelected = item.Trace.TraceId == SelectedLapTraceId;
                var accent = item.Trace.IsBest ? Color.FromRgb(198, 107, 255)
                    : item.Trace.IsValid ? Color.FromRgb(43, 140, 255) : Color.FromRgb(123, 135, 150);
                if (isSelected || item.Trace.IsBest)
                    AddInputRacingLine(item.Points, accent, isSelected ? 0.72 : 0.58, 0.18 + lineIndex * 0.012, isSelected ? 1 : 0.88);
                else
                    AddSolidRibbon(item.Points, accent, 0.26, 0.14 + lineIndex * 0.008, item.Trace.IsValid ? 0.38 : 0.24);
                renderedLines.Add(item.Points);
                lineIndex++;
            }
        }
        else if (track.Count > 1 && dynamicTrack.Count < 2)
        {
            if (IsComparison)
                AddSolidRibbon(track, ComparisonBlue, .74, .135, 1, emissive: .18);
            else
                AddInputRacingLine(track, Color.FromRgb(43, 140, 255), 0.49, 0.10, 1);
            renderedLines.Add(track);
        }

        if (reference.Count > 1 && (IsComparison || !renderedLines.Any(line => AreEquivalent(line, reference))))
        {
            if (IsComparison)
                AddSolidRibbon(reference, ComparisonOrange, 1.16, .095, 1, emissive: .18);
            else
                AddInputRacingLine(reference, Color.FromRgb(255, 157, 46), 0.56, 0.29, 0.92);
            renderedLines.Add(reference);
        }
        var fastestMatchesRenderedLine = renderedLines.Any(line => AreEquivalent(line, fastest));
        if (fastest.Count > 1 && (AlwaysShowFastestLap || !fastestMatchesRenderedLine))
        {
            AddInputRacingLine(fastest, Color.FromRgb(198, 107, 255), 0.52, 0.39, 0.94);
            renderedLines.Add(fastest);
        }

        RebuildDynamicTrace(dynamicTrack);
        _scene.Children.Add(_dynamicTraceScene);

        var missingExplicitTrace = hasExplicitTraceSelection
            && (selectedTrace.Points is null || selectedTrace.Points.Count < 2);
        // Mesh decimation must never downsample the measured vehicle timeline.
        var primary = missingExplicitTrace ? Array.Empty<TrackPoint>()
            : selectedTrace.Points is { Count: > 1 } ? ValidPoints(selectedTrace.Trace.Points)
            : track.Count > 1 ? ValidPoints(TrackPoints)
            : dynamicTrack.Count > 1 ? ValidPoints(DynamicTrackPoints)
            : Array.Empty<TrackPoint>();
        var referenceMotion = ValidPoints(ReferencePoints);
        var fastestMotion = ValidPoints(FastestLapPoints);
        var cameraPoints = primary.Length > 1 ? primary
            : referenceMotion.Length > 1 ? referenceMotion : fastestMotion;
        _cameraPath = PrepareMotionPath(cameraPoints);
        if (primary.Length > 1) AddVehicle(_cameraPath, ProgressKind.Current, Color.FromRgb(43, 140, 255));
        if (referenceMotion.Length > 1 && (IsComparison || !AreEquivalent(referenceMotion, primary)))
        {
            AddVehicle(PrepareMotionPath(referenceMotion), ProgressKind.Reference, Color.FromRgb(255, 157, 46));
        }
        var fastestMatchesPrimary = fastest.Count > 1 && AreEquivalent(fastestMotion, primary);
        var fastestMatchesReference = fastest.Count > 1 && AreEquivalent(fastest, reference);
        if (fastest.Count > 1 && (AlwaysShowFastestLap || (!fastestMatchesPrimary && !fastestMatchesReference)))
        {
            AddVehicle(PrepareMotionPath(fastestMotion), ProgressKind.Fastest, Color.FromRgb(198, 107, 255));
        }

        ResetCameraSmoothing();
        _poseDirty = false;
        UpdateVehiclesAndCamera(forceCamera: true);
    }

    private void ResolveOrigin(IReadOnlyList<TrackPoint> points)
    {
        if (points.Count == 0)
        {
            _originX = _originY = _originElevation = 0;
            _sceneSpan = 100;
            _overviewCenterX = _overviewCenterZ = 0;
            return;
        }
        _originX = (points.Min(point => point.X) + points.Max(point => point.X)) / 2;
        _originY = (points.Min(point => point.Y) + points.Max(point => point.Y)) / 2;
        _originElevation = points.Min(point => point.ElevationMeters);
        _sceneSpan = Math.Max(100, Math.Max(points.Max(point => point.X) - points.Min(point => point.X),
            points.Max(point => point.Y) - points.Min(point => point.Y)));
        _overviewCenterX = 0;
        _overviewCenterZ = 0;
        _camera.FarPlaneDistance = Math.Max(12_000, _sceneSpan * 5);
    }

    private void RebuildDynamicTrace(IReadOnlyList<TrackPoint> points)
    {
        _dynamicTraceScene.Children.Clear();
        if (points.Count > 1)
        {
            AddInputRacingLine(points, Color.FromRgb(43, 140, 255), 0.72, 0.24, 1, _dynamicTraceScene);
            if (_isGrowingDynamicScene) UpdateDynamicOverviewBounds(points);
        }
    }

    private void UpdateDynamicOverviewBounds(IReadOnlyList<TrackPoint> points)
    {
        var scenePoints = points.Select(ToScene).ToArray();
        if (scenePoints.Length < 2) return;
        var minimumX = scenePoints.Min(point => point.X);
        var maximumX = scenePoints.Max(point => point.X);
        var minimumZ = scenePoints.Min(point => point.Z);
        var maximumZ = scenePoints.Max(point => point.Z);
        _overviewCenterX = (minimumX + maximumX) / 2;
        _overviewCenterZ = (minimumZ + maximumZ) / 2;
        _sceneSpan = Math.Max(100, Math.Max(maximumX - minimumX, maximumZ - minimumZ));
        _camera.FarPlaneDistance = Math.Max(12_000, _sceneSpan * 5);
        if (CameraMode == Track3DCameraMode.Overview) SchedulePoseUpdate();
    }

    private void AddInputRacingLine(
        IReadOnlyList<TrackPoint> points,
        Color accent,
        double width,
        double lift,
        double opacity,
        Model3DGroup? target = null)
    {
        target ??= _scene;
        AddSolidRibbon(points, accent, width + 0.16, Math.Max(0.02, lift - 0.05),
            Math.Clamp(opacity * 0.72, 0.24, 0.82), target);
        var buckets = new Dictionary<(InputKind Kind, int Level), MeshBuilder>();
        foreach (var section in RenderableSections(points))
        {
            var closed = IsClosedLoop(section);
            var (scenePoints, normals) = ConformRibbon(section, closed);
            var segmentCount = closed ? section.Count : section.Count - 1;
            for (var index = 0; index < segmentCount; index++)
            {
                var nextIndex = (index + 1) % section.Count;
                var before = section[index];
                var after = section[nextIndex];
                var throttle = Math.Clamp((before.Throttle + after.Throttle) / 2, 0, 1);
                var brake = Math.Clamp((before.Brake + after.Brake) / 2, 0, 1);
                var kind = brake >= throttle && brake > 0.015 ? InputKind.Brake
                    : throttle > 0.015 ? InputKind.Throttle : InputKind.Coast;
                var amount = kind == InputKind.Brake ? brake : kind == InputKind.Throttle ? throttle : 0;
                var level = kind == InputKind.Coast ? 0 : Math.Clamp((int)Math.Round(amount * 5), 1, 5);
                if (!buckets.TryGetValue((kind, level), out var mesh)) buckets[(kind, level)] = mesh = new MeshBuilder();
                AddBand(mesh, scenePoints[index], scenePoints[nextIndex], normals[index], normals[nextIndex],
                    -width / 2, width / 2, lift + 0.035);
            }
        }
        foreach (var ((kind, level), mesh) in buckets)
        {
            var color = kind switch
            {
                InputKind.Brake => Blend(Color.FromRgb(86, 20, 25), Color.FromRgb(255, 42, 48), level / 5d),
                InputKind.Throttle => Blend(Color.FromRgb(18, 77, 43), Color.FromRgb(32, 239, 111), level / 5d),
                _ => accent
            };
            var displayColor = Blend(Color.FromRgb(42, 47, 54), color, Math.Clamp(opacity, 0.45, 1));
            target.Children.Add(CreateModel(mesh, displayColor, kind == InputKind.Coast ? 0.24 : 0.62));
        }
    }

    private void AddSolidRibbon(
        IReadOnlyList<TrackPoint> points,
        Color color,
        double width,
        double lift,
        double opacity,
        Model3DGroup? target = null,
        double emissive = 0.2)
    {
        target ??= _scene;
        var mesh = new MeshBuilder();
        foreach (var section in RenderableSections(points))
        {
            var closed = IsClosedLoop(section);
            var (scenePoints, normals) = ConformRibbon(section, closed);
            var segmentCount = closed ? scenePoints.Length : scenePoints.Length - 1;
            for (var index = 0; index < segmentCount; index++)
            {
                var nextIndex = (index + 1) % scenePoints.Length;
                AddBand(mesh, scenePoints[index], scenePoints[nextIndex], normals[index], normals[nextIndex],
                    -width / 2, width / 2, lift);
            }
        }
        var displayColor = Blend(Color.FromRgb(42, 47, 54), color, Math.Clamp(opacity, 0.18, 1));
        target.Children.Add(CreateModel(mesh, displayColor, emissive));
    }

    private static void AddBand(MeshBuilder mesh, Point3D a, Point3D b,
        MediaVector3D startNormal, MediaVector3D endNormal,
        double left, double right, double lift)
        => AddBand(mesh, a, b, startNormal, endNormal, left, right, left, right, lift);

    private static void AddBand(MeshBuilder mesh, Point3D a, Point3D b,
        MediaVector3D startNormal, MediaVector3D endNormal,
        double startLeft, double startRight, double endLeft, double endRight, double lift)
    {
        // Lift the annotation along the local normal. Lateral offsets include bank.
        var forward = b - a;
        var upA = MediaVector3D.CrossProduct(forward, startNormal);
        var upB = MediaVector3D.CrossProduct(forward, endNormal);
        if (upA.LengthSquared < 1e-9 || upB.LengthSquared < 1e-9) return;
        a += upA * (lift / upA.Length);
        b += upB * (lift / upB.Length);
        mesh.AddQuad(a + startNormal * startLeft, b + endNormal * endLeft,
            b + endNormal * endRight, a + startNormal * startRight);
    }

    private Point3D ToScene(TrackPoint point) => new(
        point.X - _originX,
        point.ElevationMeters - _originElevation,
        point.Y - _originY);

    private static TrackPoint[] ValidPoints(IReadOnlyList<TrackPoint>? source) =>
        source?.Where(point => double.IsFinite(point.X) && double.IsFinite(point.Y)
            && double.IsFinite(point.ElevationMeters) && double.IsFinite(point.DistanceMeters)).ToArray() ?? [];

    private static IReadOnlyList<TrackPoint> Sanitize(IReadOnlyList<TrackPoint>? source)
    {
        var valid = ValidPoints(source);
        if (valid.Length <= 2400) return valid;
        var stride = (int)Math.Ceiling(valid.Length / 2400d);
        var selectedIndexes = new SortedSet<int>();
        for (var index = 0; index < valid.Length; index += stride) selectedIndexes.Add(index);
        selectedIndexes.Add(valid.Length - 1);
        for (var index = 0; index < valid.Length; index++)
        {
            if (!valid[index].IsTimingLine && !valid[index].HasLeftCurb && !valid[index].HasRightCurb) continue;
            selectedIndexes.Add(Math.Max(0, index - 1));
            selectedIndexes.Add(index);
            selectedIndexes.Add(Math.Min(valid.Length - 1, index + 1));
        }
        return selectedIndexes.Select(index => valid[index]).ToArray();
    }

    private static IEnumerable<IReadOnlyList<TrackPoint>> ContinuousSections(IReadOnlyList<TrackPoint> points)
    {
        if (points.Count < 2) yield break;
        var thresholds = ResolveSegmentThresholds(points);
        var section = new List<TrackPoint> { points[0] };
        for (var index = 1; index < points.Count; index++)
        {
            var before = points[index - 1];
            var after = points[index];
            if (IsContinuousSegment(before, after, thresholds))
            {
                section.Add(after);
                continue;
            }

            if (section.Count > 1) yield return section;
            section = [after];
        }
        if (section.Count > 1) yield return section;
    }

    private static IReadOnlyList<IReadOnlyList<TrackPoint>> RenderableSections(IReadOnlyList<TrackPoint> points)
    {
        var sections = ContinuousSections(points).ToArray();
        var dominantClosedLoop = sections.Where(IsClosedLoop)
            .OrderByDescending(section => section.Count)
            .FirstOrDefault(section => section.Count >= points.Count * 0.7);
        return dominantClosedLoop is null ? sections : [dominantClosedLoop];
    }

    private static bool IsClosedLoop(IReadOnlyList<TrackPoint> points)
    {
        if (points.Count < 20) return false;
        var distanceSpan = points[^1].DistanceMeters - points[0].DistanceMeters;
        if (!double.IsFinite(distanceSpan) || distanceSpan < 500) return false;

        var typicalStep = MedianPositive(Enumerable.Range(1, points.Count - 1)
            .Select(index => PlanarDistance(points[index - 1], points[index])));
        var closingGap = PlanarDistance(points[^1], points[0]);
        var elevationGap = Math.Abs(points[^1].ElevationMeters - points[0].ElevationMeters);
        var maximumGap = Math.Clamp(typicalStep * 8, 20, 65);
        if (points[0].DistanceMeters <= 30) maximumGap = Math.Max(maximumGap, 30);
        return double.IsFinite(closingGap) && closingGap <= maximumGap
            && double.IsFinite(elevationGap) && elevationGap <= 12;
    }

    private static MediaVector3D[] SmoothNormals(IReadOnlyList<Point3D> points, bool closed)
    {
        var normals = new MediaVector3D[points.Count];
        var fallback = new MediaVector3D(1, 0, 0);
        for (var index = 0; index < points.Count; index++)
        {
            var before = points[OffsetIndex(index, -2, points.Count, closed)];
            var after = points[OffsetIndex(index, 2, points.Count, closed)];
            if (!TryPlanarNormal(before, after, out var normal)) normal = fallback;
            else fallback = normal;
            normals[index] = normal;
        }
        return normals;
    }

    private static IReadOnlyList<TrackPoint> MotionPath(IReadOnlyList<TrackPoint> points)
    {
        if (points.Count < 3) return points;
        var thresholds = ResolveSegmentThresholds(points);
        var bestStart = 0;
        var bestLength = 1;
        var currentStart = 0;

        for (var index = 1; index < points.Count; index++)
        {
            var before = points[index - 1];
            var after = points[index];
            if (IsContinuousSegment(before, after, thresholds)) continue;

            var currentLength = index - currentStart;
            if (currentLength > bestLength)
            {
                bestStart = currentStart;
                bestLength = currentLength;
            }
            currentStart = index;
        }

        var trailingLength = points.Count - currentStart;
        if (trailingLength > bestLength)
        {
            bestStart = currentStart;
            bestLength = trailingLength;
        }
        return bestLength == points.Count ? points : points.Skip(bestStart).Take(bestLength).ToArray();
    }

    private static PreparedPath PrepareMotionPath(IReadOnlyList<TrackPoint> points)
    {
        var domainStartTime = points.Count > 0 ? points[0].TimeSeconds : double.NaN;
        var domainEndTime = points.Count > 0 ? points[^1].TimeSeconds : double.NaN;
        var domainStartDistance = points.Count > 0 ? points[0].DistanceMeters : double.NaN;
        var domainEndDistance = points.Count > 0 ? points[^1].DistanceMeters : double.NaN;
        var hasTimeline = domainStartTime >= 0 && domainEndTime > domainStartTime
            && points.Zip(points.Skip(1)).All(pair => pair.First.TimeSeconds <= pair.Second.TimeSeconds);
        var motionPoints = hasTimeline ? points : MotionPath(points);
        var closed = IsClosedLoop(motionPoints);
        if (closed && !hasTimeline)
        {
            closed = TryNormalizeClosedSeam(motionPoints, out var normalizedPoints);
            motionPoints = normalizedPoints;
        }
        return new PreparedPath(motionPoints, closed,
            domainStartTime, domainEndTime, domainStartDistance, domainEndDistance);
    }

    private static bool TryNormalizeClosedSeam(
        IReadOnlyList<TrackPoint> points,
        out IReadOnlyList<TrackPoint> normalizedPoints)
    {
        normalizedPoints = points;
        if (points.Count < 3) return false;
        var typicalStep = MedianPositive(Enumerable.Range(1, points.Count - 1)
            .Select(index => PlanarDistance(points[index - 1], points[index])));
        var closingGap = PlanarDistance(points[^1], points[0]);
        var maximumSeamGap = Math.Clamp(typicalStep * 3, 2, 15);
        if (!double.IsFinite(closingGap) || closingGap > maximumSeamGap) return false;

        // The first and last samples normally straddle the timing line. Give both
        // timestamps the same measured seam position so a 1 -> 0 loop cannot jump,
        // without adding synthetic time that would desynchronise the telemetry.
        var first = points[0];
        var last = points[^1];
        var seamX = (first.X + last.X) / 2;
        var seamY = (first.Y + last.Y) / 2;
        var seamElevation = (first.ElevationMeters + last.ElevationMeters) / 2;
        var normalized = points.ToArray();
        normalized[0] = first with { X = seamX, Y = seamY, ElevationMeters = seamElevation };
        normalized[^1] = last with { X = seamX, Y = seamY, ElevationMeters = seamElevation };
        normalizedPoints = normalized;
        return true;
    }

    private static SegmentThresholds ResolveSegmentThresholds(IReadOnlyList<TrackPoint> points)
    {
        var indexes = Enumerable.Range(1, Math.Max(0, points.Count - 1)).ToArray();
        var planar = indexes.Select(index => PlanarDistance(points[index - 1], points[index]));
        var distance = indexes.Select(index => points[index].DistanceMeters - points[index - 1].DistanceMeters);
        var timeSteps = indexes.Where(index => points[index - 1].TimeSeconds >= 0 && points[index].TimeSeconds >= 0)
            .Select(index => points[index].TimeSeconds - points[index - 1].TimeSeconds)
            .ToArray();
        // A reconstructed road is a distance-domain aggregate of several laps, so its
        // median timestamps are intentionally not a timeline. Only enforce temporal
        // continuity when the complete path has a genuinely monotonic time domain.
        var useTime = timeSteps.Length >= Math.Max(1, points.Count / 2)
            && timeSteps.All(step => double.IsFinite(step) && step >= -0.05);
        var elevation = indexes.Select(index => Math.Abs(points[index].ElevationMeters - points[index - 1].ElevationMeters));
        return new SegmentThresholds(
            Math.Clamp(MedianPositive(planar) * 4.5, 12, 45),
            Math.Clamp(MedianPositive(distance) * 4.5, 12, 45),
            Math.Clamp(MedianPositive(timeSteps) * 6, 0.35, 1.5),
            Math.Clamp(MedianPositive(elevation) * 8, 2.5, 10),
            useTime);
    }

    private static bool IsContinuousSegment(TrackPoint before, TrackPoint after, SegmentThresholds thresholds)
    {
        var planarStep = PlanarDistance(before, after);
        var distanceStep = after.DistanceMeters - before.DistanceMeters;
        var elevationStep = Math.Abs(after.ElevationMeters - before.ElevationMeters);
        if (!double.IsFinite(planarStep) || planarStep > thresholds.Planar
            || !double.IsFinite(distanceStep) || distanceStep < -1 || distanceStep > thresholds.Distance
            || !double.IsFinite(elevationStep) || elevationStep > thresholds.Elevation)
            return false;

        if (!thresholds.UseTime || before.TimeSeconds < 0 || after.TimeSeconds < 0) return true;
        var timeStep = after.TimeSeconds - before.TimeSeconds;
        return double.IsFinite(timeStep) && timeStep >= -0.05 && timeStep <= thresholds.Time;
    }

    private static double MedianPositive(IEnumerable<double> values)
    {
        var ordered = values.Where(value => double.IsFinite(value) && value > 0.0001).Order().ToArray();
        return ordered.Length == 0 ? 0 : ordered[ordered.Length / 2];
    }

    private static bool AreEquivalent(IReadOnlyList<TrackPoint> first, IReadOnlyList<TrackPoint> second)
    {
        if (ReferenceEquals(first, second)) return true;
        if (first.Count < 2 || second.Count < 2) return false;

        var firstHasTimeline = first[0].TimeSeconds >= 0 && first[^1].TimeSeconds > first[0].TimeSeconds;
        var secondHasTimeline = second[0].TimeSeconds >= 0 && second[^1].TimeSeconds > second[0].TimeSeconds;
        if (firstHasTimeline || secondHasTimeline)
        {
            return firstHasTimeline && secondHasTimeline
                && Math.Abs(first[0].TimeSeconds - second[0].TimeSeconds) < 0.05
                && Math.Abs(first[^1].TimeSeconds - second[^1].TimeSeconds) < 0.05;
        }

        if (Math.Abs(first[0].DistanceMeters - second[0].DistanceMeters) > 0.05
            || Math.Abs(first[^1].DistanceMeters - second[^1].DistanceMeters) > 0.05)
            return false;

        var maximumDifference = 0d;
        const int probes = 9;
        for (var probe = 0; probe < probes; probe++)
        {
            var fraction = probe / (double)(probes - 1);
            var a = first[Math.Clamp((int)Math.Round(fraction * (first.Count - 1)), 0, first.Count - 1)];
            var b = second[Math.Clamp((int)Math.Round(fraction * (second.Count - 1)), 0, second.Count - 1)];
            maximumDifference = Math.Max(maximumDifference, PlanarDistance(a, b));
        }
        return maximumDifference < 0.05;
    }

    private static bool TryPlanarNormal(Point3D a, Point3D b, out MediaVector3D normal)
    {
        var direction = b - a;
        var length = Math.Sqrt(direction.X * direction.X + direction.Z * direction.Z);
        if (length < 0.001)
        {
            normal = default;
            return false;
        }
        // TrackPoint maps LMU's left-handed world plane to (X, -Z). In that plane
        // this direction is the physical left normal; PathLateral/TrackEdge use
        // negative values on the left and positive values on the right.
        normal = new MediaVector3D(direction.Z / length, 0, -direction.X / length);
        return true;
    }

    private static Point3D Lerp(Point3D from, Point3D to, double amount)
    {
        var value = Math.Clamp(amount, 0, 1);
        return new Point3D(
            from.X + (to.X - from.X) * value,
            from.Y + (to.Y - from.Y) * value,
            from.Z + (to.Z - from.Z) * value);
    }

    private static MediaVector3D Lerp(MediaVector3D from, MediaVector3D to, double amount)
    {
        var value = Math.Clamp(amount, 0, 1);
        return new MediaVector3D(
            from.X + (to.X - from.X) * value,
            from.Y + (to.Y - from.Y) * value,
            from.Z + (to.Z - from.Z) * value);
    }

    private static double PlanarDistance(TrackPoint a, TrackPoint b) =>
        Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2));

    private static int OffsetIndex(int index, int offset, int count, bool wrap)
    {
        if (!wrap) return Math.Clamp(index + offset, 0, count - 1);
        var result = (index + offset) % count;
        return result < 0 ? result + count : result;
    }

    private static double WrapProgress(double value)
    {
        var wrapped = value - Math.Floor(value);
        return wrapped < 0 ? wrapped + 1 : wrapped;
    }

    private static double NormalizeProgress(double value) => Math.Clamp(double.IsFinite(value) ? value : 0, 0, 1);

    private static GeometryModel3D CreateModel(MeshBuilder builder, Color color, double emissive)
    {
        var mesh = builder.ToMesh();
        if (mesh.CanFreeze) mesh.Freeze();
        var material = CreateMaterial(color, emissive);
        if (material.CanFreeze) material.Freeze();
        var model = new GeometryModel3D(mesh, material) { BackMaterial = material };
        if (model.CanFreeze) model.Freeze();
        return model;
    }

    private static Material CreateMaterial(Color color, double emissive)
    {
        var diffuseBrush = new SolidColorBrush(color);
        diffuseBrush.Freeze();
        var group = new MaterialGroup();
        group.Children.Add(new DiffuseMaterial(diffuseBrush));
        if (emissive > 0)
        {
            var glow = Color.FromArgb(color.A,
                (byte)Math.Clamp((int)(color.R * emissive), 0, 255),
                (byte)Math.Clamp((int)(color.G * emissive), 0, 255),
                (byte)Math.Clamp((int)(color.B * emissive), 0, 255));
            var glowBrush = new SolidColorBrush(glow);
            glowBrush.Freeze();
            group.Children.Add(new EmissiveMaterial(glowBrush));
        }
        return group;
    }

    private static Border CreateInputLegend()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(LegendItem(Color.FromRgb(32, 239, 111), "油门"));
        panel.Children.Add(LegendItem(Color.FromRgb(255, 42, 48), "刹车"));
        panel.Children.Add(LegendItem(Color.FromRgb(90, 123, 151), "渐变 = 开度"));
        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(218, 5, 14, 24)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(35, 63, 82)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(9, 5, 9, 5),
            Margin = new Thickness(10),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Child = panel,
            IsHitTestVisible = false
        };
    }

    private static FrameworkElement LegendItem(Color color, string text)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 10, 0) };
        panel.Children.Add(new Border
        {
            Width = 22, Height = 4, CornerRadius = new CornerRadius(2),
            Background = new SolidColorBrush(color), Margin = new Thickness(0, 7, 6, 0)
        });
        panel.Children.Add(new TextBlock { Text = text, Foreground = Brushes.White, FontSize = 11 });
        return panel;
    }

    private static Color Blend(Color from, Color to, double amount)
    {
        var value = Math.Clamp(amount, 0, 1);
        return Color.FromArgb(
            (byte)Math.Round(from.A + (to.A - from.A) * value),
            (byte)Math.Round(from.R + (to.R - from.R) * value),
            (byte)Math.Round(from.G + (to.G - from.G) * value),
            (byte)Math.Round(from.B + (to.B - from.B) * value));
    }

    private enum InputKind { Coast, Throttle, Brake }
    private enum ProgressKind { Current, Reference, Fastest }
    private readonly record struct SegmentThresholds(
        double Planar,
        double Distance,
        double Time,
        double Elevation,
        bool UseTime);
    private sealed record PreparedPath(
        IReadOnlyList<TrackPoint> Points,
        bool IsClosed,
        double DomainStartTimeSeconds,
        double DomainEndTimeSeconds,
        double DomainStartDistanceMeters,
        double DomainEndDistanceMeters);
    private sealed class MeshBuilder
    {
        private readonly Point3DCollection _positions = [];
        private readonly Int32Collection _indices = [];
        private readonly PointCollection _uv = [];

        public void AddPanel(Point3D a, Point3D b, Point3D c, Point3D d, double repeat = 1)
        {
            AddQuad(a, b, c, d);
            _uv.Add(new(0, 0)); _uv.Add(new(repeat, 0)); _uv.Add(new(repeat, repeat)); _uv.Add(new(0, repeat));
        }

        public void AddStrip(Point3D a, Point3D b, Point3D c, Point3D d, double start, double end, bool flip = false)
            => AddStrip(a, b, c, d, start, end, flip ? 1 : 0, flip ? 0 : 1);

        public void AddStrip(Point3D a, Point3D b, Point3D c, Point3D d,
            double start, double end, double left, double right)
        {
            AddQuad(a, b, c, d);
            _uv.Add(new(left, start)); _uv.Add(new(right, start));
            _uv.Add(new(right, end)); _uv.Add(new(left, end));
        }

        public void AddQuad(Point3D a, Point3D b, Point3D c, Point3D d)
        {
            var index = _positions.Count;
            _positions.Add(a); _positions.Add(b); _positions.Add(c); _positions.Add(d);
            _indices.Add(index); _indices.Add(index + 1); _indices.Add(index + 2);
            _indices.Add(index); _indices.Add(index + 2); _indices.Add(index + 3);
        }

        public void AddTriangle(Point3D a, Point3D b, Point3D c)
        {
            var index = _positions.Count;
            _positions.Add(a); _positions.Add(b); _positions.Add(c);
            _indices.Add(index); _indices.Add(index + 1); _indices.Add(index + 2);
        }

        public MeshGeometry3D ToMesh() => new() { Positions = _positions, TriangleIndices = _indices, TextureCoordinates = _uv };
    }
}
