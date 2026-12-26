using ApexTrace.Core;

namespace ApexTrace.Analysis.Tests;

public sealed class PitHistoryTests
{
    [Fact]
    public void UsesGameTimeForPitDurationButWallTimeForAlignment()
    {
        var result = PitHistory.Build(Example());
        Assert.Equal(2, result.Count);
        Assert.Equal(RunOrigin.Start, result[0].Origin);
        var exit = result[1];
        Assert.Equal(RunOrigin.PitLane, exit.Origin);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddSeconds(103), exit.EntryTime);
        Assert.Equal(3, exit.PitSeconds!.Value, 6);
        Assert.Equal(1, exit.StoppedSeconds!.Value, 6);
        Assert.Equal(2, exit.RefuelLiters!.Value, 6);
        Assert.Equal(1, Assert.Single(result[0].TimedLaps).LapNumber);
        Assert.Equal(3, Assert.Single(exit.TimedLaps).LapNumber);
    }

    [Theory]
    [InlineData("garage")]
    [InlineData("id")]
    [InlineData("gap")]
    [InlineData("clock")]
    [InlineData("no-scoring")]
    public void NeverTurnsGapsOrTankResetsIntoService(string scenario)
    {
        var session = Example();
        var points = session.Samples.ToArray();
        if (scenario == "garage")
            points[30] = points[30] with { Scoring = null, SpeedMetersPerSecond = 0, WorldPosition = new(300, 0, 0) };
        if (scenario == "no-scoring") points[42] = points[42] with { Scoring = null };
        if (scenario == "id") points[42] = points[42] with { Scoring = points[42].Scoring! with {VehicleId = 99} };
        if (scenario == "gap") points[42] = points[42] with { SessionElapsedSeconds = 9 };
        if (scenario == "clock") points[42] = points[42] with { SessionElapsedSeconds = 0 };
        var run = PitHistory.Build(session with { Samples = points })[1];
        Assert.Equal(scenario == "garage" ? RunOrigin.Garage : RunOrigin.Unknown, run.Origin);
        Assert.Null(run.PitSeconds);
        Assert.Null(run.RefuelLiters);
        Assert.Null(run.StoppedSeconds);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RejectsOneTickFuelJumpsAndNoisyGauge(bool jump)
    {
        var session = Example();
        var points = session.Samples.Select((p, i) => p with
        {
            FuelLiters = jump ? i >= 45 ? 70 : 50 : 50 + (i % 2) * .2
        }).ToArray();
        var run = PitHistory.Build(session with { Samples = points })[1];
        Assert.Equal(RunOrigin.PitLane, run.Origin);
        Assert.Null(run.RefuelLiters);
    }

    [Fact]
    public void FuelAddedExcludesConsumptionDuringStationaryWaits()
    {
        var session = Example();
        var points = session.Samples.Select((p, i) => p with
        {
            FuelLiters = i switch { <= 41 => 50.01, 42 => 50, 43 => 51, 44 => 52, _ => 51.99 }
        }).ToArray();
        Assert.Equal(2, PitHistory.Build(session with { Samples = points })[1].RefuelLiters!.Value, 6);
    }

    [Fact]
    public void RejectsUnscoredEvenWhenLapFlagIsTrueAndHasNoFallbackForMissingPitStatus()
    {
        var session = Example();
        var unscored = session.Laps[0] with { Timing = new(TimingSource.SectorTransitions, 0, 1, 1, .9, Unscored: true) };
        Assert.Empty(PitHistory.Build(session with { Laps = [unscored] })[0].TimedLaps);
        Assert.Empty(PitHistory.Build(session with { Samples = session.Samples.Select(p => p with {Scoring = null}).ToArray() }));
        Assert.Empty(PitHistory.Build(session with { Samples = [] }));
    }

    private static TelemetrySession Example()
    {
        var frames = Enumerable.Range(0, 90).Select(Frame).ToArray();
        var meta = new SessionMetadata(1, Guid.NewGuid(), "Track", "Layout", "Car", "", "", frames[0].CapturedAtUtc,
            frames[^1].CapturedAtUtc, TelemetryDataSource.LmuSharedMemory, "", null, null, true, "", null);
        return new(1, meta, frames,
            [new(1, 1, 0, 2.9, 2.9, true, true, 30), new(1, 2, 3, 5.9, 2.9, true, true, 30),
             new(1, 3, 6, 8.9, 2.9, true, true, 30)], new(1, "Track", "", default, null, "", [], ""), [], []);
    }

    private static TelemetrySample Frame(int i)
    {
        double t = i / 10d;
        bool pit = i is >= 30 and < 60;
        double fuel = 50 + Math.Clamp(i - 40, 0, 10) * .2;
        var wall = DateTimeOffset.UnixEpoch.AddSeconds(100 + t + (i >= 43 ? 5 : 0));
        return new(1, i, wall, t, i / 30 + 1, i, new(i, 0, 0), Orientation3D.Identity, default, default,
            i is >= 40 and < 50 ? 0 : 10, 4, 5000, 1, 0, 0, 0, fuel, .5, false, false,
            new(4, 5, 4, 6, 0, 0, 0, 0), [], new(20, 32, 0, 0, default, 1),
            new(true, true, true, true, i, 0, 0), 0, "Medium", "Medium")
        { Scoring = new(22, t, 0, 7000, pit, 2, null, null, null) };
    }
}
