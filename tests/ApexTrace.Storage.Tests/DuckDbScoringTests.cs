using ApexTrace.Core;
using DuckDB.NET.Data;

namespace ApexTrace.Storage.Tests;

public sealed class DuckDbScoringTests
{
    [Theory]
    [InlineData(7)] // S1 + S2
    [InlineData(4)] // S2 on its own
    public async Task Events_WaitForActualUpdatesAndRequireIndependentSectorCrossings(int lastSector2)
    {
        var session = await ImportFixture(lastSector2);
        Assert.All(session.Samples, sample => Assert.False(sample.Quality.HasElevation));
        Assert.Null(session.Samples[0].Scoring);
        Assert.True(session.Samples[1].Scoring!.InPits);
        Assert.False(session.Samples[5].Scoring!.InPits);
        Assert.Equal(-1, session.Samples[5].Scoring!.LapStartSeconds);
        Assert.Null(session.Samples[130].Scoring!.LastLapSeconds);
        Assert.Equal(12, session.Samples[131].Scoring!.LastLapSeconds);
        Assert.Null(session.Samples[131].Scoring!.LastSector12Seconds);
        var confirmed = session.Samples[132].Scoring!;
        Assert.Equal(-1, confirmed.VehicleId);
        Assert.Equal(13.18, confirmed.ElapsedSeconds, 6);
        Assert.Equal(13, confirmed.LapStartSeconds);
        Assert.Equal(3, confirmed.LastSector1Seconds);
        Assert.Equal(7, confirmed.LastSector12Seconds);
        var lap = Assert.Single(session.Laps, lap => lap.IsComplete);
        Assert.True(lap.IsValid);
        Assert.Equal(12, lap.LapTimeSeconds);
        Assert.Equal(3, lap.Timing!.Sector1Seconds);
        Assert.Equal(4, lap.Timing.Sector2Seconds);
        Assert.Equal(5, lap.Timing.Sector3Seconds);
    }

    [Fact]
    public async Task Events_UnconfirmedSectorConventionStaysInRawTable()
    {
        var session = await ImportFixture(6);
        Assert.Null(session.Samples[^1].Scoring!.LastSector12Seconds);
        var table = Assert.Single(session.NativeTelemetry!.Tables, table => table.Name == "Last Sector2");
        Assert.Equal(6, table.Columns[1].NumericValues![^1]);
        Assert.Equal(TimingSource.SectorTransitions, Assert.Single(session.Laps, lap => lap.IsComplete).Timing!.Source);
    }

    [Fact]
    public async Task Events_RejectInconsistentLapTimeAndExcludePitLap()
    {
        var session = await ImportFixture(7, lapTime: 42, pitEntry: true);
        var lap = Assert.Single(session.Laps, lap => lap.IsComplete);
        Assert.False(lap.IsValid);
        Assert.True(lap.Timing!.InPits);
        Assert.Null(session.Samples[^1].Scoring!.LastLapSeconds);
        Assert.Null(session.Samples[^1].Scoring!.LastSector1Seconds);
        Assert.Null(session.Samples[^1].Scoring!.LastSector12Seconds);
    }

    private static async Task<TelemetrySession> ImportFixture(int lastSector2, int lapTime = 12, bool pitEntry = false)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ApexTrace-{Guid.NewGuid():N}.duckdb");
        try
        {
            using (var connection = new DuckDBConnection($"Data Source={path}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = $"""
                    CREATE TABLE metadata AS SELECT 'TrackName' AS key, 'Synthetic' AS value;
                    CREATE TABLE "GPS Time" AS SELECT i / 10.0 AS value FROM range(136) AS r(i);
                    CREATE TABLE "GPS Latitude" AS SELECT 45 + sin(i*pi()/60)*0.001 AS value FROM range(136) AS r(i);
                    CREATE TABLE "GPS Longitude" AS SELECT 4 + cos(i*pi()/60)*0.001 AS value FROM range(136) AS r(i);
                    CREATE TABLE "Lap Dist" AS SELECT ((i+110) % 120)*5 AS value FROM range(136) AS r(i);
                    CREATE TABLE "Lap"(ts DOUBLE, value USMALLINT);
                    INSERT INTO "Lap" VALUES (0, 0), (1, 1), (13, 2);
                    CREATE TABLE "In Pits"(ts DOUBLE, value UTINYINT);
                    INSERT INTO "In Pits" VALUES (0.05, 1), (0.45, 0){(pitEntry ? ", (11.2, 1)" : "")};
                    CREATE TABLE "Current Sector"(ts DOUBLE, value UTINYINT);
                    INSERT INTO "Current Sector" VALUES (0, 1), (4, 2), (8, 3), (13, 1);
                    CREATE TABLE "Lap Time"(ts DOUBLE, value FLOAT);
                    INSERT INTO "Lap Time" VALUES (0, 0), (13.1, {lapTime});
                    CREATE TABLE "Last Sector1"(ts DOUBLE, value FLOAT);
                    INSERT INTO "Last Sector1" VALUES (0, 0), (13.15, 3);
                    CREATE TABLE "Last Sector2"(ts DOUBLE, value FLOAT);
                    INSERT INTO "Last Sector2" VALUES (0, 0), (13.18, {lastSector2});
                    """;
                command.ExecuteNonQuery();
            }
            return await new LmuDuckDbImporter().ImportAsync(path);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
