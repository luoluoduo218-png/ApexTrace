using ApexTrace.Core;

namespace ApexTrace.Core.Tests;

public sealed class TrackPointTests
{
    [Fact]
    public void FromSample_StoresSignedTrackEdgeOnItsPhysicalSide()
    {
        var left = Sample(trackEdgeMeters: -6.25);
        var right = Sample(trackEdgeMeters: 8.5);

        var leftPoint = TrackPoint.FromSample(left);
        var rightPoint = TrackPoint.FromSample(right);

        Assert.Equal(6.25, leftPoint.LeftTrackEdgeMeters);
        Assert.Null(leftPoint.RightTrackEdgeMeters);
        Assert.Null(rightPoint.LeftTrackEdgeMeters);
        Assert.Equal(8.5, rightPoint.RightTrackEdgeMeters);
    }

    [Fact]
    public void Average_KeepsLeftAndRightTrackEdgesWhenSignedValuesWouldCancel()
    {
        var point = TrackPoint.Average(
        [
            Sample(trackEdgeMeters: -6),
            Sample(trackEdgeMeters: 8)
        ]);

        Assert.Equal(1, point.TrackEdgeMeters);
        Assert.Equal(6, point.LeftTrackEdgeMeters);
        Assert.Equal(8, point.RightTrackEdgeMeters);
    }

    [Fact]
    public void FromSample_UsesSignedTrackEdgeForPhysicalCurbSide()
    {
        var rightVehicleWheelOnCurb = new[]
        {
            WheelSample.Empty,
            WheelSample.Empty with { SurfaceType = 5 },
            WheelSample.Empty,
            WheelSample.Empty with { SurfaceType = 5 }
        };

        var point = TrackPoint.FromSample(Sample(trackEdgeMeters: -6.25) with
        {
            Wheels = rightVehicleWheelOnCurb
        });

        Assert.True(point.HasLeftCurb);
        Assert.False(point.HasRightCurb);
    }

    private static TelemetrySample Sample(double trackEdgeMeters) => new(
        1, 1, DateTimeOffset.UnixEpoch, 0, 1, 100, new(1, 2, 3), Orientation3D.Identity,
        default, default, 0, 1, 0, 0, 0, 0, 0, 0, 0, false, false,
        new(0, 0, 0, 0, 0, 0, 0, 0),
        [WheelSample.Empty, WheelSample.Empty, WheelSample.Empty, WheelSample.Empty],
        new(20, 30, 0, 0, default, 0),
        new(true, true, true, true, 1, 0, 0),
        PathLateralMeters: 0,
        TrackEdgeMeters: trackEdgeMeters);
}
