using System.Security.Cryptography;
using System.Text.Json;
using ApexTrace.Core;

namespace ApexTrace.Setup;

public sealed record SetupValue(string Key, string DisplayValue, double NumericValue, bool Available);
public sealed record SetupSnapshot(int SchemaVersion, string Source, string SourceHash, IReadOnlyList<SetupValue> Values, string Diagnostic);

public static class SetupSnapshotProbe
{
    public static SetupSnapshot FromSession(TelemetrySession session)
    {
        var metadata = FromLmuMetadataJson(session.Metadata.SetupJson);
        if (metadata.Values.Count > 0) return WithNativeCoverage(metadata, session);
        if (session.Metadata.DataSource != TelemetryDataSource.LmuSharedMemory)
            return WithNativeCoverage(metadata, session);
        var sample = session.Samples.LastOrDefault(candidate => candidate.Controls is { } controls
            && (controls.Abs > 0 || controls.TractionControl > 0 || controls.TractionControlSlip > 0
                || controls.TractionControlCut > 0 || controls.FrontAntiRollBar > 0 || controls.RearAntiRollBar > 0))
            ?? session.Samples.LastOrDefault(s => s.Controls is not null && s.BrakeBiasRear is > 0 and < 1);
        if (sample is null) return WithNativeCoverage(metadata, session);
        var controls = sample.Controls;
        var snapshot = new SetupSnapshot(1, "LMU_Data telemetry controls (read-only)", string.Empty,
        [
            Value("ABS", controls.Abs),
            Value("Traction control", controls.TractionControl),
            Value("TC slip", controls.TractionControlSlip),
            Value("TC cut", controls.TractionControlCut),
            Value("Motor map", controls.MotorMap),
            Value("Migration", controls.Migration),
            Value("Front anti-roll bar", controls.FrontAntiRollBar),
            Value("Rear anti-roll bar", controls.RearAntiRollBar),
            sample.BrakeBiasRear is > 0 and < 1
                ? new SetupValue("Brake bias (rear)", $"{sample.BrakeBiasRear:P1}", sample.BrakeBiasRear, true)
                : new SetupValue("Brake bias (rear)", "—", 0, false)
        ], "显示本场最后一次可读的车载设置。共享内存未提供完整的车库文件，ApexTrace 不写回游戏。");
        return WithNativeCoverage(snapshot, session);
    }

    public static SetupSnapshot FromLmuMetadataJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Unavailable();
        try { return ParseMetadata(json); }
        catch (JsonException) { return Unavailable(); }
    }

    private static SetupSnapshot Unavailable() =>
        new(1, "Unavailable", string.Empty, [], "本场没有可读取的车辆设置。");

    private static SetupSnapshot ParseMetadata(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object) return Unavailable();
        var values = new List<SetupValue>();
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (!property.Name.StartsWith("VM_", StringComparison.Ordinal)
                && !property.Name.StartsWith("WM_", StringComparison.Ordinal))
            {
                continue;
            }

            var value = property.Value;
            if (value.ValueKind != JsonValueKind.Object) continue;
            var displayText = value.TryGetProperty("stringValue", out var display)
                ? display.ToString()
                : value.TryGetProperty("value", out var raw) ? raw.ToString() : string.Empty;
            var numericValue = value.TryGetProperty("value", out var numeric) && numeric.ValueKind == JsonValueKind.Number && numeric.TryGetDouble(out var number)
                ? number
                : double.TryParse(displayText, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
            var availableValue = !value.TryGetProperty("available", out var available)
                || available.ValueKind != JsonValueKind.False;
            values.Add(new SetupValue(property.Name, displayText, double.IsFinite(numericValue) ? numericValue : 0,
                availableValue && !string.IsNullOrWhiteSpace(displayText)));
        }

        if (values.Count == 0) return Unavailable();
        var hash = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json)));
        return new SetupSnapshot(1, "LMU native DuckDB metadata (read-only)", hash, values,
            $"从原生车辆设置元数据读取 {values.Count} 个 VM_/WM_ 调校字段；ApexTrace 不修改游戏调教文件。" );
    }

    public static SetupSnapshot ProbeSvmReadOnly(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var hash = Convert.ToHexString(SHA256.HashData(stream));
        return new SetupSnapshot(1, Path.GetFullPath(path), hash, [],
            "SVM 文件仅完成哈希与存在性探测；未知字段未解释，原文件未修改。" );
    }

    private static SetupValue Value(string key, byte value) => new(key, value.ToString(), value, true);

    private static SetupSnapshot WithNativeCoverage(SetupSnapshot snapshot, TelemetrySession session)
    {
        if (session.NativeTelemetry is not { } native) return snapshot;
        var channels = native.Tables.Where(table => !table.Name.Equals("metadata", StringComparison.OrdinalIgnoreCase))
            .Select(table => table.Name).ToArray();
        var channelPreview = string.Join("、", channels.Take(12));
        var channelList = channels.Length == 0
            ? "未发现遥测/事件表"
            : $"本次记录包含：{channelPreview}{(channels.Length > 12 ? $" 等（共 {channels.Length} 个表）" : string.Empty)}";
        var diagnostic = $"{snapshot.Diagnostic} 原始游戏数据已完整归档：{channels.Length} 个遥测/事件表，" +
                         $"{native.Tables.Sum(table => (long)table.RowCount):N0} 行。{channelList}。" +
                         ReadCaptureConfigDiagnostic(session.Metadata.SourcePath, native);
        return snapshot with { Diagnostic = diagnostic };
    }

    private static string ReadCaptureConfigDiagnostic(string sourcePath, NativeTelemetryData native)
    {
        var directory = Path.GetDirectoryName(sourcePath);
        var configPath = string.IsNullOrWhiteSpace(directory) ? string.Empty : Path.Combine(directory, "config.json");
        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
        {
            return "未找到同目录 config.json，无法核对关闭的通道；游戏未写入原始记录的数据不能事后恢复。";
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(configPath));
            var recordedNames = native.Tables.Select(table => table.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var missingChannels = ReadConfiguredNames(document.RootElement, "Channels", recordedNames);
            var missingEvents = ReadConfiguredNames(document.RootElement, "Events", recordedNames);
            var sections = new List<string>();
            if (missingChannels.Count > 0)
                sections.Add($"config.json 中启用但本记录缺失的通道：{JoinNames(missingChannels)}");
            if (missingEvents.Count > 0)
                sections.Add($"config.json 中启用但本记录缺失的事件：{JoinNames(missingEvents)}");
            return sections.Count == 0
                ? "已核对同目录 config.json：其中列出的通道和事件均出现在本次原始记录中。游戏配置中未启用的通道仍无法从该记录恢复。"
                : string.Join("。", sections) + "。需在 LMU 遥测设置中启用并重新记录；ApexTrace 只读，不会修改游戏配置。";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return $"读取同目录 config.json 失败（{exception.Message}）；游戏未写入原始记录的数据不能事后恢复。";
        }
    }

    private static List<string> ReadConfiguredNames(
        JsonElement root,
        string sectionName,
        HashSet<string> recordedNames)
    {
        var missing = new List<string>();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(sectionName, out var section) || section.ValueKind != JsonValueKind.Object) return missing;
        foreach (var item in section.EnumerateObject())
        {
            var name = item.Name;
            if (item.Value.ValueKind == JsonValueKind.Object
                && item.Value.TryGetProperty("Name", out var configuredName)
                && configuredName.ValueKind == JsonValueKind.String)
                name = configuredName.GetString() ?? name;
            if (!recordedNames.Contains(name)) missing.Add(name);
        }
        return missing;
    }

    private static string JoinNames(IReadOnlyList<string> names)
    {
        const int previewLimit = 10;
        var preview = string.Join("、", names.Take(previewLimit));
        return names.Count > previewLimit ? $"{preview} 等（{names.Count} 个）" : preview;
    }
}
