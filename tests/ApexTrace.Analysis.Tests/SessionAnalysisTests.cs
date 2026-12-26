using ApexTrace.Analysis;
using ApexTrace.Core;

namespace ApexTrace.Analysis.Tests;

public sealed class SessionAnalysisTests
{
    [Fact]
    public void CompleteLaps_ProduceComparisonAndCornerRows()
    {
        var lapTimes = new[] { 100d, 95d, 98d };
        var samples = lapTimes.SelectMany((lapTime, lapIndex) => Enumerable.Range(0, 101).Select(index =>
        {
            var distance = index * 10d;
            var angle = distance / 1000 * Math.PI * 2;
            return Sample(lapIndex + 1, lapTimes.Take(lapIndex).Sum() + lapTime * index / 100,
                distance, new(Math.Cos(angle) * 100, 0, Math.Sin(angle) * 100), distance is >= 300 and <= 500 ? .12 : 0);
        })).ToArray();
        var laps = lapTimes.Select((lapTime, index) => new LapRecord(1, index + 1,
            lapTimes.Take(index).Sum(), lapTimes.Take(index + 1).Sum(), lapTime, true, true, 101)).ToArray();
        var metadata = new SessionMetadata(1, Guid.NewGuid(), "Test", "Test", "Car", "Class", "Practice",
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddSeconds(lapTimes.Sum()), TelemetryDataSource.DesignTimeSimulation,
            "test", null, null, true, "complete", null);
        var session = new TelemetrySession(1, metadata, samples, laps,
            new(1, "Test", "runtime", TrackGeometrySource.RuntimeReconstruction, .5, "", [], ""), [], []);

        var engine = new SessionAnalysisEngine();
        var comparison = engine.Compare(session);
        var corners = engine.AnalyzeCorners(session, comparison);

        Assert.True(comparison.IsAvailable);
        Assert.Equal(3, comparison.CurrentLap!.LapNumber);
        Assert.Equal(2, comparison.ReferenceLap!.LapNumber);
        Assert.Equal(3, comparison.Sectors.Count);
        Assert.NotEmpty(corners);
        Assert.All(corners, corner => Assert.NotEmpty(corner.TrackPoints));
        Assert.All(corners.SelectMany(corner => corner.TrackPoints), point => Assert.Equal(0.5, point.Throttle, 6));
        Assert.Contains(corners.SelectMany(corner => corner.TrackPoints), point => Math.Abs(point.Brake - 0.5) < 0.000001);

        var selectedComparison = engine.Compare(session, laps[0], laps[2]);
        Assert.True(selectedComparison.IsAvailable);
        Assert.Equal(1, selectedComparison.CurrentLap!.LapNumber);
        Assert.Equal(3, selectedComparison.ReferenceLap!.LapNumber);
    }

    [Fact]
    public void BuildLapPoints_PreservesTheContinuousStintChosenByLapSelector()
    {
        var samples = new[]
        {
            Sample(1, 0.0, 0, new(0, 0, 0), 0),
            Sample(1, 1.0, 10, new(10, 0, 0), 0),
            Sample(1, 2.0, 20, new(20, 0, 0), 0),
            Sample(1, 0.1, 0, new(0, 0, 0), 0),
            Sample(1, 1.1, 10, new(10, 0, 0), 0),
            Sample(1, 2.1, 20, new(20, 0, 0), 0)
        };
        var lap = new LapRecord(1, 1, 0, 2, 2, true, true, 3);
        var selected = LapSampleSelector.Select(samples, lap);
        var points = SessionAnalysisEngine.BuildLapPoints(selected);

        Assert.Equal(3, points.Count);
        Assert.Equal([0d, 10d, 20d], points.Select(point => point.DistanceMeters));
        Assert.True(points.Zip(points.Skip(1)).All(pair => pair.First.X <= pair.Second.X));
    }

    [Fact]
    public void BuildLapPoints_PreservesMeasuredPedalInputsWhenScoringDistanceIsUnchanged()
    {
        var samples = new[]
        {
            Sample(1, 0.0, 10.0, new(10, 2, -3), 0) with { Throttle = -0.25, Brake = 0.4 },
            Sample(1, 0.1, 10.4, new(12, 4, -5), 0) with { Throttle = 1.25, Brake = 0.8 }
        };

        var points = SessionAnalysisEngine.BuildLapPoints(samples);

        Assert.Equal(2, points.Count);
        Assert.Equal(0, points[0].Throttle, 6);
        Assert.Equal(0.4, points[0].Brake, 6);
        Assert.Equal(0, points[0].TimeSeconds, 6);
        Assert.Equal(1, points[1].Throttle, 6);
        Assert.Equal(0.8, points[1].Brake, 6);
        Assert.Equal(0.1, points[1].TimeSeconds, 6);
    }

    [Fact]
    public void BuildLapPoints_PreservesPerSampleRoadOffsetsAndObservedCurbSides()
    {
        var leftCurbWheels = new[]
        {
            WheelSample.Empty with { SurfaceType = 5 }, WheelSample.Empty,
            WheelSample.Empty with { SurfaceType = 5 }, WheelSample.Empty
        };
        var rightCurbWheels = new[]
        {
            WheelSample.Empty, WheelSample.Empty with { SurfaceType = 5 },
            WheelSample.Empty, WheelSample.Empty with { SurfaceType = 5 }
        };
        var samples = new[]
        {
            Sample(1, 1.0, 10.0, new(10, 0, 2), 0) with
            {
                PathLateralMeters = 2.5, TrackEdgeMeters = -8.0, Wheels = leftCurbWheels
            },
            Sample(1, 1.1, 10.4, new(10.4, 0, 2.2), 0) with
            {
                PathLateralMeters = 3.5, TrackEdgeMeters = 10.0, Wheels = rightCurbWheels
            }
        };

        var points = SessionAnalysisEngine.BuildLapPoints(samples);

        Assert.Equal(2, points.Count);
        Assert.Equal(2.5, points[0].PathLateralMeters);
        Assert.Equal(-8, points[0].TrackEdgeMeters);
        Assert.Equal(8, points[0].LeftTrackEdgeMeters);
        Assert.Null(points[0].RightTrackEdgeMeters);
        Assert.True(points[0].HasLeftCurb);
        Assert.False(points[0].HasRightCurb);
        Assert.Equal(3.5, points[1].PathLateralMeters);
        Assert.Equal(10, points[1].TrackEdgeMeters);
        Assert.Null(points[1].LeftTrackEdgeMeters);
        Assert.Equal(10, points[1].RightTrackEdgeMeters);
        Assert.False(points[1].HasLeftCurb);
        Assert.True(points[1].HasRightCurb);
    }

    [Fact]
    public void BuildLapPoints_DoesNotAverageAStairStepScoringDistanceAcrossARealCurve()
    {
        const int count = 20;
        var samples = Enumerable.Range(0, count).Select(index =>
        {
            var angle = index / (double)(count - 1) * Math.PI / 2;
            return Sample(
                1,
                index * 0.02,
                index < 10 ? 0 : 100,
                new Vector3D(100 * Math.Cos(angle), 0, 100 * Math.Sin(angle)),
                0);
        }).ToArray();

        var points = SessionAnalysisEngine.BuildLapPoints(samples);

        Assert.Equal(count, points.Count);
        Assert.Equal(samples[0].WorldPosition.X, points[0].X, 6);
        Assert.Equal(-samples[0].WorldPosition.Z, points[0].Y, 6);
        Assert.Equal(samples[^1].WorldPosition.X, points[^1].X, 6);
        Assert.Equal(-samples[^1].WorldPosition.Z, points[^1].Y, 6);
        Assert.True(points.Select(point => (point.X, point.Y)).Distinct().Count() > 10);
    }

    [Fact]
    public void BuildLapPoints_InterpolatesSharedTimingLineAtDistanceZero()
    {
        var samples = new[]
        {
            Sample(2, 10.0, 990, new(99, 0, 0), 0),
            Sample(2, 10.2, 10, new(101, 0, 0), 0),
            Sample(2, 15.0, 500, new(150, 0, 0), 0),
            Sample(2, 20.0, 990, new(99, 0, 0), 0)
        };

        var points = SessionAnalysisEngine.BuildLapPoints(samples, 1000);

        Assert.Equal(0, points[0].DistanceMeters);
        Assert.Equal(100, points[0].X, 6);
        Assert.Equal(10.1, points[0].TimeSeconds, 6);
        Assert.True(points.Zip(points.Skip(1)).All(pair => pair.First.TimeSeconds < pair.Second.TimeSeconds));
    }

    [Fact]
    public void Compare_ExcludesShortFragmentsMarkedCompleteFromFastestLapSelection()
    {
        var fullOne = Enumerable.Range(0, 101)
            .Select(index => Sample(1, index, index * 10, new(index * 10, 0, 0), 0));
        var fullTwo = Enumerable.Range(0, 101)
            .Select(index => Sample(2, 100 + index * 0.98, index * 10, new(index * 10, 0, 1), 0));
        var shortFragment = Enumerable.Range(0, 11)
            .Select(index => Sample(3, 198 + index, index * 10, new(index * 10, 0, 2), 0));
        var samples = fullOne.Concat(fullTwo).Concat(shortFragment).ToArray();
        var laps = new[]
        {
            new LapRecord(1, 1, 0, 100, 100, true, true, 101),
            new LapRecord(1, 2, 100, 198, 98, true, true, 101),
            new LapRecord(1, 3, 198, 208, 10, true, true, 11)
        };
        var metadata = new SessionMetadata(1, Guid.NewGuid(), "Test", "Test", "Car", "Class", "Practice",
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddSeconds(208), TelemetryDataSource.DesignTimeSimulation,
            "test", null, null, true, "complete", null);
        var session = new TelemetrySession(1, metadata, samples, laps,
            new(1, "Test", "runtime", TrackGeometrySource.RuntimeReconstruction, .5, "", [], ""), [], []);

        var eligible = SessionAnalysisEngine.SelectTrackCompleteLaps(laps, samples, 1000);
        var comparison = new SessionAnalysisEngine().Compare(session);

        Assert.Equal([1, 2], eligible.Select(lap => lap.LapNumber));
        Assert.True(comparison.IsAvailable);
        Assert.Equal(2, comparison.CurrentLap!.LapNumber);
        Assert.Equal(1, comparison.ReferenceLap!.LapNumber);
    }

    [Fact]
    public void SelectTrackCompleteLaps_RejectsScoringCoverageWithoutMeasuredWorldCoverage()
    {
        var samples = Enumerable.Range(0, 100)
            .Select(index => Sample(1, index, index * 10, new(index * 0.01, 0, 0), 0))
            .ToArray();
        var lap = new LapRecord(1, 1, 0, 99, 99, true, true, samples.Length);

        var selected = SessionAnalysisEngine.SelectTrackCompleteLaps([lap], samples, 1000);

        Assert.Empty(selected);
    }

    [Fact]
    public void SelectTrackCompleteLaps_RejectsUnresolvedPlayerScoringDistance()
    {
        var samples = Enumerable.Range(0, 100)
            .Select(index =>
            {
                var sample = Sample(1, index, index * 10, new(index * 10, 0, 0), 0);
                return sample with { Quality = sample.Quality with { IsPlayerResolved = false } };
            })
            .ToArray();
        var lap = new LapRecord(1, 1, 0, 99, 99, true, true, samples.Length);

        var selected = SessionAnalysisEngine.SelectTrackCompleteLaps([lap], samples, 1000);

        Assert.Empty(selected);
    }

    [Fact]
    public void Compare_SeparatesRepeatedLapNumbersAcrossResetSessionTimelines()
    {
        var firstLap = Enumerable.Range(0, 21)
            .Select(index => Sample(2, 100 + index, index * 50, new(index * 50, 0, 0), 0));
        var resetLeadIn = Enumerable.Range(0, 5)
            .Select(index => Sample(0, index, index * 10, new(2000 + index * 10, 0, 0), 0));
        var secondLap = Enumerable.Range(0, 21)
            .Select(index => Sample(2, 100.2 + index * 0.9, index * 50, new(2000 + index * 50, 0, 0), 0));
        var samples = firstLap.Concat(resetLeadIn).Concat(secondLap).ToArray();
        var current = new LapRecord(1, 2, 100, 120, 20, true, true, 21);
        var reference = new LapRecord(1, 2, 100.2, 118.2, 18, true, true, 21);
        var metadata = new SessionMetadata(1, Guid.NewGuid(), "Test", "Test", "Car", "Class", "Practice",
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddSeconds(120), TelemetryDataSource.DesignTimeSimulation,
            "test", null, null, true, "complete", null);
        var session = new TelemetrySession(1, metadata, samples, [current, reference],
            new(1, "Test", "runtime", TrackGeometrySource.RuntimeReconstruction, .5, "", [], ""), [], []);

        var firstSelected = LapSampleSelector.Select(samples, current);
        var secondSelected = LapSampleSelector.Select(samples, reference);
        var comparison = new SessionAnalysisEngine().Compare(session, current, reference);

        Assert.Equal(21, firstSelected.Count);
        Assert.Equal(21, secondSelected.Count);
        Assert.All(firstSelected, sample => Assert.True(sample.WorldPosition.X < 2000));
        Assert.All(secondSelected, sample => Assert.True(sample.WorldPosition.X >= 2000));
        Assert.True(comparison.IsAvailable);
        Assert.All(comparison.CurrentPoints, point => Assert.True(point.X < 2000));
        Assert.All(comparison.ReferencePoints, point => Assert.True(point.X >= 2000));
    }

    private static TelemetrySample Sample(int lap, double time, double distance, Vector3D position, double steering) => new(
        1, (long)(time * 100), DateTimeOffset.UnixEpoch.AddSeconds(time), time, lap, distance, position,
        Orientation3D.Identity, default, default, 30, 4, 5000, .5, distance is >= 250 and <= 330 ? .5 : 0,
        steering, 0, 40, .48, false, false, new(1, 5, 5, 2, 1, 0, 5, 3),
        [WheelSample.Empty, WheelSample.Empty, WheelSample.Empty, WheelSample.Empty], new(20, 30, 0, 0, default, 0),
        new(true, true, true, true, 0, 0, 0));
}
