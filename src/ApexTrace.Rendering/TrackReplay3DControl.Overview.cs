using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using TrackPoint = ApexTrace.Core.TrackPoint;

namespace ApexTrace.Rendering;

public sealed partial class TrackReplay3DControl
{
    private readonly OverviewInk _overviewInk = new() { IsHitTestVisible = false };

    /// <summary>The physical ribbon is subpixel at circuit scale. Project the
    /// same inputs at a legible stroke width and cache until the view changes.</summary>
    private sealed class OverviewInk : FrameworkElement
    {
        private (Point3D Eye, Vector3D Look, Vector3D Up, double Fov, Size View)? _frame;
        private DrawingGroup? _drawing;
        private Point3D[][]? _reference, _current;
        private (Point3D Point, Color Ink)[][]? _pedals;

        public void Reset()
        {
            _frame = null;
            _drawing = null;
            _reference = _current = null;
            _pedals = null;
            InvalidateVisual();
        }

        // Sampling, continuity and road contact depend on the scene only.
        // While orbiting, project these prepared points without resampling.
        private static Point3D[][] Prepare(TrackReplay3DControl owner, IReadOnlyList<TrackPoint> trace) =>
            RenderableSections(Sanitize(trace)).Select(section =>
            {
                var closed = IsClosedLoop(section);
                var (vertices, _) = owner.ConformRibbon(section, closed);
                return closed ? [.. vertices, vertices[0]] : vertices;
            }).ToArray();

        private static Color PedalColor(TrackPoint p)
        {
            var strength = Math.Clamp(Math.Round(Math.Max(p.Brake, p.Throttle) * 5) / 5, 0, 1);
            return p.Brake >= p.Throttle && p.Brake > 0.015
                ? Blend(Color.FromRgb(191, 68, 75), Color.FromRgb(255, 66, 72), strength)
                : p.Throttle > 0.015
                    ? Blend(Color.FromRgb(38, 140, 117), Color.FromRgb(54, 241, 137), strength)
                    : ComparisonBlue;
        }

        public void Update(TrackReplay3DControl owner, GeneralTransform3DTo2D projection)
        {
            var camera = owner._camera;
            var frame = (camera.Position, camera.LookDirection, camera.UpDirection, camera.FieldOfView, owner.RenderSize);
            if (_frame == frame) return;
            _frame = frame;
            var points = owner._cameraPath.Points;
            var drawing = new DrawingGroup();
            if (owner.IsComparison)
            {
                // The narrower ribbon is under 2 pixels at this zoom. Keep
                // both colours visible even where their centre lines agree.
                using var context = drawing.Open();
                DrawTrace(_reference ??= Prepare(owner, owner.ReferencePoints), ComparisonOrange, 3.65);
                DrawTrace(_current ??= Prepare(owner, owner.TrackPoints), ComparisonBlue, 1.95);

                void DrawTrace(Point3D[][] trace, Color color, double width)
                {
                    var path = new StreamGeometry();
                    using (var builder = path.Open())
                    foreach (var vertices in trace)
                    {
                        var start = true;
                        foreach (var vertex in vertices)
                        {
                            if (!projection.TryTransform(vertex, out var p)
                                || !double.IsFinite(p.X) || !double.IsFinite(p.Y))
                            {
                                start = true;
                                continue;
                            }
                            if (start) builder.BeginFigure(p, false, false);
                            else builder.LineTo(p, true, true);
                            start = false;
                        }
                    }
                    context.DrawGeometry(null, new Pen(new SolidColorBrush(color), width)
                    {
                        LineJoin = PenLineJoin.Round
                    }, path);
                }
            }
            else using (var context = drawing.Open())
            {
                // Batch runs in one frozen geometry per pedal colour. Drawing
                // each segment separately causes thousands of allocations.
                var runs = new Dictionary<Color, (StreamGeometry Geometry, StreamGeometryContext Path)>();
                _pedals ??= RenderableSections(Sanitize(points)).Select(section =>
                    section.Select(p => (owner.ToScene(p), PedalColor(p))).ToArray()).ToArray();
                foreach (var section in _pedals)
                {
                    Point? last = null;
                    Color? lastColor = null;
                    foreach (var (vertex, ink) in section)
                    {
                        if (!projection.TryTransform(vertex, out var screen)
                            || !double.IsFinite(screen.X) || !double.IsFinite(screen.Y))
                        {
                            last = null;
                            lastColor = null;
                            continue;
                        }
                        if (last is { } prior)
                        {
                            if (!runs.TryGetValue(ink, out var run))
                            {
                                var geometry = new StreamGeometry();
                                runs[ink] = run = (geometry, geometry.Open());
                            }
                            if (ink != lastColor) run.Path.BeginFigure(prior, false, false);
                            run.Path.LineTo(screen, true, true);
                            lastColor = ink;
                        }
                        last = screen;
                    }
                }
                foreach (var (ink, run) in runs)
                {
                    run.Path.Close();
                    context.DrawGeometry(null, new Pen(new SolidColorBrush(ink), 2.15)
                    {
                        StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
                    }, run.Geometry);
                }
            }
            drawing.Freeze();
            _drawing = drawing;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (_drawing != null) dc.DrawDrawing(_drawing);
        }
    }
}
