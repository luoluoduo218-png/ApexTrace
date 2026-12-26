using System.Globalization;
using ApexTrace.Core;

namespace ApexTrace.Track;

/// <summary>One independently sourced, ordered loop of paired XYZ road edges in metres.</summary>
public sealed class ExternalRoadData
{
    internal ExternalRoadData(ExternalSection[] rows, string? layout, string? source)
        => (Rows, Layout, Source) = (rows, layout, source);

    internal ExternalSection[] Rows { get; }
    public string? Layout { get; }
    public string? Source { get; }
    public int Count => Rows.Length;
}

public sealed record ExternalRoadFit(bool Accepted, string Diagnostic, IReadOnlyList<TrackPoint> Points,
    double MedianMeters, double P95Meters)
{
    public SurveyFrame? Frame { get; init; }
}

/// <summary>Inverse of the accepted lap-to-survey transform. Inputs and outputs
/// are in metres with vertical Y, regardless of the original file's axis order.</summary>
public sealed record SurveyFrame(double Cos, double Sin, double X, double Y, double HeightCorrection)
{
    public Vector3D ToWorld(Vector3D point)
    {
        double dx = point.X - X, dy = -point.Z - Y;
        return new(Cos * dx + Sin * dy, point.Y + HeightCorrection, Sin * dx - Cos * dy);
    }
}

internal readonly record struct SurveyPoint(double X, double Y, double H = 0)
{
    public static SurveyPoint operator +(SurveyPoint a, SurveyPoint b) => new(a.X + b.X, a.Y + b.Y, a.H + b.H);
    public static SurveyPoint operator -(SurveyPoint a, SurveyPoint b) => new(a.X - b.X, a.Y - b.Y, a.H - b.H);
    public static SurveyPoint operator *(SurveyPoint a, double k) => new(a.X * k, a.Y * k, a.H * k);
    public double Length => Math.Sqrt(X * X + Y * Y);
    public double Dot(SurveyPoint b) => X * b.X + Y * b.Y;
    public double Cross(SurveyPoint b) => X * b.Y - Y * b.X;
    public SurveyPoint Unit => Length > 1e-9 ? new(X / Length, Y / Length) : default;
}

internal readonly record struct ExternalSection(double S, SurveyPoint Left, SurveyPoint Right)
{
    public SurveyPoint Center => (Left + Right) * 0.5;
    public SurveyPoint Across => Right - Left;
}

public static partial class ExternalRoadImporter
{
    private const string Header = "s,lx,ly,lz,rx,ry,rz";
    private const int MaxSections = 50_000;
    private const int MinSections = 12;

    /// <summary>
    /// Numeric CSV, invariant decimals. LMU axes are (X, altitude, Z), while
    /// # axes=track uses (X, -Z, altitude). # units=m|cm|mm applies to all columns.
    /// The final section may repeat the first with a larger station.
    /// </summary>
    public static ExternalRoadData Parse(string csv)
    {
        if (string.IsNullOrWhiteSpace(csv) || csv.Length > 16 * 1024 * 1024)
            throw new InvalidDataException("赛道 CSV 为空或超过 16 MiB。");
        using var reader = new StringReader(csv);
        var rows = new List<ExternalSection>();
        var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int lineNumber = 0;
        bool header = false, trackAxes = false;
        double scale = 1;
        var numbers = new double[7];
        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            if (line.Length > 4096) throw Invalid("单行过长");
            line = line.TrimStart('\uFEFF').Trim();
            if (line.Length == 0) continue;
            if (line[0] == '#')
            {
                int equals = line.IndexOf('=');
                if (equals < 0) continue;
                var key = line[1..equals].Trim().ToLowerInvariant();
                if (key is not ("axes" or "units" or "layout" or "source")) continue;
                var value = line[(equals + 1)..].Trim();
                if (header || value.Length is 0 or > 512 || value.Any(char.IsControl)
                    || !metadata.TryAdd(key, value)) throw Invalid("字段为空、重复或未放在表头前");
                if (key == "axes")
                    trackAxes = value.ToLowerInvariant() switch
                    {
                        "lmu" => false, "track" => true, _ => throw Invalid("axes 仅支持 lmu 或 track")
                    };
                if (key == "units")
                    scale = value.ToLowerInvariant() switch
                    {
                        "m" => 1, "cm" => 0.01, "mm" => 0.001, _ => throw Invalid("units 仅支持 m、cm 或 mm")
                    };
                continue;
            }

            var cells = line.Split(',', StringSplitOptions.TrimEntries);
            if (!header)
            {
                if (!string.Equals(string.Join(',', cells), Header, StringComparison.OrdinalIgnoreCase))
                    throw Invalid($"列顺序应为 {Header}");
                header = true;
                continue;
            }
            if (cells.Length != 7) throw Invalid("每行需要七个数");
            for (int i = 0; i < numbers.Length; i++)
            {
                if (!double.TryParse(cells[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                    || !double.IsFinite(value) || Math.Abs(value * scale) > 1e8)
                    throw Invalid($"第 {i + 1} 列不是范围内的有限小数");
                numbers[i] = value * scale;
            }
            if (rows.Count >= MaxSections + 1) throw Invalid("断面数超过限制");
            if (rows.Count > 0 && numbers[0] <= rows[^1].S) throw Invalid("s 必须沿行驶方向严格递增");
            var row = new ExternalSection(numbers[0], At(1), At(4));
            if (row.Across.Length is < 2 or > 70 || Math.Abs(row.Across.H) > 0.90 * row.Across.Length)
                throw Invalid("左右边界宽度或高度差不合理");
            rows.Add(row);
        }

        if (rows.Count > 1 && (rows[0].Center - rows[^1].Center).Length < 0.01)
        {
            if (!Coincident(rows[0].Left, rows[^1].Left) || !Coincident(rows[0].Right, rows[^1].Right))
                throw new InvalidDataException("闭环首尾边界或高程不一致。");
            ValidateStep(rows[^2], rows[^1], rows.Count - 1);
            rows.RemoveAt(rows.Count - 1);
        }
        if (rows.Count is < MinSections or > MaxSections)
            throw new InvalidDataException($"完整赛道需要 {MinSections} 至 {MaxSections} 个独立断面。");
        var sections = rows.ToArray();
        ValidateGeometry(sections);
        return new(sections, metadata.GetValueOrDefault("layout"), metadata.GetValueOrDefault("source"));

        InvalidDataException Invalid(string message) => new($"赛道 CSV 第 {lineNumber} 行，{message}。");
        SurveyPoint At(int i) => trackAxes
            ? new(numbers[i], numbers[i + 1], numbers[i + 2])
            : new(numbers[i], -numbers[i + 2], numbers[i + 1]);
        static bool Coincident(SurveyPoint a, SurveyPoint b) =>
            (a - b).Length < 0.03 && Math.Abs(a.H - b.H) < 0.03;
    }

    /// <summary>Standalone preview in the file's own frame. No timing line or lap is inferred.</summary>
    public static IReadOnlyList<TrackPoint> CreateRoad(ExternalRoadData data)
    {
        var rows = data.Rows;
        var points = new TrackPoint[rows.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            var c = row.Center;
            var half = row.Across.Length * 0.5;
            var bank = row.Across.H / (2 * half);
            points[i] = new TrackPoint(row.S - rows[0].S, c.X, c.Y, c.H)
            {
                Surface = new RoadCrossSection(half, half, BankSlope: bank, AllowClosure: true, DisplayBankSlope: bank)
                    { ExternalGeometry = true }
            };
        }
        SetGrades(points);
        return points;
    }

    private static void ValidateStep(ExternalSection a, ExternalSection b, int row)
    {
        double step = (b.Center - a.Center).Length;
        if (b.S - a.S > 3 * step + 1 || step > 3 * (b.S - a.S) + 1)
            throw new InvalidDataException($"断面 {row} 的里程与坐标间距不一致。");
    }

    private static void ValidateGeometry(ExternalSection[] rows)
    {
        var steps = new double[rows.Length];
        double length = 0;
        for (int i = 0; i < rows.Length; i++)
        {
            var a = rows[i];
            var b = rows[(i + 1) % rows.Length];
            var v = b.Center - a.Center;
            double step = steps[i] = v.Length;
            if (step is < 0.005 or > 35 || Math.Abs(v.H) > 0.30 + step * 0.46)
                throw new InvalidDataException($"断面 {i + 1} 之后存在缺口、重复或高程突变，需提供完整闭环。");
            if (i < rows.Length - 1) ValidateStep(a, b, i + 1);
            if (Math.Abs(a.Across.Length - b.Across.Length) > 1 + step * 2
                || Math.Abs(a.Across.H - b.Across.H) > 0.4 + step * 0.6)
                throw new InvalidDataException($"断面 {i + 1} 之后宽度或横坡突变。");

            // Both edge tangents must advance past both cuts. This checks the
            // handedness and the triangle winding at both ends of the quad.
            var left = b.Left - a.Left;
            var right = b.Right - a.Right;
            if (left.Cross(a.Across) <= 0 || left.Cross(b.Across) <= 0
                || right.Cross(a.Across) <= 0 || right.Cross(b.Across) <= 0
                || a.Across.Dot(b.Across) <= 0)
                throw new InvalidDataException($"断面 {i + 1} 附近边界交叉或反向，请核对左右列、行驶方向与坐标轴。");
            length += step;
        }
        var typical = steps.Order().ElementAt(rows.Length / 2);
        if (length is < 50 or > 100_000 || steps[^1] > Math.Max(8, 5 * typical)
            || Math.Abs(rows[^1].S - rows[0].S - (length - steps[^1])) > 0.10 * length)
            throw new InvalidDataException("里程跨度或首尾间距与完整闭环不符。");
        CheckCrossings(rows);
    }

    private readonly record struct Border(int Index, SurveyPoint A, SurveyPoint B);

    private static void CheckCrossings(ExternalSection[] rows)
    {
        // Check non-local crossings in a small grid. A grade-separated bridge
        // is legitimate. A same-level crossing is ambiguous for surface lookup.
        var grid = new Dictionary<(int, int), List<Border>>();
        for (int i = 0; i < rows.Length; i++)
        {
            var a = rows[i];
            var b = rows[(i + 1) % rows.Length];
            Add(new(i, a.Left, b.Left));
            Add(new(i, a.Right, b.Right));
        }

        void Add(Border edge)
        {
            var a = edge.A;
            var b = edge.B;
            for (int x = Cell(Math.Min(a.X, b.X)); x <= Cell(Math.Max(a.X, b.X)); x++)
            for (int y = Cell(Math.Min(a.Y, b.Y)); y <= Cell(Math.Max(a.Y, b.Y)); y++)
            {
                if (!grid.TryGetValue((x, y), out var candidates)) grid[(x, y)] = candidates = [];
                if (candidates.Count > 1024) throw new InvalidDataException("局部断面密度异常，请检查单位与重复圈。");
                foreach (var other in candidates)
                {
                    int diff = Math.Abs(other.Index - edge.Index);
                    if (diff <= 1 || diff == rows.Length - 1) continue;
                    var run = b - a;
                    var cross = other.B - other.A;
                    double determinant = run.Cross(cross);
                    if (Math.Abs(determinant) < 1e-9) continue;
                    var displacement = other.A - a;
                    var t = displacement.Cross(cross) / determinant;
                    var u = displacement.Cross(run) / determinant;
                    if (t is < 0 or > 1 || u is < 0 or > 1) continue;
                    if (Math.Abs(a.H + run.H * t - other.A.H - cross.H * u) < 2.5)
                        throw new InvalidDataException($"断面 {other.Index + 1} 和 {edge.Index + 1} 附近边界同层相交。");
                }
                candidates.Add(edge);
            }
        }

        static int Cell(double value) => (int)Math.Floor(value / 10);
    }

    private static void SetGrades(TrackPoint[] points)
    {
        int n = points.Length;
        for (int i = 0; i < n; i++)
        {
            var p = points[i];
            var a = points[(i + n - 1) % n];
            var b = points[(i + 1) % n];
            if (p.Surface!.BreakBefore || i == 0 && !p.Surface.AllowClosure) a = p;
            if (b.Surface!.BreakBefore || i == n - 1 && !p.Surface.AllowClosure) b = p;
            var run = double.Hypot(b.X - a.X, b.Y - a.Y);
            points[i] = p with { Surface = p.Surface with { Grade = run < 1e-6 ? null : (b.ElevationMeters - a.ElevationMeters) / run } };
        }
    }
}
