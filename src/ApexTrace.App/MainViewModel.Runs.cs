using System.IO;
using System.Text.Json;
using ApexTrace.Analysis;
using ApexTrace.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog;

namespace ApexTrace.App;

// Local, manually transcribed screenshot evidence. Never persist image
// paths, grant garage permissions, or use the captions as telemetry.
public sealed record SetupNote(DateTimeOffset First, DateTimeOffset Last, string Text);
public sealed record SetupNotes(Guid SessionId, string Vehicle, string Track, DateTimeOffset Start, SetupNote[] Notes)
{
    public static SetupNote[] Load(string root, SessionMetadata metadata)
    {
        var path = Path.Combine(root, "Notes", $"{metadata.SessionId:N}.json");
        try
        {
            if (!File.Exists(path)) return [];
            using var file = File.OpenRead(path);
            if (file.Length > 64 * 1024) return [];
            var data = JsonSerializer.Deserialize<SetupNotes>(file, JsonSerializerOptions.Web);
            if (data == null || data.SessionId != metadata.SessionId || data.Track != metadata.TrackName ||
                data.Vehicle != metadata.VehicleName || data.Start != metadata.StartedAtUtc || data.Notes == null) return [];
            return data.Notes.Where(n => n != null && n.First <= n.Last && !string.IsNullOrWhiteSpace(n.Text)
                && n.First >= data.Start.AddMinutes(-30) && n.Last <= metadata.EndedAtUtc).OrderBy(n => n.Last).ToArray();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
            Log.Warning(e, "Cannot open local setup notes");
            return [];
        }
    }
}

public sealed record RunTiming(string Lap, string Time, string Fuel, string Wear);
public sealed record RunRow(TrackRun Run, string Title, string Event, string Laps, string Best, string Summary,
    string NoteSource, string Note, string Pair, IReadOnlyList<RunTiming> Times, LapRecord? Reference)
{
    public bool CanCompare => Reference != null;
}

public partial class MainViewModel
{
    [ObservableProperty] private IReadOnlyList<RunRow> _runRows = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasRun))]
    private RunRow? _selectedRun;
    public bool HasRun => SelectedRun != null;
    private IReadOnlyList<TrackRun> _runs = [];
    private SetupNote[] _runNotes = [];

    private void ShowRuns(int? selected = null)
    {
        var rows = new List<RunRow>();
        static string Clock(DateTimeOffset t) => t.ToLocalTime().ToString("HH:mm:ss");
        static string Number(LapRecord lap) => $"L{lap.LapNumber}";
        var notes = new SetupNote?[_runs.Count];
        SetupNote? latest = null;
        for (int i = 0; i < _runs.Count; i++)
        {
            var run = _runs[i];
            var previousEnd = i == 0 ? DateTimeOffset.MinValue : _runs[i - 1].End.CapturedAtUtc;
            var batch = _runNotes.LastOrDefault(n => n.First > previousEnd && n.Last <= run.Start.CapturedAtUtc);
            if (run.Origin == RunOrigin.Unknown || i > 0 && run.Start.CapturedAtUtc <= previousEnd) latest = null;
            if (batch != null) latest = batch;
            notes[i] = latest;
        }
        for (int i = 0; i < _runs.Count; i++)
        {
            var run = _runs[i];
            var note = notes[i];
            var start = Clock(run.Start.CapturedAtUtc);
            var end = Clock(run.End.CapturedAtUtc);
            var title = $"#{run.Number:00}    {start} – {end}";
            var entry = run.EntryTime is { } at ? Clock(at) + "  " : "";
            var origin = run.Origin switch
            {
                RunOrigin.Start => Local("首次上赛道", "First run", "Erste Ausfahrt"),
                RunOrigin.Garage => entry + Local("返回车库", "Garage reset", "Zurück zur Garage"),
                RunOrigin.PitLane => entry + Local("进站", "Pit lane", "Boxengasse") + $" {run.PitSeconds:F2} s   ·   " +
                    Local("停车", "Stopped", "Standzeit") + $" {run.StoppedSeconds:F2} s" +
                    (run.RefuelLiters is { } fuel ? $"   ·   +{fuel:F2} L" : ""),
                _ => entry + Local("记录中断", "Interrupted", "Unterbrechung")
            };
            var timed = run.TimedLaps;
            var laps = timed.Count == 0 ? "—" : string.Join("  ", timed.Select(Number));
            var best = run.Fastest is { } fastest ? FormatTime(fastest.LapTimeSeconds) : "—";
            var group = note == null ? timed : _runs.Where((_, j) => notes[j] == note).SelectMany(r => r.TimedLaps).ToArray();
            var sorted = group.Select(l => l.LapTimeSeconds).Order().ToArray();
            string median = sorted.Length == 0 ? "—" :
                FormatTime((sorted[(sorted.Length-1)/2] + sorted[sorted.Length/2]) / 2);
            string summary = (note == null ? Local("本段", "Run", "Abschnitt") :
                Local("按截图时间分组", "By screenshot time", "Nach Screenshotzeit")) +
                $"   ·   {group.Count} " + Local("有效圈", "valid laps", "gültige Runden") +
                "   ·   " + Local("中位数", "Median", "Median") + $"  {median}";
            var times = timed.Select(lap =>
            {
                var item = Diagnosis.Screening.FirstOrDefault(s => s.Lap == lap);
                return new RunTiming(Number(lap), FormatTime(lap.LapTimeSeconds),
                    item?.FuelLiters is > 0 ? $"{item.FuelLiters:F1} L" : "—",
                    item?.TireWear is { Count: 4 } wear ? string.Join("   /   ", wear.Select(w => $"{w * 100:F1}")) : "—");
            }).ToArray();
            // Prefer the most recent distinct screenshot group. Within a
            // group (e.g. after a fuel stop), compare to the preceding run.
            var previous = _runs.Take(i).Where(r => r.Start.Scoring?.VehicleId == run.Start.Scoring?.VehicleId &&
                r.Fastest != null && r.Fastest.Stint == run.Fastest?.Stint).ToArray();
            var other = note == null ? null : previous.Select(r => notes[r.Number - 1]).LastOrDefault(n => n != null && n != note);
            var reference = other == null ? previous.LastOrDefault()?.Fastest :
                previous.Where(r => notes[r.Number - 1] == other).Select(r => r.Fastest!).MinBy(l => l.LapTimeSeconds);
            string pair = reference == null ? "" :
                $"{Number(run.Fastest!)}  /  {Number(reference)}   {run.Fastest!.LapTimeSeconds-reference.LapTimeSeconds:+0.000;-0.000;0.000} s";
            rows.Add(new(run, title, origin, laps, best, summary,
                note == null ? Local("本段未关联车库截图", "No linked garage screenshots", "Keine verknüpften Garage-Bilder") :
                Local("最近一次车库截图", "Latest garage screenshots", "Letzte Garage-Bilder") + $"   {Clock(note.First)} – {Clock(note.Last)}",
                note?.Text ?? Local("进站和回库只能确定驾驶分段，无法据此判断调校是否改变。",
                    "Pit and garage visits mark runs. They do not establish a setup change.",
                    "Boxenbesuche trennen Abschnitte, belegen aber keine Setup-Änderung."),
                pair, times, reference));
        }
        RunRows = rows;
        SelectedRun = rows.FirstOrDefault(r => r.Run.Number == selected) ??
            rows.LastOrDefault(r => r.Run.Fastest != null) ?? rows.LastOrDefault();
    }

    [RelayCommand]
    private void CompareRuns()
    {
        if (IsRecording || IsBusy || SelectedRun is not { Reference: { } other, Run.Fastest: { } current } ||
            !ComparisonLaps.Contains(current) || !ComparisonLaps.Contains(other)) return;
        _suppressComparisonSelection = true;
        try { SelectedComparisonCurrentLap = current; SelectedComparisonReferenceLap = other; }
        finally { _suppressComparisonSelection = false; }
        RefreshSelectedComparison();
        ReviewBiggestLoss();
    }
}
