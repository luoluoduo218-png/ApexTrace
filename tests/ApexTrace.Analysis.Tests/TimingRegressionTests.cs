using ApexTrace.Core;

namespace ApexTrace.Analysis.Tests;

public class TimingRegressionTests
{
    private static readonly DateTimeOffset Start = new(2026, 9, 23, 1, 28, 18, TimeSpan.Zero);
    private static readonly double[] Times = [648.2781, 731.7891, 814.4921, 906.6359];

    // Independent clocks, lap numbering and sector durations from LMU. Traces are synthetic.
    private const string Results = """
        <rFactorXML><RaceResults><TimeString>2026/09/23 09:28:12</TimeString>
        <TrackCourse>Test course</TrackCourse><TrackLength>1000</TrackLength><Qualify>
        <Driver><isPlayer>0</isPlayer><CarType>GT</CarType><Lap num="5" et="648.2781">79</Lap></Driver>
        <Driver><isPlayer>1</isPlayer><CarType>GT</CarType>
        <Lap num="17" et="648.2781" s1="27.4351" s2="30.4431" s3="25.6328">83.5110</Lap>
        <Lap num="18" et="731.7891" s1="26.8023" s2="30.0301" s3="25.8705">82.7029</Lap>
        <Lap num="19" et="814.4921" pit="1">--.----</Lap>
        </Driver></Qualify></RaceResults></rFactorXML>
        """;

    [Fact]
    public void PlayerResults_JoinOnClockInsteadOfLapNumber_AndExcludePitLap()
    {
        var raw = Session();
        var engine = new SessionAnalysisEngine();
        using var directory = new ResultsDirectory(Results);
        var session = engine.Prepare(raw, directory.Path);
        var comparison = engine.Compare(session);
        Assert.True(comparison.IsAvailable, comparison.Diagnostic);
        Assert.Equal(4, comparison.CurrentLap!.LapNumber);
        Assert.Equal(5, comparison.ReferenceLap!.LapNumber);
        Assert.Equal(83.5110, comparison.CurrentLap.LapTimeSeconds, 5);
        Assert.Equal(82.7029, comparison.ReferenceLap.LapTimeSeconds, 5);
        Assert.Equal(17, comparison.CurrentLap.Timing!.ResultLapNumber);
        Assert.Equal(0.8081, comparison.DeltaSeconds, 5);
        Assert.Equal([.6328, .4130, -.2377], comparison.Sectors.Select(s => Math.Round(s.DeltaSeconds, 4)));
        Assert.True(session.Laps.Last().Timing!.InPits);
        Assert.False(session.Laps.Last().IsValid);
        Assert.True(raw.Laps.Last().IsValid);
        Assert.Null(raw.Laps.First().Timing);
        Assert.Same(raw.Samples, session.Samples);
    }

    [Fact]
    public void AmbiguousOrUnrelatedResults_DoNotOverrideTransitions()
    {
        using var directory = new ResultsDirectory(Results, Results.Replace("83.5110", "83.5120"),
            Results.Replace("Test course", "Short"), Results.Replace(">GT<", ">Other<"), "<invalid");
        var engine = new SessionAnalysisEngine();
        var session = engine.Prepare(Session(), directory.Path);
        Assert.Equal(TimingSource.SectorTransitions, session.Laps[0].Timing!.Source);
        var comparison = engine.Compare(session, session.Laps[0], session.Laps[1]);
        Assert.InRange(comparison.Sectors[0].CurrentSeconds, 16.5, 16.9);
        Assert.Equal(session.Laps[0].LapTimeSeconds, comparison.Sectors.Sum(s => s.CurrentSeconds), 6);
        Assert.DoesNotContain(session.Laps, lap => lap.Timing?.InPits == true);
    }

    [Fact]
    public void MissingSectors_AreNotInventedFromEqualDistances()
    {
        var raw = Session();
        var comparison = new SessionAnalysisEngine().Compare(raw with
            { Samples = raw.Samples.Select(s => s with { CurrentSector = -1 }).ToArray() });
        Assert.True(comparison.IsAvailable);
        Assert.All(comparison.Sectors, s => Assert.Equal("--", s.DeltaText));
    }

    [Fact]
    public void ComparingInReverse_PreservesZonesAndReversesEveryDelta()
    {
        var engine = new SessionAnalysisEngine();
        var session = Session();
        var a = engine.Compare(session, session.Laps[0], session.Laps[1]);
        var b = engine.Compare(session, session.Laps[1], session.Laps[0]);
        Assert.Equal(2001, a.DeltaCurve.Count);
        Assert.Equal(a.DeltaSeconds, a.DeltaCurve[^1].DeltaSeconds, 8);
        Assert.Equal(a.DeltaSeconds, a.Intervals.Sum(x => x.DeltaSeconds), 7);
        foreach (var (point, other) in a.DeltaCurve.Zip(b.DeltaCurve))
        {
            Assert.Equal(point.DistanceMeters, other.DistanceMeters);
            Assert.Equal(point.DeltaSeconds, -other.DeltaSeconds, 8);
        }
        var corners = engine.AnalyzeCorners(session, a);
        var backwards = engine.AnalyzeCorners(session, b);
        Assert.Equal(2, corners.Count);
        Assert.Equal(corners.Count, backwards.Count);
        foreach (var (corner, reverse) in corners.Zip(backwards))
        {
            Assert.Equal(corner.StartDistanceMeters, reverse.StartDistanceMeters);
            Assert.Equal(corner.EndDistanceMeters, reverse.EndDistanceMeters);
            Assert.Equal(corner.DeltaSeconds!.Value, -reverse.DeltaSeconds!.Value, 8);
        }
        var first = corners[0];
        Assert.Equal(-10, first.BrakeStartMeters!.Value - first.ReferenceBrakeStartMeters!.Value, 3);
        Assert.Equal(8, first.ThrottleStartMeters!.Value - first.ReferenceThrottleStartMeters!.Value, 3);
        Assert.Null(corners[1].BrakeStartMeters);
        Assert.Null(corners[1].ThrottleStartMeters);
    }

    [Fact]
    public void GradualPedals_AreRecognizedOnce_AndTinySpikesAreSuppressed()
    {
        var levels = new[] { 0, .03, .043, .07, .91, .6, .035, .07, .01, .1, 0, 0 };
        var samples = Session().Samples.Take(levels.Length).Select((s, i) =>
            s with { SessionElapsedSeconds = i * .02, Throttle = levels[i], Brake = levels[i] }).ToArray();
        var events = new DrivingEventDetector().Detect(samples);
        Assert.Equal(.06, Assert.Single(events, x => x.Type == DrivingEventType.BrakeStarted).SessionElapsedSeconds, 6);
        Assert.Equal(.06, Assert.Single(events, x => x.Type == DrivingEventType.ThrottleStarted).SessionElapsedSeconds, 6);
        Assert.Equal(.91, Assert.Single(events, x => x.Type == DrivingEventType.PeakBrake).Value, 6);
    }

    [Fact]
    public void RepeatedScoringAnchors_PreserveMotionAndGaps()
    {
        var raw = Session();
        var stalled = raw.Samples.Where(s => s.LapNumber != 4 || s.LapDistanceMeters is < 801 or > 810)
            .Select(s => s with { LapDistanceMeters = Math.Floor(s.LapDistanceMeters / 2) * 2 }).ToArray();
        var c = new SessionAnalysisEngine().Compare(raw with { Samples = stalled }, raw.Laps[0], raw.Laps[1]);
        Assert.Equal(301, c.CurrentSeries!.Samples[301].LapDistanceMeters, 3);
        Assert.Equal(300, stalled[301].LapDistanceMeters);
        Assert.True(double.IsNaN(c.DeltaCurve[1610].DeltaSeconds));
        Assert.True(double.IsFinite(c.DeltaCurve[1700].DeltaSeconds));
    }

    private static TelemetrySession Session()
    {
        var laps = Enumerable.Range(0, 3).Select(i =>
            new LapRecord(1, i + 4, Times[i] + .01, Times[i + 1] - .01, Times[i + 1] - Times[i] - .02, true, true, 1001)).ToArray();
        var samples = laps.SelectMany(l => Enumerable.Range(0, 1001).Select(d =>
        {
            var time = l.StartedAtSeconds + l.LapTimeSeconds * d / 1000;
            var index = l.LapNumber - 4;
            return new TelemetrySample(1, d, Start.AddSeconds(time), time, l.LapNumber, d, new(d, 0, index),
                Orientation3D.Identity, default, default, 15 + Math.Min(20, Math.Abs(d - 370) / 2), 3, 4500,
                d < 220 || d >= (index == 0 ? 408 : 400) ? 1 : 0,
                d >= (index == 0 ? 250 : 260) && d < 350 ? .7 : 0,
                d >= 300 + 15 * index && d < 440 ? .2 : d is >= 640 and <= 730 ? -.13 : 0,
                0, 20, .5, false, false, new(0, 0, 0, 0, 0, 0, 0, 0), [], new(20, 30, 0, 0, default, 0),
                new(true, true, true, true, d, 0, 0), d < 200 ? 0 : d < 750 ? 1 : 2);
        })).ToArray();
        return new(1, new(1, Guid.NewGuid(), "Test course", "", "GT", "", "Q", Start, Start.AddHours(1),
            TelemetryDataSource.LmuSharedMemory, "test", null, null, true, "", null), samples, laps,
            new(1, "Test course", "", TrackGeometrySource.RuntimeReconstruction, null, "", [], ""), [], []);
    }

    private sealed class ResultsDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory().FullName;
        public ResultsDirectory(params string[] xml)
        {
            for (var i = 0; i < xml.Length; i++) File.WriteAllText(System.IO.Path.Combine(Path, $"{i}.xml"), xml[i]);
        }
        public void Dispose() => Directory.Delete(Path, true);
    }
}
