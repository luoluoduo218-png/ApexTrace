namespace ApexTrace.Core;

/// <summary>
/// Builds the player's measured world-space path without substituting the road
/// reference for the car position. Unresolved scoring frames keep their valid
/// telemetry position while their corrupt lap-distance/edge fields are repaired
/// from neighbouring resolved frames.
/// </summary>
public static class TelemetryPathBuilder
{
    public static bool IsMotionGap(double elapsed, double planarDistance, double typicalPeriod)
        => elapsed > Math.Max(0.25, 3 * typicalPeriod)
            || planarDistance > Math.Min(100, 2 + 130 * Math.Max(0, elapsed));

    public static IReadOnlyList<TrackPoint> BuildActualPath(IEnumerable<TelemetrySample> source)
    {
        var samples = source
            .Where(sample => sample.Quality.IsWorldPositionValid
                && double.IsFinite(sample.WorldPosition.X)
                && double.IsFinite(sample.WorldPosition.Y)
                && double.IsFinite(sample.WorldPosition.Z)
                && double.IsFinite(sample.SessionElapsedSeconds))
            .ToArray();
        if (samples.Length == 0) return [];

        var reliable = samples.Select(HasReliableTrackCoordinate).ToArray();
        var points = new TrackPoint[samples.Length];
        for (var index = 0; index < samples.Length; index++)
        {
            var point = TrackPoint.FromSample(samples[index]);
            points[index] = reliable[index]
                ? point
                : point with
                {
                    PathLateralMeters = null,
                    TrackEdgeMeters = null,
                    HasLeftCurb = false,
                    HasRightCurb = false,
                    LeftTrackEdgeMeters = null,
                    RightTrackEdgeMeters = null
                };
        }

        RepairLapDistances(points, reliable);
        return points;
    }

    /// <summary>
    /// Reduces a measured path in chronological/world-space order. LapDistance is a
    /// lower-rate scoring signal in LMU and must not be used to average vehicle positions;
    /// one scoring value can cover many metres of real movement through a corner.
    /// </summary>
    public static IReadOnlyList<TrackPoint> DownsampleByPlanarSpacing(
        IReadOnlyList<TrackPoint> points,
        double minimumPlanarSpacingMeters)
    {
        if (points.Count <= 2 || minimumPlanarSpacingMeters <= 0) return points;
        var result = new List<TrackPoint> { points[0] };
        var lastKept = points[0];
        for (var index = 1; index < points.Count - 1; index++)
        {
            var point = points[index];
            var distance = PlanarDistance(lastKept, point);
            if (!double.IsFinite(distance) || distance < minimumPlanarSpacingMeters) continue;
            result.Add(point);
            lastKept = point;
        }
        if (result[^1] != points[^1]) result.Add(points[^1]);
        return result;
    }

    public static bool HasReliableTrackCoordinate(TelemetrySample sample) =>
        sample.Quality.IsPlayerResolved
        && sample.Quality.IsLapDistanceValid
        && double.IsFinite(sample.LapDistanceMeters)
        && sample.LapDistanceMeters >= 0;

    private static void RepairLapDistances(TrackPoint[] points, IReadOnlyList<bool> reliable)
    {
        var arc = new double[points.Length];
        for (var index = 1; index < points.Length; index++)
        {
            arc[index] = arc[index - 1] + PlanarDistance(points[index - 1], points[index]);
        }

        var anchors = Enumerable.Range(0, points.Length).Where(index => reliable[index]).ToArray();
        if (anchors.Length == 0)
        {
            for (var index = 0; index < points.Length; index++)
                points[index] = points[index] with { DistanceMeters = arc[index] };
            return;
        }

        var firstAnchor = anchors[0];
        for (var index = 0; index < firstAnchor; index++)
        {
            var distance = points[firstAnchor].DistanceMeters - (arc[firstAnchor] - arc[index]);
            points[index] = points[index] with { DistanceMeters = Math.Max(0, distance) };
        }

        for (var anchorIndex = 1; anchorIndex < anchors.Length; anchorIndex++)
        {
            var beforeIndex = anchors[anchorIndex - 1];
            var afterIndex = anchors[anchorIndex];
            if (afterIndex == beforeIndex + 1) continue;

            var beforeDistance = points[beforeIndex].DistanceMeters;
            var afterDistance = points[afterIndex].DistanceMeters;
            var arcSpan = arc[afterIndex] - arc[beforeIndex];
            var canInterpolate = afterDistance >= beforeDistance - 1
                && double.IsFinite(arcSpan) && arcSpan > 0.0001;
            for (var index = beforeIndex + 1; index < afterIndex; index++)
            {
                var distance = canInterpolate
                    ? beforeDistance + (afterDistance - beforeDistance)
                        * (arc[index] - arc[beforeIndex]) / arcSpan
                    : beforeDistance + arc[index] - arc[beforeIndex];
                points[index] = points[index] with { DistanceMeters = Math.Max(0, distance) };
            }
        }

        var lastAnchor = anchors[^1];
        for (var index = lastAnchor + 1; index < points.Length; index++)
        {
            points[index] = points[index] with
            {
                DistanceMeters = Math.Max(0,
                    points[lastAnchor].DistanceMeters + arc[index] - arc[lastAnchor])
            };
        }
    }

    private static double PlanarDistance(TrackPoint first, TrackPoint second)
    {
        var deltaX = second.X - first.X;
        var deltaY = second.Y - first.Y;
        var distance = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
        return double.IsFinite(distance) ? distance : 0;
    }
}
