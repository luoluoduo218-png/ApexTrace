using System.Globalization;
using ApexTrace.Core;

namespace ApexTrace.Track;

/// <summary>Static, user-supplied triangle mesh in local metres. MTLs, textures,
/// scripts and links are never opened. The road group anchors the other groups.</summary>
public sealed class WavefrontRoad
{
    private readonly record struct Triangle(int A, int B, int C);
    private readonly record struct Span(double L, double R, double HL, double HR);
    private readonly List<Vector3D> _vertices = [];
    private readonly Dictionary<(int, int), List<Triangle>> _buckets = [];
    private readonly Dictionary<string, List<int>> _groups = new(StringComparer.Ordinal);
    private const int CellSize = 20;
    public string? Layout { get; private set; }
    public int RoadTriangleCount { get; private set; }
    private int _references;
    private WavefrontRoad() { }

    public static WavefrontRoad Parse(string obj) => Parse(obj, null);

    public static WavefrontRoad Parse(string obj, SurveyFrame? frame)
    {
        var data = new WavefrontRoad();
        using var reader = new StringReader(obj.TrimStart('\uFEFF'));
        var group = "road";
        var scale = 1d;
        bool zUp = false;
        int lineNumber = 0, count = 0;
        InvalidDataException Error(string cause) => new($"OBJ · 第 {lineNumber} 行{cause}");
        while (reader.ReadLine() is { } raw)
        {
            ++lineNumber;
            if (raw.Length > 32768) throw Error("过长");
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('#'))
            {
                if (data._vertices.Count > 0) continue;
                var meta = line[1..].Split('=', 2, StringSplitOptions.TrimEntries);
                if (meta.Length != 2) continue;
                switch (meta[0].ToLowerInvariant())
                {
                    case "layout": data.Layout = meta[1]; break;
                    case "axes": zUp = meta[1].ToLowerInvariant() switch
                    { "track" => true, "lmu" => false, _ => throw Error("坐标轴应为 lmu 或 track") }; break;
                    case "units": scale = meta[1].ToLowerInvariant() switch
                    { "m" => 1, "cm" => .01, "mm" => .001, _ => throw Error("长度单位无效") }; break;
                }
                continue;
            }
            var tokens = line.Split('#', 2)[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var op = tokens[0];
            if (op == "v")
            {
                if (tokens.Length < 4 || data._vertices.Count >= 400_000) throw Error("顶点缺失或数量超限");
                double Axis(int i) => double.TryParse(tokens[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                    && Math.Abs(x * scale) <= 100_000 ? x * scale : throw Error("坐标无效或超出本地坐标范围");
                double x = Axis(1), y = Axis(2), z = Axis(3);
                var vertex = zUp ? new Vector3D(x, z, -y) : new Vector3D(x, y, z);
                data._vertices.Add(frame?.ToWorld(vertex) ?? vertex);
            }
            else if (op is "o" or "g")
            {
                var label = tokens.ElementAtOrDefault(1)?.ToLowerInvariant().Split('_', '.', '-')[0];
                group = label switch
                {
                    "road" or "asphalt" or "track" or "tarmac" => "road",
                    "terrain" or "grass" or "gravel" or "building" or "runoff" or "barrier" or "curb" => label,
                    "kerb" => "curb",
                    "wall" or "fence" => "barrier",
                    _ => "other"
                };
            }
            else if (op == "f")
            {
                if (tokens.Length is < 4 or > 5) throw Error("只支持三角形或四边形面，请在导出前做三角化");
                int Index(int i)
                {
                    if (!int.TryParse(tokens[i].Split('/')[0], NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out var value) || value == 0) throw Error("面索引无效");
                    var index = value < 0 ? data._vertices.Count + value : value - 1;
                    return (uint)index < (uint)data._vertices.Count ? index : throw Error("面索引越界");
                }
                int a = Index(1), b = Index(2);
                for (int i = 3; i < tokens.Length; i++)
                {
                    var c = Index(i);
                    if (++count > 550_000) throw Error("三角形数量超过 55 万");
                    if (group == "road") data.Register(new(a, b, c));
                    else
                    {
                        if (!data._groups.TryGetValue(group, out var faces)) data._groups[group] = faces = [];
                        faces.Add(a); faces.Add(b); faces.Add(c);
                    }
                    b = c;
                }
            }
        }
        if (data.RoadTriangleCount < 8)
            throw new InvalidDataException("OBJ 需要连续的 road 路面分组，以验证场景与当前赛道的位置。");
        return data;
    }

    private void Register(Triangle t)
    {
        var a = _vertices[t.A]; var b = _vertices[t.B]; var c = _vertices[t.C];
        if (Math.Abs((b.X - a.X) * (c.Z - a.Z) - (c.X - a.X) * (b.Z - a.Z)) < 1e-7) return;
        int left = Cell(Math.Min(a.X, Math.Min(b.X, c.X)));
        int right = Cell(Math.Max(a.X, Math.Max(b.X, c.X)));
        int top = Cell(Math.Min(a.Z, Math.Min(b.Z, c.Z)));
        int bottom = Cell(Math.Max(a.Z, Math.Max(b.Z, c.Z)));
        if (right - left > 8 || bottom - top > 8)
            throw new InvalidDataException("OBJ 路面三角形跨度过大，请检查分组、单位或细分网格。");
        for (int u = left; u <= right; u++)
        for (int v = top; v <= bottom; v++)
        {
            if (!_buckets.TryGetValue((u, v), out var list)) _buckets[(u, v)] = list = [];
            if (++_references > 2_500_000 || list.Count > 18000)
                throw new InvalidDataException("OBJ 路面网格过密，请先简化。");
            list.Add(t);
        }
        RoadTriangleCount++;
    }

    private static int Cell(double x) => (int)Math.Floor(x / CellSize);

    /// <summary>Cut triangles with the vertical station plane. Merge only
    /// contiguous strips on the same deck, then keep the one under the main route.</summary>
    private Span? Section(TrackPoint p, double tx, double ty, ref long budget)
    {
        int u = Cell(p.X), v = Cell(-p.Y);
        var nearby = new HashSet<Triangle>();
        var spans = new List<Span>();
        for (int x = u - 2; x <= u + 2; x++)
        for (int y = v - 2; y <= v + 2; y++)
        {
            if (!_buckets.TryGetValue((x, y), out var faces)) continue;
            budget -= faces.Count;
            if (budget < 0) throw new InvalidDataException("OBJ 匹配计算量超限，请简化路面后重试。");
            foreach (var face in faces)
            {
                if (!nearby.Add(face)) continue;
                var a = _vertices[face.A]; var b = _vertices[face.B]; var c = _vertices[face.C];
                double Longitudinal(Vector3D q) => (q.X - p.X) * tx - (q.Z + p.Y) * ty;
                double l = double.PositiveInfinity, r = double.NegativeInfinity, hl = 0, hr = 0;
                void Include(double x, double z, double height)
                {
                    var d = -(z + p.Y) * tx - (x - p.X) * ty;
                    if (d < l) { l = d; hl = height; }
                    if (d > r) { r = d; hr = height; }
                }
                void Edge(Vector3D m, Vector3D n)
                {
                    var start = Longitudinal(m);
                    var end = Longitudinal(n);
                    // A cut may coincide exactly with a shared edge. Include each
                    // on-plane vertex at the start of its outgoing edge, even if
                    // its two incident faces both lie to the same side.
                    if (Math.Abs(start) < 1e-7) { Include(m.X, m.Z, m.Y); return; }
                    if (Math.Abs(end) < 1e-7 || start * end > 0) return;
                    var f = -start / (end - start);
                    Include(double.Lerp(m.X, n.X, f), double.Lerp(m.Z, n.Z, f), double.Lerp(m.Y, n.Y, f));
                }
                Edge(a, b); Edge(b, c); Edge(c, a);
                if (r - l > 1e-5 && r >= -32 && l <= 32 && Math.Abs(hr - hl) <= 0.95 * (r - l))
                    spans.Add(new(l, r, hl, hr));
            }
        }
        if (spans.Count == 0) return null;
        spans.Sort((a, b) => a.L.CompareTo(b.L));
        var groups = new List<Span>();
        foreach (var piece in spans)
        {
            var previous = groups.FindLastIndex(g => Math.Abs(g.R - piece.L) < .06 && Math.Abs(g.HR - piece.HL) < .08);
            if (previous < 0) groups.Add(piece);
            else groups[previous] = groups[previous] with { R = piece.R, HR = piece.HR };
        }
        return groups.Where(s => s.L is < -0.2 and > -32 && s.R is > 0.2 and < 32 && s.R - s.L is >= 3 and <= 48)
            .Select(s => (Span?)s).MinBy(s => Math.Abs(Height(s!.Value) - p.ElevationMeters));
    }

    private static double Height(Span s) => s.HL - s.L * (s.HR - s.HL) / (s.R - s.L);

    public (IReadOnlyList<TrackPoint> Road, TrackScenery? Scenery, double Coverage) Fit(IReadOnlyList<TrackPoint> road)
    {
        if (road.Count < 20 || road[0].Surface is not { HasElevation: true, AllowClosure: true })
            throw new InvalidDataException("OBJ 需要有高程的完整参考路线。请先载入同版完整圈或左右边界 CSV。");
        var fitted = road.ToArray();
        var errors = new List<double>();
        var length = 0d; var covered = 0d;
        long budget = 100_000_000;
        for (int i = 0; i < road.Count; i++)
        {
            var p = road[i];
            var a = road[(i + road.Count - 1) % road.Count];
            var b = road[(i + 1) % road.Count];
            var run = double.Hypot(b.X - a.X, b.Y - a.Y);
            var step = double.Hypot(p.X - a.X, p.Y - a.Y);
            length += step;
            if (run < 0.001 || p.Surface is not { } surface || surface.BreakBefore) continue;
            var cut = Section(p, (b.X - a.X) / run, (b.Y - a.Y) / run, ref budget);
            if (cut is not { } s) continue;
            var h = Height(s);
            var error = Math.Abs(h - p.ElevationMeters);
            if (error > 1.0) continue;
            var slope = (s.HR - s.HL) / (s.R - s.L);
            if (Math.Abs(slope) > .85 || surface.BankSlope.HasValue && Math.Abs(slope - surface.BankSlope.Value) > .20)
                continue;
            if (surface.ExternalGeometry && (Math.Abs(surface.LeftWidthMeters + s.L) > 1.5
                || Math.Abs(surface.RightWidthMeters - s.R) > 1.5)) continue;
            covered += step;
            errors.Add(error);
            // A validated paired boundary survey takes precedence over a render mesh.
            if (surface.ExternalGeometry) continue;
            fitted[i] = p with
            {
                ElevationMeters = h,
                Surface = surface with
                {
                    LeftWidthMeters = -s.L, RightWidthMeters = s.R,
                    ExternalGeometry = true, BankSlope = slope, DisplayBankSlope = slope,
                    ResidualMeters = null, HoldoutErrorMeters = null,
                    LearnedLeft = false, LearnedRight = false, LearnedBank = false
                }
            };
        }
        errors.Sort();
        if (errors.Count < 20 || length < 1 || covered / length < .94 || errors[errors.Count / 2] > .60)
            throw new InvalidDataException($"OBJ 与参考路面匹配不足（{covered / Math.Max(1, length):P1}）。请检查布局、坐标原点、单位和 road 分组。");
        for (int i = 0; i < fitted.Length; i++)
        {
            var a = fitted[(i + fitted.Length - 1) % fitted.Length];
            var b = fitted[(i + 1) % fitted.Length];
            var run = double.Hypot(b.X - a.X, b.Y - a.Y);
            if (run < .1 || fitted[i].Surface is not { ExternalGeometry: true } s || road[i].Surface!.ExternalGeometry) continue;
            var grade = (b.ElevationMeters - a.ElevationMeters) / run;
            if (Math.Abs(grade) <= .4) fitted[i] = fitted[i] with { Surface = s with { Grade = grade } };
        }
        var parts = _groups.Select(g => new TrackScenePart(g.Key, g.Value.ToArray())).ToArray();
        var scenery = parts.Length == 0 ? null : new TrackScenery(_vertices.ToArray(), parts,
            _groups.ContainsKey("terrain") || _groups.ContainsKey("grass"));
        return (fitted, scenery, covered / length);
    }
}
