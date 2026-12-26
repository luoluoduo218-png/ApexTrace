using System.IO;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using ApexTrace.App;
using ApexTrace.Core;
using ApexTrace.Storage;
using ApexTrace.Track;

namespace ApexTrace.Ui.Tests;

[Collection("Review languages")]
public sealed class TrackLibraryTests
{
    [Fact]
    public void RunningAppPicksUpNewGeometryAndPackagesWithNoGameOrManualRefresh()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try { await VerifyChangesAsync(); }
                catch (Exception ex) { failure = ex; }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal); }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(40)), "Timed out while watching the library.");
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static async Task VerifyChangesAsync()
    {
        string root = Directory.CreateTempSubdirectory("ApexTrace-track-ui-").FullName;
        try
        {
            var settings = new AppPreferencesStore(Path.Combine(root, "prefs.json"));
            settings.Save(new AppPreferences(LmuInstallationPath: root, Language: LocalizationManager.CurrentLanguage));
            var catalog = new RoadCatalog(Path.Combine(root, "Tracks"));
            var library = new LocalSessionRepository(Path.Combine(root, "Sessions"), catalog);
            using var broadcast = new LmuBroadcastTrackMapClient();
            using var model = new MainViewModel(new(), new(), new(), library, new(), new(), new(), broadcast, settings);
            await model.InitializeAsync();
            Assert.Empty(model.TrackLayouts);
            model.SettingsSection = "Tracks";
            var csv = new StringBuilder("# layout=Test Loop\n# axes=track\ns,lx,ly,lz,rx,ry,rz\n");
            for (int i = 0; i < 100; i++)
            {
                double angle = Math.Tau * i / 100, x = Math.Cos(angle), y = Math.Sin(angle);
                csv.AppendLine(FormattableString.Invariant($"{angle * 50},{x * 55},{y * 55},0,{x * 45},{y * 45},1"));
            }
            string survey = Path.Combine(catalog.SourceDirectory, "external.csv");
            await File.WriteAllTextAsync(survey, csv.ToString());
            await Until(() => model.PreviewRoad.Count == 100);
            Assert.Equal("Test Loop", model.SelectedLayout!.Name);
            Assert.True(model.PreviewRoad[0].Surface!.ExternalGeometry);
            Assert.Null(model.CurrentSession);
            model.UseExternalRoads = false;
            await Until(() => model.PreviewRoad.Count == 0);
            Assert.False(settings.Load().UseExternalRoads);
            model.UseExternalRoads = true;
            await Until(() => model.PreviewRoad.Count == 100);
            string path = Path.Combine(library.RootDirectory, "example.apextrace");
            var metadata = new SessionMetadata(1, Guid.NewGuid(), "Practice", "", "Test", "", "Practice",
                DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddSeconds(1),
                TelemetryDataSource.DesignTimeSimulation, "", null, null, false, "", null);
            var session = new TelemetrySession(1, metadata, [], [],
                new(1, metadata.TrackName, "", TrackGeometrySource.OfficialGeometry, null, "",
                    [new TrackPoint(0, 10, 10), new TrackPoint(10, 20, 10)], ""), [], []);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            await using (var entry = zip.CreateEntry("session.json").Open())
                await JsonSerializer.SerializeAsync(entry, session, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            await Until(() => model.TrackLayouts.Count == 2);
            Assert.Single(model.StoredSessions);
            Assert.Single(Directory.GetFiles(catalog.CacheDirectory, "*.atroad"));
            Assert.Equal("Test Loop", model.SelectedLayout!.Name);
            Assert.Null(model.CurrentSession);
            await File.WriteAllTextAsync(survey, "invalid");
            await Until(() => !model.HasTrackPreview);
            Assert.NotEmpty(model.PreviewStatus);
            File.Delete(survey);
            File.Delete(path);
            await Until(() => model.TrackLayouts.Count == 0);
            Assert.Empty(model.StoredSessions);
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!condition()) await Task.Delay(40, timeout.Token);
    }
}
