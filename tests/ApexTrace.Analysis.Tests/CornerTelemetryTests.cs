using ApexTrace.Core;

namespace ApexTrace.Analysis.Tests;

public class CornerTelemetryTests
{
    [Fact]
    public void SustainedActions_RetainFirstCrossingAndPeak_RejectTapsAndDownshiftBlips()
    {
        var series = Series(edit: (d, s) => d switch
        {
            >= 47 and <= 48.5 => s with { Brake = .99 },
            >= 56 and <= 60 => s with { Steering = -.2 },
            >= 75 and < 80 => s with { Brake = .035 },
            94 => s with { Brake = 0 },
            >= 125 and < 130 => s with { Throttle = .65 },
            >= 198 and < 199 => s with { Throttle = 1 },
            _ => s
        });
        var m = Assert.IsType<CornerLapMetrics>(CornerTelemetry.Measure(series, 25.25, 260.75));
        Assert.Equal(80, m.BrakeStartMeters);
        Assert.Equal(.9, m.PeakBrake);
        var outside = Series(edit: (d, s) => d == 260.5 ? s with { Brake = double.NaN } : s);
        Assert.Equal(.9, CornerTelemetry.Measure(outside, 25, 260.25)!.PeakBrake);
        Assert.Equal(85, m.PeakBrakeMeters);
        Assert.Equal(150, m.BrakeReleaseMeters);
        Assert.Equal(100, m.TurnInMeters);
        Assert.Equal(156.5, m.ThrottleStartMeters);
        Assert.Equal(205, m.FullThrottleMeters);
        Assert.Equal(36, m.MinimumSpeedKph);
        Assert.Equal(160, m.MinimumDistanceMeters);
        Assert.Equal(3, m.MinimumGear);
        Assert.Equal(Speed(25.25) * 3.6, m.EntrySpeedKph, 8);
        Assert.Equal(Speed(260.75) * 3.6, m.ExitSpeedKph, 8);
    }

    [Fact]
    public void HeldPedals_AndOneFrameDropouts_DoNotCreateOnsets()
    {
        var m = CornerTelemetry.Measure(Series(edit: (d, s) =>
            s with { Brake = d is >= 155 and < 157 ? .99 : 0,
                Throttle = d == 159.5 ? 0 : 1, Steering = .3, Gear = 0 }), 25, 260)!;
        Assert.Null(m.BrakeStartMeters);
        Assert.Null(m.BrakeReleaseMeters);
        Assert.Null(m.PeakBrake);
        Assert.Null(m.ThrottleStartMeters);
        Assert.Null(m.FullThrottleMeters);
        Assert.Null(m.TurnInMeters);
        Assert.Null(m.MinimumGear);
        Assert.Equal(0, CornerTelemetry.Measure(Series(edit: (_, s) => s with { Brake = 0 }), 25, 260)!.PeakBrake);
        var truncated = CornerTelemetry.Measure(Series(), 90, 145)!;
        Assert.Null(truncated.BrakeStartMeters);
        Assert.Null(truncated.BrakeReleaseMeters);
    }

    [Fact]
    public void DamagedChannel_OnlySuppressesItsOwnReadings()
    {
        var badBrake = Series(edit: (d, s) => d == 90 ? s with { Brake = double.NaN } : s);
        var m = CornerTelemetry.Measure(badBrake, 25, 260)!;
        Assert.Null(m.PeakBrake);
        Assert.Null(m.BrakeStartMeters);
        Assert.Null(m.BrakeReleaseMeters);
        Assert.Equal(156.5, m.ThrottleStartMeters);
        Assert.Equal(100, m.TurnInMeters);
        Assert.Equal(36, m.MinimumSpeedKph);
        var badGas = Series(edit: (d, s) => d == 149 ? s with { Throttle = 1.1, Steering = double.NaN } : s);
        m = CornerTelemetry.Measure(badGas, 25, 260)!;
        Assert.Null(m.ThrottleStartMeters);
        Assert.Null(m.FullThrottleMeters);
        Assert.Null(m.TurnInMeters);
        Assert.Equal(80, m.BrakeStartMeters);
        Assert.Equal(.9, m.PeakBrake);
    }

    [Fact]
    public void InteriorGap_BlocksZone_EvenWhenBothEndpointTimesAreAvailable()
    {
        var a = Series();
        var gap = new LapDistanceSeries(a.Lap, a.Samples.Where(s => s.LapDistanceMeters is < 120 or >= 138).ToArray(), 300);
        Assert.True(double.IsFinite(gap.TimeAt(260) - gap.TimeAt(25)));
        Assert.Null(CornerTelemetry.Measure(gap, 25, 260));
        Assert.Null(CornerTelemetry.Measure(gap, 138, 260)!.BrakeStartMeters);
        Assert.Equal(150, CornerTelemetry.Measure(gap, 138, 260)!.BrakeReleaseMeters);
        Assert.Equal(80, CornerTelemetry.Measure(gap, 25, 115)!.BrakeStartMeters);
        var bad = Series(edit: (d, s) => d == 180 ? s with
            { Quality = s.Quality with { IsConsistentSnapshot = false } } : s);
        Assert.Null(CornerTelemetry.Measure(bad, 25, 260));
        Assert.Null(CornerTelemetry.Measure(a, -10, 260));
        Assert.Null(CornerTelemetry.Measure(a, 25, 301));

        // The two clocks can still be read, but a gap in either lap must
        // exclude just the affected comparison, retaining original numbering.
        var b = Series(2);
        var engine = new SessionAnalysisEngine();
        var session = Session(gap, b);
        var comparison = engine.Compare(session, a.Lap, b.Lap) with
        {
            Intervals = [new(80, 145, true, 0), new(160, 240, true, 0)]
        };
        var remaining = Assert.Single(engine.AnalyzeCorners(session, comparison));
        Assert.Equal(160, remaining.StartDistanceMeters);
        Assert.Equal("弯组 2", remaining.Name);
        Assert.Empty(remaining.Phases);
    }

    [Fact]
    public void ShiftingActionsOnIdenticalClocks_CannotManufactureTimeLoss()
    {
        var a = Series();
        var b = Series(2, (d, s) => s with
        {
            Brake = d is >= 87 and < 153 ? .6 : 0,
            Steering = d is >= 115 and <= 190 ? .2 : 0,
            Throttle = d is < 90 or >= 170 ? 1 : 0,
            SpeedMetersPerSecond = Speed(d - 12)
        });
        var engine = new SessionAnalysisEngine();
        var session = Session(a, b);
        var result = Assert.Single(engine.AnalyzeCorners(session, engine.Compare(session, a.Lap, b.Lap)));
        Assert.NotEqual(result.BrakeStartMeters, result.ReferenceBrakeStartMeters);
        Assert.NotEqual(result.ThrottleStartMeters, result.ReferenceThrottleStartMeters);
        Assert.Equal(3, result.Phases.Count);
        Assert.All(result.Phases, p => Assert.Equal(0, p.DeltaSeconds, 8));
    }

    [Theory]
    [InlineData(.055, 151)]
    [InlineData(0, 130)]
    [InlineData(-.25, 130)]
    public void ASecondBrake_InTheSameLoadedTurn_IsPartOfOneManoeuvre(double steering, double release)
    {
        var a = Series(edit: (d, s) => d switch
        {
            >= 130 and < 145 => s with { Brake = 0, Steering = d == 134 ? steering : .2 },
            >= 145 and < 151 => s with { Brake = .4 },
            _ => s
        });
        var m = CornerTelemetry.Measure(a, 25, 260)!;
        Assert.Equal(80, m.BrakeStartMeters);
        Assert.Equal(release, m.BrakeReleaseMeters);
        Assert.Equal(85, m.PeakBrakeMeters);
        var session = Session(a, Series(2));
        var comparison = new SessionAnalysisEngine().Compare(session, session.Laps[0], session.Laps[1]);
        Assert.Equal(release == 151 ? 1 : 2, comparison.Intervals.Count(x => x.IsCorner));
    }

    [Fact]
    public void FixedGuideStations_ReadBothClocksAndSpeeds_AndReverseEveryDelta()
    {
        // Fastest guide is a third lap. The subject turns and reaches its
        // minimum later, so switching either split to its own event is visible.
        var a = Series(edit: (d, s) => s with
        {
            Steering = d is >= 109.5 and <= 190 ? .2 : 0,
            SpeedMetersPerSecond = Speed(d - 5),
            SessionElapsedSeconds = s.SessionElapsedSeconds + .1 * Math.Clamp((d - 50) / 50, 0, 1)
                + .1 * Math.Clamp((d - 100) / 60, 0, 1) - .3 * Math.Clamp((d - 160) / 90, 0, 1)
        });
        var b = Series(2);
        var guide = Series(3, (d, s) => s with { SessionElapsedSeconds = s.SessionElapsedSeconds - d / 600 });
        var session = Session(a, b, guide);
        var engine = new SessionAnalysisEngine();
        var forward = engine.Compare(session, a.Lap, b.Lap);
        var backward = engine.Compare(session, b.Lap, a.Lap);
        var zone = Assert.Single(engine.AnalyzeCorners(session, forward));
        var reverse = Assert.Single(engine.AnalyzeCorners(session, backward));
        Assert.Equal(zone.CurrentMetrics, reverse.ReferenceMetrics);
        Assert.Equal(zone.ReferenceMetrics, reverse.CurrentMetrics);
        Assert.Equal(109.5, zone.CurrentMetrics!.TurnInMeters);
        Assert.Equal(165, zone.CurrentMetrics.MinimumDistanceMeters);
        Assert.Equal(100, zone.CurrentMetrics.CommonTurnInMeters);
        Assert.Equal(100, zone.ReferenceMetrics!.CommonTurnInMeters);
        Assert.Equal(Speed(95) * 3.6, zone.CurrentMetrics.TurnInSpeedKph!.Value, 8);
        Assert.Equal(Speed(100) * 3.6, zone.ReferenceMetrics.TurnInSpeedKph!.Value, 8);
        Assert.Equal(3, zone.Phases.Count);
        Assert.Equal(3, reverse.Phases.Count);
        Assert.Equal(.1, zone.Phases[0].DeltaSeconds, 8);
        Assert.Equal(.1, zone.Phases[1].DeltaSeconds, 8);
        Assert.Equal(-.3, zone.Phases[2].DeltaSeconds, 8);
        Assert.Equal(-.1, zone.DeltaSeconds!.Value, 8);
        Assert.Equal(zone.DeltaSeconds.Value, zone.Phases.Sum(p => p.DeltaSeconds), 8);
        foreach (var (p, q) in zone.Phases.Zip(reverse.Phases))
        {
            Assert.Equal(p.StartMeters, q.StartMeters);
            Assert.Equal(p.EndMeters, q.EndMeters);
            Assert.Equal(p.DeltaSeconds, -q.DeltaSeconds, 8);
        }

        var noGuide = Assert.Single(engine.AnalyzeCorners(session, forward with { ZoneSeries = null }));
        Assert.Empty(noGuide.Phases);
        Assert.Null(noGuide.CurrentMetrics!.TurnInSpeedKph);
        Assert.Equal(zone.DeltaSeconds, noGuide.DeltaSeconds);
    }

    [Fact]
    public void Context_SeparatesFollowingStraightAndReversesTheSameFortyMetres()
    {
        var a = Series(edit: (d, s) => s with
        {
            SessionElapsedSeconds = s.SessionElapsedSeconds + .2 * Math.Clamp((d - 105) / 40, 0, 1)
                - .1 * Math.Clamp((d - 250) / 50, 0, 1)
        });
        var b = Series(2);
        var session = Session(a, b);
        var engine = new SessionAnalysisEngine();
        var zone = Assert.Single(engine.AnalyzeCorners(session, engine.Compare(session, a.Lap, b.Lap)));
        var reverse = Assert.Single(engine.AnalyzeCorners(session, engine.Compare(session, b.Lap, a.Lap)));
        var focus = Assert.IsType<CornerWindow>(zone.Context!.Highlight);
        var after = Assert.IsType<CornerWindow>(zone.Context.FollowingStraight);
        Assert.Equal(105, focus.StartMeters, 6);
        Assert.Equal(145, focus.EndMeters, 6);
        Assert.Equal(.2, focus.DeltaSeconds, 6);
        Assert.Equal(zone.EndDistanceMeters, after.StartMeters);
        Assert.Equal(300, after.EndMeters, 6);
        Assert.Equal(-.1, after.DeltaSeconds, 6);
        Assert.Equal(.2, zone.DeltaSeconds!.Value, 6);
        Assert.Equal(focus.StartMeters, reverse.Context!.Highlight!.StartMeters);
        Assert.Equal(-focus.DeltaSeconds, reverse.Context.Highlight.DeltaSeconds, 6);
        Assert.Equal(-after.DeltaSeconds, reverse.Context.FollowingStraight!.DeltaSeconds, 6);
        Assert.Empty(zone.Context.OtherLaps);
    }

    [Fact]
    public void Context_OnlyCountsOtherCleanLapsInSameRun_AndRejectsAStraightWithAGap()
    {
        var a = Series(edit: (d, s) => d < 275 ? s : s with { SessionElapsedSeconds = s.SessionElapsedSeconds + .32 });
        var b = Series(2);
        var slow = Series(3, (d, s) => s with { SessionElapsedSeconds = s.SessionElapsedSeconds + .12 * d / 300 });
        var different = Series(4);
        var invalid = Series(5);
        var distant = Series(6, (d, s) => s with { SessionElapsedSeconds = s.SessionElapsedSeconds + d / 300 });
        var source = Session(a, b, slow, different, invalid, distant);
        var session = source with { Laps = [a.Lap, b.Lap, slow.Lap, different.Lap with { Stint = 2 },
            invalid.Lap with { IsValid = false }, distant.Lap] };
        var engine = new SessionAnalysisEngine();
        var context = Assert.Single(engine.AnalyzeCorners(session, engine.Compare(session, a.Lap, b.Lap))).Context!;
        Assert.Equal([3], context.OtherLaps);
        Assert.Equal([3], context.SlowerLaps);
        Assert.Equal(8.08, context.OtherMedianSeconds!.Value, 6);
        Assert.Null(context.FollowingStraight);
    }

    private static double Speed(double d) => 10 + Math.Abs(d - 160) / 20;

    private static LapDistanceSeries Series(int number = 1, Func<double, TelemetrySample, TelemetrySample>? edit = null)
    {
        var offset = number * 20;
        var samples = Enumerable.Range(0, 601).Select(i =>
        {
            var d = i / 2d;
            var t = offset + d / 25;
            var s = new TelemetrySample(1, i, DateTimeOffset.UnixEpoch.AddSeconds(t), t, number, d, new(d, 0, 0),
                Orientation3D.Identity, default, default, Speed(d), 3, 5000,
                d is < 70 or >= 205 ? 1 : d < 156.5 ? .03 : .4,
                d == 85 ? .9 : d is >= 80 and < 150 ? .5 : 0, d is >= 100 and <= 190 ? .2 : 0,
                0, 20, .5, false, false, new(0, 0, 0, 0, 0, 0, 0, 0), [], new(20, 30, 0, 0, default, 0),
                new(true, true, true, true, i, 0, 0));
            return edit?.Invoke(d, s) ?? s;
        }).ToArray();
        var end = samples[^1].SessionElapsedSeconds;
        return new(new LapRecord(1, number, offset, end, end - offset, true, true, samples.Length)
            { Timing = new(TimingSource.SharedMemory, offset, null, null, null, 300) }, samples, 300);
    }

    private static TelemetrySession Session(params LapDistanceSeries[] laps) =>
        new(1, new(1, Guid.NewGuid(), "Fixture", "", "GT", "", "P", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddMinutes(2),
            TelemetryDataSource.LmuSharedMemory, "test", null, null, true, "", null),
            laps.SelectMany(l => l.Samples).ToArray(), laps.Select(l => l.Lap).ToArray(),
            new(1, "Fixture", "", TrackGeometrySource.RuntimeReconstruction, null, "", [], ""), [], []);
}
