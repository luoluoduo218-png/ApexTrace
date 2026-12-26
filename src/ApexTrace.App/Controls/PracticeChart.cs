using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ApexTrace.App.Controls;

/// <summary>Retain the static trace during playback. Only the cursor is redrawn each frame.</summary>
public sealed class PracticeChart : FrameworkElement
{
    private const double Inset = 46;
    private const double Right = 13;
    private static readonly Brush GridBrush = Ink("#22384E"), Axis = Ink("#829AB5"), Zero = Ink("#50708F"),
        Green = Ink("#38DFA3"), Red = Ink("#FF746E"), Blue = Ink("#63B8FF"), Orange = Ink("#FFB354"),
        CursorInk = Ink("#E1F1FF");
    private static readonly Typeface Face = new("Segoe UI Variable");
    private DrawingGroup? _background;
    private double Span => Math.Max(1, ActualWidth - Inset - Right);
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data),
        typeof(PracticeTrace), typeof(PracticeChart), new FrameworkPropertyMetadata(null,
            FrameworkPropertyMetadataOptions.AffectsRender, (o, _) => ((PracticeChart)o)._background = null));
    public static readonly DependencyProperty DistanceProperty = DependencyProperty.Register(nameof(Distance),
        typeof(double), typeof(PracticeChart), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public PracticeTrace? Data { get => (PracticeTrace?)GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public double Distance { get => (double)GetValue(DistanceProperty); set => SetValue(DistanceProperty, value); }
    public event EventHandler<double>? Seek;

    private static SolidColorBrush Ink(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    public PracticeChart()
    {
        Focusable = true;
        Cursor = Cursors.Cross;
        ClipToBounds = true;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo change)
    {
        _background = null;
        base.OnRenderSizeChanged(change);
    }

    private double X(double meters) => Inset + Span * (meters - Data!.Start) / (Data.End - Data.Start);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (Data == null || ActualHeight < 58 || Span < 60) return;
        if (_background == null)
        {
            _background = new DrawingGroup();
            using (var g = _background.Open()) Plot(g, Data);
            _background.Freeze();
        }
        dc.DrawDrawing(_background);
        double x = X(Distance);
        if (!double.IsFinite(x)) return;
        dc.DrawLine(new Pen(CursorInk, 1.2), new Point(x, 4), new Point(x, ActualHeight - 17));
        dc.DrawEllipse(CursorInk, null, new Point(x, 5), 3, 3);
    }

    private void Plot(DrawingContext dc, PracticeTrace plot)
    {
        double top = 7, bottom = ActualHeight - 20;
        double divide = plot.HasPair ? double.Lerp(top, bottom, .56) : top;
        double brakeTop = divide + (plot.HasPair ? 10 : 1);
        var grid = new Pen(GridBrush, .8);
        double scale = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Label(string text, double x, double y, Brush brush, double align = 0)
        {
            var label = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, 10.5, brush, scale);
            dc.DrawText(label, new Point(Math.Clamp(x - align * label.Width, 0, Math.Max(0, ActualWidth - label.Width)), y));
        }

        var ticks = Math.Clamp((int)(Span / 85), 3, 8);
        for (int i = 0; i <= ticks; i++)
        {
            var d = double.Lerp(plot.Start, plot.End, i / (double)ticks);
            var x = X(d);
            dc.DrawLine(grid, new(x, top), new(x, bottom));
            Label($"{d:F0} m", x, bottom + 4, Axis, .5);
        }
        foreach (var y in new[] { top, divide, brakeTop, bottom })
            dc.DrawLine(grid, new(Inset, y), new(Inset + Span, y));

        foreach (var (from, to) in plot.TargetGaps)
            dc.DrawRectangle(Ink("#44F6B66D"), null, new Rect(X(from), top, Math.Max(2, X(to) - X(from)), bottom - top));

        double lo = Math.Min(-.01, plot.Samples.Select(p => p.Delta).Where(double.IsFinite).DefaultIfEmpty().Min());
        double hi = Math.Max(.01, plot.Samples.Select(p => p.Delta).Where(double.IsFinite).DefaultIfEmpty().Max());
        double DeltaY(double d) => divide - (divide - top) * (d - lo) / (hi - lo);
        if (plot.HasPair)
        {
            dc.DrawLine(new Pen(Zero, 1), new(Inset, DeltaY(0)), new(Inset + Span, DeltaY(0)));
            Label($"+{hi:F2}", Inset - 6, top - 6, Axis, 1);
            Label($"{lo:F2}", Inset - 6, divide - 7, Axis, 1);
            if (divide - top > 42) Label("Δ s", Inset - 6, (top + divide) / 2 - 6, Axis, 1);
            // A baseline split keeps losses red and gains green, also at zero crossings.
            var trace = Geometry(p => p.Delta, DeltaY);
            dc.PushClip(new RectangleGeometry(new Rect(Inset, top - 2, Span, DeltaY(0) - top + 2)));
            dc.DrawGeometry(null, new Pen(Red, 1.7), trace);
            dc.Pop();
            dc.PushClip(new RectangleGeometry(new Rect(Inset, DeltaY(0), Span, divide - DeltaY(0) + 2)));
            dc.DrawGeometry(null, new Pen(Green, 1.7), trace);
            dc.Pop();
        }

        Label("100%", Inset - 6, brakeTop - 5, Axis, 1);
        Label("0", Inset - 6, bottom - 8, Axis, 1);
        double PedalY(double value) => bottom - value * (bottom - brakeTop);
        if (plot.HasPair)
        {
            var style = new DashStyle([4, 3], 0);
            dc.PushOpacity(.70);
            dc.DrawGeometry(null, new Pen(Green, 1.1) { DashStyle = style }, Geometry(p => p.ReferenceThrottle, PedalY));
            dc.DrawGeometry(null, new Pen(Red, 1.1) { DashStyle = style }, Geometry(p => p.ReferenceBrake, PedalY));
            dc.Pop();
        }
        dc.DrawGeometry(null, new Pen(Green, 1.5), Geometry(p => p.Throttle, PedalY));
        dc.DrawGeometry(null, new Pen(Red, 1.5), Geometry(p => p.Brake, PedalY));
        if (!plot.IsTarget)
        {
            var marker = new Pen(Orange, 1.1) { DashStyle = DashStyles.Dash };
            dc.DrawLine(marker, new(X(plot.Focus), top), new(X(plot.Focus), bottom));
        }
        else if (plot.Segments.Count > 1)
        {
            int n = 0;
            foreach (var segment in plot.Segments)
            {
                var x = X(segment.StartMeters);
                var w = X(segment.EndMeters) - x;
                Brush brush = segment.IsTransition ? Orange : n++ % 2 == 0 ? Blue : Green;
                dc.DrawRectangle(brush, null, new Rect(x, 0, Math.Max(1, w - 1), 3));
            }
        }

        StreamGeometry Geometry(Func<TraceValue, double> read, Func<double, double> y)
        {
            var result = new StreamGeometry();
            using (var ctx = result.Open())
            {
                bool start = true;
                foreach (var sample in plot.Samples)
                {
                    var v = read(sample);
                    if (!double.IsFinite(v)) { start = true; continue; }
                    var point = new Point(X(sample.Meters), y(v));
                    if (start) ctx.BeginFigure(point, false, false);
                    else ctx.LineTo(point, true, false);
                    start = false;
                }
            }
            result.Freeze();
            return result;
        }
    }

    private void SeekAt(MouseEventArgs e)
    {
        if (Data == null) return;
        var progress = Math.Clamp((e.GetPosition(this).X - Inset) / Span, 0, 1);
        Seek?.Invoke(this, double.Lerp(Data.Start, Data.End, progress));
        e.Handled = true;
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        CaptureMouse();
        SeekAt(e);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) SeekAt(e);
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        SeekAt(e);
        ReleaseMouseCapture();
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Data == null) return;
        var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        var d = e.Key switch
        {
            Key.Home => Data.Start, Key.End => Data.End, Key.Left => Distance - step, Key.Right => Distance + step,
            _ => double.NaN
        };
        if (!double.IsFinite(d)) return;
        Seek?.Invoke(this, Math.Clamp(d, Data.Start, Data.End));
        e.Handled = true;
    }
}
