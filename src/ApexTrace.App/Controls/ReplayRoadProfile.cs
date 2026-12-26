using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ApexTrace.App.Controls;

/// <summary>A time-aligned, seekable elevation trace. Only the cursor changes during playback.</summary>
public sealed class ReplayRoadProfile : FrameworkElement
{
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(nameof(Progress),
        typeof(double), typeof(ReplayRoadProfile), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty IsScrubbingProperty = DependencyProperty.Register(nameof(IsScrubbing),
        typeof(bool), typeof(ReplayRoadProfile), new FrameworkPropertyMetadata(false));

    private static readonly Typeface Typeface = new("Segoe UI");
    private const double AxisWidth = 54;
    private const double Top = 6;
    private const double RightInset = 4;
    private double ChartWidth => Math.Max(1, ActualWidth - AxisWidth - RightInset);
    private double Baseline => Math.Max(Top + 1, ActualHeight - 16);
    private DrawingGroup? _trace;
    private ReplayProfileSeries? _series;

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public bool IsScrubbing
    {
        get => (bool)GetValue(IsScrubbingProperty);
        set => SetValue(IsScrubbingProperty, value);
    }

    public ReplayProfileSeries? Series
    {
        get => _series;
        set
        {
            if (_series == value) return;
            EndScrub();
            _series = value;
            _trace = null;
            Cursor = value?.HasProfile == true ? Cursors.SizeWE : Cursors.Arrow;
            InvalidateVisual();
        }
    }

    public ReplayRoadProfile()
    {
        SizeChanged += (_, _) =>
        {
            _trace = null;
            InvalidateVisual();
        };
        Unloaded += (_, _) => EndScrub();
        IsVisibleChanged += (_, _) => { if (!IsVisible) EndScrub(); };
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Series?.HasProfile != true || !CaptureMouse()) return;
        SetCurrentValue(IsScrubbingProperty, true);
        Seek(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) Seek(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        Seek(e);
        EndScrub();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        SetCurrentValue(IsScrubbingProperty, false);
    }

    private void EndScrub()
    {
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    private void Seek(MouseEventArgs e)
    {
        SetCurrentValue(ProgressProperty, Math.Clamp((e.GetPosition(this).X - AxisWidth) / ChartWidth, 0, 1));
        GetBindingExpression(ProgressProperty)?.UpdateSource();
        e.Handled = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Series is not { HasProfile: true } data || ActualWidth < 100 || ActualHeight < 24) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        _trace ??= DrawTrace(data);
        dc.DrawDrawing(_trace);
        if (!double.IsFinite(Progress)) return;
        var x = AxisWidth + Math.Clamp(Progress, 0, 1) * ChartWidth;
        dc.DrawLine(new Pen(Brushes.White, 1.3), new Point(x, 1), new Point(x, Baseline + 2));
        if (data.At(Progress).ElevationMeters is { } elevation)
            dc.DrawEllipse(Brushes.White, new Pen(Brushes.DeepSkyBlue, 2),
                new Point(x, Y(data, elevation)), 3.5, 3.5);
    }

    private double Y(ReplayProfileSeries data, double elevation)
    {
        var range = Math.Max(0.2, data.Maximum - data.Minimum);
        var center = (data.Maximum + data.Minimum) / 2;
        return (Top + Baseline) / 2 - (elevation - center) * (Baseline - Top) / range;
    }

    private DrawingGroup DrawTrace(ReplayProfileSeries data)
    {
        var trace = new DrawingGroup();
        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var edge = line.Open())
        using (var fill = area.Open())
        {
            bool active = false;
            double lastX = 0;
            foreach (var item in data.Readings)
            {
                if (active && (item.BreakBefore || !item.ElevationMeters.HasValue))
                {
                    fill.LineTo(new Point(lastX, Baseline), true, false);
                    active = false;
                }
                if (item.ElevationMeters is not { } height) continue;
                var p = new Point(AxisWidth + item.Progress * ChartWidth, Y(data, height));
                if (!active)
                {
                    edge.BeginFigure(p, false, false);
                    fill.BeginFigure(new Point(p.X, Baseline), true, true);
                    active = true;
                }
                else edge.LineTo(p, true, true);
                fill.LineTo(p, true, true);
                lastX = p.X;
            }
            if (active) fill.LineTo(new Point(lastX, Baseline), true, false);
        }

        using (var dc = trace.Open())
        {
            var grid = new Pen(new SolidColorBrush(Color.FromRgb(34, 59, 80)), 1);
            var labels = new SolidColorBrush(Color.FromRgb(150, 174, 196));
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            void Label(string value, double x, double y, double align)
            {
                var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    Typeface, 10, labels, dpi);
                dc.DrawText(text, new Point(x - align * text.Width, y));
            }
            foreach (double y in new[] { Top, (Top + Baseline) / 2, Baseline })
                dc.DrawLine(grid, new Point(AxisWidth, y), new Point(AxisWidth + ChartWidth, y));
            Label($"{data.Maximum:F1} m", AxisWidth - 8, Top - 6, 1);
            Label($"{data.Minimum:F1} m", AxisWidth - 8, Baseline - 6, 1);
            for (var i = 0; i <= 8; i++)
            {
                var x = AxisWidth + i * ChartWidth / 8;
                dc.DrawLine(grid, new Point(x, Top), new Point(x, Baseline));
                var seconds = (int)Math.Round(data.DurationSeconds * i / 8);
                Label($"{seconds / 60:00}:{seconds % 60:00}", x, Baseline + 1, i == 8 ? 1 : i == 0 ? 0 : .5);
            }
            var gradient = new LinearGradientBrush(Color.FromArgb(105, 58, 197, 255),
                Color.FromArgb(12, 33, 138, 245), 90);
            dc.DrawGeometry(gradient, null, area);
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromRgb(102, 212, 255)), 1.55), line);
        }
        trace.Freeze();
        return trace;
    }
}
