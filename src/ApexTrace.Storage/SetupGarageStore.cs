using System.Text.Json;
using System.Text.Json.Serialization;
using ApexTrace.Analysis;
using ApexTrace.Core;

namespace ApexTrace.Storage;

/// <summary>Local confirmation for one recorded entry. Do not copy permissions
/// from a different event, an imported report, or even a similar vehicle.</summary>
public sealed class SetupGarageStore(string directory)
{
    private static readonly JsonSerializerOptions Format = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter<SetupParameter>(allowIntegerValues: false) }
    };

    private sealed record Entry(int Version, string Track, string Layout, DateTimeOffset Start, SetupGarage Garage);
    private string Filename(Guid id) => Path.Combine(directory, $"{id:N}.json");

    public SetupGarage? Load(TelemetrySession session)
    {
        var meta = session.Metadata;
        var path = Filename(meta.SessionId);
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            if (stream.Length > 65536) return null;
            var stored = JsonSerializer.Deserialize<Entry>(stream, Format);
            if (stored is not { Version: 1, Garage: not null } || stored.Start != meta.StartedAtUtc ||
                stored.Track != meta.TrackName || stored.Layout != meta.TrackLayout) return null;
            return SetupGarage.Resolve(session, stored.Garage);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(TelemetrySession session, SetupGarage requested)
    {
        var garage = SetupGarage.Resolve(session, requested) ??
            throw new InvalidDataException("车库信息与当前记录不匹配。");
        var meta = session.Metadata;
        var entry = new Entry(1, meta.TrackName, meta.TrackLayout, meta.StartedAtUtc, garage);
        Directory.CreateDirectory(directory);
        var path = Filename(meta.SessionId);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(entry, Format));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
