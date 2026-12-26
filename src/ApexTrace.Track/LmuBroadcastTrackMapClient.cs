using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ApexTrace.Core;

namespace ApexTrace.Track;

/// <summary>
/// Reads the same current-layout waypoint feed used by LMU's bundled Broadcast
/// Overlay. The endpoint is read-only and shares LMU world coordinates with cars.
/// It is treated as optional because Studio 397 does not publish a stability
/// contract for this particular REST route.
/// </summary>
public sealed class LmuBroadcastTrackMapClient : IDisposable
{
    public const string DefaultEndpoint = "http://127.0.0.1:6397/rest/watch/trackmap";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;

    public LmuBroadcastTrackMapClient(HttpClient? httpClient = null)
    {
        _ownsClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMilliseconds(850) };
    }

    public async Task<TrackDefinition?> TryReadCurrentLayoutAsync(
        string trackName,
        double expectedLengthMeters = 0,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _httpClient.GetAsync(DefaultEndpoint,
                HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            var waypoints = await response.Content.ReadFromJsonAsync<Waypoint[]>(JsonOptions, cancellationToken)
                .ConfigureAwait(false);
            return BuildTrack(trackName, waypoints ?? [], expectedLengthMeters);
        }
        catch (Exception exception) when (exception is HttpRequestException
            or TaskCanceledException
            or JsonException
            or NotSupportedException)
        {
            return null;
        }
    }

    public static TrackDefinition? BuildTrack(
        string trackName, IReadOnlyList<Waypoint> waypoints, double expectedLengthMeters = 0)
    {
        var main = waypoints
            .Where(point => point.Type == 0
                && double.IsFinite(point.X)
                && double.IsFinite(point.Y)
                && double.IsFinite(point.Z))
            .Select(point => new TrackPoint(0, point.X, -point.Z, point.Y, TimeSeconds: -1,
                PathLateralMeters: 0))
            .ToList();
        RemoveAdjacentDuplicates(main);
        if (main.Count > 2 && PlanarDistance(main[0], main[^1]) < 0.5) main.RemoveAt(main.Count - 1);
        if (main.Count < 20) return null;

        var spanX = main.Max(point => point.X) - main.Min(point => point.X);
        var spanY = main.Max(point => point.Y) - main.Min(point => point.Y);
        if (!double.IsFinite(spanX) || !double.IsFinite(spanY) || Math.Max(spanX, spanY) < 100) return null;

        var distance = 0d;
        for (var index = 0; index < main.Count; index++)
        {
            if (index > 0) distance += PlanarDistance(main[index - 1], main[index]);
            main[index] = main[index] with { DistanceMeters = distance };
        }
        if (distance < 500) return null;
        // Broadcast can expose a closed oval or another layout's display loop while
        // the player is on a longer road-course route. A closed line is not proof it
        // represents the scoring lap; reject it before calling it official geometry.
        var closingDistance = PlanarDistance(main[0], main[^1]);
        var loopLength = distance + closingDistance;
        if (expectedLengthMeters > 500 && double.IsFinite(expectedLengthMeters)
            && (closingDistance > 50
                || Math.Abs(loopLength - expectedLengthMeters) > expectedLengthMeters * 0.08))
            return null;

        var hashInput = string.Join('|', main.Select(point =>
            $"{point.X:F3},{point.Y:F3},{point.ElevationMeters:F3}"));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashInput)));
        var pitLanePaths = SplitAuxiliaryPaths(waypoints.Where(point => point.Type == 1).ToArray());
        return new TrackDefinition(
            1,
            trackName,
            "LMU Broadcast trackmap",
            TrackGeometrySource.OfficialGeometry,
            null,
            hash,
            main,
            $"从 LMU 当前已加载布局的只读 Broadcast trackmap 获取 {main.Count:N0} 个主线 waypoint、{pitLanePaths.Count} 段维修区参考路径（主线约 {loopLength:F0} m）；路宽与路肩仍需遥测观测补充。" )
        {
            PitLanePaths = pitLanePaths
        };
    }

    private static IReadOnlyList<IReadOnlyList<TrackPoint>> SplitAuxiliaryPaths(IReadOnlyList<Waypoint> waypoints)
    {
        var sections = new List<IReadOnlyList<TrackPoint>>();
        var current = new List<TrackPoint>();
        var distance = 0d;
        foreach (var waypoint in waypoints.Where(point => double.IsFinite(point.X)
                     && double.IsFinite(point.Y) && double.IsFinite(point.Z)))
        {
            var point = new TrackPoint(0, waypoint.X, -waypoint.Z, waypoint.Y, TimeSeconds: -1);
            var step = current.Count == 0 ? 0 : PlanarDistance(current[^1], point);
            if (step > 30)
            {
                if (current.Count >= 5) sections.Add(current.ToArray());
                current = [];
                distance = 0;
            }
            else if (step < 0.01 && current.Count > 0) continue;
            else distance += step;
            current.Add(point with { DistanceMeters = distance });
        }
        if (current.Count >= 5) sections.Add(current.ToArray());
        return sections;
    }

    public static TrackDefinition FuseObservedRoadDetails(
        TrackDefinition officialTrack,
        TrackDefinition observedTrack)
    {
        if (officialTrack.CenterLine.Count < 2 || observedTrack.CenterLine.Count < 2) return officialTrack;
        var official = AlignDirection(officialTrack.CenterLine, observedTrack.CenterLine).ToArray();
        var observed = observedTrack.CenterLine;
        var fused = new TrackPoint[official.Length];
        var distance = 0d;
        for (var index = 0; index < official.Length; index++)
        {
            if (index > 0) distance += PlanarDistance(official[index - 1], official[index]);
            var nearest = observed.MinBy(point => PlanarDistance(point, official[index]));
            // Pit lanes can run parallel to the race route. A wider nearest-point
            // match would copy pit-lane edges and rumble strips onto the circuit.
            var closeEnough = nearest is not null && PlanarDistance(nearest, official[index]) <= 10;
            var before = official[Math.Max(0, index - 1)];
            var after = official[Math.Min(official.Length - 1, index + 1)];
            var tangentX = after.X - before.X;
            var tangentY = after.Y - before.Y;
            var tangentLength = Math.Sqrt(tangentX * tangentX + tangentY * tangentY);
            var centerOffsetLeft = closeEnough && tangentLength > 0.01
                ? ((nearest!.X - official[index].X) * tangentY
                    - (nearest.Y - official[index].Y) * tangentX) / tangentLength
                : 0;
            // TrackEdge is measured from LMU's approximate AIW path. The Broadcast
            // waypoint can sit several metres away, so shift the observed edge into
            // the Broadcast center-line frame before drawing road width.
            var leftWidth = closeEnough ? ShiftWidth(nearest!.LeftTrackEdgeMeters, centerOffsetLeft) : null;
            var rightWidth = closeEnough ? ShiftWidth(nearest!.RightTrackEdgeMeters, -centerOffsetLeft) : null;
            fused[index] = official[index] with
            {
                DistanceMeters = distance,
                TimeSeconds = -1,
                PathLateralMeters = 0,
                TrackEdgeMeters = null,
                HasLeftCurb = official[index].HasLeftCurb || closeEnough && nearest!.HasLeftCurb,
                HasRightCurb = official[index].HasRightCurb || closeEnough && nearest!.HasRightCurb,
                LeftTrackEdgeMeters = leftWidth ?? official[index].LeftTrackEdgeMeters,
                RightTrackEdgeMeters = rightWidth ?? official[index].RightTrackEdgeMeters
            };
        }

        const string detailDiagnostic = " 道路中心保持官方 waypoint；左右边界与路肩仅融合本次轮胎实际观测。";
        return officialTrack with
        {
            CenterLine = fused,
            Diagnostic = officialTrack.Diagnostic.Contains(detailDiagnostic, StringComparison.Ordinal)
                ? officialTrack.Diagnostic : officialTrack.Diagnostic + detailDiagnostic
        };
    }

    private static double? ShiftWidth(double? measuredWidth, double centerOffset) =>
        measuredWidth is { } width && double.IsFinite(width)
            && double.IsFinite(centerOffset) && width + centerOffset is >= 0.25 and <= 30
                ? width + centerOffset : null;

    private static IReadOnlyList<TrackPoint> AlignDirection(
        IReadOnlyList<TrackPoint> official,
        IReadOnlyList<TrackPoint> observed)
    {
        var probeStride = Math.Max(1, observed.Count / 80);
        var nearestIndexes = observed.Where((_, index) => index % probeStride == 0)
            .Select(point => NearestIndex(official, point))
            .ToArray();
        if (nearestIndexes.Length < 3) return official;

        var directionVotes = 0;
        for (var index = 1; index < nearestIndexes.Length; index++)
        {
            var delta = nearestIndexes[index] - nearestIndexes[index - 1];
            if (delta > official.Count / 2) delta -= official.Count;
            else if (delta < -official.Count / 2) delta += official.Count;
            directionVotes += Math.Sign(delta);
        }
        return directionVotes < 0 ? official.Reverse().ToArray() : official;
    }

    private static int NearestIndex(IReadOnlyList<TrackPoint> points, TrackPoint target)
    {
        var bestIndex = 0;
        var bestDistance = double.PositiveInfinity;
        for (var index = 0; index < points.Count; index++)
        {
            var distance = PlanarDistance(points[index], target);
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            bestIndex = index;
        }
        return bestIndex;
    }

    private static void RemoveAdjacentDuplicates(List<TrackPoint> points)
    {
        for (var index = points.Count - 1; index > 0; index--)
        {
            if (PlanarDistance(points[index - 1], points[index]) < 0.01) points.RemoveAt(index);
        }
    }

    private static double PlanarDistance(TrackPoint first, TrackPoint second)
    {
        var deltaX = first.X - second.X;
        var deltaY = first.Y - second.Y;
        return Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
    }

    public void Dispose()
    {
        if (_ownsClient) _httpClient.Dispose();
    }

    public sealed record Waypoint(double X, double Y, double Z, int Type);
}
