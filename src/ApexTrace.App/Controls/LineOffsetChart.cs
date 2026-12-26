using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ApexTrace.Analysis;

namespace ApexTrace.App.Controls;

public sealed class LineOffsetChart : FrameworkElement
{
    private DrawingGroup? _plot;
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data),
        typeof(CornerLineComparison), typeof(LineOffsetChart), new FrameworkPropertyMetadata(null,
            FrameworkPropertyMetadataOptions.AffectsRender, (o,_) => ((LineOffsetChart)o)._plot = null));
    public static readonly DependencyProperty DistanceProperty = DependencyProperty.Register(nameof(Distance),
        typeof(double), typeof(LineOffsetChart), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public CornerLineComparison? Data
    {
        get => (CornerLineComparison?)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }
    public double Distance
    {
        get => (double)GetValue(DistanceProperty);
        set => SetValue(DistanceProperty, value);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo change)
    {
        _plot = null;
        base.OnRenderSizeChanged(change);
    }

    private double X(double s) => ActualWidth * (s - Data!.Points[0].DistanceMeters) /
        (Data.Points[^1].DistanceMeters - Data.Points[0].DistanceMeters);
    private double Y(double d) => ActualHeight * (.5 - .43 * d / Math.Max(.25, Math.Abs(Data?.PeakOffsetMeters ?? 0)));

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(7, 19, 30)), null, new Rect(RenderSize));
        if (Data is not { Points.Count: > 1 } line || ActualWidth < 1) return;
        var from = line.Points[0].DistanceMeters;
        var to = line.Points[^1].DistanceMeters;
        if (to <= from) return;
        if (_plot == null)
        {
            _plot = new();
            using (var plot = _plot.Open())
            {
                var zero = Y(0);
                var grid = new Pen(new SolidColorBrush(Color.FromRgb(47, 75, 97)), 1);
                var path = new StreamGeometry();
                var area = new StreamGeometry();
                using (var g = path.Open())
                using (var fill = area.Open())
                {
                    bool started = false;
                    double last = 0;
                    foreach (var p in line.Points)
                    {
                        if (p.OffsetMeters is not { } value)
                        {
                            if (started) fill.LineTo(new Point(last, zero), false, false);
                            started = false;
                            continue;
                        }
                        var point = new Point(X(p.DistanceMeters), Y(value));
                        if (!started)
                        {
                            fill.BeginFigure(new Point(point.X, zero), true, true);
                            g.BeginFigure(point, false, false);
                        }
                        else g.LineTo(point, true, false);
                        fill.LineTo(point, false, false);
                        started = true;
                        last = point.X;
                    }
                    if (started) fill.LineTo(new Point(last, zero), false, false);
                }
                for (int i = 1; i < 8; i++)
                {
                    double x = ActualWidth * i / 8;
                    plot.DrawLine(grid, new Point(x, 0), new Point(x, ActualHeight));
                }
                plot.DrawLine(grid, new Point(0, zero), new Point(ActualWidth, zero));
                plot.DrawGeometry(new SolidColorBrush(Color.FromArgb(64, 48, 163, 231)), null, area);
                plot.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromRgb(70, 198, 248)), 1.7), path);
            }
            _plot.Freeze();
        }
        dc.DrawDrawing(_plot);
        if (Distance < from || Distance > to || !double.IsFinite(Distance)) return;
        var cursor = X(Distance);
        dc.DrawLine(new Pen(Brushes.White, 1), new Point(cursor, 0), new Point(cursor, ActualHeight));
        if (line.OffsetAt(Distance) is { } offset)
            dc.DrawEllipse(Brushes.White, null, new Point(cursor, Y(offset)), 3, 3);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        CaptureMouse();
        Seek(e);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) Seek(e);
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();
    private void Seek(MouseEventArgs e)
    {
        if (Data is not { Points.Count: > 1 } d || ActualWidth <= 0 || DataContext is not MainViewModel m) return;
        var distance = double.Lerp(d.Points[0].DistanceMeters, d.Points[^1].DistanceMeters, Math.Clamp(e.GetPosition(this).X / ActualWidth,0,1));
        m.CompareAtSameDistance = true;
        m.SeekComparisonDistance(distance);
        e.Handled = true;
    }
}
