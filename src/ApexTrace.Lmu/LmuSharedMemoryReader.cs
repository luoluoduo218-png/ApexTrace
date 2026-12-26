using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using System.Text;
using ApexTrace.Core;

namespace ApexTrace.Lmu;

[SupportedOSPlatform("windows")]
public sealed class LmuSharedMemoryReader : ITelemetrySource
{
    private readonly MemoryMappedFile _mapping;
    private readonly MemoryMappedViewAccessor _view;
    private readonly byte[] _buffer = new byte[LmuHeaderLayoutV1.RootSize];
    private readonly byte[] _verification = new byte[LmuHeaderLayoutV1.RootSize];
    private double _lastTelemetryTime = double.NaN;
    private double _lastScoringTime = double.NaN;
    private uint _telemetryCounter;
    private uint _scoringCounter;
    private long _sequence;
    private readonly object _lifetime = new();
    private LmuSamplePump? _pump;
    private volatile LmuCapturedFrame? _current;
    private bool _disposed;

    /// <summary>Context for the last snapshot or yielded sample, never the
    /// newer frame that may already be waiting in the producer queue.</summary>
    public LmuSessionContext? CurrentContext => _current?.Context;

    internal int PendingFrameCount
    {
        get { lock (_lifetime) return _pump?.Frames.Count ?? 0; }
    }

    public LmuSharedMemoryReader(LmuConnectionStatus status) : this(OpenValidatedMap(status)) { }

    // The reader takes ownership of the map. Tests supply a private anonymous fixture.
    internal LmuSharedMemoryReader(MemoryMappedFile mapping)
    {
        _mapping = mapping;
        try
        {
            _view = mapping.CreateViewAccessor(0, LmuHeaderLayoutV1.ReadableBytes, MemoryMappedFileAccess.Read);
        }
        catch
        {
            mapping.Dispose();
            throw;
        }
    }

    private static MemoryMappedFile OpenValidatedMap(LmuConnectionStatus status)
    {
        if (!status.HeaderSupported)
        {
            throw new InvalidOperationException("The local official LMU Header is not supported; refusing to read shared memory.");
        }

        return MemoryMappedFile.OpenExisting(LmuHeaderLayoutV1.SharedMemoryName, MemoryMappedFileRights.Read);
    }

    public TelemetryDataSource SourceKind => TelemetryDataSource.LmuSharedMemory;

    public static bool CanOpenReadOnly()
    {
        try
        {
            using var map = MemoryMappedFile.OpenExisting(LmuHeaderLayoutV1.SharedMemoryName, MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, LmuHeaderLayoutV1.ReadableBytes, MemoryMappedFileAccess.Read);
            _ = view.ReadByte(0);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public async IAsyncEnumerable<TelemetrySample> ReadAllAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested) yield break;
        LmuSamplePump pump;
        lock (_lifetime)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_pump != null) throw new InvalidOperationException("This LMU reader is already streaming.");
            pump = _pump = new LmuSamplePump(ReadVerifiedFrame, cancellationToken);
        }
        try
        {
            // Cancel polling, then deliver all accepted frames in order.
            // A producer fault also propagates after the queue has drained.
            await foreach (var frame in pump.Frames.ReadAllAsync().ConfigureAwait(false))
            {
                _current = frame;
                yield return frame.Sample;
            }
            cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            lock (_lifetime)
            {
                if (_pump == pump)
                {
                    pump.Dispose();
                    _pump = null;
                }
            }
        }
    }

    /// <summary>When streaming, return the latest delivered snapshot without
    /// competing with the capture thread for its buffers or advancing its clock.</summary>
    public bool TryReadConsistentSnapshot(out TelemetrySample? sample, out uint telemetryCounter)
    {
        lock (_lifetime)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var frame = _pump == null ? ReadVerifiedFrame(null) : _current;
            if (frame != null && _pump == null) _current = frame;
            sample = frame?.Sample;
            telemetryCounter = sample?.Quality.TelemetryEventCounter ?? 0;
            return frame != null;
        }
    }

    private LmuCapturedFrame? ReadVerifiedFrame(long? previous)
    {
        // Cheap rejection only. Never accept a sample on a single clock
        // read. Scoring can advance independently of the telemetry clock.
        const int scoringClock = LmuHeaderLayoutV1.ScoringOffset + LmuHeaderLayoutV1.ScoringElapsedOffset;
        if (previous.HasValue)
        {
            int index = _view.ReadByte(LmuHeaderLayoutV1.TelemetryOffset + 1);
            if (index >= LmuHeaderLayoutV1.VehicleCapacity) return null;
            var clock = LmuHeaderLayoutV1.TelemInfoOffset(index) + LmuHeaderLayoutV1.TelemElapsedOffset;
            if (_view.ReadInt64(clock) == previous.Value && _view.ReadDouble(scoringClock) == _lastScoringTime)
                return null;
        }

        // The SDK queues event codes. Its entries at indices 10 and 11 do not
        // identify a snapshot. Compare two copies of the actual payload instead.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (!TryCopyFrame(_buffer, out var playerOffset, out var scoringBytes)
                || !TryCopyFrame(_verification, out var otherPlayerOffset, out var otherScoringBytes)
                || playerOffset != otherPlayerOffset || scoringBytes != otherScoringBytes
                || !Matches(LmuHeaderLayoutV1.TelemetryOffset, 3)
                || !Matches(LmuHeaderLayoutV1.ScoringOffset, LmuHeaderLayoutV1.ScoringInfoSize)
                || !Matches(LmuHeaderLayoutV1.VehicleScoringArrayOffset, scoringBytes)
                || !Matches(playerOffset, LmuHeaderLayoutV1.TelemInfoSize))
                continue;

            if (previous == BitConverter.ToInt64(_buffer, playerOffset + LmuHeaderLayoutV1.TelemElapsedOffset))
            {
                // Retain the independent scoring counter, but avoid creating
                // strings, wheel objects or a new sample for a paused car.
                var elapsed = ReadDouble(scoringClock);
                if (double.IsFinite(elapsed)) ObserveScoring(elapsed);
                return null;
            }
            return ParsePlayerSample(playerOffset);
        }

        return null;
    }

    private bool Matches(int offset, int length) =>
        _buffer.AsSpan(offset, length).SequenceEqual(_verification.AsSpan(offset, length));

    private bool TryCopyFrame(byte[] buffer, out int playerOffset, out int scoringBytes)
    {
        playerOffset = scoringBytes = 0;
        const int telemetry = LmuHeaderLayoutV1.TelemetryOffset;
        const int scoring = LmuHeaderLayoutV1.ScoringOffset;
        if (!Copy(telemetry, 3) || !Copy(scoring, LmuHeaderLayoutV1.ScoringInfoSize)) return false;
        var active = buffer[telemetry];
        var player = buffer[telemetry + 1];
        var count = BitConverter.ToInt32(buffer, scoring + LmuHeaderLayoutV1.ScoringVehicleCountOffset);
        if (buffer[telemetry + 2] != 1 || active > LmuHeaderLayoutV1.VehicleCapacity || player >= active
            || count is < 0 or > LmuHeaderLayoutV1.VehicleCapacity)
            return false;

        playerOffset = LmuHeaderLayoutV1.TelemInfoOffset(player);
        scoringBytes = count * LmuHeaderLayoutV1.VehicleScoringInfoSize;
        return Copy(playerOffset, LmuHeaderLayoutV1.TelemInfoSize)
            && (scoringBytes == 0 || Copy(LmuHeaderLayoutV1.VehicleScoringArrayOffset, scoringBytes));

        bool Copy(int offset, int length) => _view.ReadArray(offset, buffer, offset, length) == length;
    }

    private LmuCapturedFrame? ParsePlayerSample(int t)
    {
        const int scoring = LmuHeaderLayoutV1.ScoringOffset;
        var playerIndex = _buffer[LmuHeaderLayoutV1.TelemetryOffset + 1];
        var scoringVehicleCount = ReadInt32(scoring + LmuHeaderLayoutV1.ScoringVehicleCountOffset);
        var scoringPlayerIndex = ResolvePlayerScoringIndex(_buffer, playerIndex, scoringVehicleCount);
        var elapsed = ReadDouble(t + LmuHeaderLayoutV1.TelemElapsedOffset);
        var scoringElapsed = ReadDouble(scoring + LmuHeaderLayoutV1.ScoringElapsedOffset);
        var lapStart = ReadDouble(t + LmuHeaderLayoutV1.TelemLapStartOffset);
        var trackLength = ReadDouble(scoring + LmuHeaderLayoutV1.ScoringTrackLengthOffset);
        if (!double.IsFinite(elapsed) || !double.IsFinite(lapStart)
            || !double.IsFinite(trackLength) || !double.IsFinite(scoringElapsed))
            return null;

        var playerCrossCheck = scoringPlayerIndex >= 0;
        var s = playerCrossCheck ? LmuHeaderLayoutV1.VehicleScoringOffset(scoringPlayerIndex) : -1;
        var rawSector = ReadInt32(t + LmuHeaderLayoutV1.TelemCurrentSectorOffset);
        var sector = rawSector & int.MaxValue;
        if (sector > 2) sector = -1;
        var score = playerCrossCheck
            ? ReadScoring(s, ReadInt32(t), scoringElapsed, lapStart, trackLength, sector >= 0 && rawSector < 0)
            : null;
        var yawRate = ReadDouble(t + LmuHeaderLayoutV1.TelemYawRateOffset);
        // Keep telemetry mPos even during a transient scoring/telemetry association miss.
        // Invalid scoring-derived fields use safe sentinels and are repaired only for
        // display alignment by TelemetryPathBuilder; they are never used to model roads.
        var lapDistance = playerCrossCheck
            ? ReadDouble(s + LmuHeaderLayoutV1.VehicleScoringLapDistanceOffset)
            : -1;
        var pathLateral = playerCrossCheck
            ? ReadDouble(s + LmuHeaderLayoutV1.VehicleScoringPathLateralOffset)
            : double.NaN;
        var trackEdge = playerCrossCheck
            ? ReadDouble(s + LmuHeaderLayoutV1.VehicleScoringTrackEdgeOffset)
            : double.NaN;
        if (!double.IsFinite(lapDistance)) lapDistance = -1;
        var trackName = ReadString(t + 96, 64);
        var entryName = ReadString(t + 32, 64);
        var vehicleModel = ReadString(t + LmuHeaderLayoutV1.TelemVehicleModelOffset, 30);
        var lapInvalidated = ReadBool(t + 745);
        var context = new LmuSessionContext(
            trackName,
            string.IsNullOrWhiteSpace(vehicleModel) ? entryName : vehicleModel,
            entryName,
            playerCrossCheck ? ReadString(s + 200, 32) : string.Empty,
            FormatSessionType(ReadInt32(LmuHeaderLayoutV1.ScoringOffset + 64)),
            trackLength,
            lapStart,
            score?.LastLapSeconds ?? 0,
            lapInvalidated,
            ReadBool(LmuHeaderLayoutV1.ScoringOffset + 115),
            scoringVehicleCount);
        var pos = ReadVector(t + 160);
        var velocity = ReadVector(t + 184);
        var acceleration = ReadVector(t + 208);
        var speed = Math.Sqrt(velocity.X * velocity.X + velocity.Z * velocity.Z);
        var wheels = new WheelSample[4];
        for (var i = 0; i < wheels.Length; i++)
            wheels[i] = ReadWheel(t + LmuHeaderLayoutV1.TelemWheelArrayOffset + i * LmuHeaderLayoutV1.TelemWheelSize);

        // Keep the legacy quality fields as counters of observed clock changes.
        // Repeated polls while paused must not count as fresh data.
        if (_lastTelemetryTime != elapsed)
        {
            _lastTelemetryTime = elapsed;
            _telemetryCounter++;
            _sequence++;
        }
        ObserveScoring(scoringElapsed);

        var sample = new TelemetrySample(
            1,
            _sequence,
            DateTimeOffset.UtcNow,
            elapsed,
            ReadInt32(t + 20),
            lapDistance,
            pos,
            new Orientation3D(ReadVector(t + 232), ReadVector(t + 256), ReadVector(t + 280)),
            velocity,
            acceleration,
            speed,
            ReadInt32(t + 352),
            ReadDouble(t + 356),
            Clamp01(ReadDouble(t + 388)),
            Clamp01(ReadDouble(t + 396)),
            Math.Clamp(ReadDouble(t + 404), -1, 1),
            Clamp01(ReadDouble(t + 412)),
            ReadDouble(t + 524),
            Clamp01(ReadDouble(t + 664)),
            ReadBool(t + 746),
            ReadBool(t + 747),
            new VehicleControlSettings(
                _buffer[t + 750], _buffer[t + 752], _buffer[t + 754], _buffer[t + 756],
                _buffer[t + 758], _buffer[t + 760], _buffer[t + 762], _buffer[t + 764]),
            wheels,
            new EnvironmentSample(
                ReadDouble(LmuHeaderLayoutV1.ScoringOffset + 228),
                ReadDouble(LmuHeaderLayoutV1.ScoringOffset + 236),
                ReadDouble(LmuHeaderLayoutV1.ScoringOffset + 220),
                ReadDouble(LmuHeaderLayoutV1.ScoringOffset + 268),
                ReadVector(LmuHeaderLayoutV1.ScoringOffset + 244),
                _buffer[LmuHeaderLayoutV1.ScoringOffset + 349],
                ReadDouble(LmuHeaderLayoutV1.ScoringOffset + LmuHeaderLayoutV1.ScoringDarkCloudOffset)),
            new SampleQuality(
                true,
                playerCrossCheck,
                lapDistance >= 0 && (trackLength <= 0 || lapDistance <= trackLength + 20),
                double.IsFinite(pos.X) && double.IsFinite(pos.Z),
                _sequence,
                _telemetryCounter,
                _scoringCounter,
                playerCrossCheck ? null : "telemetry.playerVehicleIdx did not match scoring mIsPlayer/mControl",
                !lapInvalidated),
            sector,
            ReadString(t + LmuHeaderLayoutV1.TelemFrontTireCompoundNameOffset, LmuHeaderLayoutV1.TelemTireCompoundNameLength),
            ReadString(t + LmuHeaderLayoutV1.TelemRearTireCompoundNameOffset, LmuHeaderLayoutV1.TelemTireCompoundNameLength),
            ReadSingle(t + LmuHeaderLayoutV1.TelemPhysicalSteeringWheelRangeOffset),
            Clamp01(ReadDouble(t + LmuHeaderLayoutV1.TelemBatteryChargeFractionOffset)),
            _buffer[t + LmuHeaderLayoutV1.TelemElectricBoostMotorStateOffset],
            double.IsFinite(pathLateral) ? pathLateral : null,
            double.IsFinite(trackEdge) ? trackEdge : null,
            double.IsFinite(yawRate) ? yawRate : null)
        {
            Scoring = score
        };
        return new(sample, context);
    }

    private void ObserveScoring(double elapsed)
    {
        if (_lastScoringTime == elapsed) return;
        _lastScoringTime = elapsed;
        _scoringCounter++;
    }

    private ScoringSnapshot ReadScoring(int s, int id, double elapsed, double lapStart, double length, bool inPitLane)
    {
        var position = ReadVector(s + LmuHeaderLayoutV1.VehicleScoringPositionOffset);
        var scoringLapStart = ReadDouble(s + LmuHeaderLayoutV1.VehicleScoringLapStartOffset);
        var flag = _buffer[s + LmuHeaderLayoutV1.VehicleScoringCountLapOffset];
        return new ScoringSnapshot(id, elapsed, lapStart, length,
            inPitLane || ReadBool(s + LmuHeaderLayoutV1.VehicleScoringInPitsOffset),
            flag <= 2 ? flag : null,
            PositiveTime(LmuHeaderLayoutV1.VehicleScoringLastLapOffset),
            PositiveTime(LmuHeaderLayoutV1.VehicleScoringLastSector1Offset),
            // mLastSector2 is cumulative. Keep the source time here so it is only converted once.
            PositiveTime(LmuHeaderLayoutV1.VehicleScoringLastSector12Offset),
            double.IsFinite(position.X) && double.IsFinite(position.Y) && double.IsFinite(position.Z) ? position : null,
            double.IsFinite(scoringLapStart) ? scoringLapStart : null);

        double? PositiveTime(int offset)
        {
            var value = ReadDouble(s + offset);
            return double.IsFinite(value) && value > 0 ? value : null;
        }
    }

    private WheelSample ReadWheel(int offset)
    {
        var surfaceLeft = ReadDouble(offset + 128) - 273.15;
        var surfaceCenter = ReadDouble(offset + 136) - 273.15;
        var surfaceRight = ReadDouble(offset + 144) - 273.15;
        return new WheelSample(
            ReadDouble(offset), ReadDouble(offset + 8), ReadDouble(offset + 16), ReadDouble(offset + 24),
            ReadDouble(offset + 32), ReadDouble(offset + 40), ReadDouble(offset + 48), ReadDouble(offset + 56),
            ReadDouble(offset + 104), ReadDouble(offset + 112), ReadDouble(offset + 120),
            surfaceLeft, surfaceCenter, surfaceRight, ReadDouble(offset + 204) - 273.15,
            ReadDouble(offset + 152), ReadBool(offset + 177), ReadBool(offset + 178),
            ReadDouble(offset + 80), ReadDouble(offset + 196),
            _buffer[offset + LmuHeaderLayoutV1.TelemWheelSurfaceTypeOffset]);
    }

    internal static int ResolvePlayerScoringIndex(
        byte[] snapshot,
        int telemetryPlayerIndex,
        int scoringVehicleCount)
    {
        if (telemetryPlayerIndex is < 0 or >= LmuHeaderLayoutV1.VehicleCapacity
            || scoringVehicleCount is <= 0 or > LmuHeaderLayoutV1.VehicleCapacity)
            return -1;

        var telemetryOffset = LmuHeaderLayoutV1.TelemInfoOffset(telemetryPlayerIndex);
        if (telemetryOffset < 0 || telemetryOffset + sizeof(int) > snapshot.Length) return -1;
        var telemetryVehicleId = BitConverter.ToInt32(snapshot, telemetryOffset);
        var match = -1;
        for (var index = 0; index < scoringVehicleCount; index++)
        {
            var scoringOffset = LmuHeaderLayoutV1.VehicleScoringOffset(index);
            if (scoringOffset < 0
                || scoringOffset + LmuHeaderLayoutV1.VehicleScoringInfoSize > snapshot.Length)
                return -1;
            if (BitConverter.ToInt32(snapshot,
                    scoringOffset + LmuHeaderLayoutV1.VehicleScoringIdOffset) != telemetryVehicleId
                || snapshot[scoringOffset + LmuHeaderLayoutV1.VehicleScoringIsPlayerOffset] != 1
                || unchecked((sbyte)snapshot[scoringOffset + LmuHeaderLayoutV1.VehicleScoringControlOffset]) != 0)
                continue;
            if (match >= 0) return -1; // Ambiguous scoring data during a player change.
            match = index;
        }
        return match;
    }

    private Vector3D ReadVector(int offset) => new(ReadDouble(offset), ReadDouble(offset + 8), ReadDouble(offset + 16));
    private double ReadDouble(int offset) => BitConverter.ToDouble(_buffer, offset);
    private float ReadSingle(int offset) => BitConverter.ToSingle(_buffer, offset);
    private int ReadInt32(int offset) => BitConverter.ToInt32(_buffer, offset);
    private bool ReadBool(int offset) => _buffer[offset] != 0;
    private string ReadString(int offset, int length)
    {
        var end = Array.IndexOf(_buffer, (byte)0, offset, length);
        var count = end < 0 ? length : end - offset;
        return Encoding.UTF8.GetString(_buffer, offset, count).Trim();
    }

    private static string FormatSessionType(int session) => session switch
    {
        0 => "Test Day",
        >= 1 and <= 4 => $"Practice {session}",
        >= 5 and <= 8 => $"Qualifying {session - 4}",
        9 => "Warmup",
        >= 10 and <= 13 => $"Race {session - 9}",
        _ => $"Session {session}"
    };
    private static double Clamp01(double value) => Math.Clamp(value, 0, 1);

    public ValueTask DisposeAsync()
    {
        lock (_lifetime)
        {
            if (_disposed) return ValueTask.CompletedTask;
            _disposed = true;
            _pump?.Dispose();
            _pump = null;
            _view.Dispose();
            _mapping.Dispose();
        }
        return ValueTask.CompletedTask;
    }
}
