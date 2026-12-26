using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ApexTrace.App.Controls;
using ApexTrace.Core;
using ApexTrace.Rendering;

namespace ApexTrace.App.Pages;
public partial class ReplayPage : UserControl
{
    private bool _isInspecting;
    private ReplayRoadReference? _reference;
    private MainViewModel? _model;

    public ReplayPage() => InitializeComponent();

    private void EventLog_OnDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is DataGrid grid && e.OriginalSource is DependencyObject element &&
            ItemsControl.ContainerFromElement(grid, element) is DataGridRow { Item: ReplayEventRow row }
            && DataContext is MainViewModel model)
            model.SeekReplayEvent(row);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel) return;
        ApplyPanelRatio(viewModel.ReplayTrackPanelRatio);
        _model = viewModel;
        _model.PropertyChanged += OnPlaybackChanged;
        if (_isInspecting) ShowSurfaceInspector();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_model != null) _model.PropertyChanged -= OnPlaybackChanged;
        _model = null;
        RoadProfile.Series = null;
        _reference = null;
    }

    private void OnPlaybackChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_isInspecting || sender is not MainViewModel model) return;
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.UseThreeDimensionalMaps) when !model.UseThreeDimensionalMaps:
                ShowSurfaceInspector(false);
                break;
            case nameof(MainViewModel.TrackPoints):
            case nameof(MainViewModel.ReplayTrackPoints):
                LoadProfile(model);
                break;
            case nameof(MainViewModel.ReplayProgress):
                DisplayPosition(model.ReplayProgress);
                break;
        }
    }

    private void Camera_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: Track3DCameraMode mode }) return;
        if (ReplayTrack.CameraMode == mode) ReplayTrack.FitToView();
        else ReplayTrack.CameraMode = mode;
    }

    private void Inspector_OnClick(object sender, RoutedEventArgs e) => ShowSurfaceInspector(!_isInspecting);

    private void Page_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_isInspecting || e.Key != Key.Escape) return;
        ShowSurfaceInspector(false);
        e.Handled = true;
    }

    public void ShowSurfaceInspector(bool expanded = true)
    {
        if (DataContext is not MainViewModel model) return;
        _isInspecting = expanded && model.UseThreeDimensionalMaps;
        // Span the original columns so returning to the instruments preserves the user's split.
        Grid.SetColumnSpan(TrackContainer, _isInspecting ? 3 : 1);
        StatisticsColumn.Width = _isInspecting ? new GridLength(1.15, GridUnitType.Star) : new GridLength(0);
        TelemetryPanel.Visibility = PanelSplitter.Visibility = EventTimeline.Visibility = EventHeading.Visibility =
            _isInspecting ? Visibility.Collapsed : Visibility.Visible;
        RoadProfile.Visibility = SurfaceStatistics.Visibility = ProfileHeading.Visibility =
            _isInspecting ? Visibility.Visible : Visibility.Collapsed;
        InspectorButton.Content = _isInspecting ? "↙ 回到仪表" : "赛道剖面 ↗";
        NoElevation.Visibility = Visibility.Collapsed;
        if (_isInspecting) LoadProfile(model);
        else RoadProfile.Series = null;
    }

    private void LoadProfile(MainViewModel model)
    {
        var road = model.TrackPoints;
        if (_reference is null || !ReferenceEquals(_reference.Road, road))
        {
            _reference = new ReplayRoadReference(road);
            var summary = RoadSurfaceSummary.Measure(road);
            var hasRoad = road.Count > 1 && road.Any(point => point.Surface != null);
            string Coverage(double value) => hasRoad ? $"{value * 100:0.#}%" : "—";
            LeftCoverage.Text = Coverage(summary.LeftCoverage);
            RightCoverage.Text = Coverage(summary.RightCoverage);
            BankCoverage.Text = Coverage(summary.BankCoverage);
            GapCount.Text = hasRoad ? summary.GapCount.ToString() : "—";
            static string ShowError(double meters) => meters < 0.001 ? "<0.001" : $"{meters:F3}";
            HoldoutValue.Text = summary is { HoldoutMedianMeters: { } median, HoldoutP95Meters: { } p95 }
                ? $"{ShowError(median)} / {ShowError(p95)} m" : "—";
        }
        var profile = new ReplayProfileSeries(_reference, model.ReplayTrackPoints,
            model.ReplayStartSeconds, model.ReplayDurationSeconds);
        RoadProfile.Series = profile;
        NoElevation.Visibility = profile.HasProfile ? Visibility.Collapsed : Visibility.Visible;
        HeightRange.Text = profile.HasProfile ? $"Δh  {profile.Maximum - profile.Minimum:F1} m" : "—";
        HeightCoverage.Text = profile.HasProfile ? $"{profile.CoverageByTime * 100:0.#}%" : "—";
        DisplayPosition(model.ReplayProgress);
    }

    private void DisplayPosition(double progress)
    {
        if (RoadProfile.Series is not { } profile) return;
        var sample = profile.At(progress);
        DistanceValue.Text = sample.DistanceMeters is { } d ? $"{d:F1} m" : "—";
        ElevationValue.Text = sample.ElevationMeters is { } h ? $"{h:F2} m" : "—";
        GradeValue.Text = sample.Grade is { } g ? $"{g * 100:+0.0;-0.0;0.0}%" : "—";
        BankValue.Text = sample.BankSlope is { } b ? $"{Math.Atan(b) * 180 / Math.PI:+0.0;-0.0;0.0}°" : "—";
    }

    private void MainGridSplitter_OnDragCompleted(object sender, DragCompletedEventArgs e)
    {
        var total = TrackPanelColumn.ActualWidth + DataPanelColumn.ActualWidth;
        if (total <= 0 || DataContext is not MainViewModel viewModel) return;
        viewModel.SaveReplayTrackPanelRatio(TrackPanelColumn.ActualWidth / total);
    }
    private void ApplyPanelRatio(double ratio)
    {
        ratio = Math.Clamp(ratio, 0.28, 0.72);
        TrackPanelColumn.Width = new GridLength(ratio, GridUnitType.Star);
        DataPanelColumn.Width = new GridLength(1 - ratio, GridUnitType.Star);
    }
    private void ZoomIn_OnClick(object sender, RoutedEventArgs e) => ReplayTrack.ZoomBy(1.2);
    private void ZoomOut_OnClick(object sender, RoutedEventArgs e) => ReplayTrack.ZoomBy(0.82);
    private void Fit_OnClick(object sender, RoutedEventArgs e) => ReplayTrack.FitToView();
}
