using ApexTrace.Core;

namespace ApexTrace.Analysis.Tests;

public sealed class CornerLineComparisonTests
{
    private static LapDistanceSeries Route(Func<int, Vector3D> world, int lap = 1,
        Func<int, TelemetrySample, TelemetrySample>? update = null, double speed = 20)
    {
        var samples = Enumerable.Range(0, 201).Select(d =>
        {
            var s = new TelemetrySample(1, d, DateTimeOffset.UnixEpoch.AddSeconds(d / 20d),
                d / 20d, lap, d, world(d), Orientation3D.Identity, default, default, speed, 3, 4000,
                .5, 0, 0, 0, 22, .5, false, false, new(0, 0, 0, 0, 0, 0, 0, 0), [],
                new(20, 25, 0, 0, default, 0), new(true, true, true, true, d, 0, 0),
                PathLateralMeters: lap == 1 ? -7 : 9);
            return update?.Invoke(d, s) ?? s;
        }).ToArray();
        return new(new(1, lap, 0, 10, 10, true, true, samples.Length), samples, 200);
    }

    private static CornerLineComparison Lines(LapDistanceSeries a, LapDistanceSeries b,
        double start = 20, double end = 180) =>
        CornerLineComparison.Measure(new(true, "", a.Lap, b.Lap, [], [], [])
            { CurrentSeries = a, ReferenceSeries = b }, start, end);

    [Fact]
    public void SharedPlaneRejectsScoringPhaseAsLateralDisplacement()
    {
        // Travelling in +X makes -Z the physical right. An apparent eight metres
        // of longitudinal separation at equal timing distance has no lateral effect.
        var current = Route(d => new(d + 8, 0, -1.25));
        var reference = Route(d => new(d, 0, 0), 2);
        var view = Lines(current, reference, 40.11, 176.32);
        Assert.Equal(1, view.Coverage, 8);
        Assert.Equal(40.11, view.Points[0].DistanceMeters);
        Assert.Equal(176.32, view.Points[^1].DistanceMeters);
        Assert.All(view.Points, p => Assert.Equal(1.25, p.OffsetMeters!.Value, 6));
        Assert.Equal(1.25, view.OffsetAt(101.38)!.Value, 6);
        Assert.Equal(136.21, view.CurrentLengthMeters!.Value, 6);
        Assert.Equal(136.21, view.ReferenceLengthMeters!.Value, 6);
        Assert.Equal(0, view.LengthDeltaMeters!.Value, 6);
        Assert.Null(view.OffsetAt(40));
        Assert.Null(view.OffsetAt(180));
        Assert.Null(view.OffsetAt(double.NaN));
        Assert.Equal(-7, current.Samples[100].PathLateralMeters);
    }

    [Fact]
    public void PositiveSignFollowsTheDriverWhenHeadingRotates()
    {
        // Travelling in -Z, physical right is -X.
        var a = Route(d => new(-1.7, 0, -d));
        var b = Route(d => new(0, 0, -d), 2);
        Assert.Equal(1.7, Lines(a, b).OffsetAt(140)!.Value, 5);
        Assert.Equal(-1.7, Lines(b, a).OffsetAt(140)!.Value, 5);
    }

    [Fact]
    public void ConcentricTurnsWithPhaseErrorUseRealPolylineLengthsAndAreReciprocal()
    {
        static Vector3D Arc(double d, double radius) => new(radius * Math.Cos(d / 48), 0, -radius * Math.Sin(d / 48));
        var inside = Route(d => Arc(d + 3, 46));
        var outside = Route(d => Arc(d - 3, 48), 2);
        var view = Lines(inside, outside, 41, 158);
        var inverse = Lines(outside, inside, 41, 158);
        Assert.Equal(1, view.Coverage, 8);
        foreach (var (a, b) in view.Points.Zip(inverse.Points))
        {
            Assert.InRange(a.OffsetMeters!.Value, 1.995, 2.005);
            Assert.Equal(a.OffsetMeters.Value, -b.OffsetMeters!.Value, 8);
        }
        Assert.Equal(-view.LengthDeltaMeters!.Value, inverse.LengthDeltaMeters!.Value, 7);
        Assert.InRange(view.LengthDeltaMeters.Value, -4.89, -4.86);
        Assert.InRange(view.PeakOffsetMeters!.Value, 1.999, 2.01);
    }

    [Fact]
    public void IdenticalCurvedRouteWithScoringLagDoesNotInventALineDifference()
    {
        static Vector3D Curve(double d) => new(d, .1 * d, 9 * Math.Sin(d / 18));
        var a = Route(d => Curve(d + 5));
        var b = Route(d => Curve(d), 2);
        var result = Lines(a, b);
        Assert.Equal(1, result.Coverage, 8);
        Assert.InRange(Math.Abs(result.PeakOffsetMeters!.Value), 0, 1e-6);
        Assert.Equal(0, result.LengthDeltaMeters!.Value, 6);
    }

    [Theory]
    [InlineData("badWorld")]
    [InlineData("unresolved")]
    [InlineData("stopped")]
    [InlineData("teleport")]
    [InlineData("timeGap")]
    [InlineData("nonfinite")]
    [InlineData("scoring")]
    [InlineData("snapshot")]
    public void InvalidSegmentsLeaveLocalGapsAndSuppressLength(string reason)
    {
        var a = Route(d => new(d, 0, 0), update: (d, s) =>
        {
            if (reason == "timeGap" && d >= 100)
                return s with { SessionElapsedSeconds = s.SessionElapsedSeconds + 0.6 };
            if (d != 100) return s;
            return reason switch
            {
                "badWorld" => s with { Quality = s.Quality with { IsWorldPositionValid = false } },
                "unresolved" => s with { Quality = s.Quality with { IsPlayerResolved = false } },
                "stopped" => s with { SpeedMetersPerSecond = 0 },
                "teleport" => s with { WorldPosition = new(d + 8, 0, 0) },
                "nonfinite" => s with { WorldPosition = new(d, double.NaN, 0) },
                "scoring" => s with { Quality = s.Quality with { IsLapDistanceValid = false } },
                "snapshot" => s with { Quality = s.Quality with { IsConsistentSnapshot = false } },
                _ => s
            };
        });
        var b = Route(d => new(d, 0, 1), 2);
        var view = Lines(a, b);
        Assert.InRange(view.Coverage, .7, .9999);
        Assert.Null(view.OffsetAt(99.75));
        Assert.Null(view.LengthDeltaMeters);
        Assert.Equal(1, view.OffsetAt(80)!.Value, 7);
        Assert.Equal(1, view.OffsetAt(125)!.Value, 7);
    }

    [Fact]
    public void HorizontalOnlyTracksHaveUsableLineDataWithoutInventingAHeight()
    {
        var current = Route(d => new(d, double.NaN, -1), update: (_, s) =>
            s with { Quality = s.Quality with { HasElevation = false } });
        var reference = Route(d => new(d, 0, 0), 2, (_, s) =>
            s with { Quality = s.Quality with { HasElevation = false } });
        var result = Lines(current, reference);
        Assert.Equal(1, result.Coverage, 7);
        Assert.Equal(1, result.OffsetAt(99.43)!.Value, 7);
    }

    [Fact]
    public void MatchingHeightJumpsStillInvalidateTheLocalPaths()
    {
        var current = Route(d => new(d, d == 100 ? 4 : 0, 0));
        var reference = Route(d => new(d, d == 100 ? 4 : 0, 1), 2);
        var result = Lines(current, reference);
        Assert.Null(result.OffsetAt(100));
        Assert.Null(result.LengthDeltaMeters);
        Assert.Equal(1, result.OffsetAt(120)!.Value, 7);
    }

    [Fact]
    public void AGapNarrowerThanOneGridStepCannotBeBridged()
    {
        LapDistanceSeries Dense(int lap)
        {
            var source = Route(d => new(d * .1, 0, lap), lap);
            var samples = source.Samples.Select((s, i) => s with
            {
                LapDistanceMeters = i * .1, SpeedMetersPerSecond = 10, SessionElapsedSeconds = i * .01,
                Quality = s.Quality with { IsWorldPositionValid = lap != 1 || i != 102 }
            }).ToArray();
            return new(source.Lap with { EndedAtSeconds = 2, LapTimeSeconds = 2 }, samples, 20);
        }
        var result = Lines(Dense(1), Dense(2), 3, 18);
        Assert.Null(result.OffsetAt(10.2));
        Assert.Null(result.LengthDeltaMeters);
        Assert.Equal(1, result.OffsetAt(13)!.Value, 7);
    }

    [Fact]
    public void UnrelatedPathsAndDifferentDecksHaveNoValidCrossings()
    {
        var current = Route(d => new(d, 0, 0));
        foreach (var alternate in new[]
        {
            Route(d => new(d, 5, -1), 2),
            Route(d => new(200 - d, 0, 1), 2),
            Route(d => new(100, 0, d - 100), 2),
            Route(d => new(d, 0, -50), 2),
            Route(d => new(d + 40, 0, 0), 2),
            Route(d => new(100, 0, 0), 2)
        })
        {
            var result = Lines(current, alternate);
            Assert.Equal(0, result.Coverage);
            Assert.Null(result.PeakOffsetMeters);
            Assert.All(result.Points, p => Assert.Null(p.OffsetMeters));
            Assert.Null(result.LengthDeltaMeters);
        }
    }

    [Fact]
    public void TightFoldbackWithTwoLocalPlaneIntersectionsIsAmbiguous()
    {
        static Vector3D Fold(int d) => d switch
        {
            < 105 => new(d, 0, 0),
            < 108 => new(105, 0, d - 105),
            _ => new(213 - d, 0, 3)
        };
        var result = Lines(Route(Fold), Route(Fold, 2));
        Assert.Null(result.OffsetAt(101));
        Assert.Equal(0, result.OffsetAt(80)!.Value, 8);
        Assert.Null(result.LengthDeltaMeters);
    }

    [Fact]
    public void IncomparableAndOutOfBoundsIntervalsReturnNoMeasurements()
    {
        var a = Route(d => new(d, 0, 0));
        var b = Route(d => new(d, 0, 0), 2);
        Assert.Empty(Lines(a, b, 80, 70).Points);
        Assert.Empty(Lines(a, b, -5, 70).Points);
        Assert.Empty(Lines(a, b, 0, 210).Points);
        Assert.Empty(Lines(a, b, double.NaN, 5).Points);
        var result = CornerLineComparison.Measure(new(false, "", null, null, [], [], []), 1, 2);
        Assert.Empty(result.Points);
        Assert.Null(result.OffsetAt(1));
    }
}
