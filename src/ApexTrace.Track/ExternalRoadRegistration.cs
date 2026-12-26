using ApexTrace.Core;

namespace ApexTrace.Track;

public static partial class ExternalRoadImporter
{
    private readonly record struct Rigid(double Cos, double Sin, double X, double Y)
    {
        public SurveyPoint Apply(SurveyPoint p) =>
            new(Cos * p.X - Sin * p.Y + X, Sin * p.X + Cos * p.Y + Y, p.H);
    }

    private readonly record struct Cut(double Left, double Right, double Height, double Bank, double Station);

    /// <summary>
    /// Register an entire survey to an entire driven layout. Prefer the supplied
    /// coordinate frame. A fallback fit permits a rotation, translation, arbitrary
    /// start phase and vertical datum, never a reflection, scale or local warp.
    /// Median/P95 measure offset from the supplied edge midpoints, not accuracy.
    /// </summary>
    public static ExternalRoadFit Fit(ExternalRoadData data, IReadOnlyList<TrackPoint> road)
    {
        ExternalRoadFit Reject(string why) => new(false, why, road, 0, 0);
        if (road.Count is < MinSections or > MaxSections || road.Any(p =>
                p.Surface is not { HasElevation: true, AllowClosure: true } || p.Surface.BreakBefore ||
                !double.IsFinite(p.DistanceMeters) || !double.IsFinite(p.X) || !double.IsFinite(p.Y)
                || !double.IsFinite(p.ElevationMeters)))
            return Reject("需要完整、连续且有高程的本地闭环才能校验外部路面。");

        var local = road.Select(p => new SurveyPoint(p.X, p.Y, p.ElevationMeters)).ToArray();
        var imported = data.Rows.Select(r => r.Center).ToArray();
        var localArc = Arc(local);
        var sourceArc = Arc(imported);
        if (localArc[^1] < 50 || localArc.Zip(localArc.Skip(1)).Any(s => s.Second - s.First > 35)
            || Math.Abs(localArc[^1] - sourceArc[^1]) > 0.045 * localArc[^1])
            return Reject("外部路面与当前布局的长度或闭环间距不符。");

        var grid = new PanelIndex(data.Rows, sourceArc);
        var direct = Evaluate(new(1, 0, 0, 0));
        if (direct.Accepted && direct.P95Meters <= 0.1) return direct;
        var transform = Register(local, localArc, imported, sourceArc);
        if (transform is null) return direct.Accepted ? direct : Reject("轮廓或行驶方向不符，无法确定唯一的刚性配准。");
        var registered = Evaluate(transform.Value);
        // A small coordinate shift can leave an entire reference inside the road.
        // Only override an already valid frame if a single transform reproduces
        // the midpoint path to within 5 cm across almost the whole lap. A driven
        // line with genuine asymmetric edge widths should keep its own frame.
        if (direct.Accepted && (!registered.Accepted || registered.P95Meters > 0.05
            || registered.P95Meters > direct.P95Meters * 0.2)) return direct;
        return registered;

        ExternalRoadFit Evaluate(Rigid pose)
        {
            var aligned = local.Select(pose.Apply).ToArray();
            var sections = new Cut[local.Length];
            var bias = new double[local.Length];
            var errors = new double[local.Length];
            double progress = 0;
            for (int i = 0; i < local.Length; i++)
            {
                var p = aligned[i];
                var tangent = Tangent(aligned, i);
                if (!grid.TryCut(p, tangent, i == 0 ? null : sections[i - 1].Station, out var cut))
                    return Reject($"本地第 {i + 1} 个参考点与外部左右边界或行驶方向不符。");
                if (i > 0)
                {
                    double delta = Math.IEEERemainder(cut.Station - sections[i - 1].Station, sourceArc[^1]);
                    double step = localArc[i] - localArc[i - 1];
                    if (delta < -0.15 || delta > step * 4 + 3)
                        return Reject("沿程顺序不连续，可能误匹配了邻近车道。");
                    progress += delta;
                }
                sections[i] = cut;
                bias[i] = p.H - cut.Height;
                errors[i] = Math.Abs(cut.Left - cut.Right) / 2;
            }
            var closure = Math.IEEERemainder(sections[0].Station - sections[^1].Station, sourceArc[^1]);
            if (closure < -0.15 || closure > 4 * (localArc[^1] - localArc[^2]) + 3
                || Math.Abs(progress + closure - sourceArc[^1]) > 0.1)
                return Reject("主线未沿同一方向完整通过外部布局。");

            Array.Sort(bias);
            var verticalOffset = bias[bias.Length / 2];
            var heightErrors = bias.Select(h => Math.Abs(h - verticalOffset)).Order().ToArray();
            if (heightErrors[^1] > 1.20 || P95(heightErrors) > 0.60 || heightErrors[heightErrors.Length / 2] > 0.25)
                return Reject("高程剖面与当前布局不符，已保留原路面。");
            Array.Sort(errors);
            double median = errors[errors.Length / 2], p95 = P95(errors);
            if (median > 5 || p95 > 10)
                return Reject("道路中点与本地参考线偏离过大。");

            var output = new TrackPoint[local.Length];
            for (int i = 0; i < output.Length; i++)
            {
                var c = sections[i];
                var prev = sections[(i + output.Length - 1) % output.Length];
                var step = i > 0 ? localArc[i] - localArc[i - 1] : localArc[^1] - localArc[^2];
                if (Math.Abs(c.Height - prev.Height) > 0.25 + step * 0.45)
                    return Reject("断面配准后高程出现突变。");
                var source = road[i];
                output[i] = source with
                {
                    ElevationMeters = c.Height + verticalOffset,
                    Surface = source.Surface! with
                    {
                        LeftWidthMeters = c.Left, RightWidthMeters = c.Right,
                        BankSlope = c.Bank, DisplayBankSlope = c.Bank, ExternalGeometry = true,
                        LearnedLeft = false, LearnedRight = false, LearnedBank = false,
                        ResidualMeters = null, HoldoutErrorMeters = null
                    }
                };
            }
            SetGrades(output);
            return new(true, $"外部边界中点至本地参考线的偏距中位数 {median:F2} m，P95 {p95:F2} m。", output, median, p95)
            {
                Frame = new(pose.Cos, pose.Sin, pose.X, pose.Y, verticalOffset)
            };
        }
    }

    private static double P95(double[] sorted) => sorted[(int)Math.Ceiling(sorted.Length * 0.95) - 1];

    private static SurveyPoint Tangent(SurveyPoint[] path, int i)
    {
        int count = path.Length;
        var prev = (i + count - 1) % count;
        var next = (i + 1) % count;
        if ((path[i] - path[prev]).Length < 0.01) prev = (prev + count - 1) % count;
        if ((path[next] - path[i]).Length < 0.01) next = (next + 1) % count;
        return ((path[i] - path[prev]).Unit + (path[next] - path[i]).Unit).Unit;
    }

    private static double[] Arc(SurveyPoint[] path)
    {
        var arc = new double[path.Length + 1];
        for (int i = 0; i < path.Length; i++)
            arc[i + 1] = arc[i] + (path[(i + 1) % path.Length] - path[i]).Length;
        return arc;
    }

    private static SurveyPoint Sample(SurveyPoint[] path, double[] arc, double fraction)
    {
        var along = (fraction - Math.Floor(fraction)) * arc[^1];
        var i = Array.BinarySearch(arc, along);
        if (i >= 0) return path[i % path.Length];
        i = ~i - 1;
        var a = path[i];
        return a + (path[(i + 1) % path.Length] - a) * ((along - arc[i]) / (arc[i + 1] - arc[i]));
    }

    // Cyclic Procrustes in the horizontal plane. The z profile distinguishes
    // otherwise similar bends. Only the correlation grid uses fractional arc.
    private static Rigid? Register(SurveyPoint[] local, double[] localArc, SurveyPoint[] ext, double[] extArc)
    {
        const int count = 384;
        var a = new SurveyPoint[count];
        var b = new SurveyPoint[count];
        SurveyPoint meanA = default, meanB = default;
        for (int i = 0; i < count; i++)
        {
            meanA += a[i] = Sample(local, localArc, i / (double)count);
            meanB += b[i] = Sample(ext, extArc, i / (double)count);
        }
        meanA *= 1d / count;
        meanB *= 1d / count;
        for (int i = 0; i < count; i++) a[i] -= meanA;
        var scores = Enumerable.Range(0, count).Select(i => Score(i, true).Score).ToArray();
        int first = Array.IndexOf(scores, scores.Min());
        if (!(scores[first] < 400)) return null;
        for (int i = 0; i < count; i++)
        {
            if (Math.Abs(Math.IEEERemainder(i - first, count)) > 12 && Math.Abs(scores[i] - scores[first]) < 0.01)
                return null;
        }
        double lo = first - 1, hi = first + 1;
        for (int n = 0; n < 32; n++)
        {
            var third = (hi - lo) / 3;
            if (Score(lo + third, false).Score < Score(hi - third, false).Score) hi -= third;
            else lo += third;
        }
        return Score((lo + hi) * 0.5, false).Pose;

        (double Score, Rigid Pose) Score(double phase, bool coarse)
        {
            double dot = 0, determinant = 0;
            for (int i = 0; i < count; i++)
            {
                var q = Point(i) - meanB;
                dot += a[i].Dot(q);
                determinant += a[i].Cross(q);
            }
            var norm = double.Hypot(dot, determinant);
            if (norm < 1e-8) return (double.PositiveInfinity, default);
            var rotation = new Rigid(dot / norm, determinant / norm, 0, 0);
            var translation = meanB - rotation.Apply(meanA);
            double error = 0;
            for (int i = 0; i < count; i++)
            {
                var d = rotation.Apply(a[i]) - (Point(i) - meanB);
                error += d.Dot(d) + d.H * d.H;
            }
            return (error / count, rotation with { X = translation.X, Y = translation.Y });

            SurveyPoint Point(int i) => coarse ? b[(i + (int)phase) % count] : Sample(ext, extArc, (i + phase) / count);
        }
    }

    private sealed class PanelIndex
    {
        private readonly ExternalSection[] _rows;
        private readonly double[] _arc;
        private readonly Dictionary<(int, int), List<int>> _grid = [];

        public PanelIndex(ExternalSection[] rows, double[] arc)
        {
            _rows = rows;
            _arc = arc;
            for (int i = 0; i < rows.Length; i++)
            {
                var a = rows[i];
                var b = rows[(i + 1) % rows.Length];
                var mid = (a.Center + b.Center) * 0.5;
                var radius = 0.5 * (arc[i + 1] - arc[i] + Math.Max(a.Across.Length, b.Across.Length));
                for (int x = Cell(mid.X - radius); x <= Cell(mid.X + radius); x++)
                for (int y = Cell(mid.Y - radius); y <= Cell(mid.Y + radius); y++)
                {
                    if (!_grid.TryGetValue((x, y), out var segments)) _grid[(x, y)] = segments = [];
                    segments.Add(i);
                }
            }
        }

        private static int Cell(double value) => (int)Math.Floor(value / 20);

        public bool TryCut(SurveyPoint p, SurveyPoint forward, double? last, out Cut result)
        {
            result = default;
            if (!_grid.TryGetValue((Cell(p.X), Cell(p.Y)), out var candidates)) return false;
            int panel = -1;
            double nearest = double.PositiveInfinity, station = 0;
            foreach (int i in candidates)
            {
                var a = _rows[i];
                var b = _rows[(i + 1) % _rows.Length];
                if ((b.Left - a.Left).Cross(p - a.Left) < -1e-6 || (b.Right - a.Right).Cross(p - a.Right) > 1e-6) continue;
                double start = (p - a.Center).Cross(a.Across.Unit), end = (b.Center - p).Cross(b.Across.Unit);
                if (start < -1e-6 || end < -1e-6 || start + end < 1e-9
                    || forward.Cross((a.Across + b.Across).Unit) < 0.7) continue;
                var s = double.Lerp(_arc[i], _arc[i + 1], start / (start + end));
                var distance = last.HasValue ? Math.Abs(Math.IEEERemainder(s - last.Value, _arc[^1]))
                    : Math.Abs((p - a.Center).Dot(a.Across.Unit));
                if (distance >= nearest) continue;
                nearest = distance;
                panel = i;
                station = s;
            }
            if (panel < 0 || !Intersect(p, forward, panel, -1, out double left, out double lh)
                || !Intersect(p, forward, panel, 1, out double right, out double rh)) return false;

            double bank = (rh - lh) / (left + right);
            if (Math.Abs(bank) > 0.9) return false;
            result = new(left, right, lh + bank * left, bank, station);
            return true;
        }

        // Intersect the local normal plane with each actual 3-D edge. Picking a
        // single nearest CSV row would bias elevations on off-centre racing lines.
        private bool Intersect(SurveyPoint p, SurveyPoint forward, int panel, int side,
            out double width, out double height)
        {
            width = height = 0;
            for (int j = 0; j < Math.Min(513, _rows.Length); j++)
            {
                int offset = (j + 1) / 2 * ((j & 1) == 0 ? -1 : 1);
                int i = (panel + offset + _rows.Length) % _rows.Length;
                if (Math.Abs(Math.IEEERemainder(_arc[i] - _arc[panel], _arc[^1])) > 65) continue;
                var a = _rows[i];
                var b = _rows[(i + 1) % _rows.Length];
                var first = side < 0 ? a.Left : a.Right;
                var last = side < 0 ? b.Left : b.Right;
                double run = (last - first).Dot(forward);
                if (run < 1e-8) continue;
                double t = (p - first).Dot(forward) / run;
                if (t is < -0.000001 or > 1.000001) continue;
                var edge = first + (last - first) * t;
                width = side * forward.Cross(edge - p);
                if (width is < 0.25 or > 35) return false;
                height = edge.H;
                return true;
            }
            return false;
        }
    }
}
