using ApexTrace.Analysis;
using ApexTrace.App;
using ApexTrace.Core;

namespace ApexTrace.Ui.Tests;

public sealed class PracticeTraceTests
{
    [Fact]
    public void ZoneDeltaResetsAtTheSameDistanceOnBothLapsAndPlaysOnTheDriverClock()
    {
        var data = Session();
        var trace = Zone(data);
        Assert.True(trace.HasPair);
        Assert.False(trace.IsTarget);
        Assert.Equal(10, trace.StartTime, 7);
        Assert.Equal(22, trace.EndTime, 7);
        Assert.Equal(200, trace.Samples[0].Meters);
        Assert.Equal(400, trace.Samples[^1].Meters);
        Assert.Equal(0, trace.Read(200).Delta, 7);
        Assert.Equal(16, trace.Read(300).Seconds, 7);
        Assert.Equal(2, trace.Read(300).Delta, 7);
        Assert.Equal(4, trace.Read(400).Delta, 7);
        Assert.Equal(16d / 46, trace.Progress(300), 7);
        Assert.Equal(12d / 40, trace.ReferenceProgress(300), 7);
        Assert.Equal(300, trace.DistanceAt(16), 7);
        Assert.Equal(200, trace.DistanceAt(0));
        Assert.Equal(400, trace.DistanceAt(46));
        Assert.False(trace.Read(199).Available);
        Assert.False(trace.Read(401).Available);
        Assert.NotEmpty(trace.FocusPoints);
        Assert.All(trace.FocusPoints, p => Assert.InRange(p.DistanceMeters, 200, 400));

        var reversed = Assert.IsType<PracticeTrace>(PracticeTrace.Create(data, data.Laps[0],
            Card(data.Laps[0], data.Laps[1]), null));
        Assert.Equal(-trace.Read(300).Delta, reversed.Read(300).Delta, 7);
        Assert.Equal(trace.Progress(300), reversed.ReferenceProgress(300), 7);
    }

    [Fact]
    public void PedalsAndSpeedInterpolateFromTheActualDriversAdjacentSamples()
    {
        var trace = Zone(Session());
        var v = trace.Read(300.25);
        Assert.True(v.Available);
        Assert.Equal(16.015, v.Seconds, 7);
        Assert.Equal(.3, v.Brake, 7);
        Assert.Equal(.7, v.Throttle, 7);
        Assert.Equal(77.4, v.SpeedKph, 7);
        Assert.Equal(90, v.ReferenceSpeedKph, 7);
        Assert.Equal(0, v.ReferenceBrake);
        Assert.Equal(1, v.ReferenceThrottle);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InvalidEndpointDoesNotPolluteAnExactReadingOrInventAValueBetweenSamples(bool badSnapshot)
    {
        var trace = Zone(Session(s => s.LapNumber != 2 || s.LapDistanceMeters != 301 ? s :
            badSnapshot ? s with { Quality = s.Quality with { IsConsistentSnapshot = false } }
                        : s with { Brake = double.NaN }));
        var before = trace.Read(300);
        Assert.Equal(.2, before.Brake, 7);
        Assert.Equal(72, before.SpeedKph, 7);
        var at = trace.Read(300.5);
        Assert.True(double.IsNaN(at.Brake));
        Assert.Equal(badSnapshot, double.IsNaN(at.Throttle));
        Assert.Equal(badSnapshot, double.IsNaN(at.SpeedKph));
        Assert.True(double.IsNaN(trace.Read(301).Brake));
        Assert.True(double.IsFinite(trace.Read(302).Brake));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void GapsSuppressTheDifferenceButKeepIndependentValidSignals(int missingOnLap)
    {
        var data = Session(gap: missingOnLap);
        var trace = Zone(data);
        var gap = trace.Read(300);
        Assert.True(double.IsNaN(gap.Delta));
        Assert.Equal(missingOnLap == 1, gap.Available);
        Assert.Equal(missingOnLap == 2, double.IsFinite(gap.ReferenceSpeedKph));
        Assert.Equal(missingOnLap == 2, double.IsFinite(gap.ReferenceBrake));
        Assert.Equal(missingOnLap == 2, double.IsFinite(gap.ReferenceThrottle));
        var card = Card(data.Laps[1], data.Laps[0]);
        Assert.Null(PracticeTrace.Create(data, data.Laps[1], card with { StartMeters = 300 }, null));
        Assert.Null(PracticeTrace.Create(data, data.Laps[1], card with { EndMeters = 300 }, null));
        if (missingOnLap == 2)
        {
            Assert.True(double.IsNaN(gap.Brake));
            Assert.True(double.IsNaN(gap.Throttle));
            Assert.True(double.IsNaN(gap.SpeedKph));
            Assert.True(double.IsNaN(trace.Progress(300)));
            Assert.Equal(294, trace.DistanceAt(16), 7);
        }
        else
        {
            Assert.True(double.IsNaN(trace.ReferenceProgress(300)));
            Assert.Equal(.2, gap.Brake, 7);
            Assert.Equal(300, trace.DistanceAt(16), 7);
        }
        Assert.True(double.IsFinite(trace.Read(294).Delta));
        Assert.True(double.IsFinite(trace.Read(306).Delta));
        Assert.Contains(trace.Samples, p => p.Meters > 294 && p.Meters < 306 && double.IsNaN(p.Delta));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MeasuredTargetComparedToItselfShowsOnlyTheRealDriver(bool withTiming)
    {
        var data = Session();
        if (!withTiming) data = data with { Laps = [data.Laps[0] with { Timing = null }, data.Laps[1]] };
        var ownLap = data.Laps[0];
        var target = PersonalTarget.Build(data, ownLap);
        Assert.True(target.Available, target.Diagnostic);
        Assert.False(target.IsComposite);
        var trace = Assert.IsType<PracticeTrace>(PracticeTrace.Create(data, ownLap, null, target));
        Assert.True(trace.IsTarget);
        Assert.False(trace.HasPair);
        Assert.True(double.IsNaN(trace.Read(250).ReferenceSpeedKph));
        Assert.NotEmpty(trace.CurrentPoints);
        Assert.Empty(trace.ReferencePoints);
        Assert.Empty(trace.FocusPoints);
        Assert.Single(trace.Segments);
        Assert.True(trace.Read(300).Available);
        Assert.True(double.IsFinite(trace.Read(300).Brake));
        Assert.All(trace.Samples, p => Assert.True(double.IsNaN(p.Delta)));
    }

    [Fact]
    public void WholeLapTargetKeepsTimeLostBeforeTheDrillAndPropagatesReferenceGaps()
    {
        var session = Session(gap: 1);
        var target = PersonalTarget.Build(session, session.Laps[0]);
        Assert.True(target.Available, target.Diagnostic);
        Assert.True(target.HasGaps);
        var gap = Assert.Single(target.GapRanges());
        Assert.Equal(294, gap.Start, 6);
        Assert.Equal(306, gap.End, 6);
        var trace = Assert.IsType<PracticeTrace>(PracticeTrace.Create(session, session.Laps[1], null, target));
        Assert.True(trace.IsTarget);
        Assert.True(trace.HasPair);
        Assert.NotEmpty(trace.ReferencePoints);
        Assert.Equal(0, trace.Start);
        Assert.Equal(1000, trace.End);
        Assert.Equal(2, trace.Read(200).Delta, 7);
        Assert.True(trace.Read(300).Available);
        Assert.True(double.IsNaN(trace.Read(300).Delta));
        Assert.True(double.IsNaN(trace.Read(300).ReferenceSpeedKph));
        Assert.Equal(90, trace.Read(400).ReferenceSpeedKph, 7);
        Assert.Equal(6, trace.Read(400).Delta, 7);
        Assert.Equal(6, trace.Read(1000).Delta, 7);
    }

    [Fact]
    public void OnlyKnownEvidenceLapsAndBoundedIntervalsCanBeOpened()
    {
        var data = Session();
        var current = data.Laps[1];
        var reference = data.Laps[0];
        var card = Card(current, reference);
        Assert.Null(PracticeTrace.Create(data, reference, card, null));
        Assert.Null(PracticeTrace.Create(data, current, card with { EndMeters = 1001 }, null));
        Assert.Null(PracticeTrace.Create(data, current, card with { StartMeters = 410 }, null));
        Assert.Null(PracticeTrace.Create(data, current, card with { ReferenceLap = reference with { Stint = 3 } }, null));
        Assert.Null(PracticeTrace.Create(data, current with { Stint = 3 }, card, null));
        Assert.Null(PracticeTrace.Create(data, current, null, PersonalTarget.Empty));
        var clamped = Assert.IsType<PracticeTrace>(PracticeTrace.Create(data, current, card with { FocusMeters = 600 }, null));
        Assert.Equal(clamped.End, clamped.Focus);
        var target = PersonalTarget.Build(data, reference);
        var otherStint = current with { Stint = 2 };
        Assert.Null(PracticeTrace.Create(data with { Laps = [reference, otherStint] }, otherStint, null, target));
    }

    private static CoachCard Card(LapRecord driver, LapRecord reference) =>
        new(CoachLevel.Observation, "Z1", "", "", 200, 400, 300,
            driver, reference, [driver], 4, null, "", [], "", "");

    private static PracticeTrace Zone(TelemetrySession data) =>
        Assert.IsType<PracticeTrace>(PracticeTrace.Create(data, data.Laps[1], Card(data.Laps[1], data.Laps[0]), null));

    // L1 takes 40 s. L2 loses 2 s before 200 m, another 4 s in the
    // 200–400 m drill and then matches L1. Each lap has its own clock origin.
    private static TelemetrySession Session(Func<TelemetrySample, TelemetrySample>? edit = null, int gap = 0)
    {
        var samples = new List<TelemetrySample>();
        var laps = new List<LapRecord>();
        for (int number = 1; number <= 2; number++)
        {
            int start = number == 1 ? 120 : 160;
            int duration = number == 1 ? 40 : 46;
            int index = samples.Count;
            for (int d = 0; d <= 1000; d++)
            {
                if (gap == number && d is >= 295 and <= 305) continue;
                double time = start + (number == 1 ? d * .04 :
                    d < 200 ? d * .05 : d < 400 ? 10 + (d - 200) * .06 : 22 + (d - 400) * .04);
                double speed = number == 1 ? 25 : d == 300 ? 20 : d == 301 ? 26 :
                    d < 200 ? 20 : d < 400 ? 1 / .06 : 25;
                double brake = number == 1 ? 0 : d == 300 ? .2 : d == 301 ? .6 : 0;
                var sample = new TelemetrySample(1, samples.Count, DateTimeOffset.UnixEpoch.AddSeconds(time),
                    time, number, d, new(d, 0, 0), Orientation3D.Identity, default, default, speed,
                    3, 5000, 1 - brake, brake, 0, 0, 50, .5, false, false, new(4, 4, 4, 4, 0, 0, 0, 0),
                    [WheelSample.Empty, WheelSample.Empty, WheelSample.Empty, WheelSample.Empty],
                    new(20, 30, 0, 0, default, 1), new(true, true, true, true, samples.Count, 0, 0), 0, "Medium", "Medium");
                samples.Add(edit?.Invoke(sample) ?? sample);
            }
            laps.Add(new(1, number, start, start + duration, duration, true, true, samples.Count - index)
            {
                Timing = new(TimingSource.SharedMemory, start, null, null, null, 1000)
            });
        }
        var metadata = new SessionMetadata(1, Guid.NewGuid(), "Circuit", "", "GT", "GT", "P",
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddSeconds(206),
            TelemetryDataSource.DesignTimeSimulation, "", null, null, true, "", null);
        return new(1, metadata, samples, laps,
            new(1, "Circuit", "", TrackGeometrySource.RuntimeReconstruction, null, "", [], ""), [], []);
    }
}
