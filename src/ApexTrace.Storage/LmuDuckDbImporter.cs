using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using ApexTrace.Core;
using ApexTrace.Recording;
using ApexTrace.Track;
using DuckDB.NET.Data;

namespace ApexTrace.Storage;

public sealed class LmuDuckDbImporter
{
    private const double EarthRadiusMeters = 6_378_137;

    public Task<TelemetrySession> ImportAsync(string path, CancellationToken cancellationToken = default) =>
        Task.Run(() => Import(path, cancellationToken), cancellationToken);

    private static TelemetrySession Import(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("LMU native telemetry database was not found.", path);
        }

        using var connection = new DuckDBConnection($"Data Source={path};access_mode=read_only");
        connection.Open();

        var metadata = ReadMetadata(connection);
        var times = ReadDoubles(connection, "GPS Time", "value");
        if (times.Length == 0)
        {
            throw new InvalidDataException("The LMU DuckDB contains no GPS Time samples. It may be an empty recording.");
        }
        var nativeTelemetry = ReadAllNativeTables(connection, times[^1] - times[0], cancellationToken);

        var speedKph = ReadDoublesAny(connection, "Ground Speed", "GPS Speed");
        var rpm = TryReadDoubles(connection, "Engine RPM", "value");
        var throttle = ReadDoublesAny(connection, "Throttle Pos Unfiltered", "Throttle Pos");
        var brake = ReadDoublesAny(connection, "Brake Pos Unfiltered", "Brake Pos");
        var steering = ReadDoublesAny(connection, "Steering Pos Unfiltered", "Steering Pos");
        var clutch = TryReadDoubles(connection, "Clutch Pos Unfiltered", "value");
        var fuel = TryReadDoubles(connection, "Fuel Level", "value");
        var lapDistance = TryReadDoubles(connection, "Lap Dist", "value");
        var latitude = TryReadDoubles(connection, "GPS Latitude", "value");
        var longitude = TryReadDoubles(connection, "GPS Longitude", "value");
        var pathLateral = TryReadDoubles(connection, "Path Lateral", "value");
        var trackEdge = TryReadDoubles(connection, "Track Edge", "value");
        var lateralG = TryReadDoubles(connection, "G Force Lat", "value");
        var longitudinalG = TryReadDoubles(connection, "G Force Long", "value");
        var lateralAcceleration = TryReadDoubles(connection, "Lateral Acceleration", "value");
        var longitudinalAcceleration = TryReadDoubles(connection, "Longitudinal Acceleration", "value");
        var yawRate = TryReadDoubles(connection, "Yaw Rate", "value");
        var ambient = TryReadDoubles(connection, "Ambient Temperature", "value");
        var trackTemperature = TryReadDoubles(connection, "Track Temperature", "value");
        var ersCharge = TryReadDoubles(connection, "SoC", "value");
        var windSpeed = TryReadDoubles(connection, "Wind Speed", "value");
        var windHeading = TryReadDoubles(connection, "Wind Heading", "value");
        var tirePressure = ReadFourColumns(connection, "TyresPressure");
        var tireCarcass = ReadFourColumns(connection, "TyresCarcassTemp");
        var tireLeft = ReadFourColumns(connection, "TyresTempLeft");
        var tireCenter = ReadFourColumns(connection, "TyresTempCentre");
        var tireRight = ReadFourColumns(connection, "TyresTempRight");
        var tireWear = ReadFourColumns(connection, "Tyres Wear");
        var rideHeight = ReadFourColumns(connection, "RideHeights");
        var suspension = ReadFourColumns(connection, "Susp Pos");
        var brakeTemperature = ReadFourColumns(connection, "Brakes Temp");
        var wheelSpeed = ReadFourColumns(connection, "Wheel Speed");

        var laps = TryReadEvents<int>(connection, "Lap", value => Convert.ToInt32(value, CultureInfo.InvariantCulture));
        var gears = TryReadEvents<int>(connection, "Gear", value => Convert.ToInt32(value, CultureInfo.InvariantCulture));
        var absEvents = TryReadEvents<bool>(connection, "ABS", value => Convert.ToBoolean(value, CultureInfo.InvariantCulture));
        var tcEvents = TryReadEvents<bool>(connection, "TC", value => Convert.ToBoolean(value, CultureInfo.InvariantCulture));
        var absLevel = TryReadEvents<byte>(connection, "ABSLevel", value => Convert.ToByte(value, CultureInfo.InvariantCulture));
        var tcLevel = TryReadEvents<byte>(connection, "TCLevel", value => Convert.ToByte(value, CultureInfo.InvariantCulture));
        var tcSlip = TryReadEvents<byte>(connection, "TCSlipAngle", value => Convert.ToByte(value, CultureInfo.InvariantCulture));
        var tcCut = TryReadEvents<byte>(connection, "TCCut", value => Convert.ToByte(value, CultureInfo.InvariantCulture));
        var brakeBias = TryReadEvents<double>(connection, "Brake Bias Rear", value => Convert.ToDouble(value, CultureInfo.InvariantCulture));
        var wetness = TryReadEvents<double>(connection, "Minimum Path Wetness", value => Convert.ToDouble(value, CultureInfo.InvariantCulture));
        var cloudDarkness = TryReadEvents<bool>(connection, "CloudDarkness", value => Convert.ToBoolean(value, CultureInfo.InvariantCulture));
        var sectors = TryReadEvents<int>(connection, "Current Sector", value =>
        {
            var nativeSector = Convert.ToInt32(value, CultureInfo.InvariantCulture);
            return nativeSector is >= 1 and <= 3 ? nativeSector - 1 : -1;
        });
        // A restarted timeline can give several events the same timestamp.
        // Keep the source tables but do not attribute an ambiguous score to a lap.
        var scoring = times.Zip(times.Skip(1), (a, b) => b < a).Any(reset => reset)
            ? [] : ReadScoringEvents(connection, laps, sectors);
        var surfaceTypes = TryReadFourEvents(connection, "SurfaceTypes",
            value => Convert.ToByte(value, CultureInfo.InvariantCulture));

        var startedAtUtc = ParseRecordingTime(metadata.GetValueOrDefault("RecordingTime"));
        var originLatitude = latitude.FirstOrDefault();
        var originLongitude = longitude.FirstOrDefault();
        var samples = new List<TelemetrySample>(times.Length);

        var lapCursor = 0;
        var gearCursor = 0;
        var absCursor = 0;
        var tcCursor = 0;
        var absLevelCursor = 0;
        var tcLevelCursor = 0;
        var tcSlipCursor = 0;
        var tcCutCursor = 0;
        var brakeBiasCursor = 0;
        var wetnessCursor = 0;
        var cloudDarknessCursor = 0;
        var sectorCursor = 0;
        var scoringCursor = 0;
        var surfaceTypeCursor = 0;

        var currentLap = 0;
        var currentGear = gears.Count > 0 ? gears[0].Value : 0;
        var currentAbs = absEvents.Count > 0 && absEvents[0].Value;
        var currentTc = tcEvents.Count > 0 && tcEvents[0].Value;
        byte currentAbsLevel = absLevel.Count > 0 ? absLevel[0].Value : (byte)0;
        byte currentTcLevel = tcLevel.Count > 0 ? tcLevel[0].Value : (byte)0;
        byte currentTcSlip = tcSlip.Count > 0 ? tcSlip[0].Value : (byte)0;
        byte currentTcCut = tcCut.Count > 0 ? tcCut[0].Value : (byte)0;
        var currentBrakeBias = brakeBias.Count > 0 ? brakeBias[0].Value : 0;
        var currentWetness = wetness.Count > 0 ? wetness[0].Value : 0;
        var currentCloudDarkness = cloudDarkness.Count > 0 && cloudDarkness[0].Value;
        var currentSector = -1;
        ScoringSnapshot? currentScore = null;
        byte[] currentSurfaceTypes = [0, 0, 0, 0];
        var hasErs = ersCharge.Any(value => double.IsFinite(value) && value > 0.001);
        var steeringWheelRange = ParseSteeringWheelRange(metadata.GetValueOrDefault("CarSetup"));
        var (frontTireCompound, rearTireCompound) = ParseTireCompounds(metadata.GetValueOrDefault("CarSetup"));

        for (var index = 0; index < times.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var time = times[index];
            currentLap = Advance(laps, time, ref lapCursor, currentLap);
            currentGear = Advance(gears, time, ref gearCursor, currentGear);
            currentAbs = Advance(absEvents, time, ref absCursor, currentAbs);
            currentTc = Advance(tcEvents, time, ref tcCursor, currentTc);
            currentAbsLevel = Advance(absLevel, time, ref absLevelCursor, currentAbsLevel);
            currentTcLevel = Advance(tcLevel, time, ref tcLevelCursor, currentTcLevel);
            currentTcSlip = Advance(tcSlip, time, ref tcSlipCursor, currentTcSlip);
            currentTcCut = Advance(tcCut, time, ref tcCutCursor, currentTcCut);
            currentBrakeBias = Advance(brakeBias, time, ref brakeBiasCursor, currentBrakeBias);
            currentWetness = Advance(wetness, time, ref wetnessCursor, currentWetness);
            currentCloudDarkness = Advance(cloudDarkness, time, ref cloudDarknessCursor, currentCloudDarkness);
            currentSector = Advance(sectors, time, ref sectorCursor, currentSector);
            while (scoringCursor < scoring.Count && scoring[scoringCursor].Time <= Math.BitIncrement(time))
                currentScore = scoring[scoringCursor++].Value;
            currentSurfaceTypes = Advance(surfaceTypes, time, ref surfaceTypeCursor, currentSurfaceTypes);

            var lat = Sample(latitude, index, times.Length);
            var lon = Sample(longitude, index, times.Length);
            var world = ProjectGps(lat, lon, originLatitude, originLongitude);
            var distance = lapDistance.Length > 0
                ? SampleWithDiscontinuity(lapDistance, index, times.Length, 250) : -1;
            var speedMps = Sample(speedKph, index, times.Length) / 3.6;
            var wheels = Enumerable.Range(0, 4)
                .Select(wheel => new WheelSample(
                    Sample(suspension[wheel], index, times.Length),
                    Sample(rideHeight[wheel], index, times.Length),
                    0,
                    Sample(brakeTemperature[wheel], index, times.Length),
                    0,
                    Sample(wheelSpeed[wheel], index, times.Length),
                    0,
                    0,
                    0,
                    0,
                    Sample(tirePressure[wheel], index, times.Length),
                    Sample(tireLeft[wheel], index, times.Length),
                    Sample(tireCenter[wheel], index, times.Length),
                    Sample(tireRight[wheel], index, times.Length),
                    Sample(tireCarcass[wheel], index, times.Length),
                    1 - Clamp01(Sample(tireWear[wheel], index, times.Length) / 100.0),
                    false,
                    false,
                    0,
                    0,
                    currentSurfaceTypes[wheel]))
                .ToArray();

            var heading = Sample(windHeading, index, times.Length) * Math.PI / 180;
            var wind = Sample(windSpeed, index, times.Length);
            samples.Add(new TelemetrySample(
                1,
                index + 1,
                startedAtUtc.AddSeconds(time - times[0]),
                time,
                currentLap,
                distance,
                world,
                Orientation3D.Identity,
                new Vector3D(0, 0, -speedMps),
                new Vector3D(
                    lateralAcceleration.Length > 0
                        ? Sample(lateralAcceleration, index, times.Length)
                        : Sample(lateralG, index, times.Length) * 9.80665,
                    0,
                    -(longitudinalAcceleration.Length > 0
                        ? Sample(longitudinalAcceleration, index, times.Length)
                        : Sample(longitudinalG, index, times.Length) * 9.80665)),
                speedMps,
                currentGear,
                Sample(rpm, index, times.Length),
                Clamp01(Sample(throttle, index, times.Length) / 100.0),
                Clamp01(Sample(brake, index, times.Length) / 100.0),
                Math.Clamp(Sample(steering, index, times.Length) / 100.0, -1, 1),
                Clamp01(Sample(clutch, index, times.Length) / 100.0),
                Sample(fuel, index, times.Length),
                Clamp01(currentBrakeBias),
                currentAbs,
                currentTc,
                new VehicleControlSettings(currentTcLevel, currentTcSlip, currentTcCut, currentAbsLevel, 0, 0, 0, 0),
                wheels,
                new EnvironmentSample(
                    Sample(ambient, index, times.Length),
                    Sample(trackTemperature, index, times.Length),
                    -1,
                    Clamp01(currentWetness),
                    new Vector3D(Math.Cos(heading) * wind, 0, Math.Sin(heading) * wind),
                    0,
                    currentCloudDarkness ? 1 : 0),
                new SampleQuality(true, true, distance >= 0, latitude.Length > 0 && longitude.Length > 0, index + 1, 0, 0,
                    "LMU DuckDB GPS supplies horizontal coordinates. Event channels use source timestamps.")
                {
                    HasElevation = false
                },
                currentSector is >= 0 and <= 2 ? currentSector : -1,
                frontTireCompound,
                rearTireCompound,
                steeringWheelRange,
                hasErs ? Clamp01(Sample(ersCharge, index, times.Length) / 100.0) : -1,
                hasErs ? (byte)1 : (byte)0,
                SampleNullable(pathLateral, index, times.Length),
                SampleSignedSideNullable(trackEdge, index, times.Length),
                SampleNullable(yawRate, index, times.Length))
            {
                Scoring = currentScore
            });
        }

        var completeLaps = TelemetryLapBuilder.Build(samples);
        var hasCompleteLap = completeLaps.Any(lap => lap.IsComplete);
        var trackName = metadata.GetValueOrDefault("TrackName") ?? "Unknown track";
        var track = GpsTrackReconstructor.FromSamples(trackName, samples, hasCompleteLap);
        var diagnostic = hasCompleteLap
            ? "LMU native DuckDB contains at least one completed lap."
            : "LMU 官方 DuckDB 仅包含一段非完整记录；未检测到完整圈，因此暂不生成分圈分析与建议。";

        var sessionMetadata = new SessionMetadata(
            1,
            Guid.NewGuid(),
            trackName,
            metadata.GetValueOrDefault("TrackLayout") ?? trackName,
            metadata.GetValueOrDefault("CarName") ?? "Unknown vehicle",
            metadata.GetValueOrDefault("CarClass") ?? "Unknown class",
            metadata.GetValueOrDefault("SessionType") ?? "Unknown session",
            startedAtUtc,
            startedAtUtc.AddSeconds(times[^1] - times[0]),
            TelemetryDataSource.LmuNativeDuckDb,
            Path.GetFullPath(path),
            null,
            null,
            hasCompleteLap,
            diagnostic,
            metadata.GetValueOrDefault("CarSetup"),
            metadata.GetValueOrDefault("WeatherConditions") ?? string.Empty);

        return new TelemetrySession(
            1,
            sessionMetadata,
            samples,
            completeLaps,
            track,
            [],
            [])
        {
            NativeTelemetry = nativeTelemetry
        };
    }

    private static NativeTelemetryData ReadAllNativeTables(
        DuckDBConnection connection,
        double captureDurationSeconds,
        CancellationToken cancellationToken)
    {
        var tables = new List<NativeTelemetryTable>();
        var names = new List<(string Schema, string Name)>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT table_schema, table_name FROM information_schema.tables " +
                                  "WHERE table_type = 'BASE TABLE' AND table_schema NOT IN ('information_schema', 'pg_catalog') " +
                                  "ORDER BY table_schema, table_name";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                names.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        foreach (var (schema, name) in names)
        {
            cancellationToken.ThrowIfCancellationRequested();
            tables.Add(ReadNativeTable(connection, schema, name, captureDurationSeconds, cancellationToken));
        }

        var rowCount = tables.Sum(table => (long)table.RowCount);
        return new NativeTelemetryData(tables,
            $"完整保留 LMU DuckDB 中发现的 {tables.Count} 张原生表、{rowCount:N0} 行数据（遥测通道、事件和 metadata）；" +
            "游戏未写入数据库或在 config.json 中关闭的通道无法从该记录恢复。原始表按来源列顺序保存，数值采用不变区域格式，事件表保留原始时间列。");
    }

    private static NativeTelemetryTable ReadNativeTable(
        DuckDBConnection connection,
        string schema,
        string name,
        double captureDurationSeconds,
        CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT * FROM {QuoteIdentifier(schema)}.{QuoteIdentifier(name)}";
        using var reader = command.ExecuteReader();
        var columnNames = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
        var dataTypes = Enumerable.Range(0, reader.FieldCount).Select(reader.GetDataTypeName).ToArray();
        var numeric = dataTypes.Select(type => IsNativeNumericType(type) ? new List<double>() : null).ToArray();
        var text = dataTypes.Select(type => IsNativeNumericType(type) ? null : new List<string?>()).ToArray();
        var nullRows = Enumerable.Range(0, reader.FieldCount).Select(_ => new List<int>()).ToArray();
        var rowCount = 0;
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var index = 0; index < reader.FieldCount; index++)
            {
                if (reader.IsDBNull(index))
                {
                    nullRows[index].Add(rowCount);
                    if (numeric[index] is not null) numeric[index]!.Add(0);
                    else text[index]!.Add(null);
                    continue;
                }

                var value = reader.GetValue(index);
                if (numeric[index] is not null)
                    numeric[index]!.Add(Convert.ToDouble(value, CultureInfo.InvariantCulture));
                else
                    text[index]!.Add(FormatNativeValue(value));
            }
            rowCount++;
        }

        var columns = Enumerable.Range(0, reader.FieldCount).Select(index => new NativeTelemetryColumn(
            columnNames[index], dataTypes[index], numeric[index]?.ToArray(), text[index]?.ToArray(), nullRows[index].ToArray())).ToArray();
        var hasEventTimestamp = columnNames.Any(column => column.Equals("ts", StringComparison.OrdinalIgnoreCase));
        var estimatedFrequency = !hasEventTimestamp && captureDurationSeconds > 0
            ? rowCount / captureDurationSeconds
            : (double?)null;
        return new NativeTelemetryTable(schema, name, columns, rowCount, estimatedFrequency);
    }

    private static bool IsNativeNumericType(string dataType)
    {
        var type = dataType.ToUpperInvariant();
        if (type.Contains('[')
            || type.Contains("STRUCT", StringComparison.Ordinal)
            || type.Contains("LIST", StringComparison.Ordinal)
            || type.Contains("MAP", StringComparison.Ordinal)
            || type.Contains("UNION", StringComparison.Ordinal)) return false;
        return type.Contains("BOOL", StringComparison.Ordinal)
            || type.Contains("INT", StringComparison.Ordinal)
            || type.Contains("DECIMAL", StringComparison.Ordinal)
            || type.Contains("NUMERIC", StringComparison.Ordinal)
            || type.Contains("REAL", StringComparison.Ordinal)
            || type.Contains("DOUBLE", StringComparison.Ordinal)
            || type.Contains("FLOAT", StringComparison.Ordinal);
    }

    private static string FormatNativeValue(object value) => value switch
    {
        byte[] bytes => Convert.ToBase64String(bytes),
        DateTime dateTime => dateTime.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset dateTimeOffset => dateTimeOffset.ToString("O", CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
        _ => value.ToString() ?? string.Empty
    };

    private static string QuoteIdentifier(string identifier) => $"\"{identifier.Replace("\"", "\"\"")}\"";

    private static Dictionary<string, string> ReadMetadata(DuckDBConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT key, value FROM metadata";
        using var reader = command.ExecuteReader();
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            values[reader.GetString(0)] = reader.GetString(1);
        }

        return values;
    }

    private static double[] ReadDoubles(DuckDBConnection connection, string table, string column)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT CAST(\"{column}\" AS DOUBLE) FROM \"{table.Replace("\"", "\"\"")}\"";
        using var reader = command.ExecuteReader();
        var result = new List<double>();
        while (reader.Read())
        {
            result.Add(reader.IsDBNull(0) ? double.NaN : reader.GetDouble(0));
        }

        return result.ToArray();
    }

    private static double[] TryReadDoubles(DuckDBConnection connection, string table, string column)
    {
        try
        {
            return ReadDoubles(connection, table, column);
        }
        catch (DbException)
        {
            return [];
        }
    }

    private static double[] ReadDoublesAny(DuckDBConnection connection, params string[] tables)
    {
        foreach (var table in tables)
        {
            var values = TryReadDoubles(connection, table, "value");
            if (values.Length > 0) return values;
        }
        return [];
    }

    private static double[][] ReadFourColumns(DuckDBConnection connection, string table)
    {
        var result = Enumerable.Range(0, 4).Select(_ => new List<double>()).ToArray();
        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT CAST(value1 AS DOUBLE), CAST(value2 AS DOUBLE), CAST(value3 AS DOUBLE), CAST(value4 AS DOUBLE) FROM \"{table.Replace("\"", "\"\"")}\"";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                for (var column = 0; column < 4; column++)
                {
                    result[column].Add(reader.IsDBNull(column) ? double.NaN : reader.GetDouble(column));
                }
            }
        }
        catch (DbException)
        {
            // Optional or version-specific wheel telemetry. The lossless native table
            // snapshot below retains it whenever it exists in the source database.
        }

        return result.Select(values => values.ToArray()).ToArray();
    }

    private static List<TimedValue<ScoringSnapshot?>> ReadScoringEvents(
        DuckDBConnection connection, IReadOnlyList<TimedValue<int>> laps, IReadOnlyList<TimedValue<int>> sectors)
    {
        // DuckDB event timestamps share the GPS Time clock. A change between
        // samples takes effect on the first subsequent frame, never before it.
        var pits = ReadChannel("In Pits");
        if (pits.Count == 0) return []; // An absent pit flag is not proof of a clean lap.
        var lapTimes = ReadChannel("Lap Time");
        var sector1 = ReadChannel("Last Sector1");
        var sector2 = ReadChannel("Last Sector2");
        var changes = pits.Concat(lapTimes).Concat(sector1).Concat(sector2).Select(item => item.Time)
            .Concat(laps.Select(item => item.Time)).Distinct().Order();
        var result = new List<TimedValue<ScoringSnapshot?>>();
        int pitCursor = 0, lapCursor = 0, timeCursor = 0, s1Cursor = 0, s2Cursor = 0;
        foreach (var time in changes)
        {
            var pit = Latest(pits, time, ref pitCursor)?.Value;
            var lap = Latest(laps, time, ref lapCursor);
            var lapTime = Latest(lapTimes, time, ref timeCursor);
            var s1 = Latest(sector1, time, ref s1Cursor);
            var s2 = Latest(sector2, time, ref s2Cursor);
            if (pit is not (0 or 1))
            {
                result.Add(new(time, null));
                continue;
            }

            // The first Lap row records the state on connection, often mid-lap.
            // Require observed sequential crossings before trusting either clock.
            var start = lapCursor >= 2 && laps[lapCursor - 2].Value + 1 == lap!.Value ? lap.Time : -1;
            double? last = null, first = null, cumulative = null;
            if (lapCursor >= 3 && start >= 0 && laps[lapCursor - 3].Value + 1 == laps[lapCursor - 2].Value)
            {
                var previous = laps[lapCursor - 2].Time;
                if (AtLine(lapTime) is { } total && Math.Abs(start - previous - total) <= .15)
                {
                    last = total;
                    if (AtLine(s1) is { } split1 && split1 < total)
                    {
                        first = split1;
                        if (AtLine(s2) is { } split2)
                            cumulative = VerifySecondSector(sectors, previous, start, split1, split2, total);
                    }
                }
            }

            // Native files lack a slot ID, a scored world position and a length.
            // The reserved negative ID distinguishes them from shared memory.
            result.Add(new(time, new ScoringSnapshot(-1, time, start, 0, pit == 1, null, last, first, cumulative)));

            double? AtLine(TimedValue<double?>? row) =>
                row?.Value is > 0 && row.Time - start is >= -.25 and <= 1.5 ? row.Value : null;
        }
        return result;

        List<TimedValue<double?>> ReadChannel(string table) => TryReadEvents<double?>(connection, table, value =>
        {
            if (value is null or DBNull) return null;
            var number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            return double.IsFinite(number) ? number : null;
        });

        static TimedValue<T>? Latest<T>(IReadOnlyList<TimedValue<T>> rows, double time, ref int cursor)
        {
            while (cursor < rows.Count && rows[cursor].Time <= time) cursor++;
            return cursor == 0 ? null : rows[cursor - 1];
        }
    }

    private static double? VerifySecondSector(IReadOnlyList<TimedValue<int>> sectors, double start, double end,
        double first, double second, double total)
    {
        // Do not assume Last Sector2 has the same convention as mLastSector2.
        // Accept exactly one interpretation supported by actual sector crossings.
        var boundaries = sectors.Where(row => row.Time > start && row.Time < end)
            .SkipWhile(row => row.Value == 0).ToArray();
        if (boundaries is not [{ Value: 1 } s2, { Value: 2 } s3] || Math.Abs(s2.Time - start - first) > .25)
            return null;
        var split = s3.Time - start;
        var cumulative = second > first && second < total && Math.Abs(second - split) <= .25;
        var standalone = first + second < total && Math.Abs(first + second - split) <= .25;
        if (cumulative == standalone) return null;
        return cumulative ? second : first + second;
    }

    private static List<TimedValue<T>> ReadEvents<T>(DuckDBConnection connection, string table, Func<object, T> convert)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT ts, value FROM \"{table.Replace("\"", "\"\"")}\" ORDER BY ts";
        using var reader = command.ExecuteReader();
        var result = new List<TimedValue<T>>();
        while (reader.Read())
        {
            if (reader.IsDBNull(0)) continue;
            var time = reader.GetDouble(0);
            if (double.IsFinite(time)) result.Add(new TimedValue<T>(time, convert(reader.GetValue(1))));
        }

        return result;
    }

    private static List<TimedValue<T>> TryReadEvents<T>(DuckDBConnection connection, string table, Func<object, T> convert)
    {
        try
        {
            return ReadEvents(connection, table, convert);
        }
        catch (Exception exception) when (exception is DbException or InvalidCastException or FormatException or OverflowException)
        {
            return [];
        }
    }

    private static List<TimedValue<T[]>> TryReadFourEvents<T>(
        DuckDBConnection connection,
        string table,
        Func<object, T> convert)
    {
        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT ts, value1, value2, value3, value4 FROM \"{table.Replace("\"", "\"\"")}\" ORDER BY ts";
            using var reader = command.ExecuteReader();
            var result = new List<TimedValue<T[]>>();
            while (reader.Read())
            {
                result.Add(new TimedValue<T[]>(reader.GetDouble(0),
                    [ReadValue(1), ReadValue(2), ReadValue(3), ReadValue(4)]));
            }
            return result;

            T ReadValue(int ordinal) => reader.IsDBNull(ordinal) ? default! : convert(reader.GetValue(ordinal));
        }
        catch (Exception exception) when (exception is DbException or InvalidCastException or FormatException or OverflowException)
        {
            return [];
        }
    }

    private static T Advance<T>(IReadOnlyList<TimedValue<T>> events, double time, ref int cursor, T current)
    {
        while (cursor < events.Count && events[cursor].Time <= time + 0.00001)
        {
            current = events[cursor].Value;
            cursor++;
        }

        return current;
    }

    private static double Sample(IReadOnlyList<double> values, int targetIndex, int targetCount)
    {
        if (values.Count == 0) return 0;
        if (values.Count == 1 || targetCount <= 1) return double.IsFinite(values[0]) ? values[0] : 0;

        var sourcePosition = SourcePosition(values.Count, targetIndex, targetCount);
        var beforeIndex = Math.Clamp((int)Math.Floor(sourcePosition), 0, values.Count - 1);
        var afterIndex = Math.Min(values.Count - 1, beforeIndex + 1);
        var before = values[beforeIndex];
        var after = values[afterIndex];
        if (!double.IsFinite(before)) return double.IsFinite(after) ? after : 0;
        if (!double.IsFinite(after) || afterIndex == beforeIndex) return before;
        return before + (after - before) * (sourcePosition - beforeIndex);
    }

    private static double SampleWithDiscontinuity(
        IReadOnlyList<double> values,
        int targetIndex,
        int targetCount,
        double maximumInterpolatedStep)
    {
        if (values.Count <= 1 || targetCount <= 1) return Sample(values, targetIndex, targetCount);
        var sourcePosition = SourcePosition(values.Count, targetIndex, targetCount);
        var beforeIndex = Math.Clamp((int)Math.Floor(sourcePosition), 0, values.Count - 1);
        var afterIndex = Math.Min(values.Count - 1, beforeIndex + 1);
        var before = values[beforeIndex];
        var after = values[afterIndex];
        if (double.IsFinite(before) && double.IsFinite(after) && Math.Abs(after - before) > maximumInterpolatedStep)
            return sourcePosition - beforeIndex < 0.5 ? before : after;
        return Sample(values, targetIndex, targetCount);
    }

    private static double? SampleNullable(IReadOnlyList<double> values, int targetIndex, int targetCount) =>
        values.Count == 0 ? null : Sample(values, targetIndex, targetCount);

    private static double? SampleSignedSideNullable(
        IReadOnlyList<double> values,
        int targetIndex,
        int targetCount)
    {
        if (values.Count == 0) return null;
        if (values.Count == 1 || targetCount <= 1) return Sample(values, targetIndex, targetCount);
        var sourcePosition = SourcePosition(values.Count, targetIndex, targetCount);
        var beforeIndex = Math.Clamp((int)Math.Floor(sourcePosition), 0, values.Count - 1);
        var afterIndex = Math.Min(values.Count - 1, beforeIndex + 1);
        var before = values[beforeIndex];
        var after = values[afterIndex];
        if (double.IsFinite(before) && double.IsFinite(after)
            && Math.Sign(before) != 0 && Math.Sign(after) != 0
            && Math.Sign(before) != Math.Sign(after))
        {
            return sourcePosition - beforeIndex < 0.5 ? before : after;
        }
        return Sample(values, targetIndex, targetCount);
    }

    private static double SourcePosition(int sourceCount, int targetIndex, int targetCount)
    {
        // LMU continuous tables are fixed-rate streams over the same half-open capture
        // interval. A 10 Hz table therefore contains 457 values while GPS Time at
        // 100 Hz contains 4570; endpoint stretching would delay the low-rate stream by
        // almost one source period and misalign it with timestamped event tables.
        var position = Math.Clamp(targetIndex, 0, targetCount - 1) * sourceCount / (double)targetCount;
        return Math.Min(sourceCount - 1, position);
    }

    private static DateTimeOffset ParseRecordingTime(string? value) =>
        DateTimeOffset.TryParseExact(value, "yyyy-MM-dd'T'HH_mm_ss'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
            ? parsed
            : DateTimeOffset.UtcNow;

    private static double ParseSteeringWheelRange(string? setupJson)
    {
        if (string.IsNullOrWhiteSpace(setupJson)) return 1080;
        try
        {
            using var document = JsonDocument.Parse(setupJson);
            if (!document.RootElement.TryGetProperty("VM_STEER_LOCK", out var setting)
                || !setting.TryGetProperty("stringValue", out var value)) return 1080;
            var text = value.GetString();
            if (string.IsNullOrWhiteSpace(text)) return 1080;
            var number = new string(text.TakeWhile(character => char.IsDigit(character) || character is '.' or ',').ToArray());
            return double.TryParse(number.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var range)
                && range is >= 180 and <= 1440 ? range : 1080;
        }
        catch (JsonException)
        {
            return 1080;
        }
    }

    private static (string Front, string Rear) ParseTireCompounds(string? setupJson)
    {
        if (string.IsNullOrWhiteSpace(setupJson)) return (string.Empty, string.Empty);
        try
        {
            using var document = JsonDocument.Parse(setupJson);
            var front = ReadSetupString(document.RootElement, "VM_FRONT_TIRE_COMPOUND", "WM_COMPOUND-W_FL");
            var rear = ReadSetupString(document.RootElement, "VM_REAR_TIRE_COMPOUND", "WM_COMPOUND-W_RL");
            return (front, rear);
        }
        catch (JsonException)
        {
            return (string.Empty, string.Empty);
        }
    }

    private static string ReadSetupString(JsonElement root, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (root.TryGetProperty(key, out var setting) && setting.TryGetProperty("stringValue", out var value))
            {
                var text = value.GetString();
                if (!string.IsNullOrWhiteSpace(text)) return text.Trim();
            }
        }
        return string.Empty;
    }

    private static Vector3D ProjectGps(double latitude, double longitude, double originLatitude, double originLongitude)
    {
        var lat = latitude * Math.PI / 180;
        var originLat = originLatitude * Math.PI / 180;
        var x = (longitude - originLongitude) * Math.PI / 180 * Math.Cos((lat + originLat) / 2) * EarthRadiusMeters;
        var north = (latitude - originLatitude) * Math.PI / 180 * EarthRadiusMeters;
        return new Vector3D(x, 0, -north);
    }

    private static double Clamp01(double value) => Math.Clamp(value, 0, 1);
    private sealed record TimedValue<T>(double Time, T Value);
}
