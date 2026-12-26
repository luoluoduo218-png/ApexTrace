using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ApexTrace.Core;

namespace ApexTrace.Rendering;

public enum Track3DCameraMode
{
    Chase,
    Overview,
    Corner
}

/// <summary>
/// Keeps the established Skia track-map API while lazily hosting the 3-D replay view.
/// The 3-D child is not constructed until it is requested, which keeps library lists
/// and the default 2-D experience inexpensive.
/// </summary>
public sealed class TrackMapControl : Grid
{
    public static readonly DependencyProperty TrackPointsProperty = DependencyProperty.Register(
        nameof(TrackPoints), typeof(IReadOnlyList<TrackPoint>), typeof(TrackMapControl),
        new FrameworkPropertyMetadata(Array.Empty<TrackPoint>()));

    public static readonly DependencyProperty RoadPointsProperty = DependencyProperty.Register(
        nameof(RoadPoints), typeof(IReadOnlyList<TrackPoint>), typeof(TrackMapControl),
        new FrameworkPropertyMetadata(Array.Empty<TrackPoint>()));

    public static readonly DependencyProperty FocusPointsProperty = DependencyProperty.Register(
        nameof(FocusPoints), typeof(IReadOnlyList<TrackPoint>), typeof(TrackMapControl),
        new FrameworkPropertyMetadata(Array.Empty<TrackPoint>()));

    public static readonly DependencyProperty PitLanePathsProperty = DependencyProperty.Register(
        nameof(PitLanePaths), typeof(IReadOnlyList<IReadOnlyList<TrackPoint>>), typeof(TrackMapControl),
        new FrameworkPropertyMetadata(Array.Empty<IReadOnlyList<TrackPoint>>()));

    public static readonly DependencyProperty DynamicTrackPointsProperty = DependencyProperty.Register(
        nameof(DynamicTrackPoints), typeof(IReadOnlyList<TrackPoint>), typeof(TrackMapControl),
        new FrameworkPropertyMetadata(Array.Empty<TrackPoint>()));

    public static readonly DependencyProperty ReferencePointsProperty = DependencyProperty.Register(
        nameof(ReferencePoints), typeof(IReadOnlyList<TrackPoint>), typeof(TrackMapControl),
        new FrameworkPropertyMetadata(Array.Empty<TrackPoint>()));

    public static readonly DependencyProperty FastestLapPointsProperty = DependencyProperty.Register(
        nameof(FastestLapPoints), typeof(IReadOnlyList<TrackPoint>), typeof(TrackMapControl),
        new FrameworkPropertyMetadata(Array.Empty<TrackPoint>()));

    public static readonly DependencyProperty CurrentPointProperty = DependencyProperty.Register(
        nameof(CurrentPoint), typeof(TrackPoint), typeof(TrackMapControl),
        new FrameworkPropertyMetadata(null));

    public static readonly DependencyProperty LapTracesProperty = DependencyProperty.Register(
        nameof(LapTraces), typeof(IReadOnlyList<LapTrace>), typeof(TrackMapControl),
        new FrameworkPropertyMetadata(Array.Empty<LapTrace>()));

    public static readonly DependencyProperty SelectedLapTraceIdProperty = DependencyProperty.Register(
        nameof(SelectedLapTraceId), typeof(int), typeof(TrackMapControl),
        new FrameworkPropertyMetadata(-1));

    public static readonly DependencyProperty CurrentProgressProperty = DependencyProperty.Register(
        nameof(CurrentProgress), typeof(double), typeof(TrackMapControl),
        new FrameworkPropertyMetadata(0d));

    public static readonly DependencyProperty ReferenceProgressProperty = DependencyProperty.Register(
        nameof(ReferenceProgress), typeof(double), typeof(TrackMapControl),
        new FrameworkPropertyMetadata(double.NaN));

    public static readonly DependencyProperty FastestLapProgressProperty = DependencyProperty.Register(
        nameof(FastestLapProgress), typeof(double), typeof(TrackMapControl),
        new FrameworkPropertyMetadata(double.NaN));

    public static readonly DependencyProperty AlwaysShowFastestLapProperty = DependencyProperty.Register(
        nameof(AlwaysShowFastestLap), typeof(bool), typeof(TrackMapControl),
        new FrameworkPropertyMetadata(false));

    public static readonly DependencyProperty EventsProperty = DependencyProperty.Register(
        nameof(Events), typeof(IReadOnlyList<DrivingEvent>), typeof(TrackMapControl),
        new FrameworkPropertyMetadata(Array.Empty<DrivingEvent>()));

    public static readonly DependencyProperty ReferenceColorProperty = DependencyProperty.Register(
        nameof(ReferenceColor), typeof(string), typeof(TrackMapControl),
        new FrameworkPropertyMetadata("#FF9D2E"));

    public static readonly DependencyProperty IsThreeDimensionalProperty = DependencyProperty.Register(
        nameof(IsThreeDimensional), typeof(bool), typeof(TrackMapControl),
        new FrameworkPropertyMetadata(false, OnDisplayModeChanged));

    public static readonly DependencyProperty CameraModeProperty = DependencyProperty.Register(
        nameof(CameraMode), typeof(Track3DCameraMode), typeof(TrackMapControl),
        new FrameworkPropertyMetadata(Track3DCameraMode.Chase));

    public static readonly DependencyProperty ShowEnvironmentProperty = DependencyProperty.Register(
        nameof(ShowEnvironment), typeof(bool), typeof(TrackMapControl), new FrameworkPropertyMetadata(true));

    public static readonly DependencyProperty SceneryProperty = DependencyProperty.Register(
        nameof(Scenery), typeof(TrackScenery), typeof(TrackMapControl), new FrameworkPropertyMetadata(null));

    public static readonly DependencyProperty ShowBankCoverageProperty = DependencyProperty.Register(
        nameof(ShowBankCoverage), typeof(bool), typeof(TrackMapControl), new FrameworkPropertyMetadata(false));

    public bool ShowBankCoverage
    {
        get => (bool)GetValue(ShowBankCoverageProperty);
        set => SetValue(ShowBankCoverageProperty, value);
    }

    public TrackScenery? Scenery
    {
        get => (TrackScenery?)GetValue(SceneryProperty);
        set => SetValue(SceneryProperty, value);
    }

    public bool ShowEnvironment
    {
        get => (bool)GetValue(ShowEnvironmentProperty);
        set => SetValue(ShowEnvironmentProperty, value);
    }

    public static readonly DependencyProperty CameraResetTokenProperty = DependencyProperty.Register(
        nameof(CameraResetToken), typeof(int), typeof(TrackMapControl),
        new FrameworkPropertyMetadata(0));

    private readonly TrackCanvasControl _flatView;
    private TrackReplay3DControl? _threeDimensionalView;

    public TrackMapControl()
    {
        ClipToBounds = true;
        _flatView = new TrackCanvasControl();
        BindFlatView();
        Children.Add(_flatView);
    }

    public IReadOnlyList<TrackPoint> TrackPoints
    {
        get => (IReadOnlyList<TrackPoint>)GetValue(TrackPointsProperty);
        set => SetValue(TrackPointsProperty, value);
    }

    public IReadOnlyList<TrackPoint> RoadPoints
    {
        get => (IReadOnlyList<TrackPoint>)GetValue(RoadPointsProperty);
        set => SetValue(RoadPointsProperty, value);
    }

    public IReadOnlyList<TrackPoint> FocusPoints
    {
        get => (IReadOnlyList<TrackPoint>)GetValue(FocusPointsProperty);
        set => SetValue(FocusPointsProperty, value);
    }

    public IReadOnlyList<IReadOnlyList<TrackPoint>> PitLanePaths
    {
        get => (IReadOnlyList<IReadOnlyList<TrackPoint>>)GetValue(PitLanePathsProperty);
        set => SetValue(PitLanePathsProperty, value);
    }

    public IReadOnlyList<TrackPoint> DynamicTrackPoints
    {
        get => (IReadOnlyList<TrackPoint>)GetValue(DynamicTrackPointsProperty);
        set => SetValue(DynamicTrackPointsProperty, value);
    }

    public IReadOnlyList<TrackPoint> ReferencePoints
    {
        get => (IReadOnlyList<TrackPoint>)GetValue(ReferencePointsProperty);
        set => SetValue(ReferencePointsProperty, value);
    }

    public IReadOnlyList<TrackPoint> FastestLapPoints
    {
        get => (IReadOnlyList<TrackPoint>)GetValue(FastestLapPointsProperty);
        set => SetValue(FastestLapPointsProperty, value);
    }

    public TrackPoint? CurrentPoint
    {
        get => GetValue(CurrentPointProperty) as TrackPoint;
        set => SetValue(CurrentPointProperty, value);
    }

    public IReadOnlyList<LapTrace> LapTraces
    {
        get => (IReadOnlyList<LapTrace>)GetValue(LapTracesProperty);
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

    public IReadOnlyList<DrivingEvent> Events
    {
        get => (IReadOnlyList<DrivingEvent>)GetValue(EventsProperty);
        set => SetValue(EventsProperty, value);
    }

    public string ReferenceColor
    {
        get => (string)GetValue(ReferenceColorProperty);
        set => SetValue(ReferenceColorProperty, value);
    }

    public bool IsThreeDimensional
    {
        get => (bool)GetValue(IsThreeDimensionalProperty);
        set => SetValue(IsThreeDimensionalProperty, value);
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
        if (IsThreeDimensional)
        {
            EnsureThreeDimensionalView().FitToView();
            return;
        }

        _flatView.FitToView();
    }

    public void ZoomBy(double factor)
    {
        if (!double.IsFinite(factor) || factor <= 0) return;
        if (IsThreeDimensional)
        {
            EnsureThreeDimensionalView().ZoomBy(factor);
            return;
        }

        _flatView.ZoomBy(factor);
    }

    // A short recording dropout must neither move the car to the next available
    // frame early nor remove the measured start of the lap from the 3-D path.
    internal static bool IsMotionGap(IReadOnlyList<TrackPoint> points, TrackPoint before, TrackPoint after)
    {
        if (points.Count < 2 || before.TimeSeconds < 0 || after.TimeSeconds < 0) return false;
        var averagePeriod = (points[^1].TimeSeconds - points[0].TimeSeconds) / (points.Count - 1);
        return TelemetryPathBuilder.IsMotionGap(after.TimeSeconds - before.TimeSeconds,
            double.Hypot(after.X - before.X, after.Y - before.Y), averagePeriod);
    }

    private static void OnDisplayModeChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs _)
    {
        var control = (TrackMapControl)dependencyObject;
        if (control.IsThreeDimensional)
        {
            var view = control.EnsureThreeDimensionalView();
            view.Visibility = Visibility.Visible;
            control._flatView.Visibility = Visibility.Collapsed;
        }
        else
        {
            control._flatView.Visibility = Visibility.Visible;
            if (control._threeDimensionalView is not null)
                control._threeDimensionalView.Visibility = Visibility.Collapsed;
        }
    }

    private TrackReplay3DControl EnsureThreeDimensionalView()
    {
        if (_threeDimensionalView is not null) return _threeDimensionalView;

        _threeDimensionalView = new TrackReplay3DControl();
        Bind(_threeDimensionalView, TrackReplay3DControl.TrackPointsProperty, nameof(TrackPoints));
        Bind(_threeDimensionalView, TrackReplay3DControl.RoadPointsProperty, nameof(RoadPoints));
        Bind(_threeDimensionalView, TrackReplay3DControl.FocusPointsProperty, nameof(FocusPoints));
        Bind(_threeDimensionalView, TrackReplay3DControl.PitLanePathsProperty, nameof(PitLanePaths));
        Bind(_threeDimensionalView, TrackReplay3DControl.DynamicTrackPointsProperty, nameof(DynamicTrackPoints));
        Bind(_threeDimensionalView, TrackReplay3DControl.ReferencePointsProperty, nameof(ReferencePoints));
        Bind(_threeDimensionalView, TrackReplay3DControl.FastestLapPointsProperty, nameof(FastestLapPoints));
        Bind(_threeDimensionalView, TrackReplay3DControl.CurrentPointProperty, nameof(CurrentPoint));
        Bind(_threeDimensionalView, TrackReplay3DControl.LapTracesProperty, nameof(LapTraces));
        Bind(_threeDimensionalView, TrackReplay3DControl.SelectedLapTraceIdProperty, nameof(SelectedLapTraceId));
        Bind(_threeDimensionalView, TrackReplay3DControl.CurrentProgressProperty, nameof(CurrentProgress));
        Bind(_threeDimensionalView, TrackReplay3DControl.ReferenceProgressProperty, nameof(ReferenceProgress));
        Bind(_threeDimensionalView, TrackReplay3DControl.FastestLapProgressProperty, nameof(FastestLapProgress));
        Bind(_threeDimensionalView, TrackReplay3DControl.AlwaysShowFastestLapProperty, nameof(AlwaysShowFastestLap));
        Bind(_threeDimensionalView, TrackReplay3DControl.CameraModeProperty, nameof(CameraMode));
        Bind(_threeDimensionalView, TrackReplay3DControl.ShowEnvironmentProperty, nameof(ShowEnvironment));
        Bind(_threeDimensionalView, TrackReplay3DControl.SceneryProperty, nameof(Scenery));
        Bind(_threeDimensionalView, TrackReplay3DControl.ShowBankCoverageProperty, nameof(ShowBankCoverage));
        Bind(_threeDimensionalView, TrackReplay3DControl.CameraResetTokenProperty, nameof(CameraResetToken));
        Children.Add(_threeDimensionalView);
        Panel.SetZIndex(_threeDimensionalView, 1);
        return _threeDimensionalView;
    }

    private void BindFlatView()
    {
        Bind(_flatView, TrackCanvasControl.TrackPointsProperty, nameof(TrackPoints));
        Bind(_flatView, TrackCanvasControl.RoadPointsProperty, nameof(RoadPoints));
        Bind(_flatView, TrackCanvasControl.FocusPointsProperty, nameof(FocusPoints));
        Bind(_flatView, TrackCanvasControl.PitLanePathsProperty, nameof(PitLanePaths));
        Bind(_flatView, TrackCanvasControl.DynamicTrackPointsProperty, nameof(DynamicTrackPoints));
        Bind(_flatView, TrackCanvasControl.CurrentPointProperty, nameof(CurrentPoint));
        Bind(_flatView, TrackCanvasControl.ReferencePointsProperty, nameof(ReferencePoints));
        Bind(_flatView, TrackCanvasControl.LapTracesProperty, nameof(LapTraces));
        Bind(_flatView, TrackCanvasControl.SelectedLapTraceIdProperty, nameof(SelectedLapTraceId));
        Bind(_flatView, TrackCanvasControl.CurrentProgressProperty, nameof(CurrentProgress));
        Bind(_flatView, TrackCanvasControl.ReferenceProgressProperty, nameof(ReferenceProgress));
        Bind(_flatView, TrackCanvasControl.EventsProperty, nameof(Events));
        Bind(_flatView, TrackCanvasControl.ReferenceColorProperty, nameof(ReferenceColor));
    }

    private void Bind(DependencyObject target, DependencyProperty property, string path) =>
        BindingOperations.SetBinding(target, property, new Binding(path)
        {
            Source = this,
            Mode = BindingMode.OneWay
        });
}
