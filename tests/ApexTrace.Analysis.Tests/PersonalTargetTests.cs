using ApexTrace.Core;

namespace ApexTrace.Analysis.Tests;

public sealed class PersonalTargetTests
{
    [Fact]
    public void CombinesComplementaryTurnsWithExplicitConservativeTransitionsAndOneTimingLineOwner()
    {
        var session = Drive();
        var target = PersonalTarget.Build(session);
        Assert.True(target.IsComposite, target.Diagnostic);
        Assert.Equal(PersonalTargetKind.Composite, target.Kind);
        Assert.Equal(session.Laps[0], target.AnchorLap);
        Assert.Equal(2, target.Laps.Count);
        Assert.Equal(5, target.Segments.Count);
        Assert.False(target.HasGaps);
        Assert.Equal(new[] { 2, 1, 2 }, target.Segments.Where(s => !s.IsTransition).Select(s => s.Lap.LapNumber));
        Assert.Equal(target.Points[0].X, target.Points[^1].X, 6);
        Assert.Equal(target.Points[0].Y, target.Points[^1].Y, 6);
        Assert.Equal(1200, target.LengthMeters);
        Assert.Equal(0, target.MapProgress(0));
        Assert.Equal(1, target.MapProgress(1200));
        Assert.Equal(target.LapSeconds, target.Segments.Sum(s => s.DurationSeconds), 7);
        Assert.True(target.LapSeconds < target.AnchorLap!.LapTimeSeconds - .12);
        Assert.Contains("估算", target.Diagnostic);
        double end = 0;
        foreach (var s in target.Segments)
        {
            Assert.Equal(end, s.StartMeters);
            Assert.Equal(target.TimeAt(end), s.StartSeconds, 6);
            Assert.Equal(target.TimeAt(s.EndMeters), s.EndSeconds, 6);
            end = s.EndMeters;
            double Measured(LapRecord lap)
            {
                var raw = SessionAnalysisEngine.AlignLap(session, lap);
                return raw.TimeAt(s.EndMeters) - raw.TimeAt(s.StartMeters);
            }
            if (s.BlendTo is { } next)
            {
                Assert.NotEqual(s.Lap, next);
                Assert.Equal(60, s.EndMeters - s.StartMeters);
                Assert.True(s.StartMeters is >= 80 and <= 320 or >= 600 and <= 920);
                Assert.True(s.DurationSeconds >= Math.Max(Measured(s.Lap), Measured(next)) - 1e-8);
                var blend = target.Points.Where(p => p.DistanceMeters >= s.StartMeters && p.DistanceMeters <= s.EndMeters).ToArray();
                Assert.True(Math.Abs(blend[0].Y - blend[1].Y) < .001);
                Assert.True(Math.Abs(blend[^1].Y - blend[^2].Y) < .001);
                Assert.Equal(.2, Math.Abs(blend[0].Y - blend[blend.Length / 2].Y), 6);
            }
            else
            {
                Assert.True(s.EndMeters - s.StartMeters >= 80);
                Assert.Equal(Measured(s.Lap), s.DurationSeconds, 7);
            }
        }
        foreach (var (a, b) in target.Points.Zip(target.Points.Skip(1)))
        {
            Assert.True(a.TimeSeconds < b.TimeSeconds && a.DistanceMeters < b.DistanceMeters);
            var mid = (a.DistanceMeters + b.DistanceMeters) / 2;
            Assert.Equal((a.TimeSeconds + b.TimeSeconds) / 2, target.TimeAt(mid), 7);
            Assert.InRange(double.Hypot(a.X - b.X, a.Y - b.Y) / (b.TimeSeconds - a.TimeSeconds), 18, 29);
        }
    }

    [Fact]
    public void IndicativeWidthsCannotStandInForMeasuredEdgesButRegisteredSurveyCan()
    {
        var s = Drive();
        TrackPoint[] Surface(RoadCrossSection section) =>
            s.Track.CenterLine.Select(p => p with { Surface = section }).ToArray();
        var approximate = new RoadCrossSection(6, 6);
        var fallback = PersonalTarget.Build(s, road: Surface(approximate));
        Assert.False(fallback.IsComposite);
        Assert.Contains("边界", fallback.Diagnostic);
        var survey = PersonalTarget.Build(s, road: Surface(approximate with { ExternalGeometry = true }));
        Assert.True(survey.IsComposite, survey.Diagnostic);
    }

    [Fact]
    public void InteriorPositionFailureKeepsTheRealClockButBlocksGapInterpolation()
    {
        var s = Drive();
        var lap = s.Laps[0];
        s = s with
        {
            Samples = s.Samples.Where(x => x.LapNumber == 1).Select(x => x.LapDistanceMeters == 100
                ? x with { Quality = x.Quality with { IsWorldPositionValid = false } } : x).ToArray(),
            Laps = [lap]
        };
        var target = PersonalTarget.Build(s);
        Assert.Equal(PersonalTargetKind.SingleLap, target.Kind);
        Assert.Equal(lap.LapTimeSeconds, target.LapSeconds);
        Assert.True(target.GapBefore(100));
        Assert.True(double.IsNaN(target.MapProgress(100)));
        Assert.DoesNotContain(target.Points, p => p.DistanceMeters == 100);
        var direct = SessionAnalysisEngine.AlignLap(s, lap);
        foreach (double d in new[] { 0, 20.5, 275.25, 900, 1200 })
            Assert.Equal(direct.TimeAt(d), target.TimeAt(d), 7);
    }

    [Fact]
    public void VerifiedSparseReplayRemainsMeasured()
    {
        var s = Drive();
        var samples = s.Samples.Where(p => p.LapNumber == 1 && p.LapDistanceMeters % 10 == 0).ToArray();
        var target = PersonalTarget.Build(s with
        {
            Samples = samples,
            Laps = [s.Laps[0] with { SampleCount = samples.Length }]
        });
        Assert.Equal(PersonalTargetKind.SingleLap, target.Kind);
        Assert.Equal(samples.Length, target.Points.Count);
        Assert.Equal(s.Laps[0].LapTimeSeconds, target.LapSeconds);
        Assert.False(target.HasGaps);
    }

    [Fact]
    public void BrokenStartFinishSeamNeverClosesAComposite()
    {
        var s = Drive();
        s = s with
        {
            Samples = s.Samples.Select(x => x.LapDistanceMeters > 1160
                ? x with { WorldPosition = x.WorldPosition with
                    { Z = x.WorldPosition.Z + (x.LapDistanceMeters - 1160) * .03 } } : x).ToArray()
        };
        var target = PersonalTarget.Build(s);
        Assert.Equal(PersonalTargetKind.Comparable, target.Kind);
        Assert.Contains("过线", target.Diagnostic);
    }

    [Fact]
    public void RetainsMeasuredReferenceWhenNoMeaningfulImprovementRemains()
    {
        var target = PersonalTarget.Build(Drive(advantage: .05));
        Assert.Equal(PersonalTargetKind.Comparable, target.Kind);
        Assert.Equal(target.AnchorLap!.LapTimeSeconds, target.LapSeconds);
        Assert.Equal(target.AnchorLap, Assert.Single(target.Segments).Lap);
        Assert.Contains("明显改善", target.Diagnostic);
    }

    [Theory]
    [InlineData("steering")]
    [InlineData("brake")]
    [InlineData("height")]
    [InlineData("direction")]
    [InlineData("lateral")]
    [InlineData("scoring lag")]
    [InlineData("speed")]
    [InlineData("missing elevation")]
    [InlineData("no edges")]
    [InlineData("left unknown")]
    [InlineData("reversed road")]
    [InlineData("no clearance")]
    [InlineData("discontinuous road")]
    [InlineData("teleport")]
    public void DoesNotSpliceWhenTheOnlyUsefulJoinIsUntrustworthy(string reason)
    {
        var session = Drive();
        var road = session.Track.CenterLine;
        if (reason == "reversed road") road = road.Reverse().ToArray();
        else if (reason == "no edges") road = [];
        else road = road.Select(p => p with
        {
            Surface = reason switch
            {
                "left unknown" => p.Surface! with { LeftMeasured = false },
                "no clearance" => p.Surface! with { RightWidthMeters = 1.4 },
                "discontinuous road" => p.Surface! with { BreakBefore = p.DistanceMeters % 30 == 0 },
                _ => p.Surface
            }
        }).ToArray();

        session = session with
        {
            Samples = session.Samples.Select(s => s.LapNumber == 2 && s.LapDistanceMeters < 400 ? reason switch
            {
                "steering" => s with { Steering = .08 },
                "brake" => s with { Brake = .03 },
                "height" => s with { WorldPosition = s.WorldPosition with { Y = .8 } },
                "direction" => s with { WorldPosition = s.WorldPosition with { Z = .45 * Math.Sin(s.LapDistanceMeters * .25) } },
                "lateral" => s with { WorldPosition = s.WorldPosition with { Z = -1.6 } },
                "scoring lag" => s with { WorldPosition = s.WorldPosition with { X = s.LapDistanceMeters + 2 } },
                "speed" => s with { SpeedMetersPerSecond = 30.5 },
                "missing elevation" => s with { Quality = s.Quality with { HasElevation = false } },
                "teleport" when s.LapDistanceMeters == 200 => s with { WorldPosition = new(240, 0, 50) },
                _ => s
            } : s).ToArray()
        };
        var target = PersonalTarget.Build(session, road: road);
        Assert.True(target.Available, target.Diagnostic);
        Assert.False(target.IsComposite);
        Assert.Equal(session.Laps[0], Assert.Single(target.Segments).Lap);
        Assert.Equal(session.Laps[0].LapTimeSeconds, target.LapSeconds);
    }

    [Fact]
    public void GapsAreReportedAndNeverConsumedByTheSolver()
    {
        var s = Drive();
        // The fastest lap loses samples inside its faster turn.
        var missing = s with
        {
            Samples = s.Samples.Where(x => x.LapNumber != 1 || x.LapDistanceMeters is < 496 or > 504).ToArray(),
            Laps = [s.Laps[0] with { SampleCount = 1192 }, s.Laps[1]]
        };
        var target = PersonalTarget.Build(missing);
        Assert.True(target.Available);
        Assert.False(target.IsComposite);
        Assert.True(target.HasGaps);
        int i = Assert.Single(Enumerable.Range(0, target.Points.Count), target.GapBefore);
        Assert.Equal(505, target.Points[i].DistanceMeters);
        Assert.True(double.IsNaN(target.TimeAt(500)));
        Assert.True(double.IsNaN(target.MapProgress(497)));
        Assert.True(double.IsFinite(target.TimeAt(495)));
        Assert.True(double.IsFinite(target.TimeAt(505)));
        Assert.Contains("缺口", target.Diagnostic);
        Assert.False(target.GapBefore(-1));
        Assert.False(target.GapBefore(target.Points.Count));
    }

    [Fact]
    public void GapInAnUnusedDonorSectionDoesNotDiscardOtherValidSections()
    {
        var s = Drive();
        s = s with
        {
            Samples = s.Samples.Where(x => x.LapNumber != 2 || x.LapDistanceMeters is < 496 or > 504).ToArray(),
            Laps = [s.Laps[0], s.Laps[1] with { SampleCount = 1192 }]
        };
        var target = PersonalTarget.Build(s);
        Assert.True(target.IsComposite, target.Diagnostic);
        Assert.False(target.HasGaps);
        Assert.Equal(1, Assert.Single(target.Segments, x => x.StartMeters <= 500 && x.EndMeters > 500).Lap.LapNumber);
    }

    [Theory]
    [InlineData("fuel")]
    [InlineData("compound")]
    [InlineData("control")]
    [InlineData("grip")]
    [InlineData("clock")]
    [InlineData("stint")]
    [InlineData("invalid")]
    [InlineData("pit")]
    public void DoesNotBorrowFromIncompatibleLapEvenWithAStaleDiagnosis(string issue)
    {
        var s = Drive();
        var diagnosis = new EvidenceRecommendationEngine().Diagnose(s);
        var other = s.Laps[1];
        s = s with
        {
            Laps = [s.Laps[0], issue switch
            {
                "stint" => other with { Stint = 2 },
                "invalid" => other with { IsValid = false },
                "pit" => other with { Timing = other.Timing! with { InPits = true } },
                "clock" => other with { Timing = other.Timing! with { ConflictingResultSeconds = 12 } },
                _ => other
            }],
            Samples = s.Samples.Select(x => x.LapNumber == 2 ? issue switch
            {
                "fuel" => x with { FuelLiters = 90 },
                "compound" => x with { FrontTireCompound = "Wet" },
                "control" => x with { Controls = x.Controls with { Abs = 2 } },
                "grip" => x with { Environment = x.Environment with { TrackGripLevel = 0 } },
                _ => x
            } : x).ToArray()
        };
        var target = PersonalTarget.Build(s, s.Laps[0], diagnosis: diagnosis);
        Assert.False(target.IsComposite);
        Assert.Equal(s.Laps[0], Assert.Single(target.Laps));
        Assert.Equal(s.Laps[0].LapTimeSeconds, target.LapSeconds);
    }

    [Fact]
    public void ExplicitBasisConstrainsGroupWhileTheBestMeasuredLapRemainsTheReference()
    {
        var s = Drive();
        var target = PersonalTarget.Build(s, s.Laps[1]);
        Assert.Equal(s.Laps[0], target.AnchorLap);
        Assert.True(target.IsComposite);
        var incompatible = s with { Laps = [s.Laps[0], s.Laps[1] with { Stint = 2 }] };
        var isolated = PersonalTarget.Build(incompatible, incompatible.Laps[1]);
        Assert.Equal(PersonalTargetKind.SingleLap, isolated.Kind);
        Assert.Equal(incompatible.Laps[1], isolated.AnchorLap);
        Assert.False(PersonalTarget.Build(s, incompatible.Laps[1]).Available);
    }

    [Fact]
    public void MissingConditionsUseARealLapAndUnscoredDataNeverCreatesATarget()
    {
        var s = Drive();
        s = s with { Samples = s.Samples.Select(x => x with { FrontTireCompound = "" }).ToArray() };
        var measured = PersonalTarget.Build(s);
        Assert.Equal(PersonalTargetKind.Measured, measured.Kind);
        Assert.Contains("轮胎", measured.Diagnostic);
        Assert.Equal(s.Laps[0].LapTimeSeconds, measured.LapSeconds);
        Assert.Equal(0, measured.TimeAt(0));
        Assert.True(double.IsNaN(measured.TimeAt(-1)));
        Assert.True(double.IsNaN(measured.MapProgress(1201)));
        Assert.True(double.IsNaN(measured.MapProgress(double.NaN)));
        var invalid = PersonalTarget.Build(s with
        {
            Laps = s.Laps.Select(l => l with { Timing = l.Timing! with { Unscored = true } }).ToArray()
        });
        Assert.False(invalid.Available);
        Assert.Null(invalid.AnchorLap);
        Assert.Empty(invalid.Points);
        Assert.True(double.IsNaN(invalid.LapSeconds));
        Assert.True(double.IsNaN(invalid.TimeAt(0)));
        Assert.True(double.IsNaN(PersonalTarget.Empty.MapProgress(0)));
    }

    // Two 400 m straights and two 200 m semicircles. Both cars follow the
    // same asphalt with 40 cm separation and identical speed on the straights.
    private static TelemetrySession Drive(double advantage = 1.5)
    {
        const double radius = 200 / Math.PI;
        static TrackPoint Point(int d)
        {
            if (d < 400) return new(d, d, 0);
            if (d is >= 600 and < 1000) return new(d, 1000 - d, 2 * radius);
            double a = d < 600 ? (d - 400) / radius : Math.PI + (d - 1000) / radius;
            return new(d, (d < 600 ? 400 : 0) + radius * Math.Sin(a), radius * (1 - Math.Cos(a)));
        }
        var surface = new RoadCrossSection(6, 6, LeftMeasured: true, RightMeasured: true, AllowClosure: true);
        var road = Enumerable.Range(0, 601).Select(i => Point(2 * i) with { Surface = surface }).ToArray();
        var samples = new List<TelemetrySample>();
        var laps = new List<LapRecord>();
        double t = 0;
        for (int n = 1; n <= 2; n++)
        {
            double start = t, previous = 28;
            for (int d = 0; d <= 1200; d++)
            {
                var p = Point(d);
                bool turn = d is >= 400 and < 600 or >= 1000;
                bool disadvantage = n == 1 ? d >= 1000 : d < 600;
                double loss = disadvantage ? advantage * (n == 1 ? 1 : 1.25) : 0;
                double speed = turn ? 28 - (6 + loss) * Math.Pow(Math.Sin(d * Math.PI / 200), 2) : 28;
                if (d > 0) t += 2 / (speed + previous);
                previous = speed;
                bool brake = d is >= 380 and < 425 or >= 980 and < 1025;
                samples.Add(new(1, samples.Count, DateTimeOffset.UnixEpoch.AddSeconds(t), t, n, d,
                    new(p.X, 0, -p.Y - .4 * (n - 1)), Orientation3D.Identity, default, default, speed,
                    4, 5000, brake ? 0 : 1, brake ? .4 : 0, turn ? .18 : 0, 0, 45, .5, false, false,
                    new(5, 6, 1, 4, 0, 0, 0, 0), [WheelSample.Empty, WheelSample.Empty, WheelSample.Empty, WheelSample.Empty],
                    new(20, 32, 0, 0, default, 1), new(true, true, true, true, samples.Count, 0, 0), 0, "Medium", "Medium"));
            }
            laps.Add(new(1, n, start, t, t - start, true, true, 1201)
            {
                Timing = new(TimingSource.SharedMemory, start, null, null, null, 1200)
            });
        }
        var meta = new SessionMetadata(1, Guid.NewGuid(), "Oval", "", "GT", "", "Practice", DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddSeconds(t), TelemetryDataSource.DesignTimeSimulation, "", null, null, true, "", null);
        return new(1, meta, samples, laps, new(1, "Oval", "", TrackGeometrySource.RuntimeReconstruction, null, "", road, ""), [], []);
    }
}
