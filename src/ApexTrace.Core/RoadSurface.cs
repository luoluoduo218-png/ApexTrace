namespace ApexTrace.Core;

/// <summary>Local derivatives in m/m. Positive bank rises to the driver's right.
/// A null bank is unknown. DisplayBankSlope includes transitions for rendering only.</summary>
public sealed record RoadCrossSection(
    double LeftWidthMeters, double RightWidthMeters, double? Grade = null, double? BankSlope = null,
    bool LeftMeasured = false, bool RightMeasured = false, int LapCount = 0,
    double LateralSpanMeters = 0, double? ResidualMeters = null, bool BreakBefore = false,
    bool HasElevation = true, bool AllowClosure = false, double? DisplayBankSlope = null,
    double? HoldoutErrorMeters = null)
{
    public bool ExternalGeometry { get; init; }
    public bool LearnedBank { get; init; }
    public bool LearnedLeft { get; init; }
    public bool LearnedRight { get; init; }
}

public readonly record struct RoadSurfaceSummary(double LeftCoverage, double RightCoverage, double BankCoverage,
    int GapCount, double? HoldoutMedianMeters, double? HoldoutP95Meters)
{
    public static RoadSurfaceSummary Measure(IReadOnlyList<TrackPoint> road)
    {
        double length = 0, left = 0, right = 0, bank = 0;
        int gaps = 0;
        var errors = new List<double>();
        for (int i = 0; i < road.Count; i++)
        {
            var a = road[i];
            if (a.Surface?.HoldoutErrorMeters is { } error && double.IsFinite(error)) errors.Add(Math.Abs(error));
            if (i == 0 && a.Surface?.AllowClosure != true) continue;
            var b = i == 0 ? road[^1] : road[i - 1];
            var step = double.Hypot(a.X - b.X, a.Y - b.Y);
            if (a.Surface?.BreakBefore == true || !double.IsFinite(step) || step > 35) { gaps++; continue; }
            length += step;
            if (a.Surface?.LeftMeasured == true && b.Surface?.LeftMeasured == true) left += step;
            if (a.Surface?.RightMeasured == true && b.Surface?.RightMeasured == true) right += step;
            if (a.Surface?.BankSlope != null && b.Surface?.BankSlope != null) bank += step;
        }
        errors.Sort();
        double? Percentile(double p) => errors.Count == 0 ? null : errors[(int)Math.Ceiling(p * errors.Count) - 1];
        length = Math.Max(length, 1e-6);
        return new(left / length, right / length, bank / length, gaps, Percentile(0.50), Percentile(0.95));
    }
}

public readonly record struct RoadSurfaceHit(RoadCrossSection Surface, double ElevationMeters,
    double LateralMeters, int Segment, double Fraction, double ForwardX, double ForwardY);

/// <summary>Small uniform grid for path overlays, pose updates and the inspector.
/// Uses world coordinates, since the broadcast map and the timing line have different origins.</summary>
public sealed class RoadSurfaceIndex
{
    private const int CellSize = 24;
    private readonly IReadOnlyList<TrackPoint> _road;
    private readonly Dictionary<(int X, int Y), List<int>> _cells = [];

    public RoadSurfaceIndex(IReadOnlyList<TrackPoint> road)
    {
        _road = road;
        for (var i = 0; i < road.Count; i++)
        {
            var a = road[i];
            var next = (i + 1) % road.Count;
            var b = road[next];
            if (a.Surface is not { } start || b.Surface is not { BreakBefore: false } end
                || (next == 0 && !end.AllowClosure) || double.Hypot(a.X - b.X, a.Y - b.Y) is not (> 0.001 and <= 35)
                || Math.Abs(a.ElevationMeters - b.ElevationMeters) > 12) continue;
            var reach = Math.Max(Math.Max(start.LeftWidthMeters, start.RightWidthMeters),
                Math.Max(end.LeftWidthMeters, end.RightWidthMeters));
            if (reach is not (> 0 and <= 40)) continue;
            var minX = Cell(Math.Min(a.X, b.X) - reach);
            var minY = Cell(Math.Min(a.Y, b.Y) - reach);
            var maxX = Cell(Math.Max(a.X, b.X) + reach);
            var maxY = Cell(Math.Max(a.Y, b.Y) + reach);
            for (var x = minX; x <= maxX; x++)
            for (var y = minY; y <= maxY; y++)
            {
                if (!_cells.TryGetValue((x, y), out var indices)) _cells[(x, y)] = indices = [];
                indices.Add(i);
            }
        }
    }

    private static int Cell(double value) => (int)Math.Clamp(Math.Floor(value / CellSize), -1e8, 1e8);

    public bool TrySample(double x, double y, double elevation, out RoadSurfaceHit hit)
    {
        hit = default;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(elevation)
            || !_cells.TryGetValue((Cell(x), Cell(y)), out var candidates)) return false;
        var best = double.PositiveInfinity;
        foreach (var i in candidates)
        {
            var a = _road[i];
            var b = _road[(i + 1) % _road.Count];
            var s = a.Surface!;
            var e = b.Surface!;
            double dx = b.X - a.X, dy = b.Y - a.Y;
            var len = Math.Sqrt(dx * dx + dy * dy);
            var along = ((x - a.X) * dx + (y - a.Y) * dy) / len;
            var endError = along - Math.Clamp(along, 0, len);
            if (Math.Abs(endError) > 0.8) continue;
            var t = Math.Clamp(along / len, 0, 1);
            var lateral = ((y - a.Y) * dx - (x - a.X) * dy) / len;
            if (lateral < -Mix(s.LeftWidthMeters, e.LeftWidthMeters, t)
                || lateral > Mix(s.RightWidthMeters, e.RightWidthMeters, t)) continue;
            var bank = Mix(s.DisplayBankSlope ?? s.BankSlope ?? 0, e.DisplayBankSlope ?? e.BankSlope ?? 0, t);
            var height = Mix(a.ElevationMeters, b.ElevationMeters, t) + lateral * bank;
            var vertical = elevation - height;
            if (!double.IsFinite(height) || Math.Abs(vertical) > 1.25) continue;
            var score = lateral * lateral + endError * endError + 4 * vertical * vertical;
            if (score >= best) continue;
            best = score;
            hit = new(t < 0.5 ? s : e, height, lateral, i, t, dx / len, dy / len);
        }
        if (!double.IsFinite(best)) return false;
        var p = _road[hit.Segment].Surface!;
        var q = _road[(hit.Segment + 1) % _road.Count].Surface!;
        if (!ReferenceEquals(p, q) && hit.Fraction is > 0 and < 1)
        {
            var f = hit.Fraction;
            hit = hit with { Surface = hit.Surface with
            {
                Grade = Interpolate(p.Grade, q.Grade, f), BankSlope = Interpolate(p.BankSlope, q.BankSlope, f),
                DisplayBankSlope = Mix(p.DisplayBankSlope ?? p.BankSlope ?? 0, q.DisplayBankSlope ?? q.BankSlope ?? 0, f),
                LeftWidthMeters = Mix(p.LeftWidthMeters, q.LeftWidthMeters, f),
                RightWidthMeters = Mix(p.RightWidthMeters, q.RightWidthMeters, f),
                LeftMeasured = p.LeftMeasured && q.LeftMeasured, RightMeasured = p.RightMeasured && q.RightMeasured,
                HasElevation = p.HasElevation && q.HasElevation
            }};
        }
        return true;
    }

    private static double Mix(double a, double b, double t) => a + (b - a) * t;
    private static double? Interpolate(double? a, double? b, double t) =>
        a.HasValue && b.HasValue ? Mix(a.Value, b.Value, t) : null;
}
