using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using ApexTrace.Core;

namespace ApexTrace.Analysis;

/// <summary>Read-only results enrichment. Neither XML lap numbers nor filenames are session IDs.</summary>
internal static class LmuRaceResults
{
    private sealed record Entry(int Number, double Start, double? Time, double? S1, double? S2, double? S3, bool Pit);
    private sealed record Match(double? Length, Dictionary<int, Entry> Laps);

    public static IReadOnlyList<LapRecord> Apply(SessionMetadata metadata, IReadOnlyList<LapRecord> laps, string? folder)
    {
        if (!Directory.Exists(folder) || laps.Count < 2 ||
            metadata.DataSource == TelemetryDataSource.DesignTimeSimulation) return laps;
        Match? unique = null;
        string[] files;
        try { files = Directory.GetFiles(folder, "*.xml"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return laps; }
        foreach (var path in files)
        {
            var name = Path.GetFileName(path);
            if (name.Length >= 10 && DateTime.TryParseExact(name[..10], "yyyy_MM_dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var day) && Math.Abs((day - metadata.StartedAtUtc.UtcDateTime.Date).TotalDays) > 1)
                continue;
            try
            {
                // LMU emits an internal DOCTYPE. Do not evaluate it or follow external entities.
                using var reader = XmlReader.Create(path, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 8 * 1024 * 1024
                });
                var race = XDocument.Load(reader).Root?.Element("RaceResults");
                if (race is null || !Same(race.Element("TrackCourse")?.Value, metadata.TrackName)) continue;
                var length = Positive(race.Element("TrackLength")?.Value);
                foreach (var driver in race.Descendants("Driver").Where(d => d.Element("isPlayer")?.Value == "1"
                    && Same(d.Element("CarType")?.Value, metadata.VehicleName)))
                {
                    if (!SameSession(driver.Parent!, race, metadata.StartedAtUtc)) continue;
                    var rows = driver.Elements("Lap").Select(l => new Entry(
                        int.TryParse(l.Attribute("num")?.Value, out var n) ? n : -1,
                        Number(l.Attribute("et")?.Value) ?? -1, Positive(l.Value), Positive(l.Attribute("s1")?.Value),
                        Positive(l.Attribute("s2")?.Value), Positive(l.Attribute("s3")?.Value), l.Attribute("pit")?.Value == "1"))
                        .Where(r => r.Number >= 0 && r.Start >= 0).ToArray();
                    var match = Pair(laps, rows);
                    if (match is null) continue;
                    if (unique is not null) return laps;
                    unique = new(length is > 100 and < 100000 ? length : null, match);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException)
            {
                // A results file may still be open and incomplete while a session is being saved.
            }
        }
        if (unique is null) return laps;
        return laps.Select((lap, i) =>
        {
            if (!unique.Laps.TryGetValue(i, out var entry)) return lap;
            var pit = entry.Pit || lap.Timing?.InPits == true;
            var unscored = !entry.Time.HasValue || lap.Timing?.Unscored == true;
            var valid = lap.IsValid && !pit && !unscored;
            var previous = lap.Timing;
            if (previous?.Source is TimingSource.SharedMemory or TimingSource.NativeDuckDb && entry.Time is { } other &&
                Math.Abs(other - lap.LapTimeSeconds) > .002)
                return lap with { IsValid = false, Timing = previous with { ResultLapNumber = entry.Number, ConflictingResultSeconds = other } };
            var splits = entry.S1.HasValue && entry.S2.HasValue && entry.S3.HasValue &&
                entry.Time.HasValue && Math.Abs(entry.Time.Value - (entry.S1.Value + entry.S2.Value + entry.S3.Value)) <= .002;
            var timing = new LapTiming(splits ? TimingSource.ResultXml : previous?.Source ?? TimingSource.Telemetry,
                entry.Start, splits ? entry.S1 : previous?.Sector1Seconds, splits ? entry.S2 : previous?.Sector2Seconds,
                splits ? entry.S3 : previous?.Sector3Seconds, unique.Length ?? previous?.TrackLengthMeters,
                pit, unscored, entry.Number, previous?.RecordedLapSeconds ?? lap.LapTimeSeconds);
            return lap with { Timing = timing, LapTimeSeconds = entry.Time ?? lap.LapTimeSeconds, IsValid = valid };
        }).ToArray();
    }

    private static Dictionary<int, Entry>? Pair(IReadOnlyList<LapRecord> laps, Entry[] rows)
    {
        var paired = new Dictionary<int, Entry>();
        for (var i = 0; i < laps.Count; i++)
        {
            var lap = laps[i];
            if (!lap.IsComplete) continue;
            var candidates = rows.Where(r => Math.Abs(r.Start - lap.StartedAtSeconds) <= .2
                && (r.Time is null || Math.Abs(r.Time.Value - lap.LapTimeSeconds) <= .25)).ToArray();
            if (candidates.Length != 1) continue;
            paired[i] = candidates[0];
        }
        // Repeated ETs after a restart must not receive the same result twice.
        if (paired.Values.Distinct().Count() != paired.Count) return null;
        var anchors = paired.Where(p => paired.TryGetValue(p.Key + 1, out var next)
            && next.Number == p.Value.Number + 1 && p.Value.Time.HasValue
            && Math.Abs(p.Value.Start + p.Value.Time.Value - next.Start) <= .03
            && laps[p.Key + 1].LapNumber == laps[p.Key].LapNumber + 1).ToArray();
        if (anchors.Length == 0) return null;
        var offsets = anchors.Select(p => p.Value.Number - laps[p.Key].LapNumber).Distinct().ToArray();
        if (offsets.Length != 1) return null;
        return paired.Where(p => p.Value.Number - laps[p.Key].LapNumber == offsets[0]).ToDictionary();
    }

    private static bool SameSession(XElement group, XElement race, DateTimeOffset recorded)
    {
        if (long.TryParse((group.Element("DateTime") ?? race.Element("DateTime"))?.Value, out var stamp))
            return recorded.ToUnixTimeSeconds() - stamp is >= -120 and <= 86400;
        var text = (group.Element("TimeString") ?? race.Element("TimeString"))?.Value;
        return DateTime.TryParseExact(text, "yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var local) && Math.Abs((local - recorded.UtcDateTime).TotalHours) <= 24;
    }

    private static bool Same(string? actual, string expected) => !string.IsNullOrWhiteSpace(expected)
        && string.Equals(actual?.Trim(), expected.Trim(), StringComparison.OrdinalIgnoreCase);

    private static double? Positive(string? text) => Number(text) is { } value && value > 0 ? value : null;
    private static double? Number(string? text) => double.TryParse(text, NumberStyles.Float,
        CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
}
