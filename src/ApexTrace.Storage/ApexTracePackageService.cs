using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ApexTrace.Analysis;
using ApexTrace.Core;
using Parquet;
using Parquet.Serialization;

namespace ApexTrace.Storage;

public sealed record ApexTracePackageManifest(
    int PackageSchemaVersion,
    string AppVersion,
    string? LmuGameVersion,
    string? SharedMemoryHeaderSha256,
    string Track,
    string Vehicle,
    string Session,
    long SampleCount,
    double DurationSeconds,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset EndedAtUtc,
    TelemetryDataSource DataSource,
    bool IsComplete,
    string CompletenessDiagnostic,
    IReadOnlyDictionary<string, string> Files);

public sealed class ApexTracePackageService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultBufferSize = 64 * 1024,
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    // Large sensor streams use the same schema without display whitespace.
    private static readonly JsonSerializerOptions RecordingOptions = new(JsonOptions) { WriteIndented = false };

    public async Task<string> ExportAsync(TelemetrySession session, string outputPath,
        CancellationToken cancellationToken = default) =>
        (await ExportPackageAsync(session, outputPath, null, null, null, null, cancellationToken)
            .ConfigureAwait(false)).Path;

    public async Task<string> ExportComparisonAsync(TelemetrySession session, string outputPath,
        LapComparisonResult comparison, IReadOnlyList<CornerAnalysisResult> zones,
        CancellationToken cancellationToken = default, PracticeReview? practice = null, SetupGarage? garage = null) =>
        (await ExportPackageAsync(session, outputPath, comparison, zones, practice, garage, cancellationToken)
            .ConfigureAwait(false)).Path;

    internal Task<(string Path, string Fingerprint)> ExportForIndexAsync(TelemetrySession session,
        string outputPath, CancellationToken cancellationToken) =>
        ExportPackageAsync(session, outputPath, null, null, null, null, cancellationToken, forIndex: true);

    private static async Task<(string Path, string Fingerprint)> ExportPackageAsync(TelemetrySession session, string outputPath,
        LapComparisonResult? comparison, IReadOnlyList<CornerAnalysisResult>? zones, PracticeReview? practice,
        SetupGarage? garage, CancellationToken cancellationToken, bool forIndex = false)
    {
        if (!outputPath.EndsWith(".apextrace", StringComparison.OrdinalIgnoreCase))
        {
            outputPath += ".apextrace";
        }

        cancellationToken.ThrowIfCancellationRequested();
        outputPath = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        var staging = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            // Keep just one staging file beside the destination. It becomes
            // visible to the library only after every entry has been closed.
            await using (var zip = await ZipFile.OpenAsync(staging, ZipArchiveMode.Create, cancellationToken)
                .ConfigureAwait(false))
            {
                await WritePackageContentsAsync(session, new PackageWriter(zip, cancellationToken),
                    comparison, zones, practice, garage, cancellationToken).ConfigureAwait(false);
            }
            using (var check = ZipFile.OpenRead(staging))
            {
                foreach (string name in RequiredEntries)
                    if (check.GetEntry(name) is not { Length: > 0 })
                        throw new InvalidDataException($"Incomplete ApexTrace archive. Missing {name}.");
            }
            // Hash our own closed staging file. A subsequent replacement of the
            // same path must never get a cache hit for the previous session.
            cancellationToken.ThrowIfCancellationRequested();
            var fingerprint = forIndex ? RoadCatalog.Fingerprint(staging) : "";
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(staging, outputPath, overwrite: true);
            return (outputPath, fingerprint);
        }
        finally
        {
            if (File.Exists(staging)) File.Delete(staging);
        }
    }

    private static readonly string[] RequiredEntries =
    [
        "session.json", "manifest.json", "checksums.sha256", "analysis/review.md", "setup/diagnosis.json",
        "corners/details.json", "telemetry/samples.csv", "telemetry/samples.parquet"
    ];

    public Task<TelemetrySession> OpenAsync(string path, CancellationToken cancellationToken = default) =>
        ReadAsync(path, forIndex: false, cancellationToken);

    internal Task<TelemetrySession> OpenForIndexAsync(string path, CancellationToken cancellationToken) =>
        ReadAsync(path, forIndex: true, cancellationToken);

    // An imported recording can also carry every native sensor column in
    // duplicate. Indexing only needs the actual samples and lap/track data.
    private sealed record IndexRecording(int SchemaVersion, SessionMetadata Metadata,
        IReadOnlyList<TelemetrySample> Samples, IReadOnlyList<LapRecord> Laps,
        TrackDefinition Track, IReadOnlyList<DrivingEvent> Events)
    {
        public TelemetrySession AsSession() => new(SchemaVersion, Metadata, Samples, Laps, Track, Events, []);
    }

    private static async Task<TelemetrySession> ReadAsync(string path, bool forIndex, CancellationToken cancellationToken)
    {
        await using var archive = await ZipFile.OpenAsync(path, ZipArchiveMode.Read, cancellationToken)
            .ConfigureAwait(false);
        var entry = archive.GetEntry("session.json") ?? throw new InvalidDataException("session.json is missing from the package.");
        await using var stream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
        var session = forIndex
            ? (await JsonSerializer.DeserializeAsync<IndexRecording>(stream, RecordingOptions, cancellationToken)
                .ConfigureAwait(false))?.AsSession()
            : await JsonSerializer.DeserializeAsync<TelemetrySession>(stream, RecordingOptions, cancellationToken)
                .ConfigureAwait(false);
        if (session?.Metadata?.TrackName == null || session.Metadata.VehicleName == null ||
            session.Track?.Name == null || session.Track.CenterLine == null || session.Samples == null ||
            session.Laps == null || session.Events == null || session.Samples.Any(p => p == null) ||
            session.Track.CenterLine.Any(p => p == null) || session.Laps.Any(p => p == null))
            throw new InvalidDataException("session.json is missing required recording data.");
        return session;
    }

    private static async Task WritePackageContentsAsync(TelemetrySession session, PackageWriter package,
        LapComparisonResult? selected, IReadOnlyList<CornerAnalysisResult>? zones, PracticeReview? snapshot,
        SetupGarage? garage, CancellationToken cancellationToken)
    {
        // Old packages may contain speculative gains. Keep a single, freshly
        // derived recommendation set in the session and every exported view.
        var (diagnosis, comparison, corners, practice) = await Task.Run(() =>
        {
            var engine = new SessionAnalysisEngine();
            var pair = selected ?? engine.Compare(session);
            if (pair.IsAvailable && (pair.CurrentLap == null || pair.ReferenceLap == null ||
                !session.Laps.Contains(pair.CurrentLap) || !session.Laps.Contains(pair.ReferenceLap)))
                throw new InvalidDataException("所选圈不属于正在导出的记录。");
            // UI rows may be sorted by loss. Keep exported intervals in track order.
            var measured = pair.IsAvailable
                ? (zones ?? engine.AnalyzeCorners(session, pair)).OrderBy(z => z.StartDistanceMeters).ToArray()
                : [];
            cancellationToken.ThrowIfCancellationRequested();
            var info = new EvidenceRecommendationEngine().Diagnose(session, garage);
            snapshot?.Validate(session);
            return (info, pair, measured, snapshot ?? PracticeReview.Build(session, info, pair, measured));
        }, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        session = session with { Recommendations = diagnosis.Recommendations };

        await package.WriteJsonAsync("session.json", session, RecordingOptions, CompressionLevel.Fastest);
        await package.WriteJsonAsync("track/track.json", session.Track);
        await package.WriteJsonAsync("vehicle/vehicle.json", new
        {
            schemaVersion = 1,
            session.Metadata.VehicleName,
            session.Metadata.VehicleClass
        });
        await package.WriteJsonAsync("setup/setup.json", new
        {
            schemaVersion = 1,
            source = "LMU native metadata, read-only",
            raw = session.Metadata.SetupJson
        });
        await package.WriteJsonAsync("analysis/summary.json", new
        {
            schemaVersion = 1,
            session.Metadata.IsComplete,
            session.Metadata.CompletenessDiagnostic,
            sampleCount = session.Samples.Count,
            lapCount = session.Laps.Count,
            recommendationCount = session.Recommendations.Count,
            actionableCount = diagnosis.Findings.Count(f => f.Actionable)
        });
        await package.WriteJsonAsync("analysis/recommendations.json", session.Recommendations);
        await package.WriteJsonAsync("setup/diagnosis.json", new
        {
            schemaVersion = 1,
            diagnosis.ValidLapCount, diagnosis.ComparableLaps, diagnosis.MedianLapSeconds, diagnosis.SpreadSeconds,
            diagnosis.Summary, diagnosis.Conditions, diagnosis.NextStep, diagnosis.Screening, diagnosis.Findings,
            garage = diagnosis.Garage == null ? null : new
            {
                diagnosis.Garage.SessionId, diagnosis.Garage.Vehicle, diagnosis.Garage.FixedSetup,
                diagnosis.Garage.Symmetric,
                ranges = diagnosis.Garage.Ranges.Select(r => new
                {
                    parameter = r.Parameter.ToString(), r.CanDecrease, r.CanIncrease,
                    r.TargetMinKpa, r.TargetMaxKpa, r.Alternative
                })
            },
            diagnosis.Recommendations
        });
        // A/B may refer to another recording. It belongs only in the explicit
        // multi-session report, never in an individual telemetry archive.
        await package.WriteTextAsync("analysis/review.md", writer =>
            writer.WriteAsync(ReviewReport.Write(session, comparison, corners, diagnosis, [], [], practice)));
        var reference = comparison.ReferenceLap;
        await package.WriteJsonAsync("corners/details.json", new
        {
            schemaVersion = 1,
            comparison.IsAvailable, comparison.Diagnostic,
            currentLap = comparison.CurrentLap?.LapNumber,
            currentStint = comparison.CurrentLap?.Stint,
            referenceLap = reference?.LapNumber,
            referenceStint = reference?.Stint,
            guideLap = comparison.ZoneSeries?.Lap.LapNumber,
            guideStint = comparison.ZoneSeries?.Lap.Stint,
            zones = corners.Select(c => new
            {
                c.Name, c.StartDistanceMeters, c.ApexDistanceMeters, c.EndDistanceMeters,
                c.TimeSeconds, c.ReferenceTimeSeconds, c.DeltaSeconds,
                c.CurrentMetrics, c.ReferenceMetrics, c.Context, c.Phases, c.Line
            })
        });
        await package.WriteJsonAsync("analysis/reference-line.json", new
        {
            schemaVersion = 1,
            available = comparison.IsAvailable,
            source = "measured-lap",
            lap = reference,
            trajectory = comparison.ReferencePoints
        });
        static object? Quality(LapDistanceSeries? series) => series == null ? null : new
        {
            series.MissingTelemetrySeconds, series.DelayedScoringSamples, series.ExcludedBoundarySamples, series.HasDistanceGaps
        };
        await package.WriteJsonAsync("analysis/comparison.json", new
        {
            schemaVersion = 1,
            comparison.IsAvailable, comparison.Diagnostic, comparison.CurrentLap, comparison.ReferenceLap,
            currentQuality = Quality(comparison.CurrentSeries), referenceQuality = Quality(comparison.ReferenceSeries),
            comparison.Sectors, comparison.Intervals
        });
        var coach = practice.Coach;
        await package.WriteJsonAsync("analysis/coach.json", new
        {
            schemaVersion = 1,
            practice.SessionId, level = coach.Level.ToString(), coach.Summary, coach.NextStep, coach.PracticeLaps,
            cards = coach.Cards.Select(c => new
            {
                level = c.Level.ToString(), c.Zone, c.Title, c.Phase, c.StartMeters, c.EndMeters, c.FocusMeters,
                c.CurrentLap, c.ReferenceLap, c.EvidenceLaps, c.ReferenceLaps, c.LossSeconds, c.StraightDeltaSeconds,
                c.Metric, c.Evidence, c.Practice, c.Validation
            })
        });
        var target = practice.Target;
        await package.WriteJsonAsync("analysis/target-line.json", new
        {
            schemaVersion = 2,
            practice.SessionId, target.Available, kind = target.Kind.ToString(), target.IsComposite,
            target.AnchorLap, candidates = target.Laps, target.Diagnostic,
            targetSeconds = target.Available ? target.LapSeconds : (double?)null,
            fastestLap = practice.Fastest, fastestExclusion = practice.FastestExclusion(diagnosis),
            practice.SectorSumSeconds, target.Segments,
            // Controls are available on the source laps only. A blended join
            // carries an estimated clock and geometry, never driver inputs.
            trajectory = target.Points.Select(p => new { p.DistanceMeters, p.TimeSeconds, p.X, p.Y, p.ElevationMeters }),
            target.HasGaps,
            gapBeforeIndices = Enumerable.Range(0, target.Points.Count).Where(target.GapBefore)
        });
        await package.WriteTextAsync("track/track.svg", writer => WriteTrackSvgAsync(writer, session.Track, cancellationToken));
        await package.WriteTextAsync("telemetry/samples.csv", writer => WriteTelemetryCsvAsync(writer, session.Samples, cancellationToken));
        await package.WriteEntryAsync("telemetry/samples.parquet", stream =>
            WriteTelemetryParquetAsync(stream, session.Samples, cancellationToken), CompressionLevel.NoCompression);
        await package.WriteLinesAsync("laps/laps.csv", LapRows(session.Laps));
        var cornerLines = new[] { "zone,entry_m,minimum_speed_m,exit_m,current_lap,reference_lap,delta_s,brake_m,ref_brake_m,throttle_m,ref_throttle_m,minimum_kph,ref_minimum_kph,exit_kph,ref_exit_kph" }
            .Concat(corners.Select(c => FormattableString.Invariant(
                $"{c.Name},{c.StartDistanceMeters:F2},{c.ApexDistanceMeters:F2},{c.EndDistanceMeters:F2},{comparison.CurrentLap?.LapNumber},{reference?.LapNumber},{c.DeltaSeconds:F5},{c.BrakeStartMeters:F2},{c.ReferenceBrakeStartMeters:F2},{c.ThrottleStartMeters:F2},{c.ReferenceThrottleStartMeters:F2},{c.MinimumSpeedKph:F2},{c.ReferenceMinimumSpeedKph:F2},{c.ExitSpeedKph:F2},{c.ReferenceExitSpeedKph:F2}")));
        await package.WriteLinesAsync("corners/corners.csv", cornerLines);
        await package.WriteEntryAsync("preview/session.png", stream =>
            stream.WriteAsync(Convert.FromBase64String(TransparentPng), cancellationToken).AsTask());

        var manifest = new ApexTracePackageManifest(
            1,
            typeof(ApexTracePackageService).Assembly.GetName().Version!.ToString(3),
            session.Metadata.GameVersion,
            session.Metadata.SharedMemoryHeaderSha256,
            session.Metadata.TrackName,
            session.Metadata.VehicleName,
            session.Metadata.SessionType,
            session.Samples.Count,
            session.DurationSeconds,
            session.Metadata.StartedAtUtc,
            session.Metadata.EndedAtUtc,
            session.Metadata.DataSource,
            session.Metadata.IsComplete,
            session.Metadata.CompletenessDiagnostic,
            package.Hashes);
        await package.WriteJsonAsync("manifest.json", manifest);
        // The manifest describes the payload. The checksum list additionally
        // covers the manifest, whose digest becomes available after its write.
        await package.WriteLinesAsync("checksums.sha256", package.Hashes.Select(pair => $"{pair.Value}  {pair.Key}"));
    }

    private static async Task WriteTelemetryParquetAsync(Stream stream, IReadOnlyList<TelemetrySample> samples,
        CancellationToken cancellationToken)
    {
        var rows = samples.Select(sample => new TelemetryParquetRow
        {
            Sequence = sample.Sequence,
            SessionElapsedSeconds = sample.SessionElapsedSeconds,
            LapNumber = sample.LapNumber,
            LapDistanceMeters = sample.LapDistanceMeters,
            WorldX = sample.WorldPosition.X,
            WorldY = sample.WorldPosition.Y,
            WorldZ = sample.WorldPosition.Z,
            SpeedMetersPerSecond = sample.SpeedMetersPerSecond,
            Gear = sample.Gear,
            EngineRpm = sample.EngineRpm,
            Throttle = sample.Throttle,
            Brake = sample.Brake,
            Steering = sample.Steering,
            PathLateralMeters = sample.PathLateralMeters,
            TrackEdgeMeters = sample.TrackEdgeMeters,
            SurfaceFrontLeft = sample.Wheels.ElementAtOrDefault(0)?.SurfaceType ?? 0,
            SurfaceFrontRight = sample.Wheels.ElementAtOrDefault(1)?.SurfaceType ?? 0,
            SurfaceRearLeft = sample.Wheels.ElementAtOrDefault(2)?.SurfaceType ?? 0,
            SurfaceRearRight = sample.Wheels.ElementAtOrDefault(3)?.SurfaceType ?? 0
        });
        await ParquetSerializer.SerializeAsync(rows, stream, new ParquetOptions { RowGroupSize = 4096 },
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteTelemetryCsvAsync(StreamWriter writer, IReadOnlyList<TelemetrySample> samples,
        CancellationToken cancellationToken)
    {
        await writer.WriteLineAsync("sequence,elapsed_s,lap,lap_distance_m,world_x_m,world_y_m,world_z_m,speed_mps,gear,rpm,throttle,brake,steering,fuel_l,path_lateral_m,track_edge_m,surface_fl,surface_fr,surface_rl,surface_rr");
        foreach (var s in samples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = string.Create(CultureInfo.InvariantCulture,
                $"{s.Sequence},{s.SessionElapsedSeconds:F3},{s.LapNumber},{s.LapDistanceMeters:F3},{s.WorldPosition.X:F4}," +
                $"{s.WorldPosition.Y:F4},{s.WorldPosition.Z:F4},{s.SpeedMetersPerSecond:F4},{s.Gear},{s.EngineRpm:F1}," +
                $"{s.Throttle:F4},{s.Brake:F4},{s.Steering:F4},{s.FuelLiters:F3},{s.PathLateralMeters:F3},{s.TrackEdgeMeters:F3}," +
                $"{Surface(s, 0)},{Surface(s, 1)},{Surface(s, 2)},{Surface(s, 3)}");
            await writer.WriteLineAsync(row.AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        static byte Surface(TelemetrySample s, int index) => s.Wheels.ElementAtOrDefault(index)?.SurfaceType ?? 0;
    }

    private static IEnumerable<string> LapRows(IReadOnlyList<LapRecord> laps)
    {
        return new[] { "lap,started_s,ended_s,lap_time_s,valid,complete,samples,stint,timing_source,s1_s,s2_s,s3_s,pit,unscored,official_lap,line_s" }
            .Concat(laps.Select(l => FormattableString.Invariant(
                $"{l.LapNumber},{l.StartedAtSeconds:F4},{l.EndedAtSeconds:F4},{l.LapTimeSeconds:F4},{l.IsValid},{l.IsComplete},{l.SampleCount},{l.Stint},{l.Timing?.Source},{l.Timing?.Sector1Seconds:F4},{l.Timing?.Sector2Seconds:F4},{l.Timing?.Sector3Seconds:F4},{l.Timing?.InPits},{l.Timing?.Unscored},{l.Timing?.ResultLapNumber},{l.Timing?.StartSeconds:F4}")));
    }

    private static async Task WriteTrackSvgAsync(StreamWriter writer, TrackDefinition track, CancellationToken cancellationToken)
    {
        if (track.CenterLine.Count == 0)
        {
            await writer.WriteAsync("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"800\" height=\"450\"/>");
            return;
        }

        var minX = track.CenterLine.Min(point => point.X);
        var maxX = track.CenterLine.Max(point => point.X);
        var minY = track.CenterLine.Min(point => point.Y);
        var maxY = track.CenterLine.Max(point => point.Y);
        var width = Math.Max(1, maxX - minX);
        var height = Math.Max(1, maxY - minY);
        await writer.WriteAsync("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"800\" height=\"450\" viewBox=\"0 0 800 450\"><rect width=\"800\" height=\"450\" fill=\"#07111D\"/><polyline points=\"");
        for (int i = 0; i < track.CenterLine.Count; i++)
        {
            var p = track.CenterLine[i];
            var coordinates = string.Create(CultureInfo.InvariantCulture,
                $"{(i == 0 ? "" : " ")}{20 + (p.X - minX) / width * 760:F2},{20 + (p.Y - minY) / height * 410:F2}");
            await writer.WriteAsync(coordinates.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        await writer.WriteAsync("\" fill=\"none\" stroke=\"#2B8CFF\" stroke-width=\"5\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/></svg>");
    }

    private sealed class PackageWriter(ZipArchive zip, CancellationToken cancellationToken)
    {
        private readonly Dictionary<string, string> _hashes = new(StringComparer.Ordinal);
        public IReadOnlyDictionary<string, string> Hashes => _hashes;

        public async Task WriteEntryAsync(string name, Func<Stream, Task> write,
            CompressionLevel compression = CompressionLevel.Optimal)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = zip.CreateEntry(name, compression);
            await using var stream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
            using var hash = SHA256.Create();
            await using var digest = new CryptoStream(stream, hash, CryptoStreamMode.Write, leaveOpen: true);
            await write(digest).ConfigureAwait(false);
            await digest.FlushFinalBlockAsync(cancellationToken).ConfigureAwait(false);
            _hashes.Add(name, Convert.ToHexString(hash.Hash!));
        }

        // A full race can exceed both the contiguous UTF-8 buffer limit and
        // the CLR string limit. Stream each nested collection directly to ZIP.
        public Task WriteJsonAsync<T>(string name, T value, JsonSerializerOptions? options = null,
            CompressionLevel compression = CompressionLevel.Optimal) =>
            WriteEntryAsync(name, stream => JsonSerializer.SerializeAsync(stream, value, options ?? JsonOptions, cancellationToken),
                compression);

        public Task WriteTextAsync(string name, Func<StreamWriter, Task> write) =>
            WriteEntryAsync(name, async stream =>
            {
                await using var writer = new StreamWriter(stream, new UTF8Encoding(false), 16 * 1024, leaveOpen: true);
                await write(writer).ConfigureAwait(false);
            });

        public Task WriteLinesAsync(string name, IEnumerable<string> lines) =>
            WriteTextAsync(name, async writer =>
            {
                foreach (var line in lines)
                    await writer.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
            });
    }

    private const string TransparentPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M/wHwAF/gL+Q8u1VwAAAABJRU5ErkJggg==";

    private sealed class TelemetryParquetRow
    {
        public long Sequence { get; set; }
        public double SessionElapsedSeconds { get; set; }
        public int LapNumber { get; set; }
        public double LapDistanceMeters { get; set; }
        public double WorldX { get; set; }
        public double WorldY { get; set; }
        public double WorldZ { get; set; }
        public double SpeedMetersPerSecond { get; set; }
        public int Gear { get; set; }
        public double EngineRpm { get; set; }
        public double Throttle { get; set; }
        public double Brake { get; set; }
        public double Steering { get; set; }
        public double? PathLateralMeters { get; set; }
        public double? TrackEdgeMeters { get; set; }
        public byte SurfaceFrontLeft { get; set; }
        public byte SurfaceFrontRight { get; set; }
        public byte SurfaceRearLeft { get; set; }
        public byte SurfaceRearRight { get; set; }
    }
}
