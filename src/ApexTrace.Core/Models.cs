namespace ApexTrace.Core;

public enum AppSessionState
{
    Disconnected,
    GameDetected,
    SharedMemoryReady,
    TrackAndVehicleReady,
    ReadyToRecord,
    Recording,
    Finalizing,
    ReviewPending,
    Saved,
    Exported,
    Discarded,
    Faulted
}

public enum TelemetryDataSource
{
    LmuSharedMemory,
    LmuNativeDuckDb,
    ApexTracePackage,
    DesignTimeSimulation
}

public enum TrackGeometrySource
{
    OfficialAiw,
    OfficialGeometry,
    RuntimeReconstruction,
    RuntimeReconstructionPartial,
    ProtectedContent
}

public readonly record struct Vector3D(double X, double Y, double Z);

public readonly record struct Orientation3D(
    Vector3D Row0,
    Vector3D Row1,
    Vector3D Row2)
{
    public static Orientation3D Identity { get; } = new(
        new Vector3D(1, 0, 0),
        new Vector3D(0, 1, 0),
        new Vector3D(0, 0, 1));
}

public sealed record VehicleControlSettings(
    byte TractionControl,
    byte TractionControlSlip,
    byte TractionControlCut,
    byte Abs,
    byte MotorMap,
    byte Migration,
    byte FrontAntiRollBar,
    byte RearAntiRollBar);

public sealed record WheelSample(
    double SuspensionDeflectionMeters,
    double RideHeightMeters,
    double SuspensionForceNewtons,
    double BrakeTemperatureCelsius,
    double BrakePressure,
    double RotationRadiansPerSecond,
    double LateralPatchVelocity,
    double LongitudinalPatchVelocity,
    double TireLoadNewtons,
    double GripFraction,
    double PressureKpa,
    double SurfaceLeftCelsius,
    double SurfaceCenterCelsius,
    double SurfaceRightCelsius,
    double CarcassTemperatureCelsius,
    double WearFraction,
    bool Flat,
    bool Detached,
    double CamberRadians,
    double ToeRadians,
    byte SurfaceType = 0)
{
    public static WheelSample Empty { get; } = new(
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, false, false, 0, 0);
}

public sealed record EnvironmentSample(
    double AmbientTemperatureCelsius,
    double TrackTemperatureCelsius,
    double RainFraction,
    double PathWetnessFraction,
    Vector3D WindMetersPerSecond,
    byte TrackGripLevel,
    double CloudDarknessFraction = -1);

public sealed record SampleQuality(
    bool IsConsistentSnapshot,
    bool IsPlayerResolved,
    bool IsLapDistanceValid,
    bool IsWorldPositionValid,
    long SourceSequence,
    uint TelemetryEventCounter,
    uint ScoringEventCounter,
    string? Diagnostic = null,
    bool IsLapValid = true)
{
    public bool HasElevation { get; init; } = true;
}

public sealed record TelemetrySample(
    int SchemaVersion,
    long Sequence,
    DateTimeOffset CapturedAtUtc,
    double SessionElapsedSeconds,
    int LapNumber,
    double LapDistanceMeters,
    Vector3D WorldPosition,
    Orientation3D Orientation,
    Vector3D LocalVelocity,
    Vector3D LocalAcceleration,
    double SpeedMetersPerSecond,
    int Gear,
    double EngineRpm,
    double Throttle,
    double Brake,
    double Steering,
    double Clutch,
    double FuelLiters,
    double BrakeBiasRear,
    bool AbsActive,
    bool TcActive,
    VehicleControlSettings Controls,
    WheelSample[] Wheels,
    EnvironmentSample Environment,
    SampleQuality Quality,
    int CurrentSector = -1,
    string FrontTireCompound = "",
    string RearTireCompound = "",
    double SteeringWheelRangeDegrees = 1080,
    double ErsBatteryFraction = -1,
    byte ElectricMotorState = 0,
    double? PathLateralMeters = null,
    double? TrackEdgeMeters = null,
    double? YawRateRaw = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ScoringSnapshot? Scoring { get; init; }
}

public sealed record ScoringSnapshot(
    int VehicleId, double ElapsedSeconds, double LapStartSeconds, double TrackLengthMeters,
    bool InPits, int? CountLapFlag, double? LastLapSeconds, double? LastSector1Seconds,
    double? LastSector12Seconds, Vector3D? Position = null, double? ScoringLapStartSeconds = null);

public readonly record struct DistanceDelta(double DistanceMeters, double DeltaSeconds);

public enum TimingSource { Telemetry, SectorTransitions, SharedMemory, ResultXml, NativeDuckDb }

public sealed record LapTiming(
    TimingSource Source, double StartSeconds, double? Sector1Seconds, double? Sector2Seconds,
    double? Sector3Seconds, double? TrackLengthMeters = null, bool InPits = false,
    bool Unscored = false, int? ResultLapNumber = null, double? RecordedLapSeconds = null,
    double? ConflictingResultSeconds = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public double?[] Splits => [Sector1Seconds, Sector2Seconds, Sector3Seconds];
}

public sealed record SessionMetadata(
    int SchemaVersion,
    Guid SessionId,
    string TrackName,
    string TrackLayout,
    string VehicleName,
    string VehicleClass,
    string SessionType,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset EndedAtUtc,
    TelemetryDataSource DataSource,
    string SourcePath,
    string? GameVersion,
    string? SharedMemoryHeaderSha256,
    bool IsComplete,
    string CompletenessDiagnostic,
    string? SetupJson,
    string WeatherConditions = "");

public sealed record LapRecord(
    int SchemaVersion,
    int LapNumber,
    double StartedAtSeconds,
    double EndedAtSeconds,
    double LapTimeSeconds,
    bool IsValid,
    bool IsComplete,
    int SampleCount)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LapTiming? Timing { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int Stint { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string StatusText => (Stint > 0 ? $"#{Stint} " : "") + (!IsComplete ? "残圈" : Timing?.ConflictingResultSeconds != null
        ? "计时冲突" : Timing?.InPits == true ? "进出站"
        : Timing?.Unscored == true ? "未计时" : !IsValid ? "无效" : "");
}

public sealed record TrackPoint(
    double DistanceMeters,
    double X,
    double Y,
    double ElevationMeters = 0,
    double Throttle = 0,
    double Brake = 0,
    double TimeSeconds = -1,
    double? PathLateralMeters = null,
    double? TrackEdgeMeters = null,
    bool HasLeftCurb = false,
    bool HasRightCurb = false,
    double? LeftTrackEdgeMeters = null,
    double? RightTrackEdgeMeters = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsTimingLine { get; init; }

    // Derived for replay. The session owns the original pose and the observations
    // needed to reproduce a road, so a saved package never freezes a fitted model.
    [System.Text.Json.Serialization.JsonIgnore]
    public Orientation3D? Attitude { get; init; }

    // A small value snapshot in LMU order (FL, FR, RL, RR). Retaining the
    // original wheel array here would pin four full sensor records per point.
    [System.Text.Json.Serialization.JsonIgnore]
    public WheelMotion? Wheels { get; init; }

    public readonly record struct WheelMotion(
        System.Numerics.Vector4 RotationRadiansPerSecond,
        System.Numerics.Vector4 ToeRadians,
        float MeanRideHeightMeters)
    {
        internal static WheelMotion? Read(TelemetrySample sample)
        {
            // Native imports use an identity placeholder and "Wheel Speed"
            // channels whose units differ from the shared-memory angular rate.
            if (sample.Orientation == Orientation3D.Identity || sample.Orientation == default
                || !sample.Quality.IsConsistentSnapshot || sample.Wheels is not { Length: 4 } w)
                return null;

            static float Rate(WheelSample wheel) =>
                !wheel.Detached && Math.Abs(wheel.RotationRadiansPerSecond) <= 500
                    ? (float)wheel.RotationRadiansPerSecond : float.NaN;
            static float Toe(WheelSample wheel) =>
                !wheel.Detached && Math.Abs(wheel.ToeRadians) <= 1 ? (float)wheel.ToeRadians : 0;
            double height = 0;
            foreach (var wheel in w)
                height += !wheel.Detached && !wheel.Flat && wheel.RideHeightMeters is >= -.03 and <= .3
                    ? wheel.RideHeightMeters : double.NaN;
            return new(new(Rate(w[0]), Rate(w[1]), Rate(w[2]), Rate(w[3])),
                new(Toe(w[0]), Toe(w[1]), Toe(w[2]), Toe(w[3])), (float)(height / 4));
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public RoadCrossSection? Surface { get; init; }

    public static TrackPoint FromSample(TelemetrySample sample) => new(
        sample.LapDistanceMeters,
        sample.WorldPosition.X,
        -sample.WorldPosition.Z,
        sample.WorldPosition.Y,
        Math.Clamp(sample.Throttle, 0, 1),
        Math.Clamp(sample.Brake, 0, 1),
        sample.SessionElapsedSeconds,
        sample.PathLateralMeters,
        sample.TrackEdgeMeters,
        HasCurbOnTrackSide(sample, left: true),
        HasCurbOnTrackSide(sample, left: false),
        sample.TrackEdgeMeters is < 0 ? Math.Abs(sample.TrackEdgeMeters.Value) : null,
        sample.TrackEdgeMeters is > 0 ? sample.TrackEdgeMeters.Value : null)
        { Attitude = sample.Orientation, Wheels = WheelMotion.Read(sample) };

    public static TrackPoint Average(IEnumerable<TelemetrySample> source)
    {
        var samples = source.ToArray();
        if (samples.Length == 0) throw new ArgumentException("At least one telemetry sample is required.", nameof(source));
        return new TrackPoint(
            samples.Average(sample => sample.LapDistanceMeters),
            samples.Average(sample => sample.WorldPosition.X),
            -samples.Average(sample => sample.WorldPosition.Z),
            samples.Average(sample => sample.WorldPosition.Y),
            samples.Average(sample => Math.Clamp(sample.Throttle, 0, 1)),
            samples.Average(sample => Math.Clamp(sample.Brake, 0, 1)),
            samples.Average(sample => sample.SessionElapsedSeconds),
            AverageNullable(samples.Select(sample => sample.PathLateralMeters)),
            AverageNullable(samples.Select(sample => sample.TrackEdgeMeters)),
            samples.Any(sample => HasCurbOnTrackSide(sample, left: true)),
            samples.Any(sample => HasCurbOnTrackSide(sample, left: false)),
            AverageNullable(samples.Where(sample => sample.TrackEdgeMeters is < 0)
                .Select(sample => (double?)Math.Abs(sample.TrackEdgeMeters!.Value))),
            AverageNullable(samples.Where(sample => sample.TrackEdgeMeters is > 0)
                .Select(sample => sample.TrackEdgeMeters)));
    }

    public static TrackPoint Average(IEnumerable<TrackPoint> source)
    {
        var points = source.ToArray();
        if (points.Length == 0) throw new ArgumentException("At least one track point is required.", nameof(source));
        return new TrackPoint(
            points.Average(point => point.DistanceMeters),
            points.Average(point => point.X),
            points.Average(point => point.Y),
            points.Average(point => point.ElevationMeters),
            points.Average(point => Math.Clamp(point.Throttle, 0, 1)),
            points.Average(point => Math.Clamp(point.Brake, 0, 1)),
            points.Average(point => point.TimeSeconds),
            AverageNullable(points.Select(point => point.PathLateralMeters)),
            AverageNullable(points.Select(point => point.TrackEdgeMeters)),
            points.Any(point => point.HasLeftCurb),
            points.Any(point => point.HasRightCurb),
            AverageNullable(points.Select(point => point.LeftTrackEdgeMeters)),
            AverageNullable(points.Select(point => point.RightTrackEdgeMeters)));
    }

    private static double? AverageNullable(IEnumerable<double?> source)
    {
        var values = source.Where(value => value is { } number && double.IsFinite(number))
            .Select(value => value!.Value).ToArray();
        return values.Length == 0 ? null : values.Average();
    }

    private static bool HasCurb(IReadOnlyList<WheelSample>? wheels, int first, int second) =>
        wheels is { Count: > 0 }
        && ((first < wheels.Count && wheels[first].SurfaceType == 5)
            || (second < wheels.Count && wheels[second].SurfaceType == 5));

    private static bool HasCurbOnTrackSide(TelemetrySample sample, bool left)
    {
        var anyCurb = sample.Wheels?.Any(wheel => wheel.SurfaceType == 5) == true;
        if (!anyCurb) return false;

        // mTrackEdge is signed for the physical side of the track containing the car.
        // Prefer it over wheel side: after crossing a curb, a left vehicle wheel can be
        // sitting on the circuit's right-hand curb (and vice versa).
        if (sample.TrackEdgeMeters is { } edge && double.IsFinite(edge) && Math.Abs(edge) > 0.01)
        {
            return left ? edge < 0 : edge > 0;
        }

        return left ? HasCurb(sample.Wheels, 0, 2) : HasCurb(sample.Wheels, 1, 3);
    }
}

public sealed record LapTrace(
    int TraceId,
    int LapNumber,
    bool IsValid,
    bool IsComplete,
    bool IsBest,
    IReadOnlyList<TrackPoint> Points);

public sealed record TrackDefinition(
    int SchemaVersion,
    string Name,
    string Version,
    TrackGeometrySource Source,
    double? AccuracyEstimateMeters,
    string SourceFilesHash,
    IReadOnlyList<TrackPoint> CenterLine,
    string Diagnostic)
{
    public IReadOnlyList<IReadOnlyList<TrackPoint>> PitLanePaths { get; init; } = [];
}

public enum DrivingEventType
{
    LapStarted,
    LapCompleted,
    BrakeStarted,
    PeakBrake,
    BrakeReleased,
    TurnIn,
    Apex,
    ThrottleStarted,
    FullThrottle,
    GearShift,
    AbsActivation,
    TcActivation,
    OffTrack,
    LapInvalidated,
    PitEntry,
    PitExit,
    Impact
}

public sealed record DrivingEvent(
    int SchemaVersion,
    DrivingEventType Type,
    double SessionElapsedSeconds,
    double LapDistanceMeters,
    int LapNumber,
    double Value,
    string Evidence);

public sealed record Recommendation(
    int SchemaVersion,
    Guid Id,
    string Type,
    string Scope,
    string Title,
    IReadOnlyList<string> Evidence,
    double? CurrentValue,
    double? SuggestedValue,
    string Unit,
    double? EstimatedGainMinSeconds,
    double? EstimatedGainMaxSeconds,
    double? Confidence,
    IReadOnlyList<string> ValidationSteps);

/// <summary>
/// Lossless, read-only copy of a native LMU DuckDB table. Values are invariant strings
/// so optional channels and events remain available even when ApexTrace has no typed
/// field for a game-version-specific column yet.
/// </summary>
public sealed record NativeTelemetryTable(
    string Schema,
    string Name,
    IReadOnlyList<NativeTelemetryColumn> Columns,
    int RowCount,
    double? EstimatedSamplingFrequencyHz = null);

public sealed record NativeTelemetryColumn(
    string Name,
    string DataType,
    double[]? NumericValues,
    string?[]? TextValues,
    int[] NullRowIndices);

public sealed record NativeTelemetryData(
    IReadOnlyList<NativeTelemetryTable> Tables,
    string Diagnostic);

public sealed record TelemetrySession(
    int SchemaVersion,
    SessionMetadata Metadata,
    IReadOnlyList<TelemetrySample> Samples,
    IReadOnlyList<LapRecord> Laps,
    TrackDefinition Track,
    IReadOnlyList<DrivingEvent> Events,
    IReadOnlyList<Recommendation> Recommendations)
{
    /// <summary>All native DuckDB tables, including optional channels and timestamped events.</summary>
    public NativeTelemetryData? NativeTelemetry { get; init; }

    public double DurationSeconds => Samples.Count == 0
        ? 0
        : Math.Max(0, (Samples[^1].CapturedAtUtc - Samples[0].CapturedAtUtc).TotalSeconds);
}

public sealed record LmuConnectionStatus(
    bool ProcessDetected,
    int? ProcessId,
    bool SharedMemoryAvailable,
    bool HeaderSupported,
    string InstallationPath,
    string HeaderSha256,
    string HeaderVersion,
    string Diagnostic);
