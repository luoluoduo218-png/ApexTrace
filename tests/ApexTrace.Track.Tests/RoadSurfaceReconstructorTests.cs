using ApexTrace.Core;
using System.Text.Json;

namespace ApexTrace.Track.Tests;

public sealed class RoadSurfaceReconstructorTests
{
    [Fact]
    public void LayoutMatching_RequiresIndependentLapsDirectionAndHeight()
    {
        const int count = 128;
        const double radius = 90;
        double angle = Math.Tau / count;
        var ring = Enumerable.Range(0, count).Select(i => new TrackPoint(
            i * radius * angle, radius * Math.Cos(i * angle), radius * Math.Sin(i * angle), 0)).ToArray();
        var map = Straight() with { CenterLine = ring };
        var (original, records) = Run([0, 0], 0);
        var laps = records.Select(r => r with { SampleCount = count }).ToArray();
        var driven = laps.SelectMany(l => ring.Select((p, i) => original[0] with
        {
            LapNumber = l.LapNumber, LapDistanceMeters = p.DistanceMeters, WorldPosition = new(p.X, 0.3, -p.Y),
            SessionElapsedSeconds = l.StartedAtSeconds + i * 4.0 / count
        })).ToArray();
        Assert.True(LayoutRegistration.Matches(map, "Wrong garage", driven, laps));
        Assert.False(LayoutRegistration.Matches(map, "Wrong garage", driven, [laps[0], laps[0]]));
        Assert.False(LayoutRegistration.Matches(map with { CenterLine = ring.Reverse().ToArray() },
            map.Name, driven, laps));
        Assert.False(LayoutRegistration.Matches(map with
        {
            CenterLine = ring.Select(p => p with { ElevationMeters = 17 }).ToArray()
        }, map.Name, driven, laps));
    }

    [Fact]
    public void MissingEdgeChannelsNeverPromoteLegacyDisplayOrPitWidths()
    {
        var (samples, laps) = Run([-1, 0, 1], 0.04);
        var t = Straight();
        var road = t.CenterLine.Select(p => p with { LeftTrackEdgeMeters = 10, RightTrackEdgeMeters = 18 }).ToArray();
        var missing = samples.Select(s => s with { PathLateralMeters = null, TrackEdgeMeters = null }).ToArray();
        foreach (var source in new[] { TrackGeometrySource.OfficialGeometry, TrackGeometrySource.RuntimeReconstruction })
        {
            var result = RoadSurfaceReconstructor.Build(t with { CenterLine = road, Source = source }, missing, laps);
            Assert.All(result, p =>
            {
                Assert.False(p.Surface!.LeftMeasured || p.Surface.RightMeasured);
                Assert.Null(p.LeftTrackEdgeMeters);
                Assert.Null(p.RightTrackEdgeMeters);
            });
        }
        var aiw = RoadSurfaceReconstructor.Build(t with
        {
            CenterLine = road, Source = TrackGeometrySource.OfficialAiw
        }, missing, laps);
        Assert.Equal(10, aiw[15].LeftTrackEdgeMeters);
        Assert.Equal(18, aiw[15].RightTrackEdgeMeters);
    }

    [Fact]
    public void FrozenScoringPacketsDoNotMeasureEveryEdgePassedByTheVehicle()
    {
        var (samples, laps) = Run([-1], 0);
        var frozen = samples.Select(s => s with { LapDistanceMeters = 0 }).ToArray();
        var fitted = RoadSurfaceReconstructor.Build(Straight(), frozen, laps);
        Assert.True(fitted[0].Surface!.LeftMeasured);
        Assert.False(fitted[20].Surface!.LeftMeasured);
        Assert.Null(fitted[20].LeftTrackEdgeMeters);
    }

    [Fact]
    public void MissingTelemetryWithinAScoringPeriodDoesNotProduceACrossing()
    {
        var (samples, laps) = Run([-1, 1, 3], 0.2);
        // At 50 m/s this 160 ms hole is only 8 m, below the spatial cutoff.
        var gap = samples.Where(s => s.LapDistanceMeters is < 98 or > 102).ToArray();
        var result = RoadSurfaceReconstructor.Build(Straight(), gap, laps);
        var s = result[20].Surface!;
        Assert.Equal(0, s.LapCount);
        Assert.False(s.LeftMeasured || s.RightMeasured);
        Assert.Null(s.BankSlope);
        Assert.NotNull(result[19].Surface!.BankSlope);
        Assert.NotNull(result[21].Surface!.BankSlope);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ScoringLateralAndEdgeAreLocatedAtTheWorldCrossing(bool scoringPosition, bool switchSide)
    {
        var (samples, laps) = Run([0], 0);
        var held = samples.Select(s =>
        {
            // Telemetry at 25 Hz, scoring at 5 Hz. When the scoring packet
            // supplies its own world position it is one telemetry tick older.
            double Lateral(double x) => Math.Clamp((x - (switchSide ? 45 : 40)) * 0.08 + (switchSide ? 0 : 1), -3, 3);
            double x = s.WorldPosition.X;
            double packet = Math.Max(0, Math.Floor(x / 10) * 10 - (scoringPosition ? 2 : 0));
            return s with
            {
                LapDistanceMeters = packet, WorldPosition = s.WorldPosition with { Z = -Lateral(x) },
                PathLateralMeters = Lateral(packet), TrackEdgeMeters = Lateral(packet) < 0 ? -5 : 7 + packet * 0.01,
                Scoring = scoringPosition ? new(1, s.SessionElapsedSeconds, 80, 200, false, null, null, null, null,
                    new(packet, 10.25, -Lateral(packet))) : null
            };
        }).ToArray();
        var result = RoadSurfaceReconstructor.Build(Straight(), held, laps);
        var p = result[9];
        Assert.Equal(45, p.X);
        if (switchSide)
        {
            Assert.Equal(5, p.LeftTrackEdgeMeters!.Value, 6);
            Assert.Null(p.RightTrackEdgeMeters);
        }
        else
        {
            Assert.Null(p.LeftTrackEdgeMeters);
            Assert.Equal(7.45, p.RightTrackEdgeMeters!.Value, 6);
        }
    }

    [Fact]
    public void StalePitExitWidthsCannotWidenAnUnobservedMainStraight()
    {
        var t = Straight();
        var road = t.CenterLine.ToArray();
        road[20] = road[20] with { RightTrackEdgeMeters = 19 };
        var (samples, laps) = Run([-2, -1, 1, 3.5, 4.2], 0.1);
        var gap = samples.Where(s => s.LapDistanceMeters is < 95 or > 105).ToArray();
        var fitted = RoadSurfaceReconstructor.Build(t with { CenterLine = road }, gap, laps);
        Assert.False(fitted[20].Surface!.RightMeasured);
        Assert.Null(fitted[20].Surface!.BankSlope);
        Assert.Equal(7, fitted[20].Surface!.RightWidthMeters, 7);
        Assert.Equal(19, road[20].RightTrackEdgeMeters);
    }

    [Theory]
    [InlineData(0.60)]
    [InlineData(-0.14)]
    public void Crossings_SeparateGradeBankRideAndOffsetFromTheBroadcastLine(double bank)
    {
        var route = Straight();
        var (samples, laps) = Run([-2, -1, 1, 3.5, 4.2], bank);
        var road = RoadSurfaceReconstructor.Build(route, samples, laps);
        var cross = road[20].Surface!;
        Assert.Equal(0.04, cross.Grade!.Value, 8);
        Assert.Equal(bank, cross.BankSlope!.Value, 8);
        Assert.Equal(bank, cross.DisplayBankSlope!.Value, 8);
        Assert.Equal(3, cross.LeftWidthMeters, 8);
        Assert.Equal(7, cross.RightWidthMeters, 8);
        Assert.True(cross.LeftMeasured && cross.RightMeasured);
        Assert.Equal(6.2, cross.LateralSpanMeters, 8);
        Assert.Equal(5, cross.LapCount);
        Assert.Equal(0, cross.HoldoutErrorMeters!.Value, 8);
        Assert.Equal(0, cross.ResidualMeters!.Value, 8);
        Assert.Equal(route.CenterLine.Select(p => p.X), road.Select(p => p.X));
        Assert.Equal(route.CenterLine.Select(p => p.DistanceMeters), road.Select(p => p.DistanceMeters));
        Assert.All(route.CenterLine, p => Assert.Null(p.Surface));
        Assert.Equal(105, Assert.Single(road, p => p.IsTimingLine).X);
        Assert.DoesNotContain("Surface", JsonSerializer.Serialize(road[20]));
        Assert.DoesNotContain("Attitude", JsonSerializer.Serialize(TrackPoint.FromSample(samples[0])));

        var lookup = new RoadSurfaceIndex(road);
        var expected = 10 + 103 * 0.04 + bank * 2;
        Assert.True(lookup.TrySample(103, 2, expected + 0.3, out var hit));
        Assert.Equal(expected, hit.ElevationMeters, 7);
        Assert.Equal(1, hit.ForwardX, 7);
        Assert.Equal(2, hit.LateralMeters, 7);
        Assert.False(lookup.TrySample(103, 9, expected, out _));
        Assert.False(lookup.TrySample(103, 2, expected + 6, out _));
    }

    [Fact]
    public void Crossing_HoldsOutTheFinalLapAndRejectsUnrepresentativeHeights()
    {
        var (samples, laps) = Run([-2, -1, 0.3, 1.1, 2.4, 4], 0.22);
        var bad = samples.Select(s => s.LapNumber == 6 ? s with
        {
            WorldPosition = s.WorldPosition with { Y = s.WorldPosition.Y + 0.5 }
        } : s).ToArray();
        var section = RoadSurfaceReconstructor.Build(Straight(), bad, laps)[16].Surface!;
        Assert.Equal(0.22, section.BankSlope!.Value, 8);
        Assert.Equal(0.5, section.HoldoutErrorMeters!.Value, 8);
    }

    [Fact]
    public void LackOfLateralLeverageDoesNotBecomeEvidenceForAFlatSurface()
    {
        foreach (double[] offsets in new double[][] { [0], [-1.5, 2], [1.2, 1.5, 1.6, 1.7] })
        {
            var (samples, laps) = Run(offsets, 0.50);
            var road = RoadSurfaceReconstructor.Build(Straight(), samples, [.. laps, .. laps]);
            Assert.Equal(0, RoadSurfaceSummary.Measure(road).BankCoverage);
            Assert.Equal(offsets.Length, road[10].Surface!.LapCount);
            Assert.Null(road[10].Surface!.BankSlope);
            Assert.Null(road[10].Surface!.HoldoutErrorMeters);
            Assert.Equal(0, road[10].Surface!.DisplayBankSlope);
        }
    }

    [Fact]
    public void LowQualityPitCurbAndUnloadedWheelsDoNotContributeToBank()
    {
        var (samples, laps) = Run([-2, -1, 0, 1, 2, 3, 4, 5], 0.19);
        var filtered = samples.Select(s => s.LapNumber switch
        {
            3 => s with { Quality = s.Quality with { IsConsistentSnapshot = false } },
            4 => s with { Wheels = [s.Wheels[0] with { SurfaceType = 5 }, .. s.Wheels[1..]] },
            5 => s with { Wheels = [WheelSample.Empty, WheelSample.Empty, WheelSample.Empty, s.Wheels[3]] },
            6 => s with { Quality = s.Quality with { HasElevation = false } },
            7 => s with { Quality = s.Quality with { IsPlayerResolved = false } },
            _ => s
        }).ToArray();
        laps[^1] = laps[^1] with { Timing = new(TimingSource.ResultXml, 640, null, null, null, InPits: true) };
        var road = RoadSurfaceReconstructor.Build(Straight(), filtered, laps);
        Assert.Equal(2, road[7].Surface!.LapCount);
        Assert.True(road[7].HasLeftCurb);
        Assert.Null(road[7].Surface!.BankSlope);
    }

    [Fact]
    public void LegacyRoute_PreservesMissingHeightEdgesAndBreaks()
    {
        var t = Straight();
        var fragment = t with
        {
            Source = TrackGeometrySource.RuntimeReconstructionPartial,
            CenterLine = [.. t.CenterLine.Take(10), .. t.CenterLine.Skip(21)]
        };
        var road = RoadSurfaceReconstructor.Build(fragment, [], []);
        Assert.All(road, p =>
        {
            Assert.False(p.Surface!.HasElevation || p.Surface.AllowClosure);
            Assert.Null(p.Surface.Grade);
            Assert.False(p.Surface.LeftMeasured || p.Surface.RightMeasured);
        });
        Assert.True(road[10].Surface!.BreakBefore);
        Assert.Equal(1, RoadSurfaceSummary.Measure(road).GapCount);
        Assert.Equal(2, RoadMeshBuilder.Build(road, false).Count);
        Assert.False(new RoadSurfaceIndex(road).TrySample(70, 0, 12.8, out _));
    }

    [Fact]
    public void AParallelPitLaneIsNotAdditionalLateralSupport()
    {
        var t = Straight();
        var (samples, laps) = Run([-1.5, -0.4, 5], 0.02);
        var route = t with { PitLanePaths = [t.CenterLine.Select(p => p with { Y = 5 }).ToArray()] };
        var points = RoadSurfaceReconstructor.Build(route, samples, laps);
        Assert.Equal(2, points[20].Surface!.LapCount);
        Assert.Null(points[20].Surface!.BankSlope);
    }

    [Fact]
    public void CoverageUsesSegmentLengthAndExcludesTheGapFromDenominator()
    {
        var full = new RoadCrossSection(5, 5, 0.01, 0.02, true, true);
        var partial = full with { BankSlope = null, RightMeasured = false };
        var points = new[]
        {
            new TrackPoint(0, 0, 0) { Surface = full },
            new TrackPoint(1, 1, 0) { Surface = full },
            new TrackPoint(10, 10, 0) { Surface = partial },
            new TrackPoint(120, 120, 0) { Surface = partial with { BreakBefore = true } }
        };
        var result = RoadSurfaceSummary.Measure(points);
        Assert.Equal(0.1, result.RightCoverage);
        Assert.Equal(0.1, result.BankCoverage);
        Assert.Equal(1, result.LeftCoverage);
        Assert.Equal(1, result.GapCount);
    }

    private static TrackDefinition Straight() => new(1, "Fixture", "1", TrackGeometrySource.OfficialGeometry,
        null, "hash", Enumerable.Range(0, 41).Select(i => new TrackPoint(300 + i * 5, i * 5, 0, 10 + i * 0.2)
        { IsTimingLine = i == 21 }).ToArray(), "");

    private static (TelemetrySample[], LapRecord[]) Run(double[] offsets, double bank)
    {
        var records = new List<LapRecord>();
        var samples = new List<TelemetrySample>();
        for (int i = 0; i < offsets.Length; i++)
        {
            int lap = i + 1;
            var lateral = offsets[i];
            var ride = 0.03 + i * 0.007;
            var wheel = WheelSample.Empty with { RideHeightMeters = ride, SuspensionForceNewtons = 1200 };
            records.Add(new(1, lap, lap * 80, lap * 80 + 4, 4, true, true, 101));
            for (int j = 0; j <= 100; j++)
            {
                var x = j * 2;
                samples.Add(new(1, samples.Count, DateTimeOffset.UnixEpoch, lap * 80 + j * 0.04, lap, x,
                    new(x, 10.25 + 0.04 * x + bank * lateral + ride, -lateral), Orientation3D.Identity,
                    default, default, 50, 3, 5000, 1, 0, 0, 0, 0, 0, false, false, new(0, 0, 0, 0, 0, 0, 0, 0),
                    [wheel, wheel, wheel, wheel], new(20, 20, 0, 0, default, 0),
                    new(true, true, true, true, samples.Count, 0, 0),
                    PathLateralMeters: lateral - 2, TrackEdgeMeters: lateral < 2 ? -5 : 5));
            }
        }
        return (samples.ToArray(), records.ToArray());
    }
}
