using System.IO.MemoryMappedFiles;
using ApexTrace.Core;
using ApexTrace.Lmu;

namespace ApexTrace.Lmu.Tests;

/// <summary>
/// Independent offsets from the MSVC x64 layout. No LMU process or files needed.
/// The anonymous mapping has only the meaningful bytes and no tail padding.
/// </summary>
public sealed class PlayerSnapshotTests
{
    private const int Scoring = 1632;
    private const int Vehicle = 2192 + 584;
    private const int Telemetry = 128464;
    private const int Player = 128468 + 1888 * 103;

    private static MemoryMappedFile MakeFixture()
    {
        var fixture = MemoryMappedFile.CreateNew(null, 324820);
        using var data = fixture.CreateViewAccessor();
        data.Write(Telemetry, (byte)104);
        data.Write(Telemetry + 1, (byte)103);
        data.Write(Telemetry + 2, true);
        data.Write(Player, 731);
        data.Write(Player + 12, 731.812);
        data.Write(Player + 20, 5);
        data.Write(Player + 24, 731.7891);
        data.Write(Player + 160, 132.10);
        data.Write(Player + 184, 3d);
        data.Write(Player + 200, -4d);
        data.Write(Player + 312, -0.63);
        data.Write(Player + 600, 0);
        data.Write(Player + 745, true);
        data.Write(Player + 746, true);
        data.Write(Player + 848 + 3 * 260 + 128, 350.15);
        data.Write(Player + 848 + 3 * 260 + 176, (byte)5);
        data.Write(Scoring + 68, 731.701);
        data.Write(Scoring + 88, 3187.4);
        data.Write(Scoring + 104, 2);
        data.Write(Vehicle, 731);
        data.Write(Vehicle + 102, (sbyte)1);
        data.Write(Vehicle + 104, 3174.6);
        data.Write(Vehicle + 112, -1.4);
        data.Write(Vehicle + 120, -7.6);
        data.Write(Vehicle + 152, 27.4351);
        data.Write(Vehicle + 160, 57.8782);
        data.Write(Vehicle + 168, 83.5110);
        data.Write(Vehicle + 196, true);
        data.Write(Vehicle + 256, 648.2781);
        data.Write(Vehicle + 264, 128.43);
        data.Write(Vehicle + 272, 4.5);
        data.Write(Vehicle + 280, -52.3);
        data.Write(Vehicle + 506, (byte)2);
        return fixture;
    }

    private static TelemetrySample Read(LmuSharedMemoryReader reader)
    {
        Assert.True(reader.TryReadConsistentSnapshot(out var sample, out var counter));
        Assert.NotNull(sample);
        Assert.Equal(sample.Quality.TelemetryEventCounter, counter);
        return sample;
    }

    [Fact]
    public async Task Snapshot_PreservesSeparateClocksPositionsAndCumulativeSectorTime()
    {
        await using var reader = new LmuSharedMemoryReader(MakeFixture());
        var sample = Read(reader);
        Assert.Equal(5, sample.LapNumber);
        Assert.Equal(0, sample.CurrentSector);
        Assert.Equal(731.812, sample.SessionElapsedSeconds);
        Assert.Equal(132.1, sample.WorldPosition.X);
        Assert.Equal(5, sample.SpeedMetersPerSecond);
        Assert.Equal(-0.63, sample.YawRateRaw);
        Assert.Equal(3174.6, sample.LapDistanceMeters);
        Assert.Equal(-1.4, sample.PathLateralMeters);
        Assert.Equal(-7.6, sample.TrackEdgeMeters);
        Assert.True(sample.AbsActive);
        Assert.False(sample.TcActive);
        Assert.False(sample.Quality.IsLapValid);
        Assert.Equal(77, sample.Wheels[3].SurfaceLeftCelsius, 6);
        Assert.Equal(5, sample.Wheels[3].SurfaceType);
        Assert.Equal(new ScoringSnapshot(731, 731.701, 731.7891, 3187.4, false,
            2, 83.5110, 27.4351, 57.8782, new Vector3D(128.43, 4.5, -52.3), 648.2781),
            sample.Scoring);
    }

    [Theory]
    [InlineData(int.MinValue | 2, false, 2, true)]
    [InlineData(1, true, 1, true)]
    [InlineData(0, false, 0, false)]
    [InlineData(-1, false, -1, false)]
    public async Task Snapshot_DecodesPitBitIndependentlyOfSector(int raw, bool inPits, int sector, bool expected)
    {
        var fixture = MakeFixture();
        await using var reader = new LmuSharedMemoryReader(fixture);
        using var data = fixture.CreateViewAccessor();
        data.Write(Player + 600, raw);
        data.Write(Vehicle + 198, inPits);
        var sample = Read(reader);
        Assert.Equal(sector, sample.CurrentSector);
        Assert.Equal(expected, sample.Scoring!.InPits);
    }

    [Fact]
    public async Task Snapshot_UnavailableTimesAndFlagsRemainUnknown()
    {
        var fixture = MakeFixture();
        await using var reader = new LmuSharedMemoryReader(fixture);
        using var data = fixture.CreateViewAccessor();
        data.Write(Vehicle + 152, 0d);
        data.Write(Vehicle + 160, double.NaN);
        data.Write(Vehicle + 168, -1d);
        data.Write(Vehicle + 506, byte.MaxValue);
        var scoring = Read(reader).Scoring!;
        Assert.Null(scoring.LastLapSeconds);
        Assert.Null(scoring.LastSector1Seconds);
        Assert.Null(scoring.LastSector12Seconds);
        Assert.Null(scoring.CountLapFlag);
    }

    [Fact]
    public async Task Snapshot_DoesNotCarryStaleScoringAfterPlayerMismatch()
    {
        var fixture = MakeFixture();
        await using var reader = new LmuSharedMemoryReader(fixture);
        using var data = fixture.CreateViewAccessor();
        Assert.NotNull(Read(reader).Scoring);
        data.Write(Vehicle + 197, (byte)2);
        var sample = Read(reader);
        Assert.Null(sample.Scoring);
        Assert.False(sample.Quality.IsPlayerResolved);
        Assert.False(sample.Quality.IsLapDistanceValid);
        Assert.True(sample.Quality.IsWorldPositionValid);
        Assert.Null(sample.TrackEdgeMeters);
        Assert.Equal(0, reader.CurrentContext!.LastLapTimeSeconds);
    }

    [Fact]
    public async Task Snapshot_RejectsInvalidBoundsAndNonFiniteClocks()
    {
        var fixture = MakeFixture();
        await using var reader = new LmuSharedMemoryReader(fixture);
        using var data = fixture.CreateViewAccessor();
        data.Write(Scoring + 104, 105);
        Assert.False(reader.TryReadConsistentSnapshot(out _, out _));
        data.Write(Scoring + 104, 2);
        data.Write(Telemetry + 1, (byte)104);
        Assert.False(reader.TryReadConsistentSnapshot(out _, out _));
        data.Write(Telemetry + 1, (byte)103);
        data.Write(Player + 12, double.PositiveInfinity);
        Assert.False(reader.TryReadConsistentSnapshot(out _, out _));
    }

    [Fact]
    public async Task Snapshot_ClocksAdvanceIndependentlyOfQueueAndDuplicatePolls()
    {
        var fixture = MakeFixture();
        await using var reader = new LmuSharedMemoryReader(fixture);
        using var data = fixture.CreateViewAccessor();
        var first = Read(reader);
        data.Write(40, 11u);
        data.Write(44, 10u);
        var duplicate = Read(reader);
        Assert.Equal(first.Quality, duplicate.Quality);
        Assert.Equal(first.Sequence, duplicate.Sequence);
        data.Write(Player + 12, 731.822);
        var next = Read(reader);
        Assert.Equal(first.Quality.TelemetryEventCounter + 1, next.Quality.TelemetryEventCounter);
        Assert.Equal(first.Quality.ScoringEventCounter, next.Quality.ScoringEventCounter);
        data.Write(Scoring + 68, 731.815);
        var scoringUpdate = Read(reader);
        Assert.Equal(next.Quality.TelemetryEventCounter, scoringUpdate.Quality.TelemetryEventCounter);
        Assert.Equal(next.Quality.ScoringEventCounter + 1, scoringUpdate.Quality.ScoringEventCounter);
    }
}
