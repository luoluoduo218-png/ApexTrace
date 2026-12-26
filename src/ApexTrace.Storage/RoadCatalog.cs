using System.IO.Compression;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ApexTrace.Core;
using ApexTrace.Track;

namespace ApexTrace.Storage;

/// <summary>The cache contains only observations from one independent source.
/// Blended data never feeds back into the next session as fresh evidence.</summary>
public sealed record RoadRecord(TrackDefinition Basis, RoadLearningInput Learning,
    StoredSessionInfo? Entry = null, bool CacheHit = false);

public sealed record RoadView(IReadOnlyList<TrackPoint> Points, TrackScenery? Scenery,
    int Contributors, int ImprovedStations, string? SurveyFile, string? ModelFile, string Diagnostic)
{
    public bool External => SurveyFile != null || ModelFile != null;
    internal SurveyFrame? SurveyFrame { get; init; }
}

public sealed partial class RoadCatalog(string root)
{
    private const int CacheVersion = 7;
    private const int MaxPayload = 64 * 1024 * 1024;
    private sealed record CacheDocument(int Version, string Fingerprint, string Results, TrackDefinition Basis,
        RoadLearningInput Learning, RoadCrossSection?[] Sections, StoredSessionInfo Entry);

    public string Root { get; } = Path.GetFullPath(root);
    public string SourceDirectory => Path.Combine(Root, "Sources");
    public string CacheDirectory => Path.Combine(Root, "Cache");
    private RoadRecord[] _index = [];
    public IReadOnlyList<RoadRecord> Records => Volatile.Read(ref _index);
    public string? CacheWarning { get; internal set; }

    internal void Publish(List<RoadRecord> entries) => Volatile.Write(ref _index, entries.ToArray());

    public static RoadRecord Build(TelemetrySession prepared)
    {
        var basis = RoadSurfaceReconstructor.Resolve(prepared);
        return new(basis, RoadLearning.Capture(prepared with { Track = basis }));
    }

    // Match LmuRaceResults' date filter. A race this weekend must not
    // invalidate the whole library whenever LMU writes a new results file.
    private static string ResultsFingerprint(string? folder, SessionMetadata session)
    {
        if (!Directory.Exists(folder) || session.DataSource == TelemetryDataSource.DesignTimeSimulation) return "";
        try
        {
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var first = session.StartedAtUtc.UtcDateTime.Date;
            var last = session.EndedAtUtc.UtcDateTime.Date;
            if (last < first) last = first;
            bool any = false;
            foreach (var path in Directory.EnumerateFiles(folder, "*.xml").Order(StringComparer.OrdinalIgnoreCase))
            {
                var info = new FileInfo(path);
                if (info.Name.Length >= 10 && DateTime.TryParseExact(info.Name[..10], "yyyy_MM_dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                    && ((first - day).Days > 1 || (day - last).Days > 1)) continue;
                any = true;
                digest.AppendData(Encoding.UTF8.GetBytes(info.Name));
                if (info.Length > 8 * 1024 * 1024)
                    digest.AppendData(Encoding.UTF8.GetBytes($"{info.Length}|{info.LastWriteTimeUtc.Ticks}"));
                else
                {
                    using var file = File.OpenRead(path);
                    digest.AppendData(SHA256.HashData(file));
                }
            }
            return any ? Convert.ToHexString(digest.GetHashAndReset()) : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "unavailable"; }
    }

    // Use the package contents, not only its name, length or mtime. A replacement
    // recording may deliberately have the original timestamp.
    internal static string Fingerprint(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            131072, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private string CacheFile(string path) => Path.Combine(CacheDirectory,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant()))) + ".atroad");

    public RoadRecord Resolve(TelemetrySession prepared, string? path, string? resultsDirectory)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return Build(prepared);
        string key;
        try { key = Fingerprint(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Build(prepared); }
        var cached = Read(path, key, resultsDirectory);
        if (cached?.Learning.SessionId == prepared.Metadata.SessionId) return cached;
        var record = Build(prepared);
        var entry = LocalSessionRepository.Describe(path, prepared, record.Basis);
        record = record with { Entry = entry };
        Store(record, key, resultsDirectory);
        return record;
    }

    internal RoadRecord? Read(string path, string fingerprint, string? resultsDirectory)
    {
        try
        {
            var file = CacheFile(path);
            if (!File.Exists(file)) return null;
            using var stream = File.OpenRead(file);
            if (stream.Length is <= 32 or > MaxPayload) return null;
            Span<byte> sum = stackalloc byte[32];
            stream.ReadExactly(sum);
            if (!sum.SequenceEqual(SHA256.HashData(stream))) return null;
            stream.Position = 32;
            using var gzip = new GZipStream(stream, CompressionMode.Decompress);
            using var payload = new CachePayload(gzip);
            var doc = JsonSerializer.Deserialize<CacheDocument>(payload);
            if (doc == null || doc.Version != CacheVersion || doc.Fingerprint != fingerprint
                || doc.Learning?.Road == null || doc.Basis?.CenterLine == null || doc.Entry?.Metadata == null
                || doc.Entry.Metadata.SessionId != doc.Learning.SessionId
                || doc.Results != ResultsFingerprint(resultsDirectory, doc.Entry.Metadata)
                || doc.Sections?.Length != doc.Learning.Road.Count || doc.Basis.CenterLine.Count != doc.Sections.Length)
                return null;
            var road = new TrackPoint[doc.Sections.Length];
            for (var i = 0; i < road.Length; i++)
            {
                if (doc.Learning.Road[i] is not { } p || !double.IsFinite(p.X + p.Y + p.ElevationMeters)) return null;
                road[i] = p with { Surface = doc.Sections[i] };
            }
            var info = new FileInfo(path);
            var entry = doc.Entry with { Path = info.FullName, LastModifiedLocal = info.LastWriteTime,
                RoadPoints = doc.Basis.CenterLine };
            return new(doc.Basis, doc.Learning with { Road = road }, entry, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or NotSupportedException) { return null; }
    }

    internal void Store(RoadRecord record, string fingerprint, string? resultsDirectory)
    {
        if (record.Entry is not { } entry) return;
        try
        {
            var results = ResultsFingerprint(resultsDirectory, entry.Metadata);
            if (results == "unavailable") return;
            var doc = new CacheDocument(CacheVersion, fingerprint, results, record.Basis, record.Learning,
                record.Learning.Road.Select(p => p.Surface).ToArray(), entry with { RoadPoints = [] });
            Directory.CreateDirectory(CacheDirectory);
            WriteAtomic(CacheFile(entry.Path), output =>
            {
                // Keep the v7 layout of a SHA-256 prefix followed by GZip data.
                output.Position = 32;
                using var hash = SHA256.Create();
                using (var digest = new CryptoStream(output, hash, CryptoStreamMode.Write, leaveOpen: true))
                using (var gzip = new GZipStream(digest, CompressionLevel.Fastest, leaveOpen: true))
                using (var payload = new CachePayload(gzip))
                    JsonSerializer.Serialize(payload, doc);
                if (output.Length > MaxPayload) throw new InvalidDataException("道路缓存超过容量上限。");
                output.Position = 0;
                output.Write(hash.Hash!);
            }, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException
            or InvalidDataException)
        {
            // Read-only or full disk must not prevent opening a telemetry file.
            CacheWarning = ex.Message;
        }
    }

    // Bound the decompressed length in either direction without retaining a
    // second copy of the entire road mesh in memory. The caller owns the gzip.
    private sealed class CachePayload(GZipStream source) : Stream
    {
        private int _remaining = MaxPayload;
        public override bool CanRead => source.CanRead;
        public override bool CanWrite => source.CanWrite;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Flush() => source.Flush();
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var count = source.Read(buffer[..Math.Min(buffer.Length, _remaining + 1)]);
            Count(count);
            return count;
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Count(buffer.Length);
            source.Write(buffer);
        }

        private void Count(int count)
        {
            if (count > _remaining) throw new InvalidDataException("道路缓存超过容量上限。");
            _remaining -= count;
        }
    }

    internal static void WriteAtomic(string destination, byte[] bytes, bool overwrite) =>
        WriteAtomic(destination, output => output.Write(bytes), overwrite);

    private static void WriteAtomic(string destination, Action<FileStream> write, bool overwrite)
    {
        var tmp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(output);
                output.Flush(true);
            }
            File.Move(tmp, destination, overwrite);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    public RoadView Compose(RoadRecord current, bool external = true)
    {
        var others = Records.Where(r => r.Learning.SessionId != current.Learning.SessionId &&
                !string.IsNullOrWhiteSpace(current.Basis.Name) &&
                string.Equals(r.Basis.Name.Trim(), current.Basis.Name.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Entry?.Metadata.StartedAtUtc)
            .Select(r => r.Learning).ToArray();
        var learned = RoadLearning.Combine(current.Learning, others);
        var view = new RoadView(learned.Points, null, learned.ContributorCount,
            learned.ImprovedStations, null, null, "");
        return external ? Overlay(current.Basis.Name, view) : view;
    }
}
