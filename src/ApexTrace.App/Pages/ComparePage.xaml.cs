using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ApexTrace.App.Pages;

public partial class ComparePage : UserControl
{
    private MainViewModel? _model;
    private long _lastInputs;

    public ComparePage()
    {
        InitializeComponent();
        Chase.Click += (_, _) => ComparisonTrack.FitToView();
        Overview.Click += (_, _) => ComparisonTrack.FitToView();
        Chart.Translate = LocalizationManager.Translate;
        Inputs.IsVisibleChanged += (_, _) => RefreshInputs(true);
        Loaded += (_, _) =>
        {
            LocalizationManager.LanguageChanged += OnLanguageChanged;
            _model = DataContext as MainViewModel;
            if (_model != null) _model.PropertyChanged += OnPlaybackChanged;
            UpdateRange();
            RefreshInputs(true);
        };
        Unloaded += (_, _) =>
        {
            LocalizationManager.LanguageChanged -= OnLanguageChanged;
            if (_model != null) _model.PropertyChanged -= OnPlaybackChanged;
            _model = null;
        };
    }

    private void OnPlaybackChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ComparisonReferenceProgress)) RefreshInputs(false);
        if (e.PropertyName is nameof(MainViewModel.IsPlaying) or nameof(MainViewModel.CompareAtSameDistance)
            or nameof(MainViewModel.LapComparison)) RefreshInputs(true);
        if (e.PropertyName == nameof(MainViewModel.SelectedCorner) && sender is MainViewModel { SelectedCorner: null })
            TracesMode.IsChecked = true;
        if (e.PropertyName != nameof(MainViewModel.ComparisonDistanceMeters) || RangeMode.IsChecked != true
            || sender is not MainViewModel { SelectedCorner: { } corner } model) return;
        if (model.ComparisonDistanceMeters < corner.StartDistanceMeters - .1 ||
            model.ComparisonDistanceMeters > corner.EndDistanceMeters + .1) FullMode.IsChecked = true;
    }

    // A bounded text refresh leaves the car transforms on the render clock.
    // Seeking and pausing must always show the final position immediately.
    private void RefreshInputs(bool force)
    {
        if (!Inputs.IsVisible || _model == null) return;
        if (!force && _model.IsPlaying && !_model.IsReplayScrubbing &&
            Stopwatch.GetElapsedTime(_lastInputs).TotalMilliseconds < 50) return;
        _lastInputs = Stopwatch.GetTimestamp();
        var readings = _model.ComparisonInputs();
        CurrentInputs.Display(readings.Current);
        ReferenceInputs.Display(readings.Reference);
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => Chart.RefreshLabels();

    private void CornerTable_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        Dispatcher.InvokeAsync(UpdateRange);
    }

    private void UpdateRange()
    {
        if (CornerTable.SelectedItem is not { } item)
        {
            FullMode.IsChecked = true;
            return;
        }
        RangeMode.IsChecked = true;
        CornerTable.ScrollIntoView(item);
    }

    private void Chart_OnDistanceRequested(object sender, double distance)
    {
        if (DataContext is MainViewModel model) model.SeekComparisonDistance(distance);
    }

    private void CornerTable_OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(CornerTable, source) is DataGridRow { IsSelected: true })
            FocusSelectedCorner();
    }

    private void RangeMode_OnClick(object sender, RoutedEventArgs e) => FocusSelectedCorner();

    private void FocusSelectedCorner()
    {
        if (DataContext is MainViewModel { SelectedCorner: { } corner } model)
        {
            RangeMode.IsChecked = true;
            model.CompareAtSameDistance = true;
            model.SeekComparisonDistance(corner.ApexDistanceMeters);
        }
        else FullMode.IsChecked = true;
    }

    private void ExpandChart_OnClick(object sender, RoutedEventArgs e) =>
        SetChartExpanded(Grid.GetColumn(ChartPanel) != 0);

    private void ComparePage_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (Grid.GetColumnSpan(MapColumn) > 1) SetMapExpanded(false);
        else if (Grid.GetColumn(ChartPanel) == 0) SetChartExpanded(false);
        else return;
        e.Handled = true;
    }

    private void ExpandMap_OnClick(object sender, RoutedEventArgs e) =>
        SetMapExpanded(Grid.GetColumnSpan(MapColumn) == 1);

    internal void SetMapExpanded(bool expanded)
    {
        // A higher z-order alone still draws tens of thousands of polyline
        // segments behind the map. Leave the hidden controls in layout so
        // returning to the split view also preserves their cached geometry.
        ChartPanel.Visibility = CornerList.Visibility = expanded ? Visibility.Hidden : Visibility.Visible;
        ShowInputs.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        Sectors.Visibility = CornerDetail.Visibility = ChartPanel.Visibility;
        Grid.SetColumnSpan(MapColumn, expanded ? 2 : 1);
        Grid.SetRowSpan(MapCard, expanded ? 2 : 1);
        Panel.SetZIndex(MapColumn, expanded ? 2 : 0);
        Panel.SetZIndex(MapCard, expanded ? 1 : 0);
        if (expanded) ComparisonTrack.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        else ExpandMap.Focus();
        MapGlyph.Data = System.Windows.Media.Geometry.Parse(expanded
            ? "M1,7H7V1 M13,1V7H19 M19,13H13V19 M7,19V13H1"
            : "M1,7V1H7 M13,1H19V7 M19,13V19H13 M7,19H1V13");
    }

    private void SetChartExpanded(bool expanded)
    {
        MapColumn.Visibility = Sectors.Visibility = CornerDetail.Visibility =
            expanded ? Visibility.Hidden : Visibility.Visible;
        Grid.SetColumn(ChartPanel, expanded ? 0 : 1);
        Grid.SetColumnSpan(ChartPanel, expanded ? 2 : 1);
        Grid.SetRow(ChartPanel, expanded ? 0 : 2);
        Grid.SetRowSpan(ChartPanel, expanded ? 3 : 1);
        ExpandChart.Content = expanded ? "×  收起" : "⛶  放大";
    }
}
