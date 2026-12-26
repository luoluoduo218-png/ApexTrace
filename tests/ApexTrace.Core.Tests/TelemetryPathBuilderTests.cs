using ApexTrace.Core;

namespace ApexTrace.Core.Tests;

public sealed class TelemetryPathBuilderTests
{
    [Fact]
    public void ActualPath_PreservesWorldPositionAndRepairsOnlyBadScoringMetadata()
    {
        var samples = new[]
        {
            Sample(0, 100, 0, resolved: true),
            Sample(1, 5000, 10, resolved: false) with
            {
                PathLateralMeters = 99,
                TrackEdgeMeters = -99,
                Wheels =
                [
                    WheelSample.Empty with { SurfaceType = 5 },
                    WheelSample.Empty,
                    WheelSample.Empty,
                    WheelSample.Empty
                ]
            },
            Sample(2, 120, 20, resolved: true)
        };

        var path = TelemetryPathBuilder.BuildActualPath(samples);

        Assert.Equal(3, path.Count);
        Assert.Equal(10, path[1].X);
        Assert.Equal(-20, path[1].Y);
        Assert.Equal(110, path[1].DistanceMeters, 6);
        Assert.Null(path[1].PathLateralMeters);
        Assert.Null(path[1].TrackEdgeMeters);
        Assert.False(path[1].HasLeftCurb);
        Assert.False(path[1].HasRightCurb);
    }

    [Fact]
    public void DownsampleByPlanarSpacing_PreservesWorldPathWhenScoringDistanceIsFrozen()
    {
        var points = new[]
        {
            new TrackPoint(100, 0, 0, TimeSeconds: 0),
            new TrackPoint(100, 4, 0, TimeSeconds: 1),
            new TrackPoint(100, 4, 4, TimeSeconds: 2)
        };

        var result = TelemetryPathBuilder.DownsampleByPlanarSpacing(points, 3);

        Assert.Equal(points, result);
    }

    private static TelemetrySample Sample(long sequence, double distance, double x, bool resolved) => new(
        1, sequence, DateTimeOffset.UnixEpoch.AddSeconds(sequence), sequence, 1, distance,
        new(x, 0, x * 2), Orientation3D.Identity, default, default,
        0, 1, 0, 0, 0, 0, 0, 0, 0, false, false,
        new(0, 0, 0, 0, 0, 0, 0, 0),
        [WheelSample.Empty, WheelSample.Empty, WheelSample.Empty, WheelSample.Empty],
        new(20, 30, 0, 0, default, 0),
        new(true, resolved, true, true, sequence, 0, 0),
        PathLateralMeters: 1,
        TrackEdgeMeters: 6);
}
