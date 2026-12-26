using ApexTrace.Core;
using ApexTrace.Recording;

namespace ApexTrace.Recording.Tests;

public sealed class TelemetryLapBuilderTests
{
    [Fact]
    public void OfficialLastLap_WaitsForNewScoringClock_AndSubtractsTheCumulativeFirstSector()
    {
        var samples = Enumerable.Range(0, 3).SelectMany(n => Enumerable.Range(0, 120)
            .Select(i => Sample(n, n * 12 + i * .1, i) with
            {
                Scoring = new ScoringSnapshot(8, n * 12 + i * .1, n * 12, 120, false, 2,
                    12, 3, n == 2 && i < 2 ? 5 : 8, null, n == 2 && i < 2 ? 12 : n * 12)
            })).ToArray();
        var lap = TelemetryLapBuilder.Build(samples)[1];
        Assert.True(lap.IsValid);
        Assert.Equal(12, lap.LapTimeSeconds);
        Assert.Equal(11.9, lap.Timing!.RecordedLapSeconds!.Value, 6);
        Assert.Equal(TimingSource.SharedMemory, lap.Timing.Source);
        Assert.Equal(new double?[] { 3, 5, 4 }, lap.Timing.Splits);
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    [InlineData(false, 0)]
    public void UncountedOrPitLaps_RemainAvailableOnlyForReview(bool inPit, int flag)
    {
        var samples = Enumerable.Range(0, 3).SelectMany(n => Enumerable.Range(0, 120)
            .Select(i => Sample(n, n * 12 + i * .1, i) with
            {
                Scoring = new ScoringSnapshot(8, n * 12 + i * .1, n * 12, 120, inPit && i == 20, flag,
                    null, null, null)
            })).ToArray();
        var lap = TelemetryLapBuilder.Build(samples)[1];
        Assert.True(lap.IsComplete);
        Assert.False(lap.IsValid);
        Assert.Equal(inPit, lap.Timing!.InPits);
        Assert.Equal(flag != 2, lap.Timing.Unscored);
    }

    [Fact]
    public void Build_OnlyMarksClosedMiddleGroupsComplete()
    {
        var samples = Enumerable.Range(0, 4)
            .SelectMany(lap => Enumerable.Range(0, 120).Select(index => Sample(lap, lap * 60 + index * 0.5, index)))
            .ToArray();

        var laps = TelemetryLapBuilder.Build(samples);

        Assert.Equal(4, laps.Count);
        Assert.False(laps[0].IsComplete);
        Assert.True(laps[1].IsComplete);
        Assert.True(laps[2].IsComplete);
        Assert.False(laps[3].IsComplete);
    }

    [Fact]
    public void Build_InvalidatedSamplesMakeLapInvalid()
    {
        var samples = Enumerable.Range(0, 4)
            .SelectMany(lap => Enumerable.Range(0, 120).Select(index =>
                Sample(lap, lap * 60 + index * 0.5, index, lap != 1 || index != 60)))
            .ToArray();

        var laps = TelemetryLapBuilder.Build(samples);

        Assert.True(laps[1].IsComplete);
        Assert.False(laps[1].IsValid);
        Assert.True(laps[2].IsValid);
    }

    [Fact]
    public void Build_PlayerResolutionLossMakesApparentlyValidScoringLapInvalid()
    {
        var samples = Enumerable.Range(0, 4)
            .SelectMany(lap => Enumerable.Range(0, 120).Select(index =>
            {
                var sample = Sample(lap, lap * 60 + index * 0.5, index);
                return lap == 1 && index >= 10
                    ? sample with { Quality = sample.Quality with { IsPlayerResolved = false } }
                    : sample;
            }))
            .ToArray();

        var laps = TelemetryLapBuilder.Build(samples);

        Assert.True(laps[1].IsComplete);
        Assert.False(laps[1].IsValid);
        Assert.True(laps[2].IsValid);
    }

    [Fact]
    public void Build_SessionTimeResetNeverJoinsSameNumberedLapsAcrossSessions()
    {
        var firstSession = Enumerable.Range(0, 2)
            .SelectMany(lap => Enumerable.Range(0, 120).Select(index => Sample(lap, lap * 60 + index * 0.5, index)));
        var secondSession = Enumerable.Range(0, 3)
            .SelectMany(lap => Enumerable.Range(0, 120).Select(index => Sample(lap, lap * 60 + index * 0.5, index)));

        var laps = TelemetryLapBuilder.Build(firstSession.Concat(secondSession).ToArray());

        Assert.Equal(5, laps.Count);
        var complete = Assert.Single(laps, lap => lap.IsComplete);
        Assert.Equal(1, complete.LapNumber);
    }

    private static TelemetrySample Sample(int lap, double elapsed, int index, bool valid = true) => new(
        1, (long)elapsed * 100 + index, DateTimeOffset.UnixEpoch.AddSeconds(elapsed), elapsed, lap, index,
        new Vector3D(index, 0, -index), Orientation3D.Identity, new Vector3D(0, 0, -20), new Vector3D(0, 0, 0),
        20, 3, 5000, 0.5, 0, 0, 0, 50, 0.5, false, false,
        new VehicleControlSettings(0, 0, 0, 0, 0, 0, 0, 0), Enumerable.Repeat(WheelSample.Empty, 4).ToArray(),
        new EnvironmentSample(20, 30, 0, 0, new Vector3D(0, 0, 0), 0),
        new SampleQuality(true, true, true, true, index, 0, 0, null, valid));
}
