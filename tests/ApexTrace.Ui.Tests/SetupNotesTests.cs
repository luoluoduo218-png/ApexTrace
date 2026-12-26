using System.IO;
using System.Text.Json;
using ApexTrace.App;
using ApexTrace.Core;

namespace ApexTrace.Ui.Tests;

public sealed class SetupNotesTests
{
    [Fact]
    public void OnlyUsesLocalCaptionsForMatchingRecordingAndValidTimeWindow()
    {
        var root = Directory.CreateTempSubdirectory("ApexTrace-notes-");
        try
        {
            var id = Guid.NewGuid();
            var start = DateTimeOffset.UnixEpoch;
            var session = new SessionMetadata(1, id, "Track", "Layout", "Car", "", "", start, start.AddHours(1),
                TelemetryDataSource.LmuSharedMemory, "", null, null, true, "", null);
            Assert.Empty(SetupNotes.Load(root.FullName, session));
            var file = Path.Combine(root.CreateSubdirectory("Notes").FullName, $"{id:N}.json");
            var data = new SetupNotes(id, "Car", "Track", start, [
                new(start.AddMinutes(5), start.AddMinutes(6), "B"),
                new(start.AddMinutes(-4), start.AddMinutes(-3), "A"),
                new(start.AddMinutes(-31), start, "Different session"),
                new(start, start.AddMinutes(61), "After end"),
                new(start.AddMinutes(10), start.AddMinutes(7), "Bad clock")]);
            File.WriteAllText(file, JsonSerializer.Serialize(data, JsonSerializerOptions.Web));
            Assert.Equal(new[] {"A", "B"}, SetupNotes.Load(root.FullName, session).Select(n => n.Text));
            Assert.Empty(SetupNotes.Load(root.FullName, session with { TrackName = "Other" }));
            Assert.Empty(SetupNotes.Load(root.FullName, session with { VehicleName = "Other" }));
            Assert.Empty(SetupNotes.Load(root.FullName, session with { StartedAtUtc = start.AddSeconds(1) }));
            File.WriteAllText(file, JsonSerializer.Serialize(data with { SessionId = Guid.NewGuid() }));
            Assert.Empty(SetupNotes.Load(root.FullName, session));
            File.WriteAllText(file, "{");
            Assert.Empty(SetupNotes.Load(root.FullName, session));
        }
        finally { root.Delete(true); }
    }
}
