using ApexTrace.Analysis;
using ApexTrace.Core;
using ApexTrace.Track;

namespace ApexTrace.Storage.Tests;

[Trait("Category", "LocalSession")]
public sealed class SavedTelemetryTests
{
    private const string LongBeach = "LongBeach.apextrace";
    private const string Monza = "Monza.apextrace";
    private const string Daytona = "Daytona.apextrace";
    private const string Mixed = "Mixed.apextrace";
    private const string Laguna = "Laguna.apextrace";
    private const string Silverstone = "Silverstone.apextrace";
    private static string Sessions => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ApexTrace", "Sessions");
    private static string Results => Path.Combine(Environment.GetEnvironmentVariable("LMU_HOME")
        ?? @"D:\SteamLibrary\steamapps\common\Le Mans Ultimate", "UserData", "Log", "Results");

    private sealed class SavedFactAttribute : FactAttribute
    {
        public SavedFactAttribute(string file)
        {
            if (!File.Exists(LocalRecordings.Resolve(Sessions, file))) Skip = "Local ApexTrace replay not installed.";
            else if (file == LongBeach && !File.Exists(LocalRecordings.Resolve(Results, "LongBeach.xml")))
                Skip = "Matching LMU player results not installed.";
        }
    }

    [SavedFact(LongBeach)]
    public async Task LongBeach_OfficialClock_And_SymmetricComparison()
    {
        var original = await new ApexTracePackageService().OpenAsync(LocalRecordings.Resolve(Sessions, LongBeach));
        var engine = new SessionAnalysisEngine();
        var offline = engine.Prepare(original);
        Assert.InRange(offline.Laps[5].Timing!.Sector1Seconds!.Value, 26.77, 26.83);
        var session = engine.Prepare(original, Results);
        var c = engine.Compare(session);
        Assert.Equal(4, c.CurrentLap!.LapNumber);
        Assert.Equal(5, c.ReferenceLap!.LapNumber);
        Assert.Equal([3, 4, 5], session.Laps.Where(l => l.IsValid).Select(l => l.LapNumber));
        Assert.True(session.Laps[10].Timing!.InPits);
        Assert.Equal(83.5110, c.CurrentLap.LapTimeSeconds, 4);
        Assert.Equal(82.7029, c.ReferenceLap.LapTimeSeconds, 4);
        Assert.Equal([27.4351, 30.4431, 25.6328], c.Sectors.Select(s => s.CurrentSeconds));
        Assert.Equal([26.8023, 30.0301, 25.8705], c.Sectors.Select(s => s.ReferenceSeconds));
        Assert.Equal(.8081, c.DeltaSeconds, 5);
        Assert.Equal(c.DeltaSeconds, c.Intervals.Sum(i => i.DeltaSeconds), 7);
        var actions = c.ReferenceSeries!.Events;
        Assert.Equal(9, actions.Count(e => e.Type == DrivingEventType.BrakeStarted));
        Assert.Equal(9, actions.Count(e => e.Type == DrivingEventType.ThrottleStarted));

        var b = engine.Compare(session, c.ReferenceLap, c.CurrentLap);
        Assert.Equal(6376, c.DeltaCurve.Count);
        Assert.Contains(c.DeltaCurve, p => double.IsNaN(p.DeltaSeconds));
        Assert.Equal(c.DeltaCurve, b.DeltaCurve.Select(p => new DistanceDelta(p.DistanceMeters, -p.DeltaSeconds)));
        var forward = engine.AnalyzeCorners(session, c);
        var reverse = engine.AnalyzeCorners(session, b);
        Assert.NotEmpty(forward);
        Assert.Equal(forward.Count, reverse.Count);
        foreach (var (left, right) in forward.Zip(reverse))
        {
            Assert.Equal(left.StartDistanceMeters, right.StartDistanceMeters);
            Assert.Equal(left.EndDistanceMeters, right.EndDistanceMeters);
            Assert.Equal(left.DeltaSeconds, -right.DeltaSeconds);
            Assert.Equal(left.ReferenceBrakeStartMeters, right.BrakeStartMeters);
            Assert.Equal(left.ReferenceThrottleStartMeters, right.ThrottleStartMeters);
            Assert.False(Math.Abs((left.ThrottleStartMeters - left.ReferenceThrottleStartMeters) ?? 0) > 100);
        }
        var aligned = TrackTimingLine.Align(session.Track, session.Samples, session.Laps);
        var line = Assert.Single(aligned.CenterLine, p => p.IsTimingLine);
        Assert.InRange(line.X, 129, 135);
        Assert.InRange(line.Y, -56, -49);
        Assert.Equal(2, aligned.PitLanePaths.Count);
        Assert.DoesNotContain(original.Track.CenterLine, p => p.IsTimingLine);
        var (map, road) = Reconstruct(session);
        Assert.Equal(TrackGeometrySource.OfficialGeometry, map.Source);
        var mesh = Assert.Single(RoadMeshBuilder.Build(road, road[0].Surface!.AllowClosure));
        var timing = Assert.Single(mesh, p => p.IsTimingLine);
        Assert.Equal(line.X, timing.X, 7);
        Assert.Equal(line.Y, timing.Y, 7);
        Assert.InRange(timing.RightWidthMeters, 2, 7);
        Assert.Null(RoadSurfaceSummary.Measure(road).HoldoutP95Meters);
    }

    [SavedFact(Daytona)]
    public async Task Daytona_RoadLayout_HasBothBankedOvalAndLowBankInfield()
    {
        var (map, road) = Reconstruct(await Load(Daytona));
        Assert.Equal(TrackGeometrySource.OfficialGeometry, map.Source);
        var summary = RoadSurfaceSummary.Measure(road);
        Assert.InRange(summary.BankCoverage, 0.6, 1);
        Assert.InRange(summary.HoldoutP95Meters!.Value, 0, 0.06);
        var mesh = Assert.Single(RoadMeshBuilder.Build(road, road[0].Surface!.AllowClosure));
        Assert.Equal(mesh[0].X, mesh[^1].X);
        Assert.Equal(mesh[0].Y, mesh[^1].Y);
        Assert.True(mesh.Count(s => s.BankSlope > 0.5) > 100);
        Assert.True(mesh.Count(s => Math.Abs(s.BankSlope) < 0.05) > 100);
        Assert.InRange(mesh.Max(s => Math.Atan(s.BankSlope) * 180 / Math.PI), 28, 34);
    }

    [SavedFact(Laguna)]
    public async Task Laguna_RetainsTheCrestAndDescentOnAnEstimatedRoute()
    {
        var (map, road) = Reconstruct(await Load(Laguna));
        Assert.Equal(TrackGeometrySource.RuntimeReconstruction, map.Source);
        var mesh = Assert.Single(RoadMeshBuilder.Build(road, road[0].Surface!.AllowClosure));
        Assert.InRange(mesh.Max(s => s.ElevationMeters) - mesh.Min(s => s.ElevationMeters), 53, 57);
        Assert.Contains(road, p => p.DistanceMeters is > 2400 and < 2550 && p.Surface!.Grade < -0.14);
        Assert.InRange(RoadSurfaceSummary.Measure(road).BankCoverage, 0.70, 1);
    }

    [SavedFact(Mixed)]
    public async Task GarageNameChange_DoesNotReassignSebringLapsToDaytona()
    {
        var session = await Load(Mixed);
        var (map, _) = Reconstruct(session);
        Assert.Equal("Sebring International Raceway", map.Name);
        Assert.Equal(TrackGeometrySource.OfficialGeometry, map.Source);
        Assert.StartsWith("Daytona", session.Metadata.TrackName);
        Assert.Contains(session.Metadata.TrackName, map.Diagnostic);
    }

    [SavedFact(Silverstone)]
    public async Task OldSilverstone_DoesNotInventMeasuredEdges()
    {
        var (_, road) = Reconstruct(await Load(Silverstone));
        var summary = RoadSurfaceSummary.Measure(road);
        Assert.Equal(0, summary.LeftCoverage);
        Assert.Equal(0, summary.RightCoverage);
        Assert.True(road.Count > 2000);
        Assert.All(road, p => Assert.True(p.Surface!.LeftWidthMeters > 0 && p.Surface.RightWidthMeters > 0));
    }

    private static async Task<TelemetrySession> Load(string file) =>
        new SessionAnalysisEngine().Prepare(await new ApexTracePackageService().OpenAsync(LocalRecordings.Resolve(Sessions, file)), Results);

    private static (TrackDefinition, IReadOnlyList<TrackPoint>) Reconstruct(TelemetrySession session)
    {
        var basis = RoadSurfaceReconstructor.Resolve(session);
        return (basis, RoadSurfaceReconstructor.Build(basis, session.Samples, session.Laps));
    }

    [SavedFact(Monza)]
    public async Task Monza_ResetFragment_IsNotALap()
    {
        var raw = await new ApexTracePackageService().OpenAsync(LocalRecordings.Resolve(Sessions, Monza));
        var laps = SessionAnalysisEngine.ResolveLaps(raw, Results);
        var segment = Assert.Single(laps, l => l.LapNumber == 4 && l.LapTimeSeconds < 12);
        Assert.False(segment.IsComplete);
        Assert.False(segment.IsValid);
        Assert.Contains(laps, l => l.IsValid && l.Stint == 2 && l.LapNumber == 1);
        Assert.Contains(laps, l => l.Stint == 2 && l.LapNumber == 4 && l.Timing?.Unscored == true);
    }
}
