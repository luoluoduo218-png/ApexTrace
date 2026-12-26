using ApexTrace.Core;
using System.Text.Json;

namespace ApexTrace.Track.Tests;

public sealed class RoadLearningTests
{
    private const int Count = 160;
    private const double Radius = 100;
    private const double Step = Math.Tau / Count;
    private const double Bank = 0.18;

    [Fact]
    public void ThreeIndependentSingleLapsCanRecoverMissingBankWithoutChangingTheSession()
    {
        var current = RoadLearning.Capture(Session([-1.6]));
        var center = RoadLearning.Capture(Session([0.0], rotate: 15));
        var right = RoadLearning.Capture(Session([1.7], rotate: 49));
        var learned = RoadLearning.Combine(current, [center, right]);
        Assert.Equal(2, learned.ContributorCount);
        Assert.True(learned.ImprovedStations > Count * 0.9);
        var section = learned.Points[64].Surface!;
        Assert.True(section.LearnedBank);
        Assert.Equal(Bank, section.BankSlope!.Value, 3);
        Assert.False(section.LeftMeasured || section.RightMeasured);
        Assert.Null(section.HoldoutErrorMeters);
        Assert.Equal(1, section.LapCount);
        Assert.Equal(current.Road.Select(p => (p.X, p.Y, p.DistanceMeters, p.IsTimingLine)),
            learned.Points.Select(p => (p.X, p.Y, p.DistanceMeters, p.IsTimingLine)));
        Assert.All(current.Road, p => Assert.Null(p.Surface!.BankSlope));
        AssertRejected(current, [center, right with { Road = learned.Points }]);
    }

    [Fact]
    public void DuplicatedOrNearIdenticalTrajectoriesDoNotCreateLeverage()
    {
        var session = Session([-1.6]);
        var current = RoadLearning.Capture(session);
        var center = RoadLearning.Capture(Session([0.0]));
        var duplicate = RoadLearning.Capture(session with
        {
            Metadata = session.Metadata with { SessionId = Guid.NewGuid() }
        });
        AssertRejected(current, [center, current, duplicate, center]);
        AssertRejected(current, [RoadLearning.Capture(Session([-1.4])), RoadLearning.Capture(Session([-1.0]))]);
        var fromSameFile = RoadLearning.Capture(Session([1.8])) with { SessionId = current.SessionId };
        AssertRejected(current, [center, fromSameFile]);
    }

    [Fact]
    public void CorrectedHeightsFromDifferentModelsRequireAnIndependentDatum()
    {
        var current = RoadLearning.Capture(Session([-1.6]));
        var remote = RoadLearning.Capture(Session([0, 1.6], vehicle: "Prototype", bodyHeight: 0.60));
        AssertRejected(current, [remote]);
        var overlapping = RoadLearning.Capture(Session([-1.6, 1.6], vehicle: "Prototype", bodyHeight: 0.60));
        var learned = RoadLearning.Combine(current, [overlapping]);
        Assert.Equal(1, learned.ContributorCount);
        Assert.Equal(Bank, learned.Points[32].Surface!.BankSlope!.Value, 3);
    }

    [Fact]
    public void TransferFromIndependentFitKeepsSourceFlagsAndNeverOverwritesCurrentEvidence()
    {
        var current = RoadLearning.Capture(Session([-1.8], edges: true));
        var donor = RoadLearning.Capture(Session([-2, 0.6, 1.8], edges: true, vehicle: "Prototype", rotate: 74));
        var learned = RoadLearning.Combine(current, [donor]);
        var point = learned.Points[58];
        var section = point.Surface!;
        Assert.True(section.LearnedBank && section.LearnedRight && section.LeftMeasured);
        Assert.False(section.RightMeasured || section.LearnedLeft);
        Assert.Null(point.RightTrackEdgeMeters);
        Assert.Equal(current.Road[58].Surface!.LeftWidthMeters, section.LeftWidthMeters);
        Assert.InRange(section.RightWidthMeters, 6.95, 7.05);
        Assert.InRange(section.BankSlope!.Value, 0.179, 0.181);
        var complete = RoadLearning.Capture(Session([-1.8, 0.2, 1.8], edges: true));
        AssertRejected(complete, [donor]);
    }

    [Fact]
    public void RejectsOtherLayoutsReversalsDifferentDecksTimingOffsetsAndIncompleteSections()
    {
        var current = RoadLearning.Capture(Session([-1.8]));
        var good = RoadLearning.Capture(Session([-2, 0.2, 1.8]));
        Assert.True(RoadLearning.Combine(current, [good]).ImprovedStations > 100);
        AssertRejected(current,
        [
            good with { Layout = "Other layout" },
            good with { SessionId = Guid.NewGuid(), Road = good.Road.Reverse().ToArray() },
            good with { SessionId = Guid.NewGuid(), Road = good.Road.Select(p => p with { ElevationMeters = 6 }).ToArray() },
            good with { SessionId = Guid.NewGuid(), Road = good.Road.Select(p => p with { X = p.X + 8 }).ToArray() },
            good with { SessionId = Guid.NewGuid(), Road = good.Road.Select((p, i) => p with { IsTimingLine = i == 12 }).ToArray() },
            good with { SessionId = Guid.NewGuid(), IsPartial = true },
            good with { SessionId = Guid.NewGuid(), Road = good.Road.Select(p => p with { Surface = p.Surface! with { ExternalGeometry = true } }).ToArray() }
        ]);
        AssertRejected(current with { IsPartial = true }, [good]);
        AssertRejected(current with { Road = current.Road.Select(p => p with { Surface = p.Surface! with { HasElevation = false } }).ToArray() }, [good]);
    }

    [Fact]
    public void IndependentLayoutTagsCannotBeDiscardedEvenWithAnIdenticalMap()
    {
        static RoadLearningInput Capture(double offset, string layout)
        {
            var session = Session([offset], edges: true);
            return RoadLearning.Capture(session with { Metadata = session.Metadata with { TrackLayout = layout } });
        }
        var current = Capture(-1, "Ring-East");
        AssertRejected(current, [Capture(1, "Ring-West"), Capture(1, "Ring")]);
        AssertRejected(current with { Layout = "" }, [Capture(1, "Ring") with { Layout = "" }]);
        Assert.Equal(1, RoadLearning.Combine(current, [Capture(1, " ring-East ")]).ContributorCount);
    }

    [Fact]
    public void ProjectingIntoTheFirstHalfMetreOfAHoleCannotUseAnEndpoint()
    {
        var current = RoadLearning.Capture(Session([-1]));
        var donor = RoadLearning.Capture(Session([1], edges: true));
        var road = donor.Road.Select((p, i) => i == 61
            ? p with { Surface = p.Surface! with { BreakBefore = true } } : p).ToArray();
        var offset = current.Road.Select((p, i) => i == 60 ? p with
        {
            X = double.Lerp(p.X, road[61].X, 0.1), Y = double.Lerp(p.Y, road[61].Y, 0.1)
        } : p).ToArray();
        var learned = RoadLearning.Combine(current with { Road = offset }, [donor with { Road = road }]);
        Assert.True(learned.Points[59].Surface!.LearnedRight);
        Assert.False(learned.Points[60].Surface!.LearnedRight);
        Assert.True(learned.Points[61].Surface!.LearnedRight);
    }

    [Fact]
    public void IsolatedFirstPointDoesNotBlockLearningOrParticipateInEitherDirection()
    {
        static RoadLearningInput Expand(RoadLearningInput source, bool orphan) => source with
        {
            IsOfficial = false,
            Road = source.Road.Select((p, i) => p with
            {
                X = p.X * 2 + (orphan && i == 0 ? 32 : 0), Y = p.Y * 2, IsTimingLine = false,
                Surface = p.Surface! with { AllowClosure = !orphan, BreakBefore = orphan && i == 1 }
            }).ToArray()
        };
        var left = Expand(RoadLearning.Capture(Session([-1], edges: true)), true);
        var right = Expand(RoadLearning.Capture(Session([1], edges: true)), false);
        foreach (var result in new[] { RoadLearning.Combine(left, [right]), RoadLearning.Combine(right, [left]) })
        {
            Assert.Equal(Count - 1, result.ImprovedStations);
            Assert.False(result.Points[0].Surface!.LearnedLeft || result.Points[0].Surface!.LearnedRight);
            Assert.True(result.Points[1].Surface!.LearnedLeft || result.Points[1].Surface!.LearnedRight);
        }
    }

    [Fact]
    public void RejectsOneContinuousDivergenceSplitByTheWaypointArrayOrigin()
    {
        static RoadLearningInput Expand(RoadLearningInput source, bool divert) => source with
        {
            Road = source.Road.Select((p, i) => p with
            {
                X = p.X * 2, Y = p.Y * 2,
                ElevationMeters = divert && (i <= 2 || i >= Count - 2) ? 2.5 : 0
            }).ToArray()
        };
        var left = Expand(RoadLearning.Capture(Session([-1], edges: true)), false);
        var right = Expand(RoadLearning.Capture(Session([1], edges: true)), true);
        AssertRejected(left, [right]);
    }

    [Fact]
    public void ADisplayOnlyTransitionCannotFillMissingEvidence()
    {
        var current = RoadLearning.Capture(Session([-1.6]));
        var donor = RoadLearning.Capture(Session([1.8]));
        var synthetic = donor.Road.Select(p => p with
        {
            Surface = p.Surface! with { DisplayBankSlope = 0.5, LeftWidthMeters = 8, RightWidthMeters = 10 }
        }).ToArray();
        AssertRejected(current, [donor with { Road = synthetic }]);
    }

    [Fact]
    public void OnlyDirectEdgeEstimatesCanMoveBetweenRecordings()
    {
        var current = RoadLearning.Capture(Session([-1.6]));
        var donor = RoadLearning.Capture(Session([1.8], edges: true));
        var artificial = donor.Road.Select(p => p with
        {
            LeftTrackEdgeMeters = 11,
            Surface = p.Surface! with { LeftWidthMeters = 11, RightWidthMeters = 15 }
        }).ToArray();
        var learned = RoadLearning.Combine(current, [donor with { Road = artificial }]);
        var s = learned.Points[70].Surface!;
        Assert.True(s.LearnedRight);
        Assert.False(s.LearnedLeft || s.RightMeasured);
        Assert.InRange(s.RightWidthMeters, 6.99, 7.01);
        AssertRejected(current, [donor with
        {
            Road = artificial.Select(p => p with { RightTrackEdgeMeters = null }).ToArray()
        }]);
    }

    [Fact]
    public void FailedValidationCannotBeBypassedByReusingTheSameCrossings()
    {
        var current = RoadLearning.Capture(Session([-1.6, 0.5]));
        var donor = RoadLearning.Capture(Session([-1.3, 0, 1.8]));
        var poor = donor.Road.Select(p => p with
        {
            Surface = p.Surface! with { HoldoutErrorMeters = 0.09 }
        }).ToArray();
        AssertRejected(current, [donor with { Road = poor }]);

        var wrong = donor.Road.Select(p => p with
        {
            Surface = p.Surface! with { BankSlope = -Bank }
        }).ToArray();
        AssertRejected(current, [donor with { Road = wrong, Laps = [] }]);

        var left = RoadLearning.Capture(Session([-1.6]));
        var near = RoadLearning.Capture(Session([-0.6]));
        var high = RoadLearning.Capture(Session([0.6], bodyHeight: 0.35));
        var right = RoadLearning.Capture(Session([1.6]));
        AssertRejected(left, [near, high, right]);
    }

    [Fact]
    public void ReprojectsEachMeasuredSideToAnOffsetReferencePath()
    {
        var current = RoadLearning.Capture(Session([1.25]));
        var donor = RoadLearning.Capture(Session([-1.3, 0, 1.8], edges: true));
        var offset = current.Road.Select(p => p with
        {
            X = p.X * (Radius - 1.25) / Radius, Y = p.Y * (Radius - 1.25) / Radius,
            ElevationMeters = Bank * 1.25
        }).ToArray();
        var aligned = RoadLearning.Combine(current with { IsOfficial = false, Road = offset, Laps = [] }, [donor]);
        var s = aligned.Points[45].Surface!;
        Assert.True(s.LearnedLeft && s.LearnedRight && s.LearnedBank);
        Assert.False(s.LeftMeasured || s.RightMeasured);
        Assert.InRange(s.LeftWidthMeters, 6.20, 6.30);
        Assert.InRange(s.RightWidthMeters, 5.70, 5.80);
    }

    [Fact]
    public void DisplayTransitionsDoNotAddObservationsOrJumpAcrossABreak()
    {
        var current = RoadLearning.Capture(Session([-1.6]));
        var donor = RoadLearning.Capture(Session([-1.3, 0, 1.8]));
        var broken = current.Road.Select((p, i) => i == 90
            ? p with { Surface = p.Surface! with { BreakBefore = true } } : p).ToArray();
        var holes = donor.Road.Select((p, i) => i is 65 or (>= 90 and <= 100)
            ? p with { Surface = p.Surface! with { BankSlope = null, DisplayBankSlope = 0.55 } } : p).ToArray();
        var learned = RoadLearning.Combine(current with { Road = broken }, [donor with { Road = holes, Laps = [] }]);
        var hole = learned.Points[65].Surface!;
        Assert.Null(hole.BankSlope);
        Assert.False(hole.LearnedBank);
        Assert.InRange(hole.DisplayBankSlope!.Value, 0.01, Bank);
        Assert.Equal(0, learned.Points[90].Surface!.DisplayBankSlope!.Value);
    }

    [Fact]
    public void RepeatedCoincidentLinesAlignStintHeightButNeverTrainOnTheTestLap()
    {
        double[] offsets = [-1.5, 0, 1.2, 0, 1.6, -0.7];
        var session = ShiftSecondStint(Session(offsets), _ => 0.045);
        var input = RoadLearning.Capture(session);
        var surface = input.Road[40].Surface!;
        Assert.Equal(Bank, surface.BankSlope!.Value, 3);
        Assert.InRange(surface.HoldoutErrorMeters!.Value, 0, 0.001);
        Assert.All(input.Laps!, (lap, i) =>
        {
            var p = Assert.Single(lap.Samples, p => p.Index == 40);
            Assert.Equal(0.3 + Bank * offsets[i], p.Elevation, 6);
        });
        var outlier = ShiftSecondStint(Session(offsets),
            s => s.LapNumber == 6 ? 0.295 : 0.045);
        var held = RoadLearning.Capture(outlier).Road[40].Surface!;
        Assert.Equal(0.25, held.HoldoutErrorMeters!.Value, 3);
    }

    [Fact]
    public void NoDatumFromHoldoutOnlyOverlapsLocalBumpsOrDifferentDecks()
    {
        var shared = Session([-1.5, 0, 1.2, 0, 1.6, -0.7]);
        foreach (var session in new[]
        {
            ShiftSecondStint(Session([-1.5, 0, 1.2, -0.1, 1.6, 0]), _ => 0.045),
            ShiftSecondStint(shared, s => s.LapDistanceMeters < 220 ? 0.045 : 0),
            ShiftSecondStint(shared, _ => 0.6)
        })
        {
            var a = RoadLearning.Capture(session);
            var b = RoadLearning.Capture(session with { Laps = session.Laps.Select(l => l with { Stint = 0 }).ToArray() });
            Assert.Equal(b.Laps![3].Samples, a.Laps![3].Samples);
        }
    }

    private static TelemetrySession ShiftSecondStint(TelemetrySession session, Func<TelemetrySample, double> shift) =>
        session with
        {
            Laps = session.Laps.Select(l => l with { Stint = l.LapNumber > 3 ? 2 : 1 }).ToArray(),
            Samples = session.Samples.Select(s => s.LapNumber <= 3 ? s : s with
            {
                WorldPosition = s.WorldPosition with { Y = s.WorldPosition.Y + shift(s) }
            }).ToArray()
        };

    [Fact]
    public void TimingLineUsesMeasuredTransitionsWithALaggingScoringDistanceOnceEach()
    {
        var session = BetweenFrames([-1.75, -1.1, -0.4, 0.3, 1, 1.7]);
        var input = RoadLearning.Capture(session);
        var timing = input.Road[0].Surface!;
        Assert.Equal(5, timing.LapCount);
        Assert.Equal(Bank, timing.BankSlope!.Value, 3);
        Assert.True(timing.LeftMeasured && timing.RightMeasured);
        Assert.InRange(timing.HoldoutErrorMeters!.Value, 0, 0.001);
        Assert.Equal(5, input.Laps!.Sum(l => l.Samples.Count(s => s.Index == 0)));
        Assert.All(input.Laps!, l => Assert.InRange(l.Samples.Count(s => s.Index == 0), 0, 1));
    }

    [Fact]
    public void TimingLineDoesNotJoinMissingFramesTeleportsStintsOrInvalidLaps()
    {
        var two = BetweenFrames([-0.3, 0.3]);
        const int split = 2 * Count;
        var b = two.Samples[split];
        TelemetrySession WithFirst(TelemetrySample replacement) => two with
        {
            Samples = [.. two.Samples.Take(split), replacement, .. two.Samples.Skip(split + 1)]
        };
        TelemetrySession WithSecond(LapRecord second) => two with { Laps = [two.Laps[0], second] };
        Assert.Equal(1, RoadLearning.Capture(two).Road[0].Surface!.LapCount);
        foreach (var invalid in new[]
        {
            WithFirst(b with { Sequence = b.Sequence + 1 }),
            WithFirst(b with { SessionElapsedSeconds = b.SessionElapsedSeconds + 0.2 }),
            WithFirst(b with { SessionElapsedSeconds = b.SessionElapsedSeconds - 0.05 }),
            WithFirst(b with { WorldPosition = b.WorldPosition with { Z = b.WorldPosition.Z - 5 } }),
            WithFirst(b with { LapDistanceMeters = 180 }),
            WithFirst(b with { Quality = b.Quality with { IsLapValid = false } }),
            WithFirst(b with { Quality = b.Quality with { IsWorldPositionValid = false } }),
            WithSecond(two.Laps[1] with { Stint = 1 }),
            WithSecond(two.Laps[1] with { IsComplete = false }),
            WithSecond(two.Laps[1] with { Timing = new(TimingSource.Telemetry, 16, null, null, null, InPits: true) }),
            WithSecond(two.Laps[1] with { Timing = new(TimingSource.Telemetry, 16, null, null, null, ConflictingResultSeconds: 22) }),
            two with { Samples = [.. two.Samples.Take(split), b with { LapNumber = 0 }, .. two.Samples.Skip(split)] },
            two with { Track = two.Track with { Source = TrackGeometrySource.RuntimeReconstructionPartial } }
        })
        {
            var s = RoadLearning.Capture(invalid).Road[0].Surface!;
            Assert.Equal(0, s.LapCount);
            Assert.False(s.LeftMeasured || s.RightMeasured);
        }
    }

    [Fact]
    public void CaptureIsBoundedAndProducesSerializableEvidence()
    {
        var session = Session(Enumerable.Range(0, 14).Select(i => i * 0.1).ToArray());
        var input = RoadLearning.Capture(session);
        var roundtrip = JsonSerializer.Deserialize<RoadLearningInput>(JsonSerializer.Serialize(input))!;
        Assert.InRange(roundtrip.Laps!.Length, 1, 6);
        Assert.InRange(roundtrip.Laps!.Sum(l => l.Samples.Length), Count, 24576);
        Assert.Equal(input.Laps!.First().Samples, roundtrip.Laps!.First().Samples);
        var supplied = RoadLearning.Capture(session, input.Road);
        Assert.Equal(input.Laps!.First().Key, supplied.Laps!.First().Key);
    }

    private static void AssertRejected(RoadLearningInput input, RoadLearningInput[] donors)
    {
        var result = RoadLearning.Combine(input, donors);
        Assert.Equal(0, result.ImprovedStations);
        Assert.Equal(0, result.ContributorCount);
        Assert.Same(input.Road, result.Points);
    }

    private static TelemetrySession BetweenFrames(double[] lateralOffsets)
    {
        var session = Session(lateralOffsets, edges: true);
        var frames = session.Samples.Where((_, i) => i % (2 * Count + 1) != 0)
            .Select((s, i) => s with
            {
                Sequence = i, SessionElapsedSeconds = i * 0.05,
                LapDistanceMeters = i % (2 * Count) == 0 ? Radius * Math.Tau - 2 : s.LapDistanceMeters
            }).ToArray();
        var laps = session.Laps.Select((l, i) => l with
        {
            StartedAtSeconds = 16 * i, EndedAtSeconds = 16 * (i + 1) - 0.05, SampleCount = 2 * Count
        }).ToArray();
        return session with { Samples = frames, Laps = laps };
    }

    private static TelemetrySession Session(double[] lateralOffsets, bool edges = false, string vehicle = "GT",
        double bodyHeight = 0.3, int rotate = 0)
    {
        var road = Enumerable.Range(0, Count).Select(i =>
        {
            var station = (i + rotate) % Count;
            var angle = station * Step;
            return new TrackPoint(i * Step * Radius, Radius * Math.Cos(angle), Radius * Math.Sin(angle))
                { IsTimingLine = station == 0 };
        }).ToArray();
        var map = new TrackDefinition(1, "Ring", "v1", TrackGeometrySource.OfficialGeometry, null, "hash", road, "");
        var metadata = new SessionMetadata(1, Guid.NewGuid(), "Ring", "Ring", vehicle, vehicle, "Practice",
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1), TelemetryDataSource.LmuSharedMemory,
            "capture", null, null, true, "", null);
        var laps = new List<LapRecord>();
        var frames = new List<TelemetrySample>();
        foreach (var lateral in lateralOffsets)
        {
            var lap = laps.Count + 1;
            var ride = 0.04 + lap * 0.002;
            var wheel = WheelSample.Empty with { RideHeightMeters = ride, SuspensionForceNewtons = 2500 };
            var radius = Radius - lateral;
            var start = 40 * lap;
            laps.Add(new(1, lap, start, start + 16, 16, true, true, 2 * Count + 1));
            for (int j = 0; j <= 2 * Count; j++)
            {
                // Every waypoint is bracketed by samples, including lap start.
                var angle = (j - 0.5) * Step / 2;
                var position = new Vector3D(radius * Math.Cos(angle), Bank * lateral + ride + bodyHeight, -radius * Math.Sin(angle));
                frames.Add(new(1, frames.Count, DateTimeOffset.UnixEpoch, start + j * 0.05, lap,
                    j * Step / 2 * Radius, position, Orientation3D.Identity, default, default, 40, 3, 5000, 1, 0, 0, 0, 0, 0,
                    false, false, new(0, 0, 0, 0, 0, 0, 0, 0), [wheel, wheel, wheel, wheel], new(20, 20, 0, 0, default, 0),
                    new(true, true, true, true, frames.Count, 0, 0), PathLateralMeters: edges ? lateral : null,
                    TrackEdgeMeters: edges ? lateral < 0 ? -5 : 7 : null));
            }
        }
        return new(1, metadata, frames, laps, map, [], []);
    }
}
