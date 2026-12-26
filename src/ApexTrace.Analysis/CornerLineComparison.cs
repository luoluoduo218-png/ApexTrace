using ApexTrace.Core;

namespace ApexTrace.Analysis;

/// <summary>Signed spacing of the driven lines at a shared, transverse cut.
/// Positive means the current car passed to the right of the reference car.</summary>
public readonly record struct CornerLinePoint(double DistanceMeters, double? OffsetMeters);

/// <summary>
/// Scoring distance identifies the neighbourhood, not the lateral separation.
/// Cut both recorded polylines with the same plane through the midpoint of their
/// approximate positions, normal to the bisector of the two travel directions.
/// Swapping laps preserves each plane and reverses every signed difference.
/// </summary>
public sealed class CornerLineComparison
{
    public IReadOnlyList<CornerLinePoint> Points { get; private init; } = [];
    public double Coverage { get; private init; }
    public double? CurrentLengthMeters { get; private init; }
    public double? ReferenceLengthMeters { get; private init; }
    public double? LengthDeltaMeters => CurrentLengthMeters - ReferenceLengthMeters;
    public double? PeakOffsetMeters { get; private init; }

    private const double GridMeters = .5;
    private const double SearchMeters = 14;
    private const double TangentRadius = 2.5;

    public static CornerLineComparison Measure(LapComparisonResult comparison, double startMeters, double endMeters)
    {
        var span = endMeters - startMeters;
        if (!comparison.IsAvailable || comparison.CurrentSeries is not { } current
            || comparison.ReferenceSeries is not { } reference
            || !(span is > 0 and <= 100_000 && startMeters >= 0
                && endMeters <= current.Length && endMeters <= reference.Length)
            || current.Samples.Count < 3 || reference.Samples.Count < 3)
            return new();

        var a = new Trace(current, startMeters, endMeters);
        var b = new Trace(reference, startMeters, endMeters);
        // An ulp of rounding on a fractional start can otherwise duplicate the
        // endpoint and look like a reversal in the final pair.
        int steps = Math.Max(1, (int)Math.Ceiling(span / GridMeters - 1e-9));
        var points = new CornerLinePoint[steps + 1];
        Pair? first = null, previous = null;
        double? peak = null;
        double covered = 0;
        bool complete = true;
        for (int i = 0; i <= steps; i++)
        {
            var d = i == steps ? endMeters : startMeters + i * GridMeters;
            var hit = Match(a, b, d);
            if (i == 0) first = hit;
            if (hit is { } now && previous is { } last)
            {
                // A missing sample can occupy less than one grid interval. Never
                // join the two sides, or allow the cut to jump backwards on a fold.
                if (now.Current.Follows(last.Current) && now.Reference.Follows(last.Reference))
                    covered += d - points[i - 1].DistanceMeters;
                else hit = null;
            }
            if (hit == null) complete = false;
            points[i] = new(d, hit?.Offset);
            if (hit is { } p && (peak == null || Math.Abs(p.Offset) > Math.Abs(peak.Value))) peak = p.Offset;
            previous = hit;
        }
        return new()
        {
            Points = points,
            Coverage = Math.Clamp(covered / span, 0, 1),
            PeakOffsetMeters = covered > 0 ? peak : null,
            // Length is the measured horizontal polyline arc between the cuts.
            // Missing or ambiguous routes are not completed with straight chords.
            CurrentLengthMeters = complete ? previous?.Current.Arc - first?.Current.Arc : null,
            ReferenceLengthMeters = complete ? previous?.Reference.Arc - first?.Reference.Arc : null
        };
    }

    /// <summary>Interpolate only between adjacent, accepted half-metre stations.</summary>
    public double? OffsetAt(double distanceMeters)
    {
        if (Points.Count < 2 || !double.IsFinite(distanceMeters)
            || distanceMeters < Points[0].DistanceMeters || distanceMeters > Points[^1].DistanceMeters) return null;
        var i = Math.Min(Points.Count - 2, (int)((distanceMeters - Points[0].DistanceMeters) / GridMeters));
        var a = Points[i];
        var b = Points[i + 1];
        if (distanceMeters == a.DistanceMeters) return a.OffsetMeters;
        if (distanceMeters == b.DistanceMeters) return b.OffsetMeters;
        if (a.OffsetMeters is not { } left || b.OffsetMeters is not { } right) return null;
        return double.Lerp(left, right, (distanceMeters - a.DistanceMeters) / (b.DistanceMeters - a.DistanceMeters));
    }

    private readonly record struct Pair(Hit Current, Hit Reference, double Offset);

    private static Pair? Match(Trace a, Trace b, double d)
    {
        if (!a.TrySeed(d, out var left) || !b.TrySeed(d, out var right)) return null;
        var origin = (left.P + right.P) * .5;
        if ((left.P - right.P).Length > 20) return null;

        // Estimate a common forward axis, then refine using the actual cuts.
        // This also removes the apparent offset from a scoring lag on a bend.
        var current = left;
        var reference = right;
        var forward = default(XY);
        for (int pass = 0; pass < 2; pass++)
        {
            var ta = a.Direction(current);
            var tb = b.Direction(reference);
            if (ta.Dot(tb) < .75) return null;
            forward = (ta + tb).Unit;
            if (!a.TryCut(left, origin, forward, out current) ||
                !b.TryCut(right, origin, forward, out reference)) return null;
        }

        // TrackPoint's horizontal plane is (world.X, -world.Z). In this frame
        // the right normal is (-forward.Y, forward.X), as in RoadMeshBuilder.
        var separation = current.P - reference.P;
        var t1 = a.Direction(current);
        var t2 = b.Direction(reference);
        if (t1.Dot(t2) < .8) return null;
        var offset = forward.X * separation.Y - forward.Y * separation.X;
        if (Math.Abs(offset) > 12 || Math.Abs(separation.Dot((t1 + t2).Unit)) > .15) return null;
        if (current.Height is { } h1 && reference.Height is { } h2
            && Math.Abs(h1 - h2) > Math.Min(2.4, .65 + .7 * Math.Abs(offset))) return null;
        return new(current, reference, offset);
    }

    private readonly record struct XY(double X, double Y)
    {
        public double Length => Math.Sqrt(X * X + Y * Y);
        public XY Unit => Length > 1e-6 ? this * (1 / Length) : default;
        public double Dot(XY v) => X * v.X + Y * v.Y;
        public static XY operator -(XY a, XY b) => new(a.X - b.X, a.Y - b.Y);
        public static XY operator +(XY a, XY b) => new(a.X + b.X, a.Y + b.Y);
        public static XY operator *(XY a, double k) => new(a.X * k, a.Y * k);
    }

    private readonly record struct Hit(XY P, double? Height, double Arc, int Run, int Segment)
    {
        public bool Follows(Hit other) => Run == other.Run && Arc - other.Arc is > 0 and <= 4;
    }

    private readonly record struct Vertex(double Distance, XY P, double? Height, double Arc, int Run);

    private sealed class Trace
    {
        private readonly Vertex[] _v;

        public Trace(LapDistanceSeries series, double start, double end)
        {
            var samples = series.Samples;
            int lo = Math.Max(0, CornerTelemetry.Bound(samples, start - SearchMeters - 5, false) - 1);
            int hi = Math.Min(samples.Count, CornerTelemetry.Bound(samples, end + SearchMeters + 5, true) + 1);
            _v = new Vertex[Math.Max(0, hi - lo)];
            int run = 0;
            double arc = 0;
            for (int j = lo; j < hi; j++)
            {
                int i = j - lo;
                var sample = samples[j];
                var world = sample.WorldPosition;
                var p = new XY(world.X, -world.Z);
                if (i > 0)
                {
                    var last = samples[j - 1];
                    var step = (p - _v[i - 1].P).Length;
                    var dt = sample.SessionElapsedSeconds - last.SessionElapsedSeconds;
                    var expected = dt * .5 * (last.SpeedMetersPerSecond + sample.SpeedMetersPerSecond);
                    // A synchronous jump to another deck could otherwise pass
                    // the inter-lap height check. Do not compare missing heights.
                    var heightJump = sample.Quality.HasElevation && last.Quality.HasElevation
                        && Math.Abs(world.Y - last.WorldPosition.Y) > .35 + step * .6;
                    if (series.Gaps[j] || !Reliable(last) || !Reliable(sample) || heightJump
                        || !(dt is > 0 and <= .25 && step is > .001 and <= 10)
                        || Math.Abs(step - expected) > Math.Max(1.25, expected * .7)
                        || sample.LapDistanceMeters <= last.LapDistanceMeters)
                        run++;
                    else arc += step;
                }
                _v[i] = new(sample.LapDistanceMeters, p, sample.Quality.HasElevation ? world.Y : null, arc, run);
            }
        }

        private static bool Reliable(TelemetrySample sample) =>
            sample.Quality is { IsConsistentSnapshot: true, IsPlayerResolved: true, IsWorldPositionValid: true }
            && TelemetryPathBuilder.HasReliableTrackCoordinate(sample)
            && double.IsFinite(sample.WorldPosition.X) && double.IsFinite(sample.WorldPosition.Z)
            && (!sample.Quality.HasElevation || double.IsFinite(sample.WorldPosition.Y))
            && sample.SpeedMetersPerSecond is >= 1 and <= 150;

        private Hit Interpolate(int index, double t)
        {
            var a = _v[index - 1];
            var b = _v[index];
            return new(a.P + (b.P - a.P) * t, a.Height is { } h && b.Height is { } k ? double.Lerp(h, k, t) : null,
                double.Lerp(a.Arc, b.Arc, t), a.Run, index);
        }

        public bool TrySeed(double distance, out Hit result)
        {
            result = default;
            if (_v.Length < 2) return false;
            int lo = 1, hi = _v.Length - 1;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (_v[mid].Distance < distance) lo = mid + 1;
                else hi = mid;
            }
            var a = _v[lo - 1];
            var b = _v[lo];
            if (a.Run != b.Run || distance < a.Distance || distance > b.Distance) return false;
            result = Interpolate(lo, (distance - a.Distance) / (b.Distance - a.Distance));
            return true;
        }

        public XY Direction(Hit p)
        {
            int i = p.Segment - 1;
            int j = p.Segment;
            while (i > 0 && _v[i].Arc > p.Arc - TangentRadius && _v[i - 1].Run == p.Run) i--;
            while (j + 1 < _v.Length && _v[j].Arc < p.Arc + TangentRadius && _v[j + 1].Run == p.Run) j++;
            var before = _v[i];
            var after = _v[j];
            var a = before.Arc >= p.Arc - TangentRadius ? before.P
                : Interpolate(i + 1, (p.Arc - TangentRadius - before.Arc) / (_v[i + 1].Arc - before.Arc)).P;
            var b = after.Arc <= p.Arc + TangentRadius ? after.P
                : Interpolate(j, (p.Arc + TangentRadius - _v[j - 1].Arc) / (after.Arc - _v[j - 1].Arc)).P;
            return (b - a).Length >= 1 ? (b - a).Unit : default;
        }

        public bool TryCut(Hit seed, XY origin, XY forward, out Hit result)
        {
            result = default;
            int i = seed.Segment;
            while (i > 1 && _v[i - 1].Arc > seed.Arc - SearchMeters && _v[i - 2].Run == seed.Run) i--;
            bool found = false;
            var a = _v[i - 1];
            double left = (a.P - origin).Dot(forward);
            for (; i < _v.Length && a.Arc < seed.Arc + SearchMeters; i++)
            {
                var b = _v[i];
                if (b.Run != seed.Run) break;
                double right = (b.P - origin).Dot(forward);
                if (left * right <= 0)
                {
                    // More than one crossing or a backwards crossing points
                    // to a fold or a near-tangent cut, not a unique pairing.
                    if (right - left < .65 * (b.Arc - a.Arc)) return false;
                    var hit = Interpolate(i, -left / (right - left));
                    if (found && Math.Abs(hit.Arc - result.Arc) > .001) return false;
                    found = true;
                    result = hit;
                }
                left = right;
                a = b;
            }
            return found && Math.Abs(result.Arc - seed.Arc) <= SearchMeters * .5;
        }
    }
}
