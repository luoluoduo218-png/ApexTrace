using ApexTrace.Core;

namespace ApexTrace.Analysis;

public sealed partial class PersonalTarget
{
    // Check the original two trajectories and the proposed curve. A positive
    // default display width alone gives no evidence of usable pavement.
    private sealed class Corridor(IReadOnlyList<TrackPoint> road)
    {
        private readonly RoadSurfaceIndex _index = new(road);

        public static bool Verified(TrackPoint p) => p.Surface is { HasElevation: true } s &&
            (s.ExternalGeometry || (s.LeftMeasured || s.LearnedLeft) && (s.RightMeasured || s.LearnedRight)) &&
            s.LeftWidthMeters is >= 1.5 and <= 30 && s.RightWidthMeters is >= 1.5 and <= 30 &&
            s.ResidualMeters is null or >= 0 and <= .25;

        public bool Fits(TrackPoint p, double fx, double fy, ref int previous)
        {
            if (!_index.TrySample(p.X, p.Y, p.ElevationMeters, out var hit) ||
                !Verified(road[hit.Segment]) || !Verified(road[(hit.Segment + 1) % road.Count]) ||
                hit.ForwardX * fx + hit.ForwardY * fy < .985 ||
                hit.LateralMeters < 1.1 - hit.Surface.LeftWidthMeters ||
                hit.LateralMeters > hit.Surface.RightWidthMeters - 1.1) return false;
            // Spatial lookup alone can jump to a parallel lane or a different
            // section at a crossing. Follow a contiguous, forward sequence.
            if (previous >= 0 && previous != hit.Segment)
            {
                double travelled = 0;
                for (int i = previous; i != hit.Segment;)
                {
                    int j = (i + 1) % road.Count;
                    var next = road[j];
                    if (!Verified(next) || next.Surface!.BreakBefore || j == 0 && !next.Surface.AllowClosure)
                        return false;
                    travelled += Distance(road[i], next);
                    if (travelled > 38 || !double.IsFinite(travelled)) return false;
                    i = j;
                }
            }
            previous = hit.Segment;
            return true;
        }
    }

    private static bool Closes(Trace line)
    {
        if (!line.Supports(0, 10) || !line.Supports(line.Length - 10, line.Length)) return false;
        var a = line.At(0, out var va);
        var b = line.At(line.Length, out var vb);
        var next = line.At(10, out _);
        var prev = line.At(line.Length - 10, out _);
        double forward = Distance(a, next);
        double norm = forward * Distance(prev, b);
        var dot = (next.X - a.X) * (b.X - prev.X) + (next.Y - a.Y) * (b.Y - prev.Y);
        var lateral = (next.X - a.X) * (b.Y - a.Y) - (next.Y - a.Y) * (b.X - a.X);
        return Distance(a, b) <= 3 && Math.Abs(a.ElevationMeters - b.ElevationMeters) <= .40 &&
            Math.Abs(lateral) <= .6 * forward && Math.Abs(va - vb) <= 3 && norm > 1 && dot >= .995 * norm;
    }

    // Position, tangent and curvature of a quintic blend converge to the
    // respective driven paths at both ends. Its clock starts at zero.
    private static double Ease(double t) => t * t * t * (10 + t * (6 * t - 15));

    private static TrackPoint[]? Transition(Trace a, Trace b, double start, Corridor road)
    {
        const int spacing = 2;
        const int n = BlendMeters / spacing;
        var end = start + BlendMeters;
        if (!a.Supports(start - 6, end + 6, true) || !b.Supports(start - 6, end + 6, true)) return null;
        var first = a.At(start, out _);
        var last = a.At(end, out _);
        double span = Distance(first, last);
        if (Math.Abs(span - BlendMeters) > 3) return null;
        double fx = (last.X - first.X) / span, fy = (last.Y - first.Y) / span;
        var blend = new TrackPoint[n + 1];
        int ia = -1, ib = -1, ic = -1;
        TrackPoint prevA = first, prevB = first;
        double speed = 0, elapsed = 0;
        for (int i = 0; i <= n; i++)
        {
            double d = start + i * spacing, weight = Ease(i / (double)n);
            var p = a.At(d, out var va);
            var q = b.At(d, out var vb);
            double dx = q.X - p.X, dy = q.Y - p.Y;
            if (Math.Abs(fx * dx + fy * dy) > .9 || Math.Abs(fx * dy - fy * dx) > .85 ||
                Math.Abs(p.ElevationMeters - q.ElevationMeters) > .25 ||
                Math.Abs(va - vb) > Math.Min(1.5, .06 * Math.Min(va, vb)) ||
                Math.Abs(p.Throttle - q.Throttle) > .18) return null;
            var mixed = Mix(p, q, weight, d, 0);
            if (!road.Fits(p, fx, fy, ref ia) || !road.Fits(q, fx, fy, ref ib) ||
                !road.Fits(mixed, fx, fy, ref ic)) return null;
            double currentSpeed = double.Lerp(va, vb, weight);
            if (i > 0)
            {
                double ad = Distance(prevA, p), bd = Distance(prevB, q);
                double ax = p.X - prevA.X, ay = p.Y - prevA.Y;
                double bx = q.X - prevB.X, by = q.Y - prevB.Y;
                if (Math.Abs(ad - spacing) > .35 || Math.Abs(bd - spacing) > .35 ||
                    ax * fx + ay * fy < .998 * ad || bx * fx + by * fy < .998 * bd ||
                    ax * bx + ay * by < .999 * ad * bd) return null;
                var step = Distance(blend[i - 1], mixed);
                elapsed += 2 * double.Hypot(step, mixed.ElevationMeters - blend[i - 1].ElevationMeters)
                    / (speed + currentSpeed);
            }
            blend[i] = mixed with { TimeSeconds = elapsed };
            speed = currentSpeed;
            prevA = p;
            prevB = q;
        }

        // Do not harvest a favourable scoring phase or omit the time needed
        // for the lateral move. A blend can never beat either original span.
        double measured = Math.Max(a.Time(end) - a.Time(start), b.Time(end) - b.Time(start));
        double extra = Math.Max(0, measured - elapsed);
        if (extra > .04 * elapsed) return null;
        double previousSpeed = 0, tx = 0, ty = 0;
        for (int i = 1; i <= n; i++)
        {
            var prev = blend[i - 1];
            var cur = blend[i] = blend[i] with { TimeSeconds = blend[i].TimeSeconds + extra * Ease(i / (double)n) };
            double step = Distance(prev, cur), dt = cur.TimeSeconds - prev.TimeSeconds;
            if (!(dt > 0 && step > 0)) return null;
            double vx = (cur.X - prev.X) / step, vy = (cur.Y - prev.Y) / step;
            double v = step / dt;
            if (i > 1 && (Math.Abs(previousSpeed - v) > 12 * dt ||
                double.Hypot(vx - tx, vy - ty) * v > 10 * dt)) return null;
            previousSpeed = v;
            tx = vx;
            ty = vy;
        }
        return blend;
    }
}
