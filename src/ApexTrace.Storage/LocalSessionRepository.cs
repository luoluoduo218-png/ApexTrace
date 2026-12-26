using ApexTrace.Analysis;
using System.Text.Json;
using ApexTrace.Core;
using ApexTrace.Track;

namespace ApexTrace.Storage;

public sealed record StoredSessionInfo(
    string Path,
    SessionMetadata Metadata,
    long FileSizeBytes,
    DateTime LastModifiedLocal,
    int SampleCount,
    int CompleteLapCount,
    int ValidLapCount,
    double DurationSeconds,
    IReadOnlyList<TrackPoint> TrackPoints,
    double? BestLapTimeSeconds,
    double TrackLengthMeters,
    double AmbientTemperatureCelsius,
    double TrackTemperatureCelsius)
{
    public string LapCountText => $"{CompleteLapCount} / {ValidLapCount}";
    public string FileSizeText => FileSizeBytes >= 1_048_576
        ? $"{FileSizeBytes / 1_048_576d:F1} MB"
        : $"{FileSizeBytes / 1024d:F1} KB";
    public string BestLapTimeText => BestLapTimeSeconds is { } seconds
        ? TimeSpan.FromMilliseconds(Math.Round(seconds * 1000, MidpointRounding.AwayFromZero)).ToString(seconds >= 3600 ? @"hh\:mm\:ss\.fff" : @"mm\:ss\.fff")
        : "--:--.---";
    public string DurationText => TimeSpan.FromSeconds(Math.Max(0, DurationSeconds)).ToString(DurationSeconds >= 3600 ? @"hh\:mm\:ss" : @"mm\:ss");
    public string TrackLengthText => TrackLengthMeters > 0 ? $"{TrackLengthMeters / 1000:F3} km" : "--";
    public string TemperatureText => $"{AmbientTemperatureCelsius:F0}°C";
    public IReadOnlyList<TrackPoint> RoadPoints { get; init; } = [];
    public TrackGeometrySource TrackSource { get; init; } = TrackGeometrySource.RuntimeReconstruction;
    public string TrackDiagnostic { get; init; } = string.Empty;
    public string? MatchedLayout { get; init; }
    public string DisplayTrackName => MatchedLayout ?? Metadata.TrackName;
    public string TrackDataStatusText => MatchedLayout != null ? "布局已按完整圈匹配 · 与记录标签不同"
        : TrackSource is TrackGeometrySource.OfficialAiw or TrackGeometrySource.OfficialGeometry
        ? "官方赛道几何"
        : RoadPoints.Any(point => point.PathLateralMeters.HasValue)
            ? RoadPoints.Any(point => point.HasLeftCurb || point.HasRightCurb)
                ? "遥测道路基准 · 已观测路肩"
                : "遥测道路基准 · 未观测到路肩"
            : "旧记录 · 道路为多圈估算 · 未采集路肩";
}

public sealed class LocalSessionRepository(string rootDirectory, RoadCatalog? roads = null) : ISessionRepository
{
    public RoadCatalog? Roads { get; } = roads;
    private readonly ApexTracePackageService _packages = new();
    public string RootDirectory => Path.GetFullPath(rootDirectory);

    private string SessionPath(TelemetrySession session)
    {
        var safeTrack = string.Concat(session.Metadata.TrackName.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character));
        var fileName = $"{safeTrack}_{session.Metadata.StartedAtUtc:yyyy-MM-dd_HH-mm-ss}.apextrace";
        return Path.Combine(rootDirectory, fileName);
    }

    public Task<string> SaveAsync(TelemetrySession session, CancellationToken cancellationToken = default) =>
        _packages.ExportAsync(session, SessionPath(session), cancellationToken);

    /// <summary>
    /// Save and prepare the next library refresh using the already loaded
    /// recording. Avoid materializing another full copy of a long race.
    /// </summary>
    public async Task<string> SaveAndIndexAsync(TelemetrySession session, string? resultsDirectory,
        CancellationToken cancellationToken = default)
    {
        if (Roads == null) return await SaveAsync(session, cancellationToken).ConfigureAwait(false);
        var saved = await _packages.ExportForIndexAsync(session, SessionPath(session), cancellationToken)
            .ConfigureAwait(false);
        // Publication is the commit point. Cancellation or an unavailable
        // cache after this point cannot turn a successful save into a failure.
        if (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Run(() =>
                {
                    // Fitted surfaces are transient replay data omitted by
                    // session.json. Never feed those back into road learning.
                    var track = session.Track;
                    if (track.CenterLine.Any(p => p.Surface != null))
                        track = track with { CenterLine = track.CenterLine.Select(p => p with { Surface = null }).ToArray() };
                    IndexSession(saved.Path, session with { Track = track }, resultsDirectory, saved.Fingerprint, null);
                }).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                or InvalidDataException or ArgumentException or InvalidOperationException)
            {
                Roads.CacheWarning = ex.Message;
            }
        }
        return saved.Path;
    }

    public Task<TelemetrySession> OpenAsync(string path, CancellationToken cancellationToken = default) =>
        _packages.OpenAsync(path, cancellationToken);

    public async Task<IReadOnlyList<SessionMetadata>> ListAsync(CancellationToken cancellationToken = default)
        => (await ListEntriesAsync(cancellationToken)).Select(entry => entry.Metadata).ToArray();

    public Task<IReadOnlyList<StoredSessionInfo>> ListEntriesAsync(CancellationToken cancellationToken = default) =>
        ListEntriesAsync(null, cancellationToken);

    public async Task<IReadOnlyList<StoredSessionInfo>> ListEntriesAsync(string? resultsDirectory,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(rootDirectory))
        {
            Roads?.Publish([]);
            return [];
        }

        var index = new List<RoadRecord>();
        var result = new List<StoredSessionInfo>();
        foreach (var path in Directory.EnumerateFiles(rootDirectory, "*.apextrace"))
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fingerprint = Roads is null ? "" : RoadCatalog.Fingerprint(path);
                if (Roads?.Read(path, fingerprint, resultsDirectory) is { Entry: not null } cached)
                {
                    result.Add(cached.Entry);
                    index.Add(cached);
                    continue;
                }
                var session = await _packages.OpenForIndexAsync(path, cancellationToken).ConfigureAwait(false);
                result.Add(IndexSession(path, session, resultsDirectory, fingerprint, index));
            }
            catch (Exception error) when (error is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
            {
                // One damaged package must not prevent the library from opening.
            }
        }

        Roads?.Publish(index);
        return result.OrderByDescending(entry => entry.Metadata.StartedAtUtc).ToArray();
    }

    private StoredSessionInfo IndexSession(string path, TelemetrySession session, string? resultsDirectory,
        string fingerprint, List<RoadRecord>? index)
    {
        session = session with { Samples = LapSampleSelector.IndexForReview(session.Samples) };
        session = session with { Laps = SessionAnalysisEngine.ResolveLaps(session, resultsDirectory) };
        if (Roads == null) return Describe(path, session, RoadSurfaceReconstructor.Resolve(session));
        var source = RoadCatalog.Build(session);
        var entry = Describe(path, session, source.Basis);
        var record = source with { Entry = entry };
        index?.Add(record);
        Roads.Store(record, fingerprint, resultsDirectory);
        return entry;
    }

    internal static StoredSessionInfo Describe(string path, TelemetrySession session, TrackDefinition previewTrack)
    {
        var file = new FileInfo(path);
        var completeLaps = session.Laps.Where(lap => lap.IsComplete).ToArray();
        var lastSample = session.Samples.LastOrDefault();
        var trackLength = completeLaps.Select(l => l.Timing?.TrackLengthMeters).FirstOrDefault(d => d is > 0)
            ?? session.Samples.Where(TelemetryPathBuilder.HasReliableTrackCoordinate)
            .Select(sample => sample.LapDistanceMeters).DefaultIfEmpty(0).Max();
        var validLaps = completeLaps.Where(lap => lap.IsValid).ToArray();
        var bestLap = validLaps.MinBy(lap => lap.LapTimeSeconds);
        var previewPoints = BuildPreviewPoints(session, bestLap);
        return new StoredSessionInfo(Path.GetFullPath(path), session.Metadata, file.Length, file.LastWriteTime,
            session.Samples.Count, completeLaps.Length, validLaps.Length, session.DurationSeconds,
            previewPoints, bestLap?.LapTimeSeconds, trackLength,
            lastSample?.Environment.AmbientTemperatureCelsius ?? 0,
            lastSample?.Environment.TrackTemperatureCelsius ?? 0)
        {
            RoadPoints = previewTrack.CenterLine,
            MatchedLayout = LayoutRegistration.NameDiffers(previewTrack, session.Metadata.TrackName)
                ? previewTrack.Name : null,
            TrackSource = previewTrack.Source,
            TrackDiagnostic = previewTrack.Diagnostic
        };
    }

    private static IReadOnlyList<TrackPoint> BuildPreviewPoints(TelemetrySession session, LapRecord? lap)
    {
        var samples = lap is null
            ? LapSampleSelector.SelectLongestContinuousPath(session.Samples)
            : LapSampleSelector.Select(session.Samples, lap);
        return TelemetryPathBuilder.DownsampleByPlanarSpacing(
            TelemetryPathBuilder.BuildActualPath(samples), 3);
    }

    public async Task<TelemetrySession?> OpenLatestAsync(CancellationToken cancellationToken = default)
        => (await OpenLatestWithPathAsync(cancellationToken)).Session;

    public async Task<(TelemetrySession? Session, string? Path)> OpenLatestWithPathAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(rootDirectory)) return default;
        foreach (var path in Directory.EnumerateFiles(rootDirectory, "*.apextrace")
                     .OrderByDescending(File.GetLastWriteTimeUtc))
        {
            try
            {
                return (await _packages.OpenAsync(path, cancellationToken), path);
            }
            catch (Exception error) when (error is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
            {
                // Continue to an older healthy package.
            }
        }
        return default;
    }

    public (int Count, long Bytes) GetStorageStatistics()
    {
        if (!Directory.Exists(rootDirectory)) return (0, 0);
        var files = Directory.EnumerateFiles(rootDirectory, "*.apextrace").Select(path => new FileInfo(path)).ToArray();
        return (files.Length, files.Sum(file => file.Length));
    }
}
