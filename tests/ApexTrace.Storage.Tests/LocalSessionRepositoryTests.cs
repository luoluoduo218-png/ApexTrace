using ApexTrace.Core;

namespace ApexTrace.Storage.Tests;

public sealed class LocalSessionRepositoryTests
{
    [Fact]
    public async Task Export_WritesMeasuredComparisonAndKeepsResultsOnReopen()
    {
        var samples = Enumerable.Range(1, 2).SelectMany(n => Enumerable.Range(0, 101).Select(i => Sample(i) with
        {
            LapNumber = n, LapDistanceMeters = i * 10, SessionElapsedSeconds = 100 * (n - 1) + i,
            Steering = i is > 25 and < 50 ? .12 : 0,
            Brake = i is >= 20 and <= 32 ? .7 : 0
        })).ToArray();
        var laps = Enumerable.Range(1, 2).Select(n => new LapRecord(1, n, 100 * (n - 1), 100 * n, 100, true, true, 101)
        {
            Timing = new(TimingSource.ResultXml, 100 * (n - 1), 25, 38, 37, 1000, ResultLapNumber: n + 1)
        }).ToArray();
        var metadata = new SessionMetadata(1, Guid.NewGuid(), "Test circuit", "", "GT", "", "Practice",
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddSeconds(200),
            TelemetryDataSource.DesignTimeSimulation, "", null, null, true, "", null);
        var source = new TelemetrySession(1, metadata, samples, laps,
            new(1, metadata.TrackName, "", TrackGeometrySource.RuntimeReconstruction, null, "", [], ""), [], []);
        var package = new ApexTracePackageService();
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.apextrace");
        try
        {
            await package.ExportAsync(source, path);
            var reopened = await package.OpenAsync(path);
            Assert.Equal(laps[0], reopened.Laps[0]);
            using var zip = System.IO.Compression.ZipFile.OpenRead(path);
            using var csv = new StreamReader(zip.GetEntry("corners/corners.csv")!.Open());
            Assert.Contains("zone,entry_m", await csv.ReadLineAsync());
            Assert.Contains("弯组 1", await csv.ReadLineAsync());
            using var line = new StreamReader(zip.GetEntry("analysis/reference-line.json")!.Open());
            Assert.Contains("measured-lap", await line.ReadToEndAsync());
            using var times = new StreamReader(zip.GetEntry("laps/laps.csv")!.Open());
            Assert.Contains("ResultXml,25.0000,38.0000,37.0000", await times.ReadToEndAsync());
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task LibraryPreview_UsesActualContinuousPathWhenNoLapIsComplete()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ApexTrace.Storage.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            var samples = Enumerable.Range(0, 40).Select(index => Sample(index)).ToArray();
            var metadata = new SessionMetadata(
                1,
                Guid.NewGuid(),
                "Partial Path Test",
                "Partial Path Test",
                "Test Car",
                "Test Class",
                "Practice",
                samples[0].CapturedAtUtc,
                samples[^1].CapturedAtUtc,
                TelemetryDataSource.LmuSharedMemory,
                "test",
                null,
                null,
                false,
                "Only a partial lap was captured.",
                null);
            var storedRoad = new TrackDefinition(
                1,
                metadata.TrackName,
                "runtime",
                TrackGeometrySource.RuntimeReconstructionPartial,
                null,
                string.Empty,
                [new TrackPoint(0, 0, -50), new TrackPoint(300, 390, -50)],
                "Synthetic stored road");
            var session = new TelemetrySession(
                1,
                metadata,
                samples,
                [new LapRecord(1, 1, 0, 39, 39, true, false, samples.Length)],
                storedRoad,
                [],
                []);
            var repository = new LocalSessionRepository(directory);

            await repository.SaveAsync(session);
            var entry = Assert.Single(await repository.ListEntriesAsync());

            Assert.Equal(0, entry.CompleteLapCount);
            Assert.Equal(samples.Length, entry.TrackPoints.Count);
            Assert.All(entry.TrackPoints, point => Assert.Equal(0, point.Y, 6));
            Assert.Equal(0, entry.TrackPoints[0].X, 6);
            Assert.Equal(390, entry.TrackPoints[^1].X, 6);
            Assert.NotEmpty(entry.RoadPoints);
            Assert.All(entry.RoadPoints, point => Assert.Equal(-5, point.Y, 6));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task LocalRoadCacheSurvivesReopenRecoversFromDamageAndRetiresRemovedInputs()
    {
        var root = Directory.CreateTempSubdirectory("ApexTrace-library-").FullName;
        try
        {
            var samples = Enumerable.Range(0, 60).Select(Sample).ToArray();
            var metadata = new SessionMetadata(1, Guid.NewGuid(), "Partial", "", "GT", "", "Practice",
                DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddSeconds(59),
                TelemetryDataSource.LmuSharedMemory, "", null, null, false, "", null);
            var session = new TelemetrySession(1, metadata, samples,
                [new LapRecord(1, 1, 0, 59, 59, false, false, samples.Length)],
                new(1, metadata.TrackName, "", TrackGeometrySource.RuntimeReconstructionPartial, null, "", [], ""), [], []);
            var roads = new RoadCatalog(Path.Combine(root, "Tracks"));
            var repository = new LocalSessionRepository(Path.Combine(root, "Sessions"), roads);
            var path = await repository.SaveAsync(session);
            var original = File.ReadAllBytes(path);
            var cold = Assert.Single(await repository.ListEntriesAsync());
            var record = Assert.Single(roads.Records);
            Assert.False(record.CacheHit);
            Assert.NotEmpty(record.Learning.Road);
            var reopened = new RoadCatalog(roads.Root);
            var library = new LocalSessionRepository(repository.RootDirectory, reopened);
            var warm = Assert.Single(await library.ListEntriesAsync());
            Assert.Equal(cold.SampleCount, warm.SampleCount);
            var restored = Assert.Single(reopened.Records);
            Assert.True(restored.CacheHit);
            Assert.Equal(record.Learning.Road.Select(p => p.Surface), restored.Learning.Road.Select(p => p.Surface));
            var results = Directory.CreateDirectory(Path.Combine(root, "Results")).FullName;
            File.WriteAllText(Path.Combine(results, "2026_01_01-new-session.xml"), "<RaceResults/>");
            await library.ListEntriesAsync(results);
            Assert.True(Assert.Single(reopened.Records).CacheHit);
            var related = Path.Combine(results, "1970_01_01-possible-match.xml");
            File.WriteAllText(related, "<RaceResults/>");
            await library.ListEntriesAsync(results);
            Assert.False(Assert.Single(reopened.Records).CacheHit);
            await library.ListEntriesAsync(results);
            Assert.True(Assert.Single(reopened.Records).CacheHit);
            File.Delete(related);
            await library.ListEntriesAsync();
            Assert.False(Assert.Single(reopened.Records).CacheHit);
            string cache = Assert.Single(Directory.GetFiles(roads.CacheDirectory, "*.atroad"));
            var damaged = File.ReadAllBytes(cache);
            damaged[^5] ^= 64;
            File.WriteAllBytes(cache, damaged);
            await library.ListEntriesAsync();
            Assert.False(Assert.Single(reopened.Records).CacheHit);
            Assert.Equal(original, File.ReadAllBytes(path));
            await library.ListEntriesAsync();
            Assert.True(Assert.Single(reopened.Records).CacheHit);
            var stamp = File.GetLastWriteTimeUtc(path);
            File.WriteAllBytes(path, new byte[original.Length]);
            File.SetLastWriteTimeUtc(path, stamp);
            Assert.Empty(await library.ListEntriesAsync());
            Assert.Empty(reopened.Records);
            File.WriteAllBytes(path, original);
            Assert.Single(await library.ListEntriesAsync());
            File.Delete(path);
            Assert.Empty(await library.ListEntriesAsync());
            Assert.Empty(reopened.Layouts());
        }
        finally { Directory.Delete(root, true); }
    }

    private static TelemetrySample Sample(int index) => new(
        1,
        index,
        DateTimeOffset.UnixEpoch.AddSeconds(index),
        index,
        1,
        index / 10 * 100,
        new Vector3D(index * 10, 0, 0),
        Orientation3D.Identity,
        default,
        default,
        10,
        1,
        1000,
        0.5,
        0,
        0,
        0,
        50,
        0,
        false,
        false,
        new VehicleControlSettings(0, 0, 0, 0, 0, 0, 0, 0),
        [WheelSample.Empty, WheelSample.Empty, WheelSample.Empty, WheelSample.Empty],
        new EnvironmentSample(20, 30, 0, 0, default, 0),
        new SampleQuality(true, true, true, true, index, 0, 0),
        PathLateralMeters: 5,
        TrackEdgeMeters: 7);
}
