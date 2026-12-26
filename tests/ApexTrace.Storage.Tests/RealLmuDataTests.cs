using System.IO.Compression;
using ApexTrace.Core;
using ApexTrace.Storage;
using ApexTrace.Track;
using DuckDB.NET.Data;

namespace ApexTrace.Storage.Tests;

[Trait("Category", "LmuDuckDb")]
public sealed class RealLmuDataTests
{
    private static string TelemetryDirectory => Path.Combine(Environment.GetEnvironmentVariable("LMU_HOME")
        ?? @"D:\SteamLibrary\steamapps\common\Le Mans Ultimate", "UserData", "Telemetry");
    private const string Spa = "Spa.duckdb";
    private const string EmptySpa = "EmptySpa.duckdb";
    private const string LongBeach = "LongBeach.duckdb";

    private sealed class NativeRecordingFactAttribute : FactAttribute
    {
        public NativeRecordingFactAttribute(string name)
        {
            if (!File.Exists(LocalRecordings.Resolve(TelemetryDirectory, name))) Skip = "Local LMU recording not installed.";
        }
    }

    [NativeRecordingFact(Spa)]
    public async Task SpaOfficialDuckDb_ImportsActualSamplesAndStaysPartial()
    {
        var path = LocalRecordings.Resolve(TelemetryDirectory, Spa);
        var session = await new LmuDuckDbImporter().ImportAsync(path);

        Assert.Equal(TelemetryDataSource.LmuNativeDuckDb, session.Metadata.DataSource);
        Assert.Contains("Spa", session.Metadata.TrackName);
        Assert.Equal(4570, session.Samples.Count);
        Assert.InRange(session.DurationSeconds, 45.67, 45.71);
        Assert.True(session.Samples.Max(sample => sample.LapDistanceMeters) > 1400);
        Assert.All(session.Samples, sample => { Assert.InRange(sample.Throttle, 0, 1); Assert.InRange(sample.Brake, 0, 1); });
        Assert.Contains("中性", session.Samples[0].FrontTireCompound);
        Assert.Contains("中性", session.Samples[0].RearTireCompound);
        Assert.Equal("微云", session.Metadata.WeatherConditions);
        Assert.Equal(-1, session.Samples[0].Environment.RainFraction);
        Assert.Equal(0, session.Samples[0].ElectricMotorState);
        Assert.All(session.Samples, sample => Assert.NotNull(sample.PathLateralMeters));
        Assert.All(session.Samples, sample => Assert.NotNull(sample.TrackEdgeMeters));
        Assert.All(session.Samples, sample =>
        {
            Assert.False(sample.Quality.HasElevation);
            Assert.NotNull(sample.Scoring);
            Assert.Equal(sample.SessionElapsedSeconds < 140.2, sample.Scoring.InPits);
            Assert.Null(sample.Scoring.LastLapSeconds);
            Assert.Null(sample.Scoring.LastSector1Seconds);
            Assert.Null(sample.Scoring.LastSector12Seconds);
        });
        var afterPitExit = session.Samples.First(sample => !sample.Scoring!.InPits);
        Assert.Equal(140.205, afterPitExit.SessionElapsedSeconds, 6);
        Assert.Equal(140.2, afterPitExit.Scoring!.ElapsedSeconds, 6);
        Assert.Contains(session.Samples.SelectMany(sample => sample.Wheels), wheel => wheel.SurfaceType == 5);
        Assert.Contains(session.Samples, sample => sample.PathLateralMeters < 0
            && sample.TrackEdgeMeters < 0
            && (sample.Wheels[0].SurfaceType == 5 || sample.Wheels[2].SurfaceType == 5));
        Assert.Contains(session.Track.CenterLine, point => point.HasLeftCurb || point.HasRightCurb);
        var nativeTables = Assert.IsType<NativeTelemetryData>(session.NativeTelemetry).Tables;
        Assert.Equal(ReadSourceTableNames(path), nativeTables.Select(table => $"{table.Schema}.{table.Name}"));
        var gpsTime = Assert.Single(nativeTables, table => table.Name == "GPS Time");
        Assert.Equal(session.Samples.Count, gpsTime.RowCount);
        Assert.Equal(gpsTime.RowCount, Assert.Single(gpsTime.Columns).NumericValues!.Length);
        Assert.Contains(nativeTables, table => table.Name == "metadata");
        Assert.All(session.Laps, lap => Assert.False(lap.IsComplete));
        Assert.False(session.Metadata.IsComplete);
        var basis = RoadSurfaceReconstructor.Resolve(session);
        var road = RoadSurfaceReconstructor.Build(basis, session.Samples, session.Laps);
        Assert.NotEmpty(road);
        Assert.All(road, p =>
        {
            Assert.False(p.Surface!.AllowClosure);
            Assert.False(p.Surface.HasElevation);
            Assert.Null(p.Surface.BankSlope);
            Assert.Null(p.Surface.Grade);
            Assert.False(p.IsTimingLine);
        });
        var paths = RoadMeshBuilder.Build(road, road[0].Surface!.AllowClosure);
        Assert.NotEmpty(paths);
        Assert.All(paths, p => Assert.NotEqual((p[0].X, p[0].Y), (p[^1].X, p[^1].Y)));
    }

    [NativeRecordingFact(LongBeach)]
    public async Task LongBeachPartialRecording_StaysInPitsWithoutLapTimes()
    {
        var session = await new LmuDuckDbImporter().ImportAsync(LocalRecordings.Resolve(TelemetryDirectory, LongBeach));
        Assert.Equal(500, session.Samples.Count);
        Assert.All(session.Samples, sample =>
        {
            Assert.False(sample.Quality.HasElevation);
            Assert.True(sample.Scoring!.InPits);
            Assert.Null(sample.Scoring.LastLapSeconds);
        });
        Assert.All(session.Laps, lap =>
        {
            Assert.False(lap.IsValid);
            Assert.False(lap.IsComplete);
            Assert.True(lap.Timing!.InPits);
        });
    }

    [NativeRecordingFact(EmptySpa)]
    public async Task EmptySpaRecording_ReportsMissingGpsClock()
    {
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new LmuDuckDbImporter().ImportAsync(LocalRecordings.Resolve(TelemetryDirectory, EmptySpa)));
        Assert.Contains("GPS Time", error.Message);
    }

    [NativeRecordingFact(Spa)]
    public async Task ImportedRecording_RoundTripsThroughApexTracePackage()
    {
        var service = new ApexTracePackageService();
        var source = await new LmuDuckDbImporter().ImportAsync(LocalRecordings.Resolve(TelemetryDirectory, Spa));
        var output = Path.Combine(Path.GetTempPath(), "ApexTrace.Tests", Guid.NewGuid() + ".apextrace");
        try
        {
            await service.ExportAsync(source, output);
            using (var archive = ZipFile.OpenRead(output))
            {
                Assert.NotNull(archive.GetEntry("manifest.json"));
                Assert.True(archive.GetEntry("telemetry/samples.parquet")!.Length > 0);
                Assert.True(archive.GetEntry("telemetry/samples.csv")!.Length > 0);
                Assert.True(archive.GetEntry("preview/session.png")!.Length > 0);
            }
            var reopened = await service.OpenAsync(output);
            Assert.Equal(source.Samples.Count, reopened.Samples.Count);
            Assert.Equal(source.Metadata.SessionId, reopened.Metadata.SessionId);
            Assert.Equal(source.Samples[0].Scoring, reopened.Samples[0].Scoring);
            Assert.False(reopened.Samples[0].Quality.HasElevation);
            var reopenedNative = Assert.IsType<NativeTelemetryData>(reopened.NativeTelemetry);
            Assert.Equal(source.NativeTelemetry!.Tables.Count, reopenedNative.Tables.Count);
            var sourceRpm = Assert.Single(source.NativeTelemetry.Tables, table => table.Name == "Engine RPM");
            var reopenedRpm = Assert.Single(reopenedNative.Tables, table => table.Name == "Engine RPM");
            Assert.Equal(sourceRpm.RowCount, reopenedRpm.RowCount);
            Assert.Equal(sourceRpm.Columns[0].NumericValues, reopenedRpm.Columns[0].NumericValues);
        }
        finally
        {
            if (File.Exists(output)) File.Delete(output);
        }
    }

    private static string[] ReadSourceTableNames(string path)
    {
        using var connection = new DuckDBConnection($"Data Source={path};access_mode=read_only");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT table_schema, table_name FROM information_schema.tables " +
                              "WHERE table_type = 'BASE TABLE' AND table_schema NOT IN ('information_schema', 'pg_catalog') " +
                              "ORDER BY table_schema, table_name";
        using var reader = command.ExecuteReader();
        var names = new List<string>();
        while (reader.Read()) names.Add($"{reader.GetString(0)}.{reader.GetString(1)}");
        return names.ToArray();
    }
}
