using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using ApexTrace.Core;
using Parquet;
using Parquet.Serialization;

namespace ApexTrace.Storage.Tests;

public sealed class PackageStreamingTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ApexTrace-Streaming-");
    private readonly ApexTracePackageService _package = new();

    public void Dispose() => _root.Delete(true);

    [Fact]
    public async Task StreamedArchivePreservesEveryDigestAndRoundTripsBothParquetRowGroups()
    {
        var session = Recording(4099);
        var path = await _package.ExportAsync(session, Path.Combine(_root.FullName, "stream"));
        Assert.EndsWith(".apextrace", path);
        Assert.Empty(_root.EnumerateFiles("*.tmp"));
        var reopened = await _package.OpenAsync(path);
        Assert.Equal(session.Metadata, reopened.Metadata);
        Assert.Equal(session.Samples.Count, reopened.Samples.Count);
        Assert.Equal(session.Samples[^1].Scoring, reopened.Samples[^1].Scoring);
        Assert.Equal(7, reopened.Samples[^1].Wheels[0].SurfaceType);
        var table = Assert.Single(reopened.NativeTelemetry!.Tables);
        Assert.True(double.IsNaN(table.Columns[0].NumericValues![1]));
        Assert.Equal(double.NegativeInfinity, table.Columns[0].NumericValues![2]);
        Assert.Equal("轻", table.Columns[1].TextValues![0]);
        Assert.Null(table.Columns[1].TextValues![1]);

        using var archive = ZipFile.OpenRead(path);
        await using var manifestStream = archive.GetEntry("manifest.json")!.Open();
        using var manifest = await JsonDocument.ParseAsync(manifestStream);
        Assert.Equal(1, manifest.RootElement.GetProperty("packageSchemaVersion").GetInt32());
        Assert.Equal(session.Samples.Count, manifest.RootElement.GetProperty("sampleCount").GetInt32());
        var files = manifest.RootElement.GetProperty("files");
        Assert.Equal(archive.Entries.Count - 2, files.EnumerateObject().Count());
        var sums = new Dictionary<string, string>();
        using (var reader = new StreamReader(archive.GetEntry("checksums.sha256")!.Open()))
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                var parts = line.Split("  ");
                sums.Add(parts[1], parts[0]);
            }
        }
        Assert.Equal(archive.Entries.Count - 1, sums.Count);
        foreach (var entry in archive.Entries.Where(e => e.FullName != "checksums.sha256"))
        {
            await using var content = entry.Open();
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(content));
            Assert.Equal(actual, sums[entry.FullName]);
            if (entry.FullName != "manifest.json") Assert.Equal(actual, files.GetProperty(entry.FullName).GetString());
        }

        using (var reader = new StreamReader(archive.GetEntry("telemetry/samples.csv")!.Open()))
        {
            Assert.StartsWith("sequence,", await reader.ReadLineAsync());
            int count = 0;
            string? last = null;
            while (await reader.ReadLineAsync() is { } row)
            {
                last = row;
                count++;
            }
            Assert.Equal(session.Samples.Count, count);
            Assert.EndsWith(",-0.123,7.000,7,0,0,0", last);
        }

        // The reader seeks to column offsets in a file originally produced on
        // a non-seekable hashing stream. Check the incomplete final group too.
        await using var parquet = File.Create(Path.Combine(_root.FullName, "samples.parquet"));
        await using (var content = archive.GetEntry("telemetry/samples.parquet")!.Open())
            await content.CopyToAsync(parquet);
        parquet.Position = 0;
        await using (var reader = await ParquetReader.CreateAsync(parquet, leaveStreamOpen: true))
        {
            Assert.Equal(2, reader.RowGroupCount);
            using var group = reader.OpenRowGroupReader(0);
            Assert.Equal(4096, group.RowCount);
        }
        parquet.Position = 0;
        var tail = (await ParquetSerializer.DeserializeAsync<ParquetValues>(parquet, rowGroupIndex: 1)).Data;
        Assert.Equal([4096L, 4097L, 4098L], tail.Select(p => p.Sequence));
        Assert.Null(tail[0].PathLateralMeters);
        Assert.Equal(-.123, tail[^1].PathLateralMeters);
        Assert.Equal(7, tail[^1].SurfaceFrontLeft);
    }

    [Fact]
    public async Task SavingWithIndexProducesAWarmLibraryIdenticalToAFreshColdIndex()
    {
        var catalog = new RoadCatalog(Path.Combine(_root.FullName, "Tracks"));
        var library = new LocalSessionRepository(_root.FullName, catalog);
        var results = _root.CreateSubdirectory("Results").FullName;
        var xml = Path.Combine(results, "1970_01_01-session.xml");
        await File.WriteAllTextAsync(xml, "<RaceResults/>");
        var recording = Recording(160);
        var path = await library.SaveAndIndexAsync(recording, results);
        Assert.Null(catalog.CacheWarning);
        var cache = Assert.Single(Directory.EnumerateFiles(catalog.CacheDirectory, "*.atroad"));
        await using (var file = File.OpenRead(cache))
        {
            var expected = new byte[32];
            await file.ReadExactlyAsync(expected);
            Assert.Equal(expected, await SHA256.HashDataAsync(file));
            file.Position = 32;
            await using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var json = await JsonDocument.ParseAsync(gzip);
            Assert.Equal(7, json.RootElement.GetProperty("Version").GetInt32());
        }

        var reloaded = new RoadCatalog(catalog.Root);
        var freshLibrary = new LocalSessionRepository(_root.FullName, reloaded);
        var warm = Assert.Single(await freshLibrary.ListEntriesAsync(results));
        Assert.True(Assert.Single(reloaded.Records).CacheHit);
        Assert.Equal(recording.Metadata.SessionId, warm.Metadata.SessionId);
        Assert.Equal(recording.Samples.Count, warm.SampleCount);
        Assert.NotEmpty(warm.TrackPoints);
        Assert.NotEmpty(warm.RoadPoints);

        File.Delete(xml);
        var cold = Assert.Single(await freshLibrary.ListEntriesAsync(results));
        Assert.False(Assert.Single(reloaded.Records).CacheHit);
        Assert.Equal(warm.SampleCount, cold.SampleCount);
        Assert.Equal(warm.TrackPoints.Select(p => (p.X, p.Y)), cold.TrackPoints.Select(p => (p.X, p.Y)));
        Assert.Equal(warm.RoadPoints.Select(p => (p.X, p.Y)), cold.RoadPoints.Select(p => (p.X, p.Y)));

        var replacement = Recording(60);
        Assert.Equal(path, await library.SaveAsync(replacement));
        var changed = Assert.Single(await freshLibrary.ListEntriesAsync(results));
        Assert.False(Assert.Single(reloaded.Records).CacheHit);
        Assert.Equal(replacement.Metadata.SessionId, changed.Metadata.SessionId);
        Assert.Equal(replacement.Samples.Count, changed.SampleCount);
        Assert.Equal("保留原始通道", (await library.OpenAsync(path)).NativeTelemetry!.Diagnostic);
    }

    [Fact]
    public async Task UnwritableCacheStillLeavesACompleteRecording()
    {
        var catalog = new RoadCatalog(Path.Combine(_root.FullName, "Tracks"));
        Directory.CreateDirectory(catalog.Root);
        await File.WriteAllTextAsync(catalog.CacheDirectory, "cache path is a file");
        var library = new LocalSessionRepository(_root.FullName, catalog);
        var recording = Recording(120);
        var path = await library.SaveAndIndexAsync(recording, null);
        Assert.False(string.IsNullOrWhiteSpace(catalog.CacheWarning));
        Assert.Equal(recording.Metadata, (await library.OpenAsync(path)).Metadata);
        Assert.Equal("cache path is a file", await File.ReadAllTextAsync(catalog.CacheDirectory));
        Assert.Empty(_root.EnumerateFiles("*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task InterruptedWriteDoesNotReplaceExistingSessionOrLeaveAStagingFile()
    {
        var session = Recording(16);
        var path = await _package.ExportAsync(session, Path.Combine(_root.FullName, "saved"));
        using var cts = new CancellationTokenSource();
        var interrupted = session with
        {
            NativeTelemetry = new(new CancelOnRead<NativeTelemetryTable>(session.NativeTelemetry!.Tables, cts), "")
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _package.ExportAsync(interrupted, path, cts.Token));
        Assert.Empty(_root.EnumerateFiles("*.tmp"));
        Assert.Single(_root.EnumerateFiles());
        Assert.Equal("保留原始通道", (await _package.OpenAsync(path)).NativeTelemetry!.Diagnostic);
    }

    private sealed class CancelOnRead<T>(IReadOnlyList<T> values, CancellationTokenSource cts) : IReadOnlyList<T>
    {
        public int Count => values.Count;
        public T this[int index] { get { cts.Cancel(); return values[index]; } }
        public IEnumerator<T> GetEnumerator()
        {
            cts.Cancel();
            return values.GetEnumerator();
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class ParquetValues
    {
        public long Sequence { get; set; }
        public double? PathLateralMeters { get; set; }
        public byte SurfaceFrontLeft { get; set; }
    }

    private static TelemetrySession Recording(int count)
    {
        var epoch = DateTimeOffset.UnixEpoch;
        var samples = Enumerable.Range(0, count).Select(i => new TelemetrySample(1, i, epoch.AddSeconds(.02 * i),
            .02 * i, 1, .5 * i, new(.5 * i, 0, 1), Orientation3D.Identity, default, default, 25,
            3, 4100, .5, .05, -.12, 0, 45, .5, false, false, new(4, 5, 1, 3, 0, 0, 0, 0),
            i == count - 1 ? [WheelSample.Empty with { SurfaceType = 7 }] : [],
            new(19, 31, 0, 0, default, 2), new(true, true, true, true, i, 0, 0),
            PathLateralMeters: i == count - 1 ? -.123 : null, TrackEdgeMeters: 7)
        {
            Scoring = new(11, .02 * i, 0, 2500, false, 2, null, null, null, new(.5 * i, 0, 1), 0)
        }).ToArray();
        return new(1, new(1, Guid.NewGuid(), "流式试验", "", "GT", "", "Practice", epoch,
            samples[^1].CapturedAtUtc, TelemetryDataSource.LmuSharedMemory, "", null, null, true, "", null),
            samples, [], new(1, "流式试验", "", TrackGeometrySource.RuntimeReconstruction, null, "", [], ""), [], [])
        {
            NativeTelemetry = new([new("main", "sensors", [
                new("channel", "DOUBLE", [1, double.NaN, double.NegativeInfinity], null, []),
                new("text", "VARCHAR", null, ["轻", null, "重"], [1])], 3)], "保留原始通道")
        };
    }
}
