using ApexTrace.Core;
using ApexTrace.Track;

namespace ApexTrace.Track.Tests;

public sealed class TrackSourceTests
{
    [Fact]
    public void SpaManifest_IsReadWithoutOpeningProtectedMas()
    {
        const string root = @"D:\SteamLibrary\steamapps\common\Le Mans Ultimate\Installed\Locations\Spa_2023";
        Assert.True(Directory.Exists(root));
        var path = Directory.EnumerateFiles(root, "*.mft", SearchOption.AllDirectories)
            .OrderByDescending(file => Version.Parse(Path.GetFileName(Path.GetDirectoryName(file))!))
            .First();
        var manifest = LmuTrackManifestProbe.Probe(path);
        Assert.Equal("Spa_2023", manifest.ComponentName);
        Assert.Equal(Path.GetFileName(Path.GetDirectoryName(path)), manifest.Version);
        Assert.Equal("Studio 397", manifest.Author);
        Assert.True(manifest.ProtectedContent);
        Assert.Equal(4, manifest.MasFiles.Count);
    }

    [Fact]
    public void PartialRuntimeTrack_IsNeverMarkedAccurate()
    {
        var track = GpsTrackReconstructor.FromSamples("Spa", [Sample(0, 0), Sample(100, 1)], false);
        Assert.Equal(TrackGeometrySource.RuntimeReconstructionPartial, track.Source);
        Assert.Null(track.AccuracyEstimateMeters);
    }

    [Fact]
    public void Reconstruction_SelectsOneContinuousLapInsteadOfStitchingLaps()
    {
        var partial = Enumerable.Range(0, 20).Select(index => Sample(index * 2, index) with
        {
            LapNumber = 1,
            WorldPosition = new(index * 2, 0, index * 2)
        });
        var complete = Enumerable.Range(0, 60).Select(index => Sample(index * 2, 100 + index) with
        {
            LapNumber = 2,
            WorldPosition = new(1000 + index * 2, 0, 1000 + index * 2)
        });

        var track = GpsTrackReconstructor.FromSamples("Test", partial.Concat(complete).ToArray(), true);

        Assert.NotEmpty(track.CenterLine);
        Assert.All(track.CenterLine, point => Assert.True(point.X >= 1000));
    }

    [Fact]
    public void Reconstruction_DoesNotImportCurbsFromSpatiallyDistantCandidateLap()
    {
        var selectedLap = Enumerable.Range(0, 60).Select(index => Sample(index * 2, index) with
        {
            LapNumber = 1,
            SessionElapsedSeconds = index,
            WorldPosition = new(index * 2, 0, 0)
        });
        var distantLap = Enumerable.Range(0, 60).Select(index => Sample(index * 2, 100 + index * 2) with
        {
            LapNumber = 2,
            SessionElapsedSeconds = 100 + index * 2,
            WorldPosition = new(1000 + index * 2, 0, 1000),
            Wheels =
            [
                WheelSample.Empty with { SurfaceType = 5 },
                WheelSample.Empty,
                WheelSample.Empty,
                WheelSample.Empty
            ]
        });

        var track = GpsTrackReconstructor.FromSamples("Test", selectedLap.Concat(distantLap).ToArray(), true);

        Assert.NotEmpty(track.CenterLine);
        Assert.All(track.CenterLine, point => Assert.False(point.HasLeftCurb));
    }

    [Fact]
    public void Reconstruction_RejectsStationarySegmentWithBogusFullLapScoringCoverage()
    {
        var actualLap = Enumerable.Range(0, 101).Select(index => Sample(index * 10, index) with
        {
            LapNumber = 1,
            SessionElapsedSeconds = index,
            WorldPosition = new(index * 10, 0, 0)
        });
        var bogusTail = Enumerable.Range(0, 111).Select(index => Sample(index * 10, 200 + index) with
        {
            LapNumber = 2,
            SessionElapsedSeconds = 200 + index,
            WorldPosition = new(2000 + index * 0.01, 0, 0)
        });

        var track = GpsTrackReconstructor.FromSamples(
            "Test", actualLap.Concat(bogusTail).ToArray(), true);

        Assert.NotEmpty(track.CenterLine);
        Assert.True(track.CenterLine.Max(point => point.X) - track.CenterLine.Min(point => point.X) > 900);
        Assert.All(track.CenterLine, point => Assert.True(point.X < 1500));
    }

    [Fact]
    public void Reconstruction_NeverBuildsRoadAcrossAWorldPositionTeleport()
    {
        var before = Enumerable.Range(0, 30).Select(index => Sample(index * 10, index) with
        {
            WorldPosition = new(index * 10, 0, 0)
        });
        var after = Enumerable.Range(30, 30).Select(index => Sample(index * 10, index) with
        {
            WorldPosition = new(1000 + index * 10, 0, 0)
        });

        var track = GpsTrackReconstructor.FromSamples("Test", before.Concat(after).ToArray(), true);
        var maximumStep = track.CenterLine.Zip(track.CenterLine.Skip(1))
            .Select(pair => Math.Sqrt(
                Math.Pow(pair.Second.X - pair.First.X, 2)
                + Math.Pow(pair.Second.Y - pair.First.Y, 2)))
            .DefaultIfEmpty(0)
            .Max();

        Assert.NotEmpty(track.CenterLine);
        Assert.InRange(maximumStep, 0, 20);
    }

    [Fact]
    public void Reconstruction_FusesOnlySpatiallyCompatiblePartialLapsAtTheirEnds()
    {
        var latePartial = Enumerable.Range(10, 50).Select(index => Sample(index * 10, index) with
        {
            LapNumber = 1,
            WorldPosition = new(index * 10, 0, 0)
        });
        var earlyPartial = Enumerable.Range(0, 31).Select(index => Sample(index * 10, 100 + index) with
        {
            LapNumber = 2,
            WorldPosition = new(index * 10, 0, 0)
        });

        var track = GpsTrackReconstructor.FromSamples(
            "Test", latePartial.Concat(earlyPartial).ToArray(), true);

        Assert.NotEmpty(track.CenterLine);
        Assert.InRange(track.CenterLine[0].DistanceMeters, 0, 2);
        Assert.True(track.CenterLine[^1].DistanceMeters >= 588);
        Assert.All(track.CenterLine.Zip(track.CenterLine.Skip(1)), pair =>
            Assert.InRange(Math.Abs(pair.Second.X - pair.First.X), 0, 5));
    }

    [Fact]
    public void Reconstruction_StoresRoadReferenceInsteadOfThePlayersOffsetLine()
    {
        var samples = Enumerable.Range(0, 60).Select(index => Sample(index * 10, index) with
        {
            WorldPosition = new(index * 10, 0, -5),
            PathLateralMeters = 5,
            TrackEdgeMeters = 8
        }).ToArray();

        var track = GpsTrackReconstructor.FromSamples("Test", samples, true);

        Assert.NotEmpty(track.CenterLine);
        Assert.All(track.CenterLine.Skip(2).SkipLast(2), point =>
        {
            Assert.Equal(0, point.Y, 6);
            Assert.Equal(0, point.PathLateralMeters);
        });
    }

    [Fact]
    public void Reconstruction_ResamplesEveryLapBeforeBuildingLegacyMedianRoad()
    {
        static IEnumerable<TelemetrySample> Lap(int lap, int phase, double z, long sequenceOffset) =>
            Enumerable.Range(0, 24).Select(index => Sample(index * 10 + phase, sequenceOffset + index) with
            {
                LapNumber = lap,
                SessionElapsedSeconds = sequenceOffset + index,
                WorldPosition = new(index * 10 + phase, 0, z)
            });

        var samples = Lap(1, 0, 0, 0)
            .Concat(Lap(2, 1, 4, 100))
            .Concat(Lap(3, 2, 8, 200))
            .ToArray();

        var track = GpsTrackReconstructor.FromSamples("Test", samples, true);
        var point = track.CenterLine.MinBy(item => Math.Abs(item.DistanceMeters - 20));

        Assert.NotNull(point);
        Assert.Equal(-4, point.Y, 6);
        Assert.Null(track.AccuracyEstimateMeters);
        Assert.Contains("中位轨迹", track.Diagnostic);
        Assert.True(track.CenterLine.Count > 40);
    }

    [Fact]
    public void Reconstruction_DistanceDomainRoadNeverCarriesCrossLapTimeline()
    {
        var samples = Enumerable.Range(0, 60).Select(index => Sample(index * 10, index) with
        {
            SessionElapsedSeconds = index,
            WorldPosition = new(index * 10, 0, 0)
        }).ToArray();

        var track = GpsTrackReconstructor.FromSamples("Test", samples, true);

        Assert.NotEmpty(track.CenterLine);
        Assert.All(track.CenterLine, point => Assert.Equal(-1, point.TimeSeconds));
        Assert.Null(track.AccuracyEstimateMeters);
    }

    [Fact]
    public void BroadcastTrackMap_UsesLmuWorldCoordinatesAndMainLayoutOnly()
    {
        var waypoints = Enumerable.Range(0, 32)
            .Select(index =>
            {
                var angle = index * Math.PI * 2 / 32;
                return new LmuBroadcastTrackMapClient.Waypoint(
                    100 * Math.Cos(angle), 7 + index, 100 * Math.Sin(angle), 0);
            })
            .Append(new LmuBroadcastTrackMapClient.Waypoint(10_000, 0, 10_000, 1))
            .ToArray();

        var track = LmuBroadcastTrackMapClient.BuildTrack("Synthetic", waypoints);

        Assert.NotNull(track);
        Assert.Equal(TrackGeometrySource.OfficialGeometry, track.Source);
        Assert.Equal(32, track.CenterLine.Count);
        Assert.Equal(100, track.CenterLine[0].X, 6);
        Assert.Equal(0, track.CenterLine[0].Y, 6);
        Assert.Equal(7, track.CenterLine[0].ElevationMeters, 6);
        Assert.All(track.CenterLine, point => Assert.Equal(-1, point.TimeSeconds));
        Assert.DoesNotContain(track.CenterLine, point => point.X == 10_000);
    }

    [Fact]
    public void BroadcastTrackMap_RejectsClosedLoopThatDoesNotMatchScoringLapLength()
    {
        var waypoints = Enumerable.Range(0, 100)
            .Select(index => new LmuBroadcastTrackMapClient.Waypoint(
                500 * Math.Cos(index * Math.PI * 2 / 100), 0,
                500 * Math.Sin(index * Math.PI * 2 / 100), 0))
            .ToArray();

        Assert.NotNull(LmuBroadcastTrackMapClient.BuildTrack("Oval", waypoints, 3_140));
        Assert.Null(LmuBroadcastTrackMapClient.BuildTrack("Road course", waypoints, 5_700));
    }

    [Fact]
    public void BroadcastTrackMap_SplitsPitLaneAtUnrelatedSpatialJump()
    {
        var main = Enumerable.Range(0, 50).Select(index => new LmuBroadcastTrackMapClient.Waypoint(
            500 * Math.Cos(index * Math.PI * 2 / 50), 0,
            500 * Math.Sin(index * Math.PI * 2 / 50), 0));
        var firstPit = Enumerable.Range(0, 8).Select(index => new LmuBroadcastTrackMapClient.Waypoint(
            index * 5, 0, 20, 1));
        var secondPit = Enumerable.Range(0, 8).Select(index => new LmuBroadcastTrackMapClient.Waypoint(
            500 + index * 5, 0, 20, 1));

        var track = LmuBroadcastTrackMapClient.BuildTrack("Test", main.Concat(firstPit).Concat(secondPit).ToArray());

        Assert.NotNull(track);
        Assert.Equal(2, track.PitLanePaths.Count);
        Assert.All(track.PitLanePaths, section => Assert.Equal(8, section.Count));
    }

    [Fact]
    public void BroadcastFusion_ExpressesMeasuredEdgesRelativeToBroadcastCenter()
    {
        var official = new TrackDefinition(1, "Test", "broadcast", TrackGeometrySource.OfficialGeometry,
            null, "", Enumerable.Range(0, 6).Select(i => new TrackPoint(i * 10, i * 10, 0)).ToArray(), "");
        var observed = official with
        {
            CenterLine = Enumerable.Range(0, 6).Select(i => new TrackPoint(i * 10, i * 10, -4,
                LeftTrackEdgeMeters: 6, RightTrackEdgeMeters: 8, HasLeftCurb: true)).ToArray()
        };

        var fused = LmuBroadcastTrackMapClient.FuseObservedRoadDetails(official, observed);

        Assert.All(fused.CenterLine, point =>
        {
            Assert.Equal(10, point.LeftTrackEdgeMeters);
            Assert.Equal(4, point.RightTrackEdgeMeters);
            Assert.True(point.HasLeftCurb);
        });
    }

    [Fact]
    public void BroadcastFusion_DoesNotPaintParallelPitLaneAsRaceTrackEdge()
    {
        var official = new TrackDefinition(1, "Test", "broadcast", TrackGeometrySource.OfficialGeometry,
            null, "", Enumerable.Range(0, 6).Select(i => new TrackPoint(i * 10, i * 10, 0)).ToArray(), "");
        var pitLane = official with
        {
            CenterLine = Enumerable.Range(0, 6).Select(i => new TrackPoint(i * 10, i * 10, -16,
                LeftTrackEdgeMeters: 4, HasLeftCurb: true)).ToArray()
        };

        var fused = LmuBroadcastTrackMapClient.FuseObservedRoadDetails(official, pitLane);

        Assert.All(fused.CenterLine, point =>
        {
            Assert.Null(point.LeftTrackEdgeMeters);
            Assert.False(point.HasLeftCurb);
        });
    }

    [Fact]
    public void StoredOfficialGeometry_MustOverlapMeasuredPlayerWorldPath()
    {
        var road = Enumerable.Range(0, 60)
            .Select(index => new TrackPoint(index * 10, index * 10, 0))
            .ToArray();
        var track = new TrackDefinition(
            1, "Test", "official", TrackGeometrySource.OfficialGeometry, null, string.Empty, road, string.Empty);
        var aligned = Enumerable.Range(0, 60).Select(index => Sample(index * 10, index) with
        {
            WorldPosition = new(index * 10, 0, -5)
        }).ToArray();
        var mismatched = aligned.Select(sample => sample with
        {
            WorldPosition = sample.WorldPosition with { X = sample.WorldPosition.X + 5000 }
        }).ToArray();

        Assert.True(GpsTrackReconstructor.IsStoredGeometryCompatible(track, aligned));
        Assert.False(GpsTrackReconstructor.IsStoredGeometryCompatible(track, mismatched));
    }

    private static TelemetrySample Sample(double distance, long sequence) => new(
        1, sequence, DateTimeOffset.UtcNow, sequence, 1, distance, new(distance, 0, distance), Orientation3D.Identity,
        default, default, 0, 1, 0, 0, 0, 0, 0, 0, 0, false, false,
        new(0,0,0,0,0,0,0,0), [WheelSample.Empty, WheelSample.Empty, WheelSample.Empty, WheelSample.Empty],
        new(20,30,0,0,default,0), new(true,true,true,true,sequence,0,0));
}
