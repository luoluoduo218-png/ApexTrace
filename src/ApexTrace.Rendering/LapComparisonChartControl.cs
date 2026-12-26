using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ApexTrace.Core;

namespace ApexTrace.Rendering;

/// <summary>One distance axis for the two laps and the time difference computed by the analysis engine.</summary>
public sealed class LapComparisonChartControl : FrameworkElement
{
    private static DependencyProperty Register<T>(string name, T initial) => DependencyProperty.Register(
        name, typeof(T), typeof(LapComparisonChartControl),
        new FrameworkPropertyMetadata(initial, FrameworkPropertyMetadataOptions.AffectsRender,
            (sender, _) => ((LapComparisonChartControl)sender)._needsBackground = true));

    public static readonly DependencyProperty CurrentSamplesProperty =
        Register<IReadOnlyList<TelemetrySample>>(nameof(CurrentSamples), Array.Empty<TelemetrySample>());
    public static readonly DependencyProperty ReferenceSamplesProperty =
        Register<IReadOnlyList<TelemetrySample>>(nameof(ReferenceSamples), Array.Empty<TelemetrySample>());
    public static readonly DependencyProperty CurrentGapsProperty =
        Register<IReadOnlyList<bool>>(nameof(CurrentGaps), Array.Empty<bool>());
    public static readonly DependencyProperty ReferenceGapsProperty =
        Register<IReadOnlyList<bool>>(nameof(ReferenceGaps), Array.Empty<bool>());
    public static readonly DependencyProperty DeltaCurveProperty =
        Register<IReadOnlyList<DistanceDelta>>(nameof(DeltaCurve), Array.Empty<DistanceDelta>());
    public static readonly DependencyProperty RangeStartProperty = Register(nameof(RangeStart), 0d);
    public static readonly DependencyProperty RangeEndProperty = Register(nameof(RangeEnd), 0d);
    public static readonly DependencyProperty ZoomToRangeProperty = Register(nameof(ZoomToRange), false);
    public static readonly DependencyProperty CursorDistanceProperty = DependencyProperty.Register(
        nameof(CursorDistance), typeof(double), typeof(LapComparisonChartControl),
        new FrameworkPropertyMetadata(double.NaN, (sender, _) =>
        {
            var chart = (LapComparisonChartControl)sender;
            if (chart.IsVisible) chart.InvalidateVisual();
        }));

    public IReadOnlyList<TelemetrySample> CurrentSamples
    {
        get => (IReadOnlyList<TelemetrySample>?)GetValue(CurrentSamplesProperty) ?? [];
        set => SetValue(CurrentSamplesProperty, value);
    }
    public IReadOnlyList<TelemetrySample> ReferenceSamples
    {
        get => (IReadOnlyList<TelemetrySample>?)GetValue(ReferenceSamplesProperty) ?? [];
        set => SetValue(ReferenceSamplesProperty, value);
    }
    public IReadOnlyList<bool> CurrentGaps
    {
        get => (IReadOnlyList<bool>?)GetValue(CurrentGapsProperty) ?? [];
        set => SetValue(CurrentGapsProperty, value);
    }
    public IReadOnlyList<bool> ReferenceGaps
    {
        get => (IReadOnlyList<bool>?)GetValue(ReferenceGapsProperty) ?? [];
        set => SetValue(ReferenceGapsProperty, value);
    }
    public IReadOnlyList<DistanceDelta> DeltaCurve
    {
        get => (IReadOnlyList<DistanceDelta>?)GetValue(DeltaCurveProperty) ?? [];
        set => SetValue(DeltaCurveProperty, value);
    }
    public double RangeStart { get => (double)GetValue(RangeStartProperty); set => SetValue(RangeStartProperty, value); }
    public double RangeEnd { get => (double)GetValue(RangeEndProperty); set => SetValue(RangeEndProperty, value); }
    public bool ZoomToRange { get => (bool)GetValue(ZoomToRangeProperty); set => SetValue(ZoomToRangeProperty, value); }
    public double CursorDistance { get => (double)GetValue(CursorDistanceProperty); set => SetValue(CursorDistanceProperty, value); }
    public event EventHandler<double>? DistanceRequested;
    public Func<string, string> Translate { get; set; } = static text => text;

    public void RefreshLabels()
    {
        _needsBackground = true;
        InvalidateVisual();
    }

    private static readonly Brush Current = Ink(0x50ACFF);
    private static readonly Brush Reference = Ink(0xFFAD4A);
    private static readonly Brush Slower = Ink(0xFF7373);
    private static readonly Brush Faster = Ink(0x39DE99);
    private static readonly Brush Secondary = Ink(0xA7BACD);
    private static readonly Brush Axis = Ink(0x8599AE);
    private static readonly Pen GridLine = new(Ink(0x213345), 1);
    private static readonly Pen Baseline = new(Ink(0x466079), 1);
    private static readonly Typeface LabelFace = new("Segoe UI, Microsoft YaHei UI");
    private const double Left = 125;
    private double Right => ActualWidth - 7;
    private double Bottom => ActualHeight - 22;
    private double _start, _end;
    // Retain the actual rasterized static layer. Replaying a DrawingGroup
    // on every cursor update still tessellates the whole lap on WPF.
    private readonly DrawingVisual _traces = new();
    private readonly DrawingVisual _cursor = new();
    private readonly record struct Readout(string Text, Drawing Drawing);
    private Readout[] _readouts = [];
    private bool _needsBackground = true;
    private static readonly Pen CursorPen = new(Secondary, 1);

    public LapComparisonChartControl()
    {
        AddVisualChild(_traces);
        AddVisualChild(_cursor);
        IsVisibleChanged += (_, _) => { if (IsVisible) InvalidateVisual(); };
    }

    protected override int VisualChildrenCount => 2;
    protected override Visual GetVisualChild(int index) => index switch
    {
        0 => _traces, 1 => _cursor, _ => throw new ArgumentOutOfRangeException(nameof(index))
    };
    private Row[] _rows = [];

    private readonly record struct Reading(double Distance, double Value, bool Break = false);
    private sealed record Row(string Label, Reading[] A, Reading[] B, double Min, double Max, bool IsGear = false)
    {
        public double Y(double value, Rect plot) =>
            plot.Bottom - (value - Min) / (Max - Min) * plot.Height;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        _needsBackground = true;
        base.OnRenderSizeChanged(sizeInfo);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        RefreshLabels();
    }

    protected override void OnRender(DrawingContext surface)
    {
        surface.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        using var dc = _cursor.RenderOpen();
        if (_needsBackground)
        {
            using var background = _traces.RenderOpen();
            _rows = [];
            if (Right > Left && Bottom >= 120)
            {
                _traces.CacheMode = new BitmapCache(VisualTreeHelper.GetDpi(this).DpiScaleX);
                DrawChart(background);
            }
            _needsBackground = false;
            _readouts = new Readout[2 * _rows.Length];
        }
        if (_rows.Length == 0) return;

        var distance = CursorDistance;
        if (!double.IsFinite(distance) || distance < _start || distance > _end)
        {
            Text(dc, Translate("区间外"), 2, Bottom + 10, Secondary);
            return;
        }
        var x = X(distance);
        dc.DrawLine(CursorPen, new Point(x, 0), new Point(x, Bottom));
        Text(dc, $"{distance:F1} m", 2, Bottom + 10, Brushes.White, 12);
        for (var i = 0; i < _rows.Length; i++)
        {
            var row = _rows[i];
            var plot = RowBounds(i);
            var a = Interpolate(row.A, distance, row.IsGear);
            var b = Interpolate(row.B, distance, row.IsGear);
            var firstInk = i != 0 ? Current : a > 0 ? Slower : a < 0 ? Faster : Secondary;
            var textY = plot.Top + plot.Height / 2 + 8;
            if (i == 0)
                Text(dc, double.IsFinite(a) ? $"{a:+0.000;-0.000;0.000} s" : "—", 2, textY, firstInk);
            else
            {
                DrawReading(dc, 2 * i, Format(a), 2, textY, Current);
                DrawReading(dc, 2 * i + 1, Format(b), 47, textY, Reference);
            }
            if (double.IsFinite(b)) dc.DrawEllipse(Reference, null, new Point(x, row.Y(b, plot)), 4, 4);
            if (double.IsFinite(a)) dc.DrawEllipse(firstInk, null, new Point(x, row.Y(a, plot)), 2.65, 2.65);
        }
    }

    // Most integer readouts repeat across frames. Keep one glyph drawing per
    // slot and discard it with the chart on layout, DPI and language changes.
    private void DrawReading(DrawingContext dc, int slot, string value, double x, double y, Brush brush)
    {
        ref var last = ref _readouts[slot];
        if (last.Text != value)
        {
            var drawing = new DrawingGroup();
            using (var label = drawing.Open()) Text(label, value, x, y, brush);
            drawing.Freeze();
            last = new(value, drawing);
        }
        dc.DrawDrawing(last.Drawing);
    }

    private void DrawChart(DrawingContext dc)
    {
        var length = DeltaCurve.Count > 0 ? DeltaCurve[^1].DistanceMeters :
            CurrentSamples.Concat(ReferenceSamples).Select(s => s.LapDistanceMeters)
                .Where(double.IsFinite).DefaultIfEmpty().Max();
        var hasRange = RangeStart >= 0 && RangeEnd > RangeStart && RangeStart < length;
        _start = ZoomToRange && hasRange ? RangeStart : 0;
        _end = ZoomToRange && hasRange ? Math.Min(length, RangeEnd) : length;
        if (!(_end > _start) || !double.IsFinite(_end) || CurrentSamples.Count == 0 || ReferenceSamples.Count == 0)
        {
            _rows = [];
            Text(dc, Translate("选择两圈后查看同一距离的遥测曲线"), ActualWidth / 2, ActualHeight / 2, Secondary, 13, .5);
            return;
        }

        var delta = DeltaCurve.Select(d => new Reading(d.DistanceMeters, d.DeltaSeconds)).ToArray();
        var offset = ZoomToRange && hasRange ? Interpolate(delta, _start, false) : double.NaN;
        if (double.IsFinite(offset))
            for (var i = 0; i < delta.Length; i++) delta[i] = new Reading(delta[i].Distance, delta[i].Value - offset);
        var limits = Extent(delta, [], double.IsFinite(offset) ? 0.02 : 0.1);
        _rows =
        [
            new(double.IsFinite(offset) ? "区间时间差 · s" : "累计时间差 · s", delta, [], Math.Min(0, limits.Min), Math.Max(0, limits.Max)),
            TelemetryRow("速度 · km/h", s => s.SpeedMetersPerSecond * 3.6, 20),
            TelemetryRow("制动 · %", s => s.Brake * 100, 10, (0, 100)),
            TelemetryRow("油门 · %", s => s.Throttle * 100, 10, (0, 100)),
            TelemetryRow("转向 · %", s => s.Steering * 100, 10, symmetric: true),
            TelemetryRow("挡位", s => s.Gear, 1, isGear: true)
        ];
        if (hasRange && !ZoomToRange)
            dc.DrawRectangle(Ink(0x132E48), null, new Rect(new Point(X(RangeStart), 0), new Point(X(Math.Min(length, RangeEnd)), Bottom)));

        var ticks = Math.Clamp((int)((Right - Left) / 85), 2, 10);
        for (var i = 0; i <= ticks; i++)
        {
            var ratio = (double)i / ticks;
            var distance = _start + ratio * (_end - _start);
            var x = X(distance);
            dc.DrawLine(GridLine, new Point(x, 0), new Point(x, Bottom));
            Text(dc, $"{distance:F0} m", x, Bottom + 10, Secondary, 10, i == ticks ? 1 : i == 0 ? 0 : .5);
        }
        for (var i = 0; i < _rows.Length; i++)
        {
            var row = _rows[i];
            var plot = RowBounds(i);
            Text(dc, Translate(row.Label), 2, plot.Top + plot.Height / 2 - 8, Secondary, 11);
            Text(dc, row.Max.ToString("0.##"), Left - 7, plot.Top, Axis, 10, 1);
            Text(dc, row.Min.ToString("0.##"), Left - 7, plot.Bottom, Axis, 10, 1);
            dc.DrawLine(GridLine, plot.TopLeft, plot.TopRight);
            dc.DrawLine(GridLine, plot.BottomLeft, plot.BottomRight);
            if (row.Min <= 0 && row.Max >= 0)
                dc.DrawLine(Baseline, new Point(Left, row.Y(0, plot)), new Point(Right, row.Y(0, plot)));
            if (i == 0)
            {
                var zero = row.Y(0, plot);
                var trace = Path(row, row.A, plot);
                Stroke(dc, trace, Slower, new Rect(plot.Left, plot.Top - 1, plot.Width, zero - plot.Top + 1));
                Stroke(dc, trace, Faster, new Rect(plot.Left, zero, plot.Width, plot.Bottom - zero + 1));
            }
            else
            {
                var clip = Rect.Inflate(plot, 0, 1.5);
                Stroke(dc, Path(row, row.B, plot), Reference, clip);
                Stroke(dc, Path(row, row.A, plot), Current, clip);
            }
        }
    }

    private Row TelemetryRow(string label, Func<TelemetrySample, double> read, double tick,
        (double Min, double Max)? fixedRange = null, bool symmetric = false, bool isGear = false)
    {
        Reading[] Project(IReadOnlyList<TelemetrySample> samples, IReadOnlyList<bool> gaps)
        {
            var result = new List<Reading>(samples.Count);
            var disconnect = true;
            for (var i = 0; i < samples.Count; i++)
            {
                var sample = samples[i];
                var distance = sample.LapDistanceMeters;
                if (!double.IsFinite(distance) || distance < 0 || (result.Count > 0 && distance < result[^1].Distance))
                {
                    disconnect = true;
                    continue;
                }
                result.Add(new Reading(distance, read(sample), disconnect || i < gaps.Count && gaps[i]));
                disconnect = false;
            }
            return result.ToArray();
        }

        var a = Project(CurrentSamples, CurrentGaps);
        var b = Project(ReferenceSamples, ReferenceGaps);
        var (min, max) = fixedRange ?? Extent(a, b, tick);
        if (symmetric) { max = Math.Max(Math.Abs(min), Math.Abs(max)); min = -max; }
        return new(label, a, b, min, max, isGear);
    }

    private (double Min, double Max) Extent(Reading[] first, Reading[] second, double tick)
    {
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        foreach (var p in first.Concat(second))
        {
            if (p.Distance < _start || p.Distance > _end || !double.IsFinite(p.Value)) continue;
            min = Math.Min(min, p.Value);
            max = Math.Max(max, p.Value);
        }
        if (min > max) return (0, tick);
        min = Math.Floor(min / tick) * tick;
        return (min, Math.Max(min + tick, Math.Ceiling(max / tick) * tick));
    }

    private StreamGeometry Path(Row row, Reading[] points, Rect plot)
    {
        var path = new StreamGeometry();
        using var context = path.Open();
        var last = new Point(double.NaN, double.NaN);
        for (var i = 0; i < points.Length; i++)
        {
            var p = points[i];
            if (p.Distance < _start && i + 1 < points.Length && points[i + 1].Distance < _start) continue;
            if (!double.IsFinite(p.Value)) { last.Y = double.NaN; continue; }
            var next = new Point(X(p.Distance), row.Y(p.Value, plot));
            if (p.Break || !double.IsFinite(last.Y)) context.BeginFigure(next, false, false);
            else
            {
                if (row.IsGear && next.Y != last.Y) context.LineTo(new Point(next.X, last.Y), true, false);
                context.LineTo(next, true, false);
            }
            last = next;
            if (p.Distance >= _end) break;
        }
        return path;
    }

    private static double Interpolate(Reading[] points, double distance, bool step)
    {
        var low = 0;
        var high = points.Length;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (points[middle].Distance <= distance) low = middle + 1;
            else high = middle;
        }
        if (low == 0) return double.NaN;
        var before = points[low - 1];
        if (before.Distance == distance) return before.Value;
        if (low >= points.Length || points[low].Break) return double.NaN;
        var after = points[low];
        return step ? before.Value :
            before.Value + (after.Value - before.Value) * ((distance - before.Distance) / (after.Distance - before.Distance));
    }

    private static void Stroke(DrawingContext dc, Geometry path, Brush color, Rect clip)
    {
        dc.PushClip(new RectangleGeometry(clip));
        dc.DrawGeometry(null, new Pen(color, 1.7) { LineJoin = PenLineJoin.Round }, path);
        dc.Pop();
    }

    private void Text(DrawingContext dc, string text, double x, double y, Brush ink, double size = 11, double align = 0)
    {
        var label = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            LabelFace, size, ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(label, new Point(x - label.Width * align, y - label.Height / 2));
    }

    private Rect RowBounds(int i) => new(Left, i * Bottom / _rows.Length + 7, Right - Left, Bottom / _rows.Length - 14);
    private double X(double distance) => Left + (Right - Left) * (distance - _start) / (_end - _start);
    private static string Format(double value) => double.IsFinite(value) ? $"{value:F0}" : "—";
    private static SolidColorBrush Ink(int rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var x = e.GetPosition(this).X;
        if (_rows.Length == 0 || x < Left || x > Right) return;
        CaptureMouse();
        Seek(x);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) Seek(e.GetPosition(this).X);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!IsMouseCaptured) return;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    private void Seek(double x)
    {
        var fraction = Math.Clamp((x - Left) / (Right - Left), 0, 1);
        DistanceRequested?.Invoke(this, _start + fraction * (_end - _start));
    }
}
