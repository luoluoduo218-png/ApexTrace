using ApexTrace.Core;

namespace ApexTrace.Core.Tests;

public sealed class LapSampleSelectorTests
{
    [Fact]
    public void ReviewIndex_PreservesRangeBoundariesAndIsIndependentOfLiveBuffer()
    {
        var samples = new List<TelemetrySample> { Sample(0, 900), Sample(1, 980), Sample(2, 10), Sample(3, 40) };
        var first = new LapRecord(1, 1, 0, 1, 1, true, true, 2);
        var second = new LapRecord(1, 1, 2, 3, 1, true, true, 2);
        var expected = LapSampleSelector.SelectMany(samples, [second, first]);
        var snapshot = LapSampleSelector.IndexForReview(samples);
        samples.Clear();
        Assert.Same(snapshot, LapSampleSelector.IndexForReview(snapshot));
        Assert.Equal(4, snapshot.Count);
        Assert.Equal(expected, LapSampleSelector.SelectMany(snapshot, [second, first]));
        Assert.Same(expected[0], snapshot[2]);
    }

    [Fact]
    public void ReviewIndex_KeepsAmbiguousLapsUnresolved()
    {
        var snapshot = LapSampleSelector.IndexForReview([Sample(0, 5), Sample(1, 50), Sample(0, 5), Sample(1, 50)]);
        Assert.Empty(LapSampleSelector.Select(snapshot, new LapRecord(1, 1, 0, 1, 1, true, true, 2)));
    }

    [Fact]
    public void Select_SplitsSameLapNumberWhenLapDistanceRewinds()
    {
        var samples = new[]
        {
            Sample(0, 900),
            Sample(1, 980),
            Sample(2, 10),
            Sample(3, 40)
        };
        var lap = new LapRecord(1, 1, 2, 3, 1, true, true, 2);

        var selected = LapSampleSelector.Select(samples, lap);

        Assert.Equal(2, selected.Count);
        Assert.Equal([10d, 40d], selected.Select(sample => sample.LapDistanceMeters));
    }

    [Fact]
    public void Select_DoesNotSplitOnLapDistanceFromUnresolvedScoringFrame()
    {
        var samples = new[]
        {
            Sample(0, 10) with { WorldPosition = new(0, 0, 0) },
            Sample(1, 5000) with
            {
                WorldPosition = new(10, 0, 0),
                Quality = Quality(1, playerResolved: false)
            },
            Sample(2, 30) with { WorldPosition = new(20, 0, 0) },
            Sample(3, 40) with { WorldPosition = new(30, 0, 0) }
        };
        var lap = new LapRecord(1, 1, 0, 3, 3, true, true, 4);

        var selected = LapSampleSelector.Select(samples, lap);

        Assert.Equal(4, selected.Count);
        Assert.Equal(5000, selected[1].LapDistanceMeters);
    }

    [Fact]
    public void Select_DoesNotJoinAWorldPositionTeleportIntoTheLapLine()
    {
        var samples = new[]
        {
            Sample(0, 10) with { WorldPosition = new(0, 0, 0) },
            Sample(1, 20) with { WorldPosition = new(10, 0, 0) },
            Sample(2, 30) with { WorldPosition = new(1000, 0, 0) },
            Sample(3, 40) with { WorldPosition = new(1010, 0, 0) }
        };
        var lap = new LapRecord(1, 1, 2, 3, 1, true, true, 2);

        var selected = LapSampleSelector.Select(samples, lap);

        Assert.Equal(2, selected.Count);
        Assert.Equal(1000, selected[0].WorldPosition.X);
        Assert.Equal(1010, selected[1].WorldPosition.X);
    }

    [Fact]
    public void SelectLongestContinuousPath_UsesMeasuredMotionInsteadOfBogusScoringCoverage()
    {
        var samples = new[]
        {
            Sample(0, 0) with { LapNumber = 1, WorldPosition = new(0, 0, 0) },
            Sample(1, 10) with { LapNumber = 1, WorldPosition = new(10, 0, 0) },
            Sample(2, 20) with { LapNumber = 1, WorldPosition = new(20, 0, 0) },
            Sample(3, 30) with { LapNumber = 1, WorldPosition = new(30, 0, 0) },
            Sample(4, 0) with { LapNumber = 2, WorldPosition = new(1000, 0, 0) },
            Sample(5, 1000) with { LapNumber = 2, WorldPosition = new(1000.1, 0, 0) },
            Sample(6, 2000) with { LapNumber = 2, WorldPosition = new(1000.2, 0, 0) },
            Sample(7, 3000) with { LapNumber = 2, WorldPosition = new(1000.3, 0, 0) },
            Sample(8, 4000) with { LapNumber = 2, WorldPosition = new(1000.4, 0, 0) }
        };

        var selected = LapSampleSelector.SelectLongestContinuousPath(samples);

        Assert.Equal(4, selected.Count);
        Assert.All(selected, sample => Assert.Equal(1, sample.LapNumber));
        Assert.Equal([0d, 10d, 20d, 30d], selected.Select(sample => sample.WorldPosition.X));
    }

    [Fact]
    public void Select_ReturnsNoPathWhenResetSegmentsHaveIdenticalLapIdentity()
    {
        var samples = new[]
        {
            Sample(0, 0) with { SessionElapsedSeconds = 0, WorldPosition = new(0, 0, 0) },
            Sample(1, 10) with { SessionElapsedSeconds = 1, WorldPosition = new(10, 0, 0) },
            Sample(2, 20) with { SessionElapsedSeconds = 2, WorldPosition = new(20, 0, 0) },
            Sample(3, 0) with { SessionElapsedSeconds = 0, WorldPosition = new(1000, 0, 0) },
            Sample(4, 10) with { SessionElapsedSeconds = 1, WorldPosition = new(1010, 0, 0) },
            Sample(5, 20) with { SessionElapsedSeconds = 2, WorldPosition = new(1020, 0, 0) }
        };
        var lap = new LapRecord(1, 1, 0, 2, 2, true, true, 3);

        var selected = LapSampleSelector.Select(samples, lap);

        Assert.Empty(selected);
    }

    private static TelemetrySample Sample(long sequence, double distance) => new(
        1, sequence, DateTimeOffset.UnixEpoch, sequence, 1, distance,
        new(distance, 0, 0), Orientation3D.Identity, default, default,
        0, 1, 0, 0, 0, 0, 0, 0, 0, false, false,
        new(0, 0, 0, 0, 0, 0, 0, 0),
        [WheelSample.Empty, WheelSample.Empty, WheelSample.Empty, WheelSample.Empty],
        new(20, 30, 0, 0, default, 0),
        Quality(sequence));

    private static SampleQuality Quality(long sequence, bool playerResolved = true) =>
        new(true, playerResolved, true, true, sequence, 0, 0);
}
