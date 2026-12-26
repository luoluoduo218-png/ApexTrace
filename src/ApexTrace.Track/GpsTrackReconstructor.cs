using System.Security.Cryptography;
using System.Text;
using ApexTrace.Core;

namespace ApexTrace.Track;

public static class GpsTrackReconstructor
{
    private const double EarthRadiusMeters = 6_378_137;

    public static TrackDefinition FromSamples(string trackName, IReadOnlyList<TelemetrySample> samples, bool isComplete)
    {
        // Never stitch unrelated partial segments. Pick one coherent lap as the spatial
        // baseline, then combine at most one observation per candidate lap in each bin.
        // This is important for legacy captures: using the baseline lap itself as the road
        // made that player's car appear glued to the middle of the rendered asphalt.
        var segments = SplitIntoContinuousLaps(samples);
        var usableSegments = segments
            .Where(segment => segment.Count >= 20 && HasPlausibleSpatialCoverage(segment))
            .ToArray();
        var maximumCoverage = usableSegments.Length == 0 ? 0 : usableSegments.Max(Coverage);
        var candidates = usableSegments
            .Where(segment => Coverage(segment) >= maximumCoverage * 0.97)
            .ToArray();
        var selected = candidates
            .Where(segment => segment[0].LapDistanceMeters <= Math.Max(30, maximumCoverage * 0.03))
            .OrderByDescending(Coverage)
            .ThenBy(segment => segment[^1].SessionElapsedSeconds - segment[0].SessionElapsedSeconds)
            .ThenByDescending(segment => segment.Count)
            .FirstOrDefault()
            ?? candidates.OrderByDescending(Coverage).ThenByDescending(segment => segment.Count).FirstOrDefault()
            ?? [];

        const double binSizeMeters = 2.0;
        var selectedSeries = BuildDistanceSeries(selected);
        // A short capture can contain two clean partial laps that overlap spatially and
        // together cover the whole circuit. Admit only partial series proven compatible
        // with the primary lap; this fills its ends without stitching unrelated stints.
        var candidateSeries = usableSegments.Select(BuildDistanceSeries)
            .Where(series => series.Length > 1 && IsSpatiallyCompatible(selectedSeries, series))
            .ToArray();
        if (candidateSeries.Length == 0 && selectedSeries.Length > 1) candidateSeries = [selectedSeries];
        var firstDistance = candidateSeries.Length == 0
            ? 0 : Math.Ceiling(candidateSeries.Min(series => series[0].DistanceMeters) / binSizeMeters) * binSizeMeters;
        var lastDistance = candidateSeries.Length == 0
            ? -1 : Math.Floor(candidateSeries.Max(series => series[^1].DistanceMeters) / binSizeMeters) * binSizeMeters;
        var targetDistances = lastDistance < firstDistance
            ? []
            : Enumerable.Range(0, (int)Math.Floor((lastDistance - firstDistance) / binSizeMeters) + 1)
                .Select(index => firstDistance + index * binSizeMeters)
                .ToArray();
        var valid = targetDistances
            .Select(distance =>
            {
                var baseline = InterpolateAtDistance(selectedSeries, distance);
                var observations = candidateSeries
                    .Select(series => InterpolateAtDistance(series, distance))
                    .OfType<TrackPoint>()
                    .ToArray();
                if (baseline is null && observations.Length == 0) return null;
                var nearby = baseline is null
                    ? observations
                    : observations.Where(point => PlanarDistance(point, baseline) <= 25
                        && Math.Abs(point.ElevationMeters - baseline.ElevationMeters) <= 8).ToArray();
                return (nearby.Length > 0 ? MedianPoint(nearby) : baseline!) with
                {
                    DistanceMeters = distance,
                    // This is a distance-domain road aggregate, not one lap's timeline.
                    // Keeping a median time from unrelated laps makes renderers split an
                    // otherwise continuous road whenever that synthetic time moves back.
                    TimeSeconds = -1
                };
            })
            .OfType<TrackPoint>()
            .ToArray();

        var hashInput = string.Join('|', valid.Select(point => $"{point.DistanceMeters:F1},{point.X:F3},{point.Y:F3}"));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashInput)));
        var hasRoadReference = valid.Any(point => point.PathLateralMeters is { } lateral && double.IsFinite(lateral));
        var hasTrackEdges = valid.Any(point => point.LeftTrackEdgeMeters.HasValue || point.RightTrackEdgeMeters.HasValue);
        var hasObservedCurbs = valid.Any(point => point.HasLeftCurb || point.HasRightCurb);
        var diagnostic = BuildDiagnostic(isComplete, valid.Length, candidateSeries.Length,
            hasRoadReference, hasTrackEdges, hasObservedCurbs);

        return new TrackDefinition(
            1,
            trackName,
            "runtime",
            isComplete ? TrackGeometrySource.RuntimeReconstruction : TrackGeometrySource.RuntimeReconstructionPartial,
            // Shared-memory PathLateral is documented as relative to a very approximate
            // center path. Do not claim a fixed sub-metre accuracy we did not measure.
            null,
            hash,
            valid,
            diagnostic);
    }

    public static Vector3D ProjectGps(double latitude, double longitude, double originLatitude, double originLongitude)
    {
        var latitudeRadians = DegreesToRadians(latitude);
        var originLatitudeRadians = DegreesToRadians(originLatitude);
        var x = DegreesToRadians(longitude - originLongitude)
            * Math.Cos((latitudeRadians + originLatitudeRadians) / 2)
            * EarthRadiusMeters;
        var north = DegreesToRadians(latitude - originLatitude) * EarthRadiusMeters;
        return new Vector3D(x, 0, -north);
    }

    public static bool IsStoredGeometryCompatible(
        TrackDefinition track,
        IReadOnlyList<TelemetrySample> samples)
    {
        if (track.CenterLine.Count < 2) return false;
        if (samples.Count < 2) return true;

        var segment = LapSampleSelector.SelectLongestContinuousPath(samples);
        var actualPath = TelemetryPathBuilder.BuildActualPath(segment);
        if (actualPath.Count < 10) return true;
        var stride = Math.Max(1, actualPath.Count / 120);
        var distances = actualPath.Where((_, index) => index % stride == 0 || index == actualPath.Count - 1)
            .Select(point => track.CenterLine.Min(road => PlanarDistance(point, road)))
            .Order()
            .ToArray();
        if (distances.Length < 10) return true;
        var p80 = distances[(int)Math.Round((distances.Length - 1) * 0.80)];
        var p95 = distances[(int)Math.Round((distances.Length - 1) * 0.95)];
        return p80 <= 35 && p95 <= 100;
    }

    private static double DegreesToRadians(double degrees) => degrees * Math.PI / 180.0;

    private static List<IReadOnlyList<TelemetrySample>> SplitIntoContinuousLaps(IReadOnlyList<TelemetrySample> samples)
    {
        var result = new List<IReadOnlyList<TelemetrySample>>();
        var current = new List<TelemetrySample>();
        TelemetrySample? previous = null;
        foreach (var sample in samples)
        {
            if (!IsUsablePosition(sample)) continue;
            var planarStep = previous is null ? 0 : PlanarDistance(previous, sample);
            var boundary = previous is not null && (sample.LapNumber != previous.LapNumber
                || sample.SessionElapsedSeconds < previous.SessionElapsedSeconds - 0.5
                || sample.SessionElapsedSeconds - previous.SessionElapsedSeconds > 2
                || sample.LapDistanceMeters < previous.LapDistanceMeters - 250
                || sample.LapDistanceMeters > previous.LapDistanceMeters + 250
                // Pauses, replay transitions and garage returns can keep a plausible
                // scoring distance while mPos teleports. Never bridge that as asphalt.
                || planarStep > 45);
            if (boundary && current.Count > 0)
            {
                result.Add(current);
                current = [];
            }
            current.Add(sample);
            previous = sample;
        }
        if (current.Count > 0) result.Add(current);
        return result;
    }

    private static bool IsUsablePosition(TelemetrySample sample) =>
        sample.Quality.IsWorldPositionValid
        && TelemetryPathBuilder.HasReliableTrackCoordinate(sample)
        && double.IsFinite(sample.WorldPosition.X)
        && double.IsFinite(sample.WorldPosition.Z);

    private static double Coverage(IReadOnlyList<TelemetrySample> segment) => segment.Count == 0
        ? 0
        : segment.Max(sample => sample.LapDistanceMeters) - segment.Min(sample => sample.LapDistanceMeters);

    private static bool HasPlausibleSpatialCoverage(IReadOnlyList<TelemetrySample> segment)
    {
        if (segment.Count < 2) return false;
        var spatialArc = segment.Zip(segment.Skip(1), PlanarDistance).Sum();
        var scoringCoverage = Coverage(segment);
        return double.IsFinite(spatialArc)
            && spatialArc >= 40
            // Scoring can be low rate, but a car cannot cover a full scoring lap while
            // its measured world position remains almost stationary. Such segments are
            // common around player-resolution loss and garage/replay transitions.
            && (scoringCoverage < 40 || spatialArc >= scoringCoverage * 0.35);
    }

    private static double PlanarDistance(TrackPoint first, TrackPoint second)
    {
        var deltaX = first.X - second.X;
        var deltaY = first.Y - second.Y;
        return Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
    }

    private static double PlanarDistance(TelemetrySample first, TelemetrySample second)
    {
        var deltaX = first.WorldPosition.X - second.WorldPosition.X;
        var deltaZ = first.WorldPosition.Z - second.WorldPosition.Z;
        return Math.Sqrt(deltaX * deltaX + deltaZ * deltaZ);
    }

    private static TrackPoint[] BuildDistanceSeries(IReadOnlyList<TelemetrySample> segment)
    {
        var driven = segment.Where(IsUsablePosition).Select(TrackPoint.FromSample).ToArray();
        var roadReference = driven.Select((point, index) => ToRoadReference(driven, index)).ToArray();
        return roadReference
            .GroupBy(point => point.DistanceMeters)
            .OrderBy(group => group.Key)
            .Select(group => TrackPoint.Average(group))
            .ToArray();
    }

    private static TrackPoint ToRoadReference(IReadOnlyList<TrackPoint> driven, int index)
    {
        var point = driven[index];
        if (point.PathLateralMeters is not { } lateral || !double.IsFinite(lateral)) return point;

        var before = index;
        var after = index;
        for (var offset = 1; offset <= 25 && (before == index || after == index); offset++)
        {
            if (before == index && index - offset >= 0
                && PlanarDistance(driven[index - offset], point) >= 0.5)
                before = index - offset;
            if (after == index && index + offset < driven.Count
                && PlanarDistance(point, driven[index + offset]) >= 0.5)
                after = index + offset;
        }
        if (before == after) return point;

        var directionX = driven[after].X - driven[before].X;
        var directionY = driven[after].Y - driven[before].Y;
        var length = Math.Sqrt(directionX * directionX + directionY * directionY);
        if (!double.IsFinite(length) || length < 0.001) return point;

        // Same LMU-to-rendered-plane convention as TrackReplay3DControl: this is
        // the physical left normal, so adding a positive (right-side) mPathLateral
        // moves the driven car position back to the road reference center.
        var normalX = directionY / length;
        var normalY = -directionX / length;
        return point with
        {
            X = point.X + normalX * lateral,
            Y = point.Y + normalY * lateral,
            PathLateralMeters = 0
        };
    }

    private static TrackPoint? InterpolateAtDistance(IReadOnlyList<TrackPoint> points, double distance)
    {
        if (points.Count == 0 || distance < points[0].DistanceMeters - 0.01
            || distance > points[^1].DistanceMeters + 0.01) return null;

        var low = 0;
        var high = points.Count - 1;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            var currentDistance = points[middle].DistanceMeters;
            if (Math.Abs(currentDistance - distance) <= 0.01) return points[middle] with { DistanceMeters = distance };
            if (currentDistance < distance) low = middle + 1;
            else high = middle - 1;
        }

        var afterIndex = Math.Clamp(low, 1, points.Count - 1);
        var before = points[afterIndex - 1];
        var after = points[afterIndex];
        var span = after.DistanceMeters - before.DistanceMeters;
        if (!double.IsFinite(span) || span <= 0 || span > 50) return null;
        var fraction = Math.Clamp((distance - before.DistanceMeters) / span, 0, 1);
        var curbObservationRadius = Math.Min(3, span / 2);
        return new TrackPoint(
            distance,
            Interpolate(before.X, after.X, fraction),
            Interpolate(before.Y, after.Y, fraction),
            Interpolate(before.ElevationMeters, after.ElevationMeters, fraction),
            Interpolate(before.Throttle, after.Throttle, fraction),
            Interpolate(before.Brake, after.Brake, fraction),
            Interpolate(before.TimeSeconds, after.TimeSeconds, fraction),
            InterpolateNullable(before.PathLateralMeters, after.PathLateralMeters, fraction),
            InterpolateNullable(before.TrackEdgeMeters, after.TrackEdgeMeters, fraction),
            CurbObservedNear(before.HasLeftCurb, after.HasLeftCurb, before.DistanceMeters,
                after.DistanceMeters, distance, curbObservationRadius),
            CurbObservedNear(before.HasRightCurb, after.HasRightCurb, before.DistanceMeters,
                after.DistanceMeters, distance, curbObservationRadius),
            InterpolateNullable(before.LeftTrackEdgeMeters, after.LeftTrackEdgeMeters, fraction),
            InterpolateNullable(before.RightTrackEdgeMeters, after.RightTrackEdgeMeters, fraction));
    }

    private static bool IsSpatiallyCompatible(
        IReadOnlyList<TrackPoint> primary,
        IReadOnlyList<TrackPoint> candidate)
    {
        if (primary.Count < 2 || candidate.Count < 2) return false;
        var overlapStart = Math.Max(primary[0].DistanceMeters, candidate[0].DistanceMeters);
        var overlapEnd = Math.Min(primary[^1].DistanceMeters, candidate[^1].DistanceMeters);
        var overlap = overlapEnd - overlapStart;
        if (!double.IsFinite(overlap) || overlap < 40) return false;

        var probeCount = Math.Clamp((int)Math.Floor(overlap / 25) + 1, 3, 25);
        var comparable = 0;
        var close = 0;
        for (var index = 0; index < probeCount; index++)
        {
            var distance = overlapStart + overlap * index / Math.Max(1, probeCount - 1);
            var first = InterpolateAtDistance(primary, distance);
            var second = InterpolateAtDistance(candidate, distance);
            if (first is null || second is null) continue;
            comparable++;
            if (PlanarDistance(first, second) <= 18
                && Math.Abs(first.ElevationMeters - second.ElevationMeters) <= 8)
                close++;
        }
        return comparable >= 3 && close >= Math.Ceiling(comparable * 0.7);
    }

    private static bool CurbObservedNear(
        bool beforeHasCurb,
        bool afterHasCurb,
        double beforeDistance,
        double afterDistance,
        double targetDistance,
        double radius) =>
        beforeHasCurb && afterHasCurb
        || beforeHasCurb && targetDistance - beforeDistance <= radius
        || afterHasCurb && afterDistance - targetDistance <= radius;

    private static double Interpolate(double before, double after, double fraction) =>
        before + (after - before) * fraction;

    private static double? InterpolateNullable(double? before, double? after, double fraction)
    {
        var validBefore = before is { } first && double.IsFinite(first);
        var validAfter = after is { } second && double.IsFinite(second);
        if (validBefore && validAfter) return Interpolate(before!.Value, after!.Value, fraction);
        return validBefore ? before : validAfter ? after : null;
    }

    private static TrackPoint MedianPoint(IReadOnlyList<TrackPoint> points) => new(
        Median(points.Select(point => point.DistanceMeters)),
        Median(points.Select(point => point.X)),
        Median(points.Select(point => point.Y)),
        Median(points.Select(point => point.ElevationMeters)),
        Median(points.Select(point => point.Throttle)),
        Median(points.Select(point => point.Brake)),
        Median(points.Select(point => point.TimeSeconds)),
        MedianNullable(points.Select(point => point.PathLateralMeters)),
        null,
        points.Any(point => point.HasLeftCurb),
        points.Any(point => point.HasRightCurb),
        MedianNullable(points.Select(point => point.LeftTrackEdgeMeters)),
        MedianNullable(points.Select(point => point.RightTrackEdgeMeters)));

    private static string BuildDiagnostic(
        bool isComplete,
        int pointCount,
        int candidateLapCount,
        bool hasRoadReference,
        bool hasTrackEdges,
        bool hasObservedCurbs)
    {
        if (!isComplete)
        {
            return "只检测到 LMU 原生遥测片段；当前道路是不完整运行时重建，不能标记为精准赛道。";
        }

        if (!hasRoadReference)
        {
            return $"旧版记录未采集 PathLateral、TrackEdge 和轮胎表面类型；道路仅由 {candidateLapCount} 圈同距离玩家坐标的中位轨迹估算（{pointCount:N0} 点），真实赛道中心、边界和路肩无法从该文件恢复。";
        }

        var edges = hasTrackEdges ? "已观测赛道边界" : "未观测到有效赛道边界";
        var curbs = hasObservedCurbs ? "已显示玩家实际接触过的路肩" : "本次记录未观测到玩家接触路肩";
        return $"使用 LMU PathLateral 分离玩家走线与道路基准（{pointCount:N0} 点、{candidateLapCount} 圈）；{edges}，{curbs}。未接触路肩仍需官方 AIW 才能完整确认。";
    }

    private static double Median(IEnumerable<double> source)
    {
        var values = source.Where(double.IsFinite).Order().ToArray();
        if (values.Length == 0) return 0;
        var middle = values.Length / 2;
        return values.Length % 2 == 0 ? (values[middle - 1] + values[middle]) / 2 : values[middle];
    }

    private static double? MedianNullable(IEnumerable<double?> source)
    {
        var values = source.Where(value => value is { } number && double.IsFinite(number))
            .Select(value => value!.Value).Order().ToArray();
        if (values.Length == 0) return null;
        var middle = values.Length / 2;
        return values.Length % 2 == 0 ? (values[middle - 1] + values[middle]) / 2 : values[middle];
    }
}
