using ApexTrace.Core;

namespace ApexTrace.Track;

/// <summary>
/// A render cross-section in track coordinates. At signed lateral offset d the
/// surface is (X + d * RightX, Y + d * RightY, ElevationMeters + d * BankSlope).
/// Widths are horizontal distances. Positive bank raises the right edge.
/// </summary>
public readonly record struct RoadSlice(
    double X, double Y, double ElevationMeters,
    double RightX, double RightY,
    double LeftWidthMeters, double RightWidthMeters, double BankSlope,
    bool IsTimingLine, bool HasLeftCurb, bool HasRightCurb, bool LeftMeasured, bool RightMeasured);

public static class RoadMeshBuilder
{
    private const double CoincidentMeters = 0.015;
    private const double MaxSpanMeters = 10;
    private const double MaxBankGapMeters = 12;

    /// <summary>
    /// Render adjacent pairs only. A verified loop repeats its first section at
    /// the end, without duplicating its timing-line annotation. The source points,
    /// scoring stations, measured widths and coverage flags are never modified.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<RoadSlice>> Build(IReadOnlyList<TrackPoint> points, bool allowClosure)
    {
        if (points.Count < 2) return [];
        var maxStep = ContinuityLimit(points);
        var paths = new List<IReadOnlyList<RoadSlice>>();
        var run = new List<TrackPoint>();
        void Break()
        {
            if (run.Count >= 2) paths.Add(Tessellate(run, false));
            run.Clear();
            allowClosure = false;
        }

        foreach (var p in points)
        {
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.ElevationMeters))
            {
                Break();
                continue;
            }
            if (p.Surface?.BreakBefore == true) Break();
            if (run.Count > 0)
            {
                var prev = run[^1];
                var step = Distance(prev, p);
                var rise = Math.Abs(p.ElevationMeters - prev.ElevationMeters);
                if (step > maxStep || rise > 0.25 + step * 0.45) Break();
                else if (step < CoincidentMeters)
                {
                    run[^1] = Merge(prev, p);
                    continue;
                }
                else if (run.Count > 1 && Direction(run[^2], prev).Dot(Direction(prev, p)) < -0.5)
                {
                    // A reversal at one position has no usable shared cross-section.
                    Break();
                    run.Add(prev with { IsTimingLine = false });
                }
            }
            run.Add(p);
        }

        if (run.Count >= 2)
        {
            var closed = allowClosure && CanClose(run, Math.Min(maxStep, 25));
            if (closed && Distance(run[0], run[^1]) < CoincidentMeters)
            {
                run[0] = Merge(run[0], run[^1]);
                run.RemoveAt(run.Count - 1);
            }
            paths.Add(Tessellate(run, closed));
        }
        return paths;
    }

    private static TrackPoint Merge(TrackPoint a, TrackPoint b) => (b.IsTimingLine ? b : a) with
    {
        HasLeftCurb = a.HasLeftCurb || b.HasLeftCurb,
        HasRightCurb = a.HasRightCurb || b.HasRightCurb
    };

    internal static double ContinuityLimit(IReadOnlyList<TrackPoint> points)
    {
        var steps = Enumerable.Range(1, points.Count - 1)
            .Select(i => Distance(points[i - 1], points[i]))
            .Where(s => s is >= CoincidentMeters and <= 35).Order().ToArray();
        return steps.Length == 0 ? 10 : Math.Clamp(steps[steps.Length / 2] * 5, 10, 35);
    }

    internal static bool CanClose(IReadOnlyList<TrackPoint> run, double maxStep)
    {
        if (run.Count < 8) return false;
        var gap = Distance(run[0], run[^1]);
        if (gap > maxStep || Math.Abs(run[^1].ElevationMeters - run[0].ElevationMeters) > 0.15 + 0.35 * gap)
            return false;
        var start = Direction(run[0], run[1]);
        var end = Direction(run[^2], run[^1]);
        if (start.Dot(end) < 0.25) return false;
        if (gap < CoincidentMeters) return true;
        var across = Direction(run[^1], run[0]);
        return across.Dot(start) > 0.5 && across.Dot(end) > 0.5;
    }

    private static RoadSlice[] Tessellate(List<TrackPoint> run, bool closed)
    {
        var source = new RoadSlice[run.Count];
        var hasBank = run.Exists(p => KnownBank(p).HasValue);
        for (var i = 0; i < run.Count; ++i)
        {
            var p = run[i];
            var s = p.Surface;
            var left = Width(s?.LeftWidthMeters);
            var right = Width(s?.RightWidthMeters);
            source[i] = new RoadSlice(p.X, p.Y, p.ElevationMeters, 0, 0,
                left ?? 5.6, right ?? 5.6, hasBank ? Bank(run, i, closed) : 0,
                p.IsTimingLine, p.HasLeftCurb, p.HasRightCurb,
                left.HasValue && s is { LeftMeasured: true } or { ExternalGeometry: true } or { LearnedLeft: true },
                right.HasValue && s is { RightMeasured: true } or { ExternalGeometry: true } or { LearnedRight: true });
        }
        var knots = new List<RoadSlice> { source[0] };
        for (var start = 0; start < source.Length - 1;)
        {
            // Grow blocks geometrically, then refine the last accepted endpoint.
            // Dense streams must not retest every prefix of a long straight.
            var end = start + 1;
            var stride = 1;
            while (end + stride < source.Length && CanMerge(source, start, end + stride))
            {
                end += stride;
                stride *= 2;
            }
            for (stride /= 2; stride > 0; stride /= 2)
                if (end + stride < source.Length && CanMerge(source, start, end + stride)) end += stride;
            knots.Add(source[end]);
            start = end;
        }

        var samples = new List<RoadSlice>(knots.Count);
        for (var i = 0; i < (closed ? knots.Count : knots.Count - 1); ++i)
        {
            var a = knots[i];
            var b = knots[(i + 1) % knots.Count];
            var before = i == 0 && !closed ? a : knots[(i - 1 + knots.Count) % knots.Count];
            var after = i + 2 == knots.Count && !closed ? b : knots[(i + 2) % knots.Count];
            Subdivide(samples, before, a, b, after);
        }
        if (!closed) samples.Add(knots[^1]);

        // Compute each normal just once, including at a closed seam. A short
        // chord either side damps sub-metre noise without moving the trajectory.
        var result = new RoadSlice[samples.Count + (closed ? 1 : 0)];
        for (var i = 0; i < samples.Count; ++i)
        {
            var forward = Heading(samples, i, closed);
            result[i] = samples[i] with { RightX = -forward.Y, RightY = forward.X };
        }
        for (var i = 1; i < samples.Count; ++i) LimitInside(ref result[i - 1], ref result[i]);
        if (closed)
        {
            LimitInside(ref result[^2], ref result[0]);
            result[^1] = result[0] with { IsTimingLine = false };
        }
        return result;
    }

    private static double? Width(double? value) => value is >= 0.25 and <= 35 ? value : null;

    private static double? KnownBank(TrackPoint p)
    {
        if (p.Surface?.DisplayBankSlope is >= -1 and <= 1 and { } display) return display;
        return p.Surface?.BankSlope is >= -1 and <= 1 and { } bank ? bank : null;
    }

    // The estimator can supply a continuous display curve while keeping its
    // measured bank nullable. For standalone inputs bridge only short gaps.
    private static double Bank(List<TrackPoint> run, int i, bool closed)
    {
        if (KnownBank(run[i]) is { } known) return known;
        (double slope, double distance) Nearby(int direction)
        {
            var distance = 0.0;
            for (var j = i; distance < MaxBankGapMeters;)
            {
                var next = j + direction;
                if (!closed && (next < 0 || next >= run.Count)) break;
                next = (next + run.Count) % run.Count;
                if (next == i) break;
                distance += Distance(run[j], run[next]);
                if (distance >= MaxBankGapMeters) break;
                if (KnownBank(run[next]) is { } slope) return (slope, distance);
                j = next;
            }
            return (0, MaxBankGapMeters);
        }

        var before = Nearby(-1);
        var after = Nearby(1);
        var span = before.distance + after.distance;
        if (span <= MaxBankGapMeters)
            return double.Lerp(before.slope, after.slope, before.distance / span);
        return before.slope * Math.Max(0, 1 - 2 * before.distance / MaxBankGapMeters)
            + after.slope * Math.Max(0, 1 - 2 * after.distance / MaxBankGapMeters);
    }

    // Remove only nearly straight, constant-profile spans. Test every skipped
    // station against the chord so small errors cannot accumulate over a bend.
    private static bool CanMerge(RoadSlice[] source, int first, int last)
    {
        var a = source[first];
        var b = source[last];
        var chord = Offset(a, b);
        var length = chord.Length;
        if (length is < CoincidentMeters or > MaxSpanMeters) return false;
        for (var i = first + 1; i < last; ++i)
        {
            var p = source[i];
            if (p.IsTimingLine || p.HasLeftCurb || p.HasRightCurb
                || a.HasLeftCurb || a.HasRightCurb || b.HasLeftCurb || b.HasRightCurb
                || a.LeftMeasured != p.LeftMeasured || b.LeftMeasured != p.LeftMeasured
                || a.RightMeasured != p.RightMeasured || b.RightMeasured != p.RightMeasured) return false;
            var offset = Offset(a, p);
            var t = offset.Dot(chord) / (length * length);
            if (t is <= 0 or >= 1 || Math.Abs(offset.Cross(chord)) > 0.025 * length
                || Math.Abs(p.ElevationMeters - double.Lerp(a.ElevationMeters, b.ElevationMeters, t)) > 0.008
                || Math.Abs(p.BankSlope - double.Lerp(a.BankSlope, b.BankSlope, t)) > 0.002
                || Math.Abs(p.LeftWidthMeters - double.Lerp(a.LeftWidthMeters, b.LeftWidthMeters, t)) > 0.04
                || Math.Abs(p.RightWidthMeters - double.Lerp(a.RightWidthMeters, b.RightWidthMeters, t)) > 0.04)
                return false;
        }
        return true;
    }

    private static void Subdivide(List<RoadSlice> samples, RoadSlice before, RoadSlice a, RoadSlice b, RoadSlice after)
    {
        samples.Add(a);
        var delta = Offset(a, b);
        var length = delta.Length;
        var forward = delta.Unit;
        var incoming = before == a ? forward : Offset(before, a).Unit;
        var outgoing = b == after ? forward : Offset(b, after).Unit;
        var ta = (incoming + forward).Unit;
        var tb = (forward + outgoing).Unit;
        var grade = (b.ElevationMeters - a.ElevationMeters) / length;
        var g0 = before == a ? grade : Slope(grade, (a.ElevationMeters - before.ElevationMeters) / Offset(before, a).Length);
        var g1 = after == b ? grade : Slope(grade, (after.ElevationMeters - b.ElevationMeters) / Offset(b, after).Length);

        var bend = Math.Acos(Math.Clamp(ta.Dot(forward), -1, 1)) + Math.Acos(Math.Clamp(tb.Dot(forward), -1, 1));
        var crest = Math.Abs(g0 - grade) + Math.Abs(g1 - grade);
        var spacing = a.HasLeftCurb || b.HasLeftCurb || a.HasRightCurb || b.HasRightCurb ? 2 : MaxSpanMeters;
        var desired = Math.Max(length / spacing, Math.Max(bend / 0.055, crest / 0.012));
        var count = Math.Max(1, (int)Math.Ceiling(Math.Min(length / 1.2, desired)));
        for (var i = 1; i < count; i++)
        {
            var t = (double)i / count;
            // Cubic Hermite interpolant. Harmonic endpoint slopes preserve the
            // measured extrema at a crest and avoid creating artificial dips.
            double Curve(double x, double y, double m, double n) =>
                x + t * t * (3 - 2 * t) * (y - x) + length * t * (1 - t) * ((1 - t) * m - t * n);
            samples.Add(new RoadSlice(Curve(a.X, b.X, ta.X, tb.X), Curve(a.Y, b.Y, ta.Y, tb.Y),
                Curve(a.ElevationMeters, b.ElevationMeters, g0, g1), 0, 0,
                double.Lerp(a.LeftWidthMeters, b.LeftWidthMeters, t), double.Lerp(a.RightWidthMeters, b.RightWidthMeters, t),
                double.Lerp(a.BankSlope, b.BankSlope, t), false,
                a.HasLeftCurb && b.HasLeftCurb && length <= 8, a.HasRightCurb && b.HasRightCurb && length <= 8,
                a.LeftMeasured && b.LeftMeasured, a.RightMeasured && b.RightMeasured));
        }

        static double Slope(double a, double b) => a * b > 0 ? 2 * a * b / (a + b) : 0;
    }

    private static Vector Heading(List<RoadSlice> samples, int i, bool closed)
    {
        Vector Chord(int direction, double radius)
        {
            var offset = default(Vector);
            for (var j = i; radius > 0;)
            {
                var next = j + direction;
                if (!closed && (next < 0 || next >= samples.Count)) break;
                next = (next + samples.Count) % samples.Count;
                if (next == i) break;
                var step = Offset(samples[j], samples[next]);
                offset += step * Math.Min(1, radius / step.Length);
                radius -= step.Length;
                j = next;
            }
            return offset.Unit * direction;
        }

        var incoming = Chord(-1, CoincidentMeters);
        var outgoing = Chord(1, CoincidentMeters);
        var smooth = (Chord(-1, 3.5) + Chord(1, 3.5)).Unit;
        if ((incoming == default || incoming.Dot(smooth) > 0.4)
            && (outgoing == default || outgoing.Dot(smooth) > 0.4)) return smooth;
        return (incoming + outgoing).Unit;
    }

    // A strip stays convex if both endpoints of each lateral edge lie strictly
    // ahead of the preceding cross-section and behind the next one. For a heading
    // change theta, a width w consumes w * |sin(theta)| of that separation on the
    // inside of the turn. Only trim the offending side, keeping the outside intact.
    private static void LimitInside(ref RoadSlice a, ref RoadSlice b)
    {
        var ta = new Vector(a.RightY, -a.RightX);
        var tb = new Vector(b.RightY, -b.RightX);
        var turn = ta.Cross(tb);
        if (Math.Abs(turn) < 1e-9) return;
        var delta = Offset(a, b);
        var scale = 0.95 / Math.Abs(turn);
        a = Limit(a, delta.Dot(tb) * scale);
        b = Limit(b, delta.Dot(ta) * scale);

        RoadSlice Limit(RoadSlice s, double max) => turn > 0
            ? s.RightWidthMeters > max ? s with { RightWidthMeters = max, RightMeasured = false } : s
            : s.LeftWidthMeters > max ? s with { LeftWidthMeters = max, LeftMeasured = false } : s;
    }

    private static double Distance(TrackPoint a, TrackPoint b) => double.Hypot(b.X - a.X, b.Y - a.Y);
    private static Vector Direction(TrackPoint a, TrackPoint b) => new Vector(b.X - a.X, b.Y - a.Y).Unit;
    private static Vector Offset(RoadSlice a, RoadSlice b) => new(b.X - a.X, b.Y - a.Y);

    private readonly record struct Vector(double X, double Y)
    {
        public double Length => double.Hypot(X, Y);
        public Vector Unit => Length > 1e-10 ? this * (1 / Length) : default;
        public double Dot(Vector other) => X * other.X + Y * other.Y;
        public double Cross(Vector other) => X * other.Y - Y * other.X;
        public static Vector operator +(Vector a, Vector b) => new(a.X + b.X, a.Y + b.Y);
        public static Vector operator *(Vector a, double factor) => new(a.X * factor, a.Y * factor);
    }
}
