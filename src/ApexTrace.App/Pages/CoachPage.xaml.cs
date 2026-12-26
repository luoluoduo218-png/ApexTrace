using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ApexTrace.App.Pages;

public partial class CoachPage : UserControl
{
    private MainViewModel? _model;
    private readonly Stopwatch _clock = new();
    private double _anchor;
    private bool _slow;

    public CoachPage()
    {
        InitializeComponent();
        Follow.Click += (_, _) => PracticeMap.FitToView();
        Overhead.Click += (_, _) => PracticeMap.FitToView();
        Loaded += (_, _) =>
        {
            _model = DataContext as MainViewModel;
            if (_model != null) _model.PropertyChanged += ModelChanged;
            ChooseCamera();
        };
        Unloaded += (_, _) =>
        {
            Stop();
            if (_model != null) _model.PropertyChanged -= ModelChanged;
            _model = null;
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Space || e.OriginalSource is Button or ComboBox || e.IsRepeat) return;
            Toggle();
            e.Handled = true;
        };
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MainViewModel.PracticePlot))
        {
            Stop();
            PracticeNotes.ScrollToTop();
        }
        if (args.PropertyName is nameof(MainViewModel.UseThreeDimensionalMaps) or nameof(MainViewModel.IsTargetMode))
            ChooseCamera();
    }

    private void ChooseCamera()
    {
        if (_model is { UseThreeDimensionalMaps: true, IsTargetMode: false }) Follow.IsChecked = true;
        else Overhead.IsChecked = true;
    }

    private void Stop()
    {
        if (!_clock.IsRunning) return;
        _clock.Stop();
        CompositionTarget.Rendering -= Frame;
        Play.Content = LocalizationManager.Translate("循环播放");
    }

    private void Play_OnClick(object sender, RoutedEventArgs e) => Toggle();

    private void Toggle()
    {
        if (_clock.IsRunning) { Stop(); return; }
        if (_model?.PracticePlot is not { } plot || !(plot.EndTime > plot.StartTime)) return;
        double now = plot.Read(_model.PracticeMeters).Seconds;
        _anchor = double.IsFinite(now) && now < plot.EndTime ? now : plot.StartTime;
        _slow = Slow.IsChecked == true;
        Play.Content = LocalizationManager.Translate("暂停");
        _clock.Restart();
        CompositionTarget.Rendering += Frame;
    }

    private void Frame(object? sender, EventArgs e)
    {
        if (_model?.PracticePlot is not { } plot || _model.CurrentPage != PageKind.Coach || !IsVisible)
        {
            Stop();
            return;
        }
        var length = plot.EndTime - plot.StartTime;
        var t = plot.StartTime + (_anchor - plot.StartTime + _clock.Elapsed.TotalSeconds * (_slow ? .5 : 1)) % length;
        if (_slow != (Slow.IsChecked == true))
        {
            _slow = Slow.IsChecked == true;
            _anchor = t;
            _clock.Restart();
        }
        _model.PracticeMeters = plot.DistanceAt(t);
    }

    private void Seek(double meters)
    {
        Stop();
        if (_model?.PracticePlot is { } plot)
            _model.PracticeMeters = Math.Clamp(meters, plot.Start, plot.End);
    }

    private void Graph_Seek(object sender, double d) => Seek(d);
    private void Reset_OnClick(object sender, RoutedEventArgs e) => Seek(_model?.PracticePlot?.Start ?? 0);
    private void Focus_OnClick(object sender, RoutedEventArgs e) => Seek(_model?.PracticePlot?.Focus ?? 0);
    private void Segment_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: LinePart { Segment: var p } }) Seek((p.StartMeters + p.EndMeters) / 2);
    }
}
