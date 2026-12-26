using ApexTrace.Core;

namespace ApexTrace.Track.Tests;

public sealed class TrackTimingLineTests
{
    [Fact]
    public void Align_UsesMeasuredCrossingTimeAndPreservesTheRoadAndPitGeometry()
    {
        var track = Track();
        var samples = Crossing(4, 53, -2).Concat(Crossing(5, 53.2, 2)).ToArray();
        var laps = new[] { Lap(4), Lap(5) };
        var aligned = TrackTimingLine.Align(track, samples, laps);
        var marker = Assert.Single(aligned.CenterLine, point => point.IsTimingLine);

        Assert.Equal(53.1, marker.X, 6);
        Assert.Equal(0, marker.Y, 6);
        Assert.Equal(53.1, marker.DistanceMeters, 6);
        Assert.Equal(6.31, marker.LeftTrackEdgeMeters!.Value, 6);
        Assert.Null(marker.RightTrackEdgeMeters);
        Assert.Same(track.PitLanePaths, aligned.PitLanePaths);
        Assert.Equal(track.SourceFilesHash, aligned.SourceFilesHash);
        Assert.Equal(track.CenterLine, aligned.CenterLine.Where(point => !point.IsTimingLine));
        Assert.DoesNotContain(track.CenterLine, point => point.IsTimingLine);
        Assert.Equal(aligned.CenterLine, TrackTimingLine.Align(aligned, samples, laps).CenterLine);
    }

    [Fact]
    public void Align_UsesFirstRawFrameIfOfficialTimeIsUnavailable()
    {
        var samples = Crossing(4, 53).Concat(Crossing(5, 53)).ToArray();
        var aligned = TrackTimingLine.Align(Track(), samples,
            [Lap(4) with { Timing = null }, Lap(5) with { Timing = null }]);

        var marker = Assert.Single(aligned.CenterLine, point => point.IsTimingLine);
        // The first sample of both laps still has the previous scoring distance.
        Assert.Equal(53.5, marker.X, 6);
    }

    [Fact]
    public void Align_RejectsAnEvenSplitAndIgnoresAnOutlyingCrossing()
    {
        var track = Track();
        var samples = Crossing(3, 90).Concat(Crossing(4, 50)).Concat(Crossing(5, 50)).ToArray();
        Assert.Same(track, TrackTimingLine.Align(track, samples, [Lap(3), Lap(4)]));

        var aligned = TrackTimingLine.Align(track, samples, [Lap(3), Lap(4), Lap(5)]);
        var marker = Assert.Single(aligned.CenterLine, point => point.IsTimingLine);
        Assert.Equal(50, marker.X);
        Assert.Equal(track.CenterLine.Count, aligned.CenterLine.Count);
    }

    [Fact]
    public void Align_OnlyUsesShortContinuousSeamsAndPreservesTheDistanceDomain()
    {
        var track = Track() with
        {
            CenterLine = [
                new(0, 55, 0), new(5, 60, 0), new(105, 60, 100), new(125, 40, 100),
                new(225, 40, 0), new(235, 50, 0)
            ]
        };
        var samples = Crossing(4, 53).Concat(Crossing(5, 53)).ToArray();
        var aligned = TrackTimingLine.Align(track, samples, [Lap(4), Lap(5)]);
        Assert.Equal(53, Assert.Single(aligned.CenterLine, point => point.IsTimingLine).X, 6);
        Assert.Equal(track.CenterLine[^1].DistanceMeters, aligned.CenterLine[^1].DistanceMeters);

        var broken = track with { CenterLine = [new(0, 92, 24), .. track.CenterLine.Skip(1)] };
        Assert.Same(broken, TrackTimingLine.Align(broken, samples, [Lap(4), Lap(5)]));
    }

    [Fact]
    public void Align_RequiresTwoDistinctValidUnambiguousStarts()
    {
        var track = Track();
        var samples = Crossing(4, 53).Concat(Crossing(5, 53)).ToArray();
        var lap = Lap(5);
        foreach (var unusable in new[]
        {
            Lap(4), lap with { IsValid = false }, lap with { IsComplete = false },
            lap with { Timing = lap.Timing! with { InPits = true } },
            lap with { Timing = lap.Timing! with { Unscored = true } }
        })
            Assert.Same(track, TrackTimingLine.Align(track, samples, [Lap(4), unusable]));

        Assert.Same(track, TrackTimingLine.Align(track,
            [.. samples, .. Crossing(5, 53)], [Lap(4), Lap(5)]));
        var partial = track with { Source = TrackGeometrySource.RuntimeReconstructionPartial };
        Assert.Same(partial, TrackTimingLine.Align(partial, samples, [Lap(4), Lap(5)]));
    }

    [Fact]
    public void Align_RejectsPitLaneOppositeHeadingOverpassAndDroppedFrames()
    {
        var track = Track();
        var good = Crossing(4, 53);
        var jump = Crossing(5, 53);
        jump[1] = jump[1] with { WorldPosition = new(120, 0, 0) };
        var gap = Crossing(5, 53);
        gap[1] = gap[1] with { SessionElapsedSeconds = gap[2].SessionElapsedSeconds - 0.6 };
        var unresolved = Crossing(5, 53);
        unresolved[2] = unresolved[2] with { Quality = unresolved[2].Quality with { IsPlayerResolved = false } };
        foreach (var bad in new[]
        {
            Crossing(5, 53, 7), Crossing(5, 53, speed: -50), Crossing(5, 53, elevation: 8),
            jump, gap, unresolved
        })
            Assert.Same(track, TrackTimingLine.Align(track, [.. good, .. bad], [Lap(4), Lap(5)]));
    }

    private static TrackDefinition Track() => new(1, "Test", "Broadcast", TrackGeometrySource.OfficialGeometry,
        null, "hash", Enumerable.Range(0, 12).Select(i => new TrackPoint(i * 10, i * 10, 0,
            LeftTrackEdgeMeters: i + 1, RightTrackEdgeMeters: i == 5 ? 5 : null)).ToArray(), "")
    {
        PitLanePaths = [Enumerable.Range(0, 12).Select(i => new TrackPoint(i * 10, i * 10, 7)).ToArray()]
    };

    private static LapRecord Lap(int lap) => new(1, lap, lap * 80 + 0.01, (lap + 1) * 80 - 0.01, 80,
        true, true, 1000)
    {
        Timing = new(TimingSource.ResultXml, lap * 80, 20, 30, 30, 1000)
    };

    private static TelemetrySample[] Crossing(int lap, double x, double y = 0, double speed = 50, double elevation = 0)
    {
        return new[] { -0.03, -0.01, 0.01, 0.02 }.Select((offset, index) => new TelemetrySample(
            1, index, DateTimeOffset.UnixEpoch, lap * 80 + offset, offset < 0 ? lap - 1 : lap,
            index == 3 ? 0.5 : 999, new(x + speed * offset, elevation, -y),
            Orientation3D.Identity, default, default, Math.Abs(speed), 3, 1000, 1, 0, 0, 0, 0, 0, false, false,
            new(0, 0, 0, 0, 0, 0, 0, 0), [], new(20, 30, 0, 0, default, 0),
            new(true, true, true, true, index, 0, 0))).ToArray();
    }
}
