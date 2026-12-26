using ApexTrace.Core;

namespace ApexTrace.Track;

/// <summary>
/// Build a display surface without editing the recorded route, scoring distances or vehicle paths.
/// Crossings use the normal plane of each individual waypoint, not bins of stale scoring packets.
/// An observation is one crossing per lap regardless of frame rate or speed.
/// </summary>
public static partial class RoadSurfaceReconstructor
{
    private const double MinimumSpread = 0.70;
    private const int MaxLaps = 32;

    internal readonly record struct Observation(int Lap, double Offset, double Height, double? Lateral,
        double? Edge, bool Curb, bool Grounded);
    internal readonly record struct Plane(double Slope, double Intercept, double Residual);
    private readonly record struct Station(double X, double Y, double Tx, double Ty, double? Progress);
    private readonly record struct Width(double? Left, double? Right, double? CenterShift);

    internal static bool Eligible(LapRecord lap) => lap.IsComplete && lap.IsValid &&
        lap.Timing is not ({ InPits: true } or { Unscored: true } or { ConflictingResultSeconds: not null });

    public static TrackDefinition Resolve(TelemetrySession session)
    {
        var stored = session.Track;
        var useStored = LayoutRegistration.Matches(stored, session.Metadata.TrackName, session.Samples, session.Laps);
        var basis = useStored || session.Samples.Count < 2 ? stored :
            GpsTrackReconstructor.FromSamples(session.Metadata.TrackName, session.Samples,
                session.Laps.Any(l => l.IsComplete));
        if (useStored && LayoutRegistration.NameDiffers(stored, session.Metadata.TrackName))
            basis = basis with
            {
                Diagnostic = $"记录标签为 {session.Metadata.TrackName}，完整圈轨迹匹配包内布局 {stored.Name}。{stored.Diagnostic}"
            };
        return TrackTimingLine.Align(basis, session.Samples, session.Laps);
    }

    public static IReadOnlyList<TrackPoint> Build(TrackDefinition track,
        IReadOnlyList<TelemetrySample> samples, IReadOnlyList<LapRecord> laps)
        => BuildWithEvidence(track, samples, laps, null);

    internal static IReadOnlyList<TrackPoint> BuildWithEvidence(TrackDefinition track,
        IReadOnlyList<TelemetrySample> samples, IReadOnlyList<LapRecord> laps,
        List<(int Lap, RoadLearningLap Data)>? captured)
    {
        var raw = track.CenterLine;
        var n = raw.Count;
        if (n < 2 || track.Source == TrackGeometrySource.ProtectedContent) return raw;
        var official = track.Source is TrackGeometrySource.OfficialAiw or TrackGeometrySource.OfficialGeometry;
        var hasElevation = official || samples.Any(s => s.Quality is { HasElevation: true, IsWorldPositionValid: true }
            && double.IsFinite(s.WorldPosition.Y));
        var gap = new bool[n];
        gap[0] = raw[0].Surface?.BreakBefore == true;
        var limit = RoadMeshBuilder.ContinuityLimit(raw);
        for (int i = 1; i < n; i++)
        {
            var step = Distance(raw[i - 1], raw[i]);
            gap[i] = raw[i].Surface?.BreakBefore == true || !double.IsFinite(step) || step > limit
                || Math.Abs(raw[i].ElevationMeters - raw[i - 1].ElevationMeters) > 0.25 + step * 0.45
                || raw[i].DistanceMeters - raw[i - 1].DistanceMeters > 35;
        }
        var closed = track.Source != TrackGeometrySource.RuntimeReconstructionPartial && !gap.Contains(true)
            && RoadMeshBuilder.CanClose(raw, Math.Min(limit, 20));
        var points = raw.ToArray();
        // Legacy distance bins contain the median of packets updated at a lower rate
        // than world position. Suppress their jitter without moving a timing marker.
        if (!official)
        {
            for (int i = 2; i < n - 2; i++)
            {
                if (raw[i].IsTimingLine || gap[i - 1] || gap[i] || gap[i + 1] || gap[i + 2]
                    || Distance(raw[i - 2], raw[i + 2]) > 14) continue;
                points[i] = raw[i] with
                {
                    X = (raw[i - 2].X + 4 * raw[i - 1].X + 6 * raw[i].X + 4 * raw[i + 1].X + raw[i + 2].X) / 16,
                    Y = (raw[i - 2].Y + 4 * raw[i - 1].Y + 6 * raw[i].Y + 4 * raw[i + 1].Y + raw[i + 2].Y) / 16
                };
            }
        }
        var arc = new double[n];
        for (var i = 1; i < n; i++) arc[i] = arc[i - 1] + (gap[i] ? 0 : Distance(points[i - 1], points[i]));
        var length = arc[^1] + (closed ? Distance(points[^1], points[0]) : 0);
        var start = Array.FindIndex(points, p => p.IsTimingLine);
        var observations = new List<Observation>[n];
        var stations = new Station[n];
        var grid = new Dictionary<(int, int), List<int>>();
        for (int i = 0; i < n; i++)
        {
            observations[i] = [];
            var a = points[Walk(i, -1, 4)];
            var b = points[Walk(i, 1, 4)];
            var len = Distance(a, b);
            if (len is not (> 0.01 and <= 70)) continue;
            var p = points[i];
            var progress = closed && start >= 0 && length > 100
                ? (double?)((arc[i] - arc[start] + length) % length) / length : null;
            stations[i] = new(p.X, p.Y, (b.X - a.X) / len, (b.Y - a.Y) / len, progress);
            var cell = Cell(p.X, p.Y);
            if (!grid.TryGetValue(cell, out var list)) grid[cell] = list = [];
            list.Add(i);
        }

        var eligible = laps.Where(Eligible)
            .DistinctBy(l => (l.LapNumber, l.StartedAtSeconds, l.EndedAtSeconds))
            .TakeLast(MaxLaps).ToArray();
        var transitions = new Dictionary<TelemetrySample, TelemetrySample>(ReferenceEqualityComparer.Instance);
        if (eligible.Length > 1) samples = LapSampleSelector.IndexForReview(samples);
        if (closed && start >= 0 && eligible.Length > 1)
        {
            // Lap numbers, sequence and the clock can all restart. Only connect
            // neighbouring frames in the original recording, never two slices
            // made adjacent by filtering invalid, pit or incomplete laps.
            for (int k = 1; k < samples.Count; k++)
                if (samples[k].LapNumber == samples[k - 1].LapNumber + 1)
                    transitions[samples[k]] = samples[k - 1];
        }
        TelemetrySample? previousEnd = null;
        for (int lap = 0; lap < eligible.Length; lap++)
        {
            var record = eligible[lap];
            var path = LapSampleSelector.Select(samples, record);
            var previous = previousEnd;
            previousEnd = null;
            if (path.Count < 2) continue;
            var scale = record.Timing?.TrackLengthMeters ?? path.Max(s => s.LapDistanceMeters);
            if (closed && scale > 0 && Math.Abs(scale - length) > length * 0.08) continue;
            var boundary = lap > 0 && previous != null && record.Stint == eligible[lap - 1].Stint
                && transitions.TryGetValue(path[0], out var adjacent) && ReferenceEquals(previous, adjacent)
                && ContinuousLapChange(previous, path[0], scale) ? previous : null;
            AddCrossings(path, boundary, lap, scale, grid, stations, observations, points, track.PitLanePaths);
            previousEnd = path[^1];
            if (captured != null)
                RoadLearning.Collect(captured, path, lap, observations);
        }

        var holdout = eligible.Length - 1;
        AlignStintHeights(eligible, holdout, observations, arc, captured);
        var widths = new Width[n];
        var planes = new Plane?[n];
        var errors = new double?[n];
        var support = new int[n];
        var spans = new double[n];
        var heights = new double[n];
        var evidence = new Observation[n][];
        // Broadcast and runtime packages may contain legacy widths copied by
        // nearest waypoint from a pit lap. An absent channel cannot verify them.
        var useStoredEdges = track.Source == TrackGeometrySource.OfficialAiw;
        for (int i = 0; i < n; i++)
        {
            var p = points[i];
            var obs = observations[i];
            // The waypoint is often on the racing line. A signed TrackEdge is relative
            // to the AIW path, not to that waypoint or to the vehicle's wheel.
            var shift = Median(obs.Where(o => o.Lateral.HasValue).Select(o => o.Offset - o.Lateral!.Value));
            double? MeasuredWidth(int side) => Median(obs
                .Where(o => o.Lateral.HasValue && o.Edge * side > 0)
                .Select(o => (o.Offset + o.Edge!.Value - o.Lateral!.Value) * side)
                .Where(w => w is > 0.25 and <= 30));
            widths[i] = useStoredEdges
                ? new(ValidWidth(p.LeftTrackEdgeMeters), ValidWidth(p.RightTrackEdgeMeters), shift)
                : new(MeasuredWidth(-1), MeasuredWidth(1), shift);
            var clean = evidence[i] = obs.Where(o => o.Grounded).ToArray();
            support[i] = clean.Length;
            spans[i] = clean.Length < 2 ? 0 : clean.Max(o => o.Offset) - clean.Min(o => o.Offset);
            if (clean.Length < 3 || spans[i] < MinimumSpread) continue;
            planes[i] = Fit(clean);
            // The final lap is never used in the prediction against which it is checked.
            if (clean.Length >= 4 && clean[^1].Lap == holdout && Fit(clean[..^1]) is { } training)
                errors[i] = Math.Abs(clean[^1].Height - training.Intercept - training.Slope * clean[^1].Offset);
        }

        var typicalWidth = Math.Clamp(Median(observations.SelectMany(s => s)
            .Where(o => o.Edge.HasValue).Select(o => Math.Abs(o.Edge!.Value))) ?? 5.6, 3, 12);
        var bank = new double?[n];
        for (int i = 0; i < n; i++)
        {
            if (planes[i] is not { } plane) continue;
            var nearby = Around(i, 10).Select(j => planes[j]).OfType<Plane>().Select(p => p.Slope);
            var median = Median(nearby) ?? plane.Slope;
            if (Math.Abs(plane.Slope - median) <= 0.09) bank[i] = median * 0.65 + plane.Slope * 0.35;
        }
        double? Interpolated(int i, Func<int, double?> value, double limit)
        {
            if (value(i) is { } v) return v;
            var prev = Find(i, -1, value, limit);
            var next = Find(i, 1, value, limit);
            if (prev is { } a && next is { } b)
                return (a.Value * b.Distance + b.Value * a.Distance) / Math.Max(1e-6, a.Distance + b.Distance);
            if (prev is { } l) return l.Value * Math.Clamp(2 * (1 - l.Distance / limit), 0, 1);
            if (next is { } r) return r.Value * Math.Clamp(2 * (1 - r.Distance / limit), 0, 1);
            return null;
        }
        var displayBank = new double[n];
        var centers = new double[n];
        for (int i = 0; i < n; i++)
            centers[i] = Interpolated(i, j => widths[j].CenterShift, 45) ?? 0;
        // Interpolate the half-width in the AIW frame. In waypoint coordinates
        // the much larger, varying racing-line offset would masquerade as width.
        double? LeftResidual(int j) => widths[j].Left + centers[j] - typicalWidth;
        double? RightResidual(int j) => widths[j].Right - centers[j] - typicalWidth;
        var left = new double[n];
        var right = new double[n];
        for (int i = 0; i < n; i++)
        {
            displayBank[i] = Interpolated(i, j => bank[j], 65) ?? 0;
            var clean = evidence[i];
            heights[i] = official || !hasElevation ? points[i].ElevationMeters :
                Median(clean.Select(o => o.Height - o.Offset * displayBank[i])) ?? points[i].ElevationMeters;
            left[i] = Math.Clamp(typicalWidth + (Interpolated(i, LeftResidual, 90) ?? 0) - centers[i], 0.65, 30);
            right[i] = Math.Clamp(typicalWidth + (Interpolated(i, RightResidual, 90) ?? 0) + centers[i], 0.65, 30);
        }
        var result = new TrackPoint[n];
        for (int i = 0; i < n; i++)
        {
            var local = Around(i, 7).ToArray();
            var p = points[i];
            var height = !official && hasElevation ? Smooth(local, heights, i) : p.ElevationMeters;
            var a = Walk(i, -1, 5);
            var b = Walk(i, 1, 5);
            var run = Distance(points[a], points[b]);
            double? grade = hasElevation && run > 0.1 ? (heights[b] - heights[a]) / run : null;
            var edgeWindow = Around(i, 13).ToArray();
            var cross = new RoadCrossSection(Smooth(edgeWindow, left, i, 14), Smooth(edgeWindow, right, i, 14),
                grade, bank[i], widths[i].Left.HasValue, widths[i].Right.HasValue, support[i], spans[i],
                planes[i]?.Residual, gap[i], hasElevation, closed, Smooth(local, displayBank, i), errors[i]);
            result[i] = p with
            {
                ElevationMeters = height, Surface = cross,
                HasLeftCurb = p.HasLeftCurb || observations[i].Any(o => o.Curb && o.Edge < 0),
                HasRightCurb = p.HasRightCurb || observations[i].Any(o => o.Curb && o.Edge > 0),
                // Cache the independent observation, never the display blend
                // of a measurement, interpolated neighbours and fallback width.
                LeftTrackEdgeMeters = widths[i].Left,
                RightTrackEdgeMeters = widths[i].Right
            };
        }
        return result;

        int Next(int i, int direction)
        {
            if (direction < 0 && gap[i]) return -1;
            int j = i + direction;
            if (j < 0 || j >= n) return closed ? (j + n) % n : -1;
            return direction > 0 && gap[j] ? -1 : j;
        }
        int Walk(int i, int direction, double distance)
        {
            int j = i;
            for (int k = 0; k < Math.Min(12, n / 2); k++)
            {
                var next = Next(j, direction);
                if (next < 0) break;
                j = next;
                if (Distance(points[i], points[j]) >= distance) break;
            }
            return j;
        }
        IEnumerable<int> Around(int i, double radius)
        {
            yield return i;
            for (int d = -1; d <= 1; d += 2)
            {
                double total = 0;
                for (int j = i, k = 0; k < Math.Min(12, n / 2); k++)
                {
                    var next = Next(j, d);
                    if (next < 0 || (total += Distance(points[j], points[next])) > radius) break;
                    yield return j = next;
                }
            }
        }
        (double Value, double Distance)? Find(int i, int d, Func<int, double?> value, double limit)
        {
            double distance = 0;
            for (int j = i, k = 0; k < Math.Min(n / 2, 80); k++)
            {
                var next = Next(j, d);
                if (next < 0 || (distance += Distance(points[j], points[next])) > limit) break;
                if (value(next) is { } v) return (v, distance);
                j = next;
            }
            return null;
        }
        double Smooth(int[] local, double[] data, int i, double scale = 8)
        {
            double sum = 0, weights = 0;
            foreach (int j in local)
            {
                var weight = 1 - Distance(points[j], points[i]) / scale;
                sum += data[j] * weight;
                weights += weight;
            }
            return sum / weights;
        }
    }

    private static double? ValidWidth(double? width) => width is >= 0.25 and <= 30 ? width : null;
    private static double Distance(TrackPoint a, TrackPoint b) => double.Hypot(a.X - b.X, a.Y - b.Y);
    private static (int, int) Cell(double x, double y) => ((int)Math.Floor(x / 32), (int)Math.Floor(y / 32));

    internal static Plane? Fit(Observation[] obs)
    {
        // A Theil-Sen seed prevents a single wrong-level crossing from dragging
        // the slope. Refit after rejecting outliers, and recheck lateral leverage.
        var slopes = new List<double>();
        for (int i = 0; i < obs.Length; i++)
        for (int j = 0; j < i; j++)
        {
            double span = obs[i].Offset - obs[j].Offset;
            if (Math.Abs(span) < 0.35) continue;
            slopes.Add((obs[i].Height - obs[j].Height) / span);
        }
        if (Median(slopes) is not { } slope || Math.Abs(slope) > 0.8) return null;
        var intercept = Median(obs.Select(o => o.Height - slope * o.Offset))!.Value;
        var keep = obs.Where(o => Math.Abs(o.Height - intercept - slope * o.Offset) < 0.07).ToArray();
        if (keep.Length < 3 || keep.Length * 3 < obs.Length * 2
            || keep.Max(o => o.Offset) - keep.Min(o => o.Offset) < MinimumSpread) return null;
        var x = keep.Average(o => o.Offset);
        var y = keep.Average(o => o.Height);
        var variance = keep.Sum(o => (o.Offset - x) * (o.Offset - x));
        slope = keep.Sum(o => (o.Offset - x) * (o.Height - y)) / variance;
        if (!double.IsFinite(slope) || Math.Abs(slope) > 0.8) return null;
        var errors = keep.Select(o => Math.Abs(o.Height - y - (o.Offset - x) * slope));
        double residual = Median(errors)!.Value;
        return residual > 0.035 ? null : new(slope, y - x * slope, residual);
    }

    private static double? Median(IEnumerable<double> source)
    {
        var a = source.Where(double.IsFinite).Order().ToArray();
        return a.Length == 0 ? null : (a[a.Length / 2] + a[(a.Length - 1) / 2]) * 0.5;
    }

    private static bool ContinuousLapChange(TelemetrySample a, TelemetrySample b, double length)
    {
        // Scoring can still show the end of the previous lap for a short
        // time. Require positions near the line and physically plausible motion.
        var dt = b.SessionElapsedSeconds - a.SessionElapsedSeconds;
        var expected = dt * (a.SpeedMetersPerSecond + b.SpeedMetersPerSecond) / 2;
        var travel = double.Hypot(b.WorldPosition.X - a.WorldPosition.X, b.WorldPosition.Z - a.WorldPosition.Z);
        return dt is > 0 and <= 0.075 && length > 100
            && (a.Sequence == 0 && b.Sequence == 0 || b.Sequence == a.Sequence + 1)
            && (a.Scoring == null || b.Scoring == null || a.Scoring.VehicleId == b.Scoring.VehicleId)
            && Math.Abs(a.LapDistanceMeters - length) < 35
            && (Math.Abs(b.LapDistanceMeters - length) < 35 || b.LapDistanceMeters < 35)
            && Math.Abs(travel - expected) <= 0.1 + 0.2 * expected
            && Math.Abs(b.WorldPosition.Y - a.WorldPosition.Y) < 0.25 + 0.35 * travel;
    }

    private static void AddCrossings(IReadOnlyList<TelemetrySample> path, TelemetrySample? boundary, int lap, double scale,
        Dictionary<(int, int), List<int>> grid, Station[] stations, List<Observation>[] observations,
        TrackPoint[] points, IReadOnlyList<IReadOnlyList<TrackPoint>> pitPaths)
    {
        var pairLimit = PairLimit(path);
        // A real, bracketed lap change belongs to the arriving lap exactly
        // once; the final frame of a lap is never joined back to its own start.
        for (int k = boundary == null ? 1 : 0; k < path.Count; k++)
        {
            var a = k == 0 ? boundary! : path[k - 1];
            var b = path[k];
            if (!Usable(a) || !Usable(b) || !Continuous(a, b, pairLimit)) continue;
            double x = a.WorldPosition.X, y = -a.WorldPosition.Z;
            double dx = b.WorldPosition.X - x, dy = -b.WorldPosition.Z - y;
            double distance = double.Hypot(dx, dy);
            if (distance is not (> 0.001 and < 12)) continue;
            var (cx, cy) = Cell(x, y);
            for (int u = -1; u <= 1; u++)
            for (int v = -1; v <= 1; v++)
            {
                if (!grid.TryGetValue((cx + u, cy + v), out var indices)) continue;
                foreach (int i in indices)
                {
                    var s = stations[i];
                    var advance = dx * s.Tx + dy * s.Ty;
                    if (advance < distance * 0.72) continue;
                    var along = (s.X - x) * s.Tx + (s.Y - y) * s.Ty;
                    if (along < 0 || along >= advance) continue;
                    var f = along / advance;
                    var offset = (y + f * dy - s.Y) * s.Tx - (x + f * dx - s.X) * s.Ty;
                    if (Math.Abs(offset) > 18) continue;
                    var sample = f < 0.5 ? a : b;
                    if (scale > 0 && s.Progress is { } progress &&
                        Math.Abs(Math.IEEERemainder(sample.LapDistanceMeters / scale - progress, 1)) > 0.04) continue;
                    double height = a.WorldPosition.Y + (b.WorldPosition.Y - a.WorldPosition.Y) * f;
                    if (Math.Abs(height - points[i].ElevationMeters) > 1.5 + Math.Abs(offset) * 0.78) continue;
                    if (Math.Abs(offset) > 2 && pitPaths.Any(p => p.Any(q =>
                        double.Hypot(q.X - x - f * dx, q.Y - y - f * dy) + 1 < Math.Abs(offset)
                        && Math.Abs(q.ElevationMeters - height) < 1.5))) continue;
                    var obs = observations[i];
                    if (obs.Count > 0 && obs[^1].Lap == lap)
                    {
                        if (Math.Abs(obs[^1].Offset) <= Math.Abs(offset)) continue;
                        obs.RemoveAt(obs.Count - 1);
                    }
                    var (lateral, edge) = BoundaryReading(path, k, sample, s, f, pairLimit);
                    var curb = sample.Wheels.Any(w => w.SurfaceType == 5);
                    var valid = Grounded(a) && Grounded(b)
                        && !(edge is { } e && lateral is { } l && Math.Abs(l) > Math.Abs(e) + 0.6);
                    var correction = valid ? RideHeight(a) * (1 - f) + RideHeight(b) * f : 0;
                    obs.Add(new(lap, offset, height - correction, lateral, edge, curb, valid));
                }
            }
        }
    }

    private static bool Usable(TelemetrySample s) => s.Quality is { IsConsistentSnapshot: true, IsWorldPositionValid: true, IsLapValid: true }
        && TelemetryPathBuilder.HasReliableTrackCoordinate(s) && s.Scoring?.InPits != true
        && double.IsFinite(s.WorldPosition.Y) && double.IsFinite(s.SpeedMetersPerSecond) && s.SpeedMetersPerSecond > 3;

    private static bool Grounded(TelemetrySample s)
    {
        if (!s.Quality.HasElevation || s.Wheels.Any(w => w.Flat || w.Detached || w.SurfaceType != 0)) return false;
        // Some LMU versions return zero in every tire-load channel. Only use a
        // channel as a contact veto if that capture actually provides a signal.
        if (s.Wheels.Any(w => w.TireLoadNewtons > 100) && s.Wheels.Count(w => w.TireLoadNewtons > 50) < 3) return false;
        return !s.Wheels.Any(w => w.SuspensionForceNewtons > 100)
            || s.Wheels.Count(w => w.SuspensionForceNewtons > 50) >= 3;
    }

    private static double RideHeight(TelemetrySample s)
    {
        if (s.Wheels.Length != 4 || s.Wheels.Any(w => w.RideHeightMeters is not (>= -0.03 and <= 0.3))) return 0;
        // The four-corner mean cancels first-order roll and pitch. Vehicle reference
        // height is constant within one session and absorbed in the fitted intercept.
        var up = s.Orientation.Row1.Y is > 0.7 and <= 1 ? s.Orientation.Row1.Y : 1;
        return s.Wheels.Average(w => w.RideHeightMeters) / up;
    }
}
