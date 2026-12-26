using ApexTrace.Core;

namespace ApexTrace.Analysis.Tests;

public sealed class LapDistanceAlignmentTests
{
    [Fact]
    public void ChaseReadoutUsesMeasuredInputsAndBlanksDuringGapsAndAfterFinish()
    {
        var line = Align(Ticks.Where(i => i <= 200 || i >= 240)
            .Select(i => Frame(i, i) with { Gear = i >= 240 ? 3 : 4, Brake = i >= 240 ? .6 : 0 }).ToArray());
        Assert.Equal(4, line.InputAt(3.999)!.Gear);
        Assert.Equal(0, line.InputAt(4)!.Brake);
        Assert.Null(line.InputAt(4.26));
        Assert.Equal(3, line.InputAt(4.8)!.Gear);
        Assert.Equal(.6, line.InputAt(4.809)!.Brake);
        Assert.Null(line.InputAt(20.01));
        Assert.Null(line.InputAt(double.NaN));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MovesDelayedScoresToExistingTelemetryFramesWithoutChangingRawSamples(bool includePosition)
    {
        var raw = Ticks.Select(i => i < 32
            ? Frame(i, 990, Score(-10) with { ScoringLapStartSeconds = Start - 20 })
            : Frame(i, (i - 12) / 10 * 10, Score((i - 12) / 10 * 10, includePosition))).ToArray();

        var line = Align(raw);
        Assert.False(line.HasDistanceGaps);
        Assert.Equal(0, line.MissingTelemetrySeconds);
        Assert.True(line.DelayedScoringSamples > 32);
        Assert.Equal(20, line.Samples[20].LapDistanceMeters);
        Assert.Equal(.4, line.TimeAt(20), 9);
        Assert.Equal(990, raw[20].LapDistanceMeters);
        Assert.Equal(20, raw[32].LapDistanceMeters);
        Assert.Equal(raw[20].SessionElapsedSeconds, line.Samples[20].SessionElapsedSeconds);
        Assert.Equal(raw[20].WorldPosition, line.Samples[20].WorldPosition);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void IndependentScoreClockMayLeadByOneTelemetryTick(int lead)
    {
        var line = Align(Ticks.Select(i =>
        {
            int d = (i + lead) / 10 * 10;
            return Frame(i, d, Score(d));
        }).ToArray());
        Assert.Equal(.2, line.TimeAt(10), 9);
        Assert.Equal(lead > 0, line.DelayedScoringSamples > 0);
        Assert.False(line.HasDistanceGaps);
    }

    [Fact]
    public void NativeLapEventsDoNotSupplyTheTimeOfEachPosition()
    {
        var line = Align(Ticks.Select(i => Frame(i, i, Score(0) with { VehicleId = -1 })).ToArray());
        Assert.False(line.HasDistanceGaps);
        Assert.Equal(0, line.DelayedScoringSamples);
        Assert.Equal(12, line.TimeAt(600), 9);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PacketObservedDuringRealHoleCannotShortenIt(bool withSnapshot)
    {
        var raw = Ticks.Where(i => i < 4 || i >= 29).Select(i =>
        {
            int d = i < 4 ? 990 : i / 10 * 10;
            return Frame(i, d, withSnapshot ? Score(i < 4 ? -10 : d) : null);
        }).ToArray();

        var line = Align(raw);
        Assert.Equal(.52, line.MissingTelemetrySeconds, 9);
        Assert.True(line.DelayedScoringSamples >= 5);
        Assert.True(line.Gaps[4]);
        Assert.Equal(.06, line.TimeAt(3), 9);
        Assert.True(double.IsNaN(line.TimeAt(28)));
        Assert.Equal(.58, line.TimeAt(29), 9);
        Assert.Equal(.59, line.TimeAt(29.5), 9);
        Assert.Equal(3, line.DistanceAt(.4), 9);
        Assert.Equal(20, raw[4].LapDistanceMeters);
        Assert.Equal(raw.Length, line.Samples.Count);
    }

    [Fact]
    public void BothClocksIdentifyAStallShorterThanTheGenericGapLimitNearTheTimingLine()
    {
        var line = Align(Ticks.Where(i => i < 4 || i >= 12)
            .Select(i => Frame(i, i) with { Brake = i is >= 12 and <= 16 ? .8 : 0 }).ToArray());
        Assert.Equal(.18, line.MissingTelemetrySeconds, 9);
        Assert.True(double.IsNaN(line.TimeAt(8)));
        Assert.Equal(.24, line.TimeAt(12), 9);
        Assert.Equal(0, line.DelayedScoringSamples);
        Assert.DoesNotContain(line.Events, e => e.Type == DrivingEventType.BrakeStarted);
    }

    [Fact]
    public void DoesNotLocateAnUnclockedPacketBetweenTwoStallsByLookingAcrossTheSecond()
    {
        var raw = Ticks.Where(i => i < 4 || i is 29 or 30 || i >= 49)
            .Select(i => Frame(i, i < 4 ? 990 : i <= 30 ? 20 : i / 10 * 10)).ToArray();
        var line = Align(raw);
        Assert.Equal(.9, line.MissingTelemetrySeconds, 9);
        Assert.Equal(.06, line.TimeAt(3), 9);
        Assert.True(double.IsNaN(line.TimeAt(20)));
        Assert.True(double.IsNaN(line.TimeAt(29)));
        Assert.True(double.IsNaN(line.TimeAt(48)));
        Assert.Equal(.98, line.TimeAt(49), 9);
        Assert.False(line.Samples[4].Quality.IsLapDistanceValid);
        Assert.True(raw[4].Quality.IsLapDistanceValid);
    }

    [Fact]
    public void IndependentHighRateDistanceSurvivesMissingWorldCoordinatesOnTheFarSide()
    {
        var raw = Ticks.Where(i => i < 4 || i >= 29).Select(i =>
        {
            var sample = Frame(i, i);
            return i == 30 ? sample with { Quality = sample.Quality with { IsWorldPositionValid = false } } : sample;
        }).ToArray();
        var line = Align(raw);
        Assert.Equal(.52, line.MissingTelemetrySeconds, 9);
        Assert.True(double.IsNaN(line.TimeAt(28)));
        Assert.Equal(.58, line.TimeAt(29), 9);
        Assert.Equal(0, line.DelayedScoringSamples);
    }

    [Fact]
    public void UnlocatedFramesDoNotBecomeExactDistanceMeasurementsOrPersonalTargetPoints()
    {
        var raw = Ticks.Select(i => Frame(i, i is > 200 and < 240 ? 200 : i)).ToArray();
        var line = Align(raw);
        Assert.True(line.HasDistanceGaps);
        Assert.Equal(0, line.MissingTelemetrySeconds);
        Assert.True(double.IsNaN(line.TimeAt(210)));
        Assert.Equal(200, line.DistanceAt(4.2), 9);
        Assert.Equal(.2, line.MapProgress(4.2), 9);
        Assert.Null(line.InputAt(4.2));
        Assert.Equal(4.8, line.TimeAt(240), 9);
        Assert.False(line.Samples[210].Quality.IsLapDistanceValid);
        Assert.True(raw[210].Quality.IsLapDistanceValid);

        var metadata = new SessionMetadata(1, Guid.NewGuid(), "Test", "", "GT", "", "Practice",
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddSeconds(120),
            TelemetryDataSource.DesignTimeSimulation, "", null, null, true, "", null);
        var target = PersonalTarget.Build(new(1, metadata, raw, [line.Lap],
            new(1, "Test", "", TrackGeometrySource.RuntimeReconstruction, null, "", [], ""), [], []));
        Assert.True(target.Available, target.Diagnostic);
        Assert.True(target.HasGaps);
        Assert.False(target.IsComposite);
        Assert.Equal(20, target.LapSeconds);
        Assert.True(double.IsNaN(target.TimeAt(210)));
        Assert.True(target.GapBefore(201));
        Assert.DoesNotContain(target.Points, p => p.DistanceMeters > 200 && p.DistanceMeters < 240);
    }

    [Fact]
    public void OnlyAConfirmedClockCanExcludeFramesFromTheOtherSideOfTheTimingLine()
    {
        var raw = Enumerable.Range(-2, 1005).Select(i => Frame(i, i < 0 ? 1000 + i : i > 1000 ? i - 1000 : i)).ToArray();
        var line = Align(raw);
        Assert.Equal(4, line.ExcludedBoundarySamples);
        Assert.Equal(1001, line.Samples.Count);
        Assert.Equal(raw.Length, line.Lap.SampleCount);
        Assert.Equal(0, line.TimeAt(0));
        Assert.Equal(20, line.TimeAt(1000));
        Assert.Equal(Start, line.Samples[0].SessionElapsedSeconds);
        Assert.Equal(Start + 20, line.Samples[^1].SessionElapsedSeconds);
        Assert.False(line.HasDistanceGaps);
        Assert.Equal(0, Align(raw, TimingSource.Telemetry).ExcludedBoundarySamples);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OfficialTimeDoesNotProvideMissingFirstOrLastPositions(bool start)
    {
        var raw = Ticks.Where(i => start ? i >= 18 : i <= 982).Select(i => Frame(i, i)).ToArray();
        var line = Align(raw);
        Assert.Equal(.36, line.MissingTelemetrySeconds, 9);
        Assert.True(double.IsNaN(line.TimeAt(start ? 10 : 990)));
        Assert.True(double.IsNaN(line.MapProgress(start ? .2 : 19.8)));
        Assert.Equal(0, line.TimeAt(0));
        Assert.Equal(20, line.TimeAt(1000));
        Assert.Equal(1000, line.DistanceAt(20));
    }

    [Fact]
    public void LateLapCounterAndMissingTailAreHandledIndependently()
    {
        var raw = Enumerable.Range(-2, 985).Select(i => Frame(i, i < 0 ? i + 1000 : i)).ToArray();
        var line = Align(raw);
        Assert.Equal(2, line.ExcludedBoundarySamples);
        Assert.Equal(Start, line.Samples[0].SessionElapsedSeconds);
        Assert.Equal(.36, line.MissingTelemetrySeconds, 9);
        Assert.Equal(1, line.TimeAt(50), 9);
        Assert.True(double.IsNaN(line.TimeAt(990)));
    }

    [Fact]
    public void DisconnectedPriorRunIsUnavailableWithoutCountingItsDurationAsLostSamples()
    {
        var raw = Ticks.Skip(100).Select(i => Frame(i, i)).ToArray();
        var lap = Align(raw, TimingSource.SectorTransitions).Lap with { StartedAtSeconds = Start, SampleCount = 1001 };
        var line = new LapDistanceSeries(lap, raw, 1000);
        Assert.True(line.HasDistanceGaps);
        Assert.Equal(0, line.MissingTelemetrySeconds);
        Assert.True(double.IsNaN(line.TimeAt(99)));
        Assert.True(double.IsNaN(line.MapProgress(1)));
        Assert.Equal(2.02, line.TimeAt(101), 9);
    }

    [Theory]
    [InlineData(10000, 0)]
    [InlineData(201, 5)]
    public void ScoreClockCannotOverrideIncompatibleWorldPosition(double x, double y)
    {
        var line = Align(Ticks.Select(i => i == 201
            ? Frame(i, 208, Score(i) with { Position = new(x, y, 0) })
            : Frame(i, i, Score(i))).ToArray());
        Assert.Equal(201, line.Samples[201].LapDistanceMeters);
        Assert.Equal(4.02, line.TimeAt(201), 9);
        Assert.Equal(0, line.DelayedScoringSamples);
        Assert.False(line.HasDistanceGaps);
    }

    // A straight 1 km lap at 50 m/s, one telemetry sample per metre.
    private const double Start = 100;
    private static IEnumerable<int> Ticks => Enumerable.Range(0, 1001);

    private static LapDistanceSeries Align(TelemetrySample[] raw, TimingSource source = TimingSource.ResultXml)
    {
        var lap = new LapRecord(1, 2, raw[0].SessionElapsedSeconds, raw[^1].SessionElapsedSeconds,
            20, true, true, raw.Length) { Timing = new(source, Start, 5, 8, 7, 1000) };
        return new(lap, raw, 1000);
    }

    private static ScoringSnapshot Score(int tick, bool withPosition = true) =>
        new(22, Start + .02 * tick, Start, 1000, false, 2, null, null, null,
            withPosition ? new Vector3D(tick, 0, 0) : null, Start);

    private static TelemetrySample Frame(int tick, int d, ScoringSnapshot? score = null)
    {
        double t = Start + .02 * tick;
        return new(1, tick, DateTimeOffset.UnixEpoch.AddSeconds(t), t, 2, d, new(tick, 0, 0),
            Orientation3D.Identity, default, default, 50, 4, 5000, 1, 0, 0, 0, 55, .5, false, false,
            new(4, 5, 4, 6, 0, 0, 0, 0), [], new(20, 32, 0, 0, default, 1),
            new(true, true, true, true, tick, 0, 0), 0, "Medium", "Medium") { Scoring = score };
    }
}
