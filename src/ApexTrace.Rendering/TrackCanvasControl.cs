using System.Windows;
using System.Windows.Input;
using ApexTrace.Core;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;

namespace ApexTrace.Rendering;

public sealed class TrackCanvasControl : SKElement
{
    public static readonly DependencyProperty TrackPointsProperty = DependencyProperty.Register(
        nameof(TrackPoints), typeof(IReadOnlyList<TrackPoint>), typeof(TrackCanvasControl),
        new FrameworkPropertyMetadata(Array.Empty<TrackPoint>(), FrameworkPropertyMetadataOptions.AffectsRender, OnStaticMapChanged));

    public static readonly DependencyProperty RoadPointsProperty = DependencyProperty.Register(
        nameof(RoadPoints), typeof(IReadOnlyList<TrackPoint>), typeof(TrackCanvasControl),
        new FrameworkPropertyMetadata(Array.Empty<TrackPoint>(), FrameworkPropertyMetadataOptions.AffectsRender, OnStaticMapChanged));

    public static readonly DependencyProperty FocusPointsProperty = DependencyProperty.Register(
        nameof(FocusPoints), typeof(IReadOnlyList<TrackPoint>), typeof(TrackCanvasControl),
        new FrameworkPropertyMetadata(Array.Empty<TrackPoint>(), (control, _) => ((TrackCanvasControl)control).FitToView()));

    public static readonly DependencyProperty PitLanePathsProperty = DependencyProperty.Register(
        nameof(PitLanePaths), typeof(IReadOnlyList<IReadOnlyList<TrackPoint>>), typeof(TrackCanvasControl),
        new FrameworkPropertyMetadata(Array.Empty<IReadOnlyList<TrackPoint>>(),
            FrameworkPropertyMetadataOptions.AffectsRender, OnStaticMapChanged));

    public static readonly DependencyProperty DynamicTrackPointsProperty = DependencyProperty.Register(
        nameof(DynamicTrackPoints), typeof(IReadOnlyList<TrackPoint>), typeof(TrackCanvasControl),
        new FrameworkPropertyMetadata(Array.Empty<TrackPoint>(), FrameworkPropertyMetadataOptions.AffectsRender, OnDynamicMapChanged));

    public static readonly DependencyProperty CurrentPointProperty = DependencyProperty.Register(
        nameof(CurrentPoint), typeof(TrackPoint), typeof(TrackCanvasControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ReferencePointsProperty = DependencyProperty.Register(
        nameof(ReferencePoints), typeof(IReadOnlyList<TrackPoint>), typeof(TrackCanvasControl),
        new FrameworkPropertyMetadata(Array.Empty<TrackPoint>(), FrameworkPropertyMetadataOptions.AffectsRender, OnStaticMapChanged));

    public static readonly DependencyProperty LapTracesProperty = DependencyProperty.Register(
        nameof(LapTraces), typeof(IReadOnlyList<LapTrace>), typeof(TrackCanvasControl),
        new FrameworkPropertyMetadata(Array.Empty<LapTrace>(), FrameworkPropertyMetadataOptions.AffectsRender, OnStaticMapChanged));

    public static readonly DependencyProperty SelectedLapTraceIdProperty = DependencyProperty.Register(
        nameof(SelectedLapTraceId), typeof(int), typeof(TrackCanvasControl),
        new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender, OnStaticMapChanged));

    public static readonly DependencyProperty CurrentProgressProperty = DependencyProperty.Register(
        nameof(CurrentProgress), typeof(double), typeof(TrackCanvasControl),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ReferenceProgressProperty = DependencyProperty.Register(
        nameof(ReferenceProgress), typeof(double), typeof(TrackCanvasControl),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty EventsProperty = DependencyProperty.Register(
        nameof(Events), typeof(IReadOnlyList<DrivingEvent>), typeof(TrackCanvasControl),
        new FrameworkPropertyMetadata(Array.Empty<DrivingEvent>(), FrameworkPropertyMetadataOptions.AffectsRender, OnStaticMapChanged));

    public static readonly DependencyProperty ReferenceColorProperty = DependencyProperty.Register(
        nameof(ReferenceColor), typeof(string), typeof(TrackCanvasControl),
        new FrameworkPropertyMetadata("#FF9D2E", FrameworkPropertyMetadataOptions.AffectsRender, OnStaticMapChanged));

    private double _zoom = 1;
    private Vector _pan;
    private Point? _dragStart;
    private Vector _panAtDragStart;
    private SKPicture? _staticLayer;
    private int _staticLayerWidth;
    private int _staticLayerHeight;
    private IReadOnlyList<TrackPoint> _renderCurrentPoints = [];
    private IReadOnlyList<TrackPoint> _renderReferencePoints = [];
    private TransformInfo? _renderTransform;

    public TrackCanvasControl()
    {
        Focusable = true;
        PaintSurface += OnPaintSurface;
        MouseWheel += OnMouseWheel;
        MouseLeftButtonDown += OnMouseDown;
        MouseLeftButtonUp += OnMouseUp;
        MouseMove += OnMouseMove;
        Unloaded += (_, _) => InvalidateStaticLayer();
        Cursor = Cursors.Hand;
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
        get => (IReadOnlyList<TrackPoint>?)GetValue(FocusPointsProperty) ?? [];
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

    public TrackPoint? CurrentPoint
    {
        get => GetValue(CurrentPointProperty) as TrackPoint;
        set => SetValue(CurrentPointProperty, value);
    }

    public IReadOnlyList<TrackPoint> ReferencePoints
    {
        get => (IReadOnlyList<TrackPoint>)GetValue(ReferencePointsProperty);
        set => SetValue(ReferencePointsProperty, value);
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

    public void FitToView()
    {
        _zoom = 1;
        _pan = default;
        InvalidateStaticLayer();
        InvalidateVisual();
    }

    public void ZoomBy(double factor)
    {
        _zoom = Math.Clamp(_zoom * factor, 0.4, 8);
        InvalidateStaticLayer();
        InvalidateVisual();
    }

    private void OnPaintSurface(object? sender, SKPaintSurfaceEventArgs e)
    {
        var canvas = e.Surface.Canvas;
        canvas.Clear(SKColor.Parse("#07111D"));
        EnsureStaticLayer(e.Info.Width, e.Info.Height);
        if (_staticLayer is not null) canvas.DrawPicture(_staticLayer);
        if (_renderTransform is not { } transform) return;

        var dynamicPoints = DynamicTrackPoints.ToArray();
        if (dynamicPoints.Length > 1)
            DrawPath(canvas, dynamicPoints, transform, SKColor.Parse("#4E9DFF"), 3, false);

        if (_renderReferencePoints.Count > 0 && double.IsFinite(ReferenceProgress))
            DrawPosition(canvas, _renderReferencePoints, ReferenceProgress, transform, ParseColor(ReferenceColor, "#FF9D2E"), 8);
        if (CurrentPoint is { } current && double.IsFinite(current.X) && double.IsFinite(current.Y))
        {
            var location = Transform(current, transform);
            using var halo = new SKPaint { Color = SKColors.White.WithAlpha(100), IsAntialias = true };
            using var car = new SKPaint { Color = SKColors.White, IsAntialias = true };
            canvas.DrawCircle(location, 11, halo);
            canvas.DrawCircle(location, 4.5f, car);
        }
        else if (_renderCurrentPoints.Count > 0 && double.IsFinite(CurrentProgress))
            DrawPosition(canvas, _renderCurrentPoints, CurrentProgress, transform,
                _renderReferencePoints.Count > 1 ? SKColor.Parse("#50ACFF") : SKColors.White);
    }

    private static void OnStaticMapChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs _) =>
        ((TrackCanvasControl)dependencyObject).InvalidateStaticLayer();

    private static void OnDynamicMapChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs _)
    {
        var control = (TrackCanvasControl)dependencyObject;
        if (control.RoadPoints.Count < 2 && control.TrackPoints.Count < 2)
            control.InvalidateStaticLayer();
    }

    private void EnsureStaticLayer(int width, int height)
    {
        if (width <= 0 || height <= 0) return;
        if (_staticLayer is not null && _staticLayerWidth == width && _staticLayerHeight == height) return;
        InvalidateStaticLayer();

        // Bindings may supply live collections. Hold one immutable render frame so a
        // producer cannot change Count between the bounds check and indexed access.
        var trackPoints = TrackPoints.ToArray();
        var roadPoints = RoadPoints.ToArray();
        var pitLanePaths = PitLanePaths.Where(path => path.Count > 1)
            .Select(path => path.ToArray()).ToArray();
        var referencePoints = ReferencePoints.ToArray();
        var events = Events.ToArray();
        var lapTraces = LapTraces
            .Where(trace => trace.Points.Count > 1)
            .Select(trace => trace with { Points = trace.Points.ToArray() })
            .ToArray();
        var transformPoints = roadPoints
            .Concat(trackPoints)
            .Concat(pitLanePaths.SelectMany(path => path))
            .Concat(roadPoints.Length < 2 && trackPoints.Length < 2 ? DynamicTrackPoints : [])
            .Concat(referencePoints)
            .Concat(lapTraces.SelectMany(trace => trace.Points))
            .ToArray();

        using var recorder = new SKPictureRecorder();
        var canvas = recorder.BeginRecording(new SKRect(0, 0, width, height));
        DrawGrid(canvas, width, height);
        if (transformPoints.Length < 2)
        {
            DrawEmptyMessage(canvas, width, height);
            _staticLayer = recorder.EndRecording();
            _staticLayerWidth = width;
            _staticLayerHeight = height;
            return;
        }

        // Focus changes only the camera. Both complete timelines stay intact.
        var focus = FocusPoints.Where(point => double.IsFinite(point.X) && double.IsFinite(point.Y)).ToArray();
        var transform = focus.Length > 1
            ? CalculateTransform(focus, width, height, marginMeters: 12)
            : CalculateTransform(transformPoints, width, height);
        _renderTransform = transform;
        _renderReferencePoints = referencePoints;
        var road = roadPoints.Length > 1 ? roadPoints : trackPoints;
        if (lapTraces.Length == 0)
        {
            if (road.Length > 1)
            {
                DrawRoad(canvas, road, transform);
            }
            foreach (var pitLane in pitLanePaths)
                DrawPath(canvas, pitLane, transform, SKColor.Parse("#718A95"), 2.5f, true);
            if (trackPoints.Length > 1)
            {
                DrawPath(canvas, trackPoints, transform, SKColor.Parse("#2B8CFF"), 5, false);
            }
            if (referencePoints.Length > 1)
            {
                DrawPath(canvas, referencePoints, transform, ParseColor(ReferenceColor, "#FF9D2E"), 3, true);
            }
            if (trackPoints.Length > 0)
            {
                if (events.Length > 0) DrawEventMarkers(canvas, trackPoints, events, transform);
                _renderCurrentPoints = trackPoints;
            }
        }
        else
        {
            if (road.Length > 1)
            {
                DrawRoad(canvas, road, transform);
            }
            foreach (var pitLane in pitLanePaths)
                DrawPath(canvas, pitLane, transform, SKColor.Parse("#718A95"), 2.5f, true);
            foreach (var trace in lapTraces.Where(trace => trace.TraceId != SelectedLapTraceId && !trace.IsBest)
                         .OrderBy(trace => trace.IsValid))
            {
                var color = trace.IsValid ? SKColor.Parse("#2B8CFF").WithAlpha(105) : SKColor.Parse("#7B8796").WithAlpha(135);
                DrawPath(canvas, trace.Points, transform, color, trace.IsValid ? 2.2f : 2.5f, !trace.IsValid);
            }
            foreach (var trace in lapTraces.Where(trace => trace.IsBest && trace.TraceId != SelectedLapTraceId))
            {
                DrawPath(canvas, trace.Points, transform, SKColor.Parse("#32B7FF").WithAlpha(230), 3.8f, false);
            }
            var selected = ResolveSelectedTrace(lapTraces, SelectedLapTraceId);
            if (selected is not null)
            {
                DrawPath(canvas, selected.Points, transform, SKColor.Parse("#0D4F98").WithAlpha(190), 9, false);
                DrawPath(canvas, selected.Points, transform, SKColor.Parse("#4E9DFF"), 4.5f, false);
            }
            if (referencePoints.Length > 1)
            {
                DrawPath(canvas, referencePoints, transform, ParseColor(ReferenceColor, "#FF9D2E"), 3, true);
            }
            if (selected is not null)
            {
                _renderCurrentPoints = selected.Points;
            }
        }
        if (road.FirstOrDefault(point => point.IsTimingLine) is { } timingLine)
            DrawStartFinish(canvas, timingLine, transform);

        _staticLayer = recorder.EndRecording();
        _staticLayerWidth = width;
        _staticLayerHeight = height;
    }

    private static LapTrace? ResolveSelectedTrace(IReadOnlyList<LapTrace> traces, int selectedTraceId)
    {
        var selected = traces.FirstOrDefault(trace => trace.TraceId == selectedTraceId);
        if (selected is not null || selectedTraceId >= 0) return selected;
        return traces.FirstOrDefault(trace => trace.IsBest) ?? traces.LastOrDefault();
    }

    private void InvalidateStaticLayer()
    {
        _staticLayer?.Dispose();
        _staticLayer = null;
        _staticLayerWidth = 0;
        _staticLayerHeight = 0;
        _renderCurrentPoints = [];
        _renderReferencePoints = [];
        _renderTransform = null;
    }

    private static void DrawPosition(
        SKCanvas canvas,
        IReadOnlyList<TrackPoint> points,
        double progress,
        TransformInfo transform,
        SKColor color,
        float radius = 5)
    {
        if (points.Count == 0) return;
        var current = Transform(PointAtProgress(points, progress), transform);
        using var halo = new SKPaint { Color = color.WithAlpha(70), IsAntialias = true };
        using var car = new SKPaint { Color = color, IsAntialias = true };
        canvas.DrawCircle(current, radius + 7, halo);
        canvas.DrawCircle(current, radius, car);
    }

    private static TrackPoint PointAtProgress(IReadOnlyList<TrackPoint> points, double progress)
    {
        if (points.Count == 0) return new TrackPoint(0, 0, 0);
        if (points.Count == 1) return points[0];

        var normalized = Math.Clamp(double.IsFinite(progress) ? progress : 0, 0, 1);
        if (normalized <= 0) return points[0];
        if (normalized >= 1) return points[^1];

        var firstTime = points[0].TimeSeconds;
        var lastTime = points[^1].TimeSeconds;
        if (double.IsFinite(firstTime) && double.IsFinite(lastTime) && lastTime > firstTime)
        {
            var targetTime = firstTime + (lastTime - firstTime) * normalized;
            var low = 1;
            var high = points.Count - 1;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (points[middle].TimeSeconds < targetTime) low = middle + 1;
                else high = middle;
            }

            var before = points[low - 1];
            var after = points[low];
            var timeSpan = after.TimeSeconds - before.TimeSeconds;
            if (targetTime < after.TimeSeconds && TrackMapControl.IsMotionGap(points, before, after)) return before;
            if (double.IsFinite(timeSpan) && timeSpan > 0)
                return InterpolatePoint(before, after, (targetTime - before.TimeSeconds) / timeSpan);
        }

        var scaledIndex = normalized * (points.Count - 1);
        var beforeIndex = Math.Clamp((int)Math.Floor(scaledIndex), 0, points.Count - 2);
        return InterpolatePoint(points[beforeIndex], points[beforeIndex + 1], scaledIndex - beforeIndex);
    }

    private static TrackPoint InterpolatePoint(TrackPoint before, TrackPoint after, double fraction)
    {
        var amount = Math.Clamp(double.IsFinite(fraction) ? fraction : 0, 0, 1);
        return before with
        {
            DistanceMeters = Lerp(before.DistanceMeters, after.DistanceMeters, amount),
            X = Lerp(before.X, after.X, amount),
            Y = Lerp(before.Y, after.Y, amount),
            ElevationMeters = Lerp(before.ElevationMeters, after.ElevationMeters, amount),
            TimeSeconds = Lerp(before.TimeSeconds, after.TimeSeconds, amount)
        };
    }

    private static double Lerp(double before, double after, double amount) =>
        double.IsFinite(before) && double.IsFinite(after) ? before + (after - before) * amount : before;

    private static void DrawGrid(SKCanvas canvas, int width, int height)
    {
        using var paint = new SKPaint { Color = SKColor.Parse("#102235"), StrokeWidth = 1 };
        for (var x = 0; x < width; x += 64) canvas.DrawLine(x, 0, x, height, paint);
        for (var y = 0; y < height; y += 64) canvas.DrawLine(0, y, width, y, paint);
    }

    private static void DrawEmptyMessage(SKCanvas canvas, int width, int height)
    {
        using var paint = new SKPaint { Color = SKColor.Parse("#233243"), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2 };
        canvas.DrawCircle(width / 2f, height / 2f, 28, paint);
        canvas.DrawLine(width / 2f - 12, height / 2f, width / 2f + 12, height / 2f, paint);
    }

    private static void DrawPath(SKCanvas canvas, IReadOnlyList<TrackPoint> points, TransformInfo transform, SKColor color, float width, bool dashed)
    {
        using var path = new SKPath();
        var first = Transform(points[0], transform);
        path.MoveTo(first);
        var distanceBreakThreshold = CalculateBreakThreshold(points, static (before, after) =>
            Math.Abs(after.DistanceMeters - before.DistanceMeters));
        var positionBreakThreshold = CalculateBreakThreshold(points, static (before, after) =>
            Math.Sqrt(Math.Pow(after.X - before.X, 2) + Math.Pow(after.Y - before.Y, 2)));
        for (var index = 1; index < points.Count; index++)
        {
            var before = points[index - 1];
            var current = points[index];
            var distanceStep = current.DistanceMeters - before.DistanceMeters;
            var positionStep = Math.Sqrt(Math.Pow(current.X - before.X, 2) + Math.Pow(current.Y - before.Y, 2));
            var transformed = Transform(current, transform);
            if (!double.IsFinite(distanceStep) || !double.IsFinite(positionStep)
                || TrackMapControl.IsMotionGap(points, before, current)
                || distanceStep < -1 || distanceStep > distanceBreakThreshold || positionStep > positionBreakThreshold)
            {
                path.MoveTo(transformed);
            }
            else
            {
                path.LineTo(transformed);
            }
        }
        using var paint = new SKPaint
        {
            Color = color,
            StrokeWidth = width,
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            PathEffect = dashed ? SKPathEffect.CreateDash([12, 10], 0) : null
        };
        canvas.DrawPath(path, paint);
    }

    private static void DrawRoad(SKCanvas canvas, IReadOnlyList<TrackPoint> points, TransformInfo transform)
    {
        // The Broadcast route carries a reference line, not asphalt boundaries.
        // Keep unmeasured stretches as a guide instead of inventing a pixel width.
        DrawPath(canvas, points, transform, SKColor.Parse("#365067"), 1.5f, false);
        using var asphalt = new SKPaint { Color = SKColor.Parse("#273F50"), IsAntialias = true };
        using var observedEdge = new SKPaint { Color = SKColor.Parse("#9DB6C3"), IsAntialias = true };
        using var redCurb = new SKPaint { Color = SKColor.Parse("#CD2B31"), IsAntialias = true };
        using var whiteCurb = new SKPaint { Color = SKColor.Parse("#E1E7EC"), IsAntialias = true };
        for (var index = 1; index < points.Count; index++)
        {
            var before = points[index - 1];
            var after = points[index];
            var dx = after.X - before.X;
            var dy = after.Y - before.Y;
            var length = Math.Sqrt(dx * dx + dy * dy);
            if (!double.IsFinite(length) || length < 0.01 || length > 35
                || after.DistanceMeters < before.DistanceMeters - 1
                || after.DistanceMeters - before.DistanceMeters > 45) continue;

            var normalX = dy / length;
            var normalY = -dx / length;
            var beforeLeft = RoadHalfWidth(before, left: true);
            var afterLeft = RoadHalfWidth(after, left: true);
            var beforeRight = RoadHalfWidth(before, left: false);
            var afterRight = RoadHalfWidth(after, left: false);
            if (beforeLeft is { } leftA && afterLeft is { } leftB
                && beforeRight is { } rightA && afterRight is { } rightB)
            {
                DrawRoadBand(canvas, before, after, normalX, normalY,
                    -rightA, leftA, -rightB, leftB, transform, asphalt);
            }
            if (beforeLeft is { } edgeLeftA && afterLeft is { } edgeLeftB)
                DrawRoadBand(canvas, before, after, normalX, normalY,
                    edgeLeftA - 0.08, edgeLeftA + 0.08,
                    edgeLeftB - 0.08, edgeLeftB + 0.08, transform, observedEdge);
            if (beforeRight is { } edgeRightA && afterRight is { } edgeRightB)
                DrawRoadBand(canvas, before, after, normalX, normalY,
                    -edgeRightA - 0.08, -edgeRightA + 0.08,
                    -edgeRightB - 0.08, -edgeRightB + 0.08, transform, observedEdge);
            var curbPaint = ((int)Math.Floor(before.DistanceMeters / 4) & 1) == 0 ? redCurb : whiteCurb;
            if (before.HasLeftCurb && after.HasLeftCurb && beforeLeft is { } curbLeftA && afterLeft is { } curbLeftB)
                DrawRoadBand(canvas, before, after, normalX, normalY,
                    curbLeftA, curbLeftA + 0.75, curbLeftB, curbLeftB + 0.75, transform, curbPaint);
            if (before.HasRightCurb && after.HasRightCurb && beforeRight is { } curbRightA && afterRight is { } curbRightB)
                DrawRoadBand(canvas, before, after, normalX, normalY,
                    -curbRightA - 0.75, -curbRightA, -curbRightB - 0.75, -curbRightB, transform, curbPaint);
        }
    }

    private static double? RoadHalfWidth(TrackPoint point, bool left)
    {
        var width = left ? point.LeftTrackEdgeMeters : point.RightTrackEdgeMeters;
        if (width is null && point.TrackEdgeMeters is { } signedEdge)
            width = left && signedEdge < 0 ? -signedEdge
                : !left && signedEdge > 0 ? signedEdge : null;
        return width is { } value && double.IsFinite(value) && value is >= 0.25 and <= 30
            ? value : null;
    }

    private static void DrawRoadBand(SKCanvas canvas, TrackPoint before, TrackPoint after,
        double normalX, double normalY, double beforeOuter, double beforeInner,
        double afterOuter, double afterInner, TransformInfo transform, SKPaint paint)
    {
        SKPoint Offset(TrackPoint point, double distance) => Transform(
            point with { X = point.X + normalX * distance, Y = point.Y + normalY * distance }, transform);
        using var band = new SKPath();
        band.MoveTo(Offset(before, beforeOuter));
        band.LineTo(Offset(before, beforeInner));
        band.LineTo(Offset(after, afterInner));
        band.LineTo(Offset(after, afterOuter));
        band.Close();
        canvas.DrawPath(band, paint);
    }

    private static double CalculateBreakThreshold(
        IReadOnlyList<TrackPoint> points,
        Func<TrackPoint, TrackPoint, double> measure)
    {
        var steps = Enumerable.Range(1, points.Count - 1)
            .Select(index => measure(points[index - 1], points[index]))
            .Where(step => double.IsFinite(step) && step > 0.01)
            .Order()
            .ToArray();
        var typicalStep = steps.Length == 0 ? 0 : steps[steps.Length / 2];
        return Math.Max(60, typicalStep * 8);
    }

    private static void DrawStartFinish(SKCanvas canvas, TrackPoint point, TransformInfo transform)
    {
        var p = Transform(point, transform);
        using var white = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var dark = new SKPaint { Color = SKColor.Parse("#07111D"), IsAntialias = true };
        for (var row = 0; row < 4; row++)
        for (var column = 0; column < 2; column++)
        {
            canvas.DrawRect(p.X - 8 + column * 8, p.Y - 16 + row * 8, 8, 8, (row + column) % 2 == 0 ? white : dark);
        }
    }

    private static void DrawEventMarkers(SKCanvas canvas, IReadOnlyList<TrackPoint> points, IReadOnlyList<DrivingEvent> events, TransformInfo transform)
    {
        var visibleEvents = new List<DrivingEvent>();
        foreach (var item in events.Where(item => item.Type is DrivingEventType.BrakeStarted or DrivingEventType.TurnIn
                     or DrivingEventType.Apex or DrivingEventType.ThrottleStarted))
        {
            var sameCategoryNearby = visibleEvents.Any(existing => existing.Type == item.Type
                && Math.Abs(existing.LapDistanceMeters - item.LapDistanceMeters) < 120);
            if (!sameCategoryNearby) visibleEvents.Add(item);
            if (visibleEvents.Count == 18) break;
        }
        for (var index = 0; index < visibleEvents.Count; index++)
        {
            var item = visibleEvents[index];
            var nearest = points.MinBy(point => Math.Abs(point.DistanceMeters - item.LapDistanceMeters));
            if (nearest is null) continue;
            var position = Transform(nearest, transform);
            var color = item.Type switch
            {
                DrivingEventType.BrakeStarted or DrivingEventType.PeakBrake => SKColor.Parse("#F04444"),
                DrivingEventType.Apex or DrivingEventType.TurnIn => SKColor.Parse("#F5B942"),
                _ => SKColor.Parse("#20C76F")
            };
            using var halo = new SKPaint { Color = SKColors.White, IsAntialias = true };
            using var marker = new SKPaint { Color = color, IsAntialias = true };
            using var label = new SKPaint { Color = SKColors.White, IsAntialias = true, TextSize = 12 };
            canvas.DrawCircle(position, 6, halo);
            canvas.DrawCircle(position, 4, marker);
            canvas.DrawText($"T{index + 1}", position.X + 7, position.Y - 7, label);
        }
    }

    private static SKColor ParseColor(string? value, string fallback)
    {
        try { return SKColor.Parse(string.IsNullOrWhiteSpace(value) ? fallback : value); }
        catch { return SKColor.Parse(fallback); }
    }

    private TransformInfo CalculateTransform(IReadOnlyList<TrackPoint> points, int width, int height, double marginMeters = 0)
    {
        var minX = points.Min(point => point.X) - marginMeters;
        var maxX = points.Max(point => point.X) + marginMeters;
        var minY = points.Min(point => point.Y) - marginMeters;
        var maxY = points.Max(point => point.Y) + marginMeters;
        var contentWidth = Math.Max(1, maxX - minX);
        var contentHeight = Math.Max(1, maxY - minY);
        var padding = Math.Clamp(Math.Min(width, height) * 0.12, 8, 40);
        var scale = Math.Min((width - padding * 2) / contentWidth, (height - padding * 2) / contentHeight) * _zoom;
        return new TransformInfo(minX, minY, scale,
            (width - contentWidth * scale) / 2 + _pan.X,
            (height - contentHeight * scale) / 2 + _pan.Y);
    }

    private static SKPoint Transform(TrackPoint point, TransformInfo transform) =>
        new((float)((point.X - transform.MinX) * transform.Scale + transform.OffsetX),
            (float)((point.Y - transform.MinY) * transform.Scale + transform.OffsetY));

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        _zoom = Math.Clamp(_zoom * (e.Delta > 0 ? 1.12 : 0.89), 0.4, 8);
        InvalidateStaticLayer();
        InvalidateVisual();
        e.Handled = true;
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            FitToView();
            e.Handled = true;
            return;
        }

        _dragStart = e.GetPosition(this);
        _panAtDragStart = _pan;
        CaptureMouse();
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        ReleaseMouseCapture();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is null || e.LeftButton != MouseButtonState.Pressed) return;
        var current = e.GetPosition(this);
        _pan = _panAtDragStart + (current - _dragStart.Value);
        InvalidateStaticLayer();
        InvalidateVisual();
    }

    private sealed record TransformInfo(double MinX, double MinY, double Scale, double OffsetX, double OffsetY);
}
