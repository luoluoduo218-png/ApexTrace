using System.IO;
using System.Net.Http;
using System.Collections.Concurrent;
using System.Reflection;
using ApexTrace.Analysis;
using ApexTrace.App;
using ApexTrace.Core;
using ApexTrace.Setup;
using ApexTrace.Storage;
using ApexTrace.Track;

namespace ApexTrace.Ui.Tests;

[Collection("Review languages")]
public sealed class SetupWorkflowTests
{
    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
    }

    [Theory]
    [InlineData("discard")]
    [InlineData("export")]
    [InlineData("save")]
    public async Task FinishRecording_WaitsForReviewAndOnlySaveAddsToLibrary(string choice)
    {
        var root = Directory.CreateTempSubdirectory("ApexTrace-pending-");
        try
        {
            using var http = new HttpClient(new Offline());
            using var broadcast = new LmuBroadcastTrackMapClient(http);
            var prefs = new AppPreferencesStore(Path.Combine(root.FullName, "prefs.json"));
            prefs.Save(new AppPreferences(LmuInstallationPath: root.FullName, Language: LocalizationManager.CurrentLanguage));
            var library = new LocalSessionRepository(Path.Combine(root.FullName, "Sessions"));
            using var vm = new MainViewModel(new(), new(), new(), library, new(), new(), new(), broadcast, prefs)
                { IsBusy = false, IsRecording = true };
            var queue = (ConcurrentQueue<TelemetrySample>)typeof(MainViewModel)
                .GetField("_liveSamples", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
            for (int i = 0; i < 60; i++)
            {
                double t = i * .05;
                queue.Enqueue(new TelemetrySample(1, i, DateTimeOffset.UnixEpoch.AddSeconds(t), t, 1, t * 20,
                    new(t * 20, 0, 0), Orientation3D.Identity, default, default, 20, 2, 3500, .4, 0, .2,
                    0, 40, .5, false, false, new(3, 1, 2, 0, 0, 0, 0, 0), [], new(20, 30, 0, 0, default, 0),
                    new(true, true, true, true, i, 0, 0)));
            }
            await vm.EndRecordingCommand.ExecuteAsync(null);
            Assert.True(vm.IsEndModalVisible, vm.StatusMessage);
            Assert.Empty(await library.ListAsync());
            Assert.Equal(60, vm.CurrentSession!.Samples.Count);
            if (choice == "save")
            {
                await vm.SaveSessionCommand.ExecuteAsync(null);
                Assert.Single(await library.ListAsync());
            }
            else
            {
                if (choice == "discard") await vm.DiscardCommand.ExecuteAsync(null);
                else
                {
                    var path = Path.Combine(root.FullName, "review.apextrace");
                    await vm.ExportToAsync(path);
                    Assert.Equal(60, (await library.OpenAsync(path)).Samples.Count);
                }
                Assert.Empty(await library.ListAsync());
            }
            Assert.False(vm.IsEndModalVisible, vm.ReviewError);
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("{")]
    [InlineData("""{"VM_bad":null,"WM_scalar":1}""")]
    public void DamagedSetupMetadataDoesNotPreventLapReview(string json) =>
        Assert.Empty(SetupSnapshotProbe.FromLmuMetadataJson(json).Values);

    [Fact]
    public void SetupMetadataPreservesReadableTextAndMarksUnavailableFields()
    {
        var values = SetupSnapshotProbe.FromLmuMetadataJson("""
            {"VM_1":{"value":"1.25"},"VM_2":{"value":2,"available":false},"WM_3":{},"other":{}}
            """).Values;
        Assert.Equal(3, values.Count);
        Assert.True(values[0].Available);
        Assert.Equal(1.25, values[0].NumericValue);
        Assert.False(values[1].Available);
        Assert.False(values[2].Available);
    }

    [Fact]
    public void LockedGroupPersistsAcrossSessionsAndCannotBeReusedForGroupB()
    {
        using var broadcast = new LmuBroadcastTrackMapClient();
        var root = Path.Combine(Path.GetTempPath(), "ApexTrace-tests-" + Guid.NewGuid());
        var prefs = new AppPreferencesStore(Path.Combine(root, "prefs.json"));
        using var model = new MainViewModel(new(), new(), new(), new LocalSessionRepository(root),
            new(), new(), new(), broadcast, prefs) { IsBusy = false };
        var publish = typeof(MainViewModel).GetMethod("PublishSetup", BindingFlags.Instance | BindingFlags.NonPublic)!;
        void Load(int day)
        {
            var id = Guid.NewGuid();
            var group = Enumerable.Range(1, 3).Select(i =>
            {
                double time = 92 + i * .1 - day * .3;
                var lap = new LapRecord(1, i, i * 95, i * 95 + time, time, true, true, 4500);
                SetupLapConditions conditions = new(lap, "", 35, 29, 0, 0, "M", "M", new(4, 1, 2, 3, 0, 0, 0, 0), .5);
                return new SetupTrialLap(id, "Layout", "GT", conditions,
                    DateTimeOffset.UnixEpoch.AddDays(day).AddSeconds(i * 95), 3, 1);
            }).ToArray();
            var diagnosis = new SetupDiagnosis(3, group.Select(x => x.Lap).ToArray(), 92.2 - day * .3, .2, "", "", "", [], [])
                { Screening = group.Select(x => x.Conditions).ToArray() };
            publish.Invoke(model, [diagnosis, group]);
        }

        Load(0);
        Assert.All(model.LapChecks, check => Assert.True(check.Included));
        model.OpenSetupCommand.Execute("Trial");
        Assert.Equal(PageKind.Setup, model.CurrentPage);
        Assert.Equal("Trial", model.SetupSection);
        model.TrialChoices[0].ToggleCommand.Execute("A");
        model.PinBaselineCommand.Execute(null);
        Assert.False(model.HasBaseline);
        Assert.NotEmpty(model.TrialMessage);
        model.FillTrialCommand.Execute("A");
        model.PinBaselineCommand.Execute(null);
        Assert.True(model.HasBaseline);
        Assert.All(model.TrialChoices, c =>
        {
            Assert.False(c.CanJoinB);
            c.ToggleCommand.Execute("B");
            Assert.False(c.IsB);
        });
        Load(1);
        Assert.True(model.HasBaseline);
        model.FillTrialCommand.Execute("B");
        Assert.True(model.Trial.Comparable, model.Trial.Status);
        Assert.Equal(-.3, model.Trial.Metrics[0].Change, 7);
        model.TrialChoices[1].ToggleCommand.Execute("B");
        Assert.False(model.Trial.Comparable);
        model.PinBaselineCommand.Execute(null);
        Assert.True(model.CanSelectBaseline);
        model.FillTrialCommand.Execute("Clear");
        Assert.All(model.TrialChoices, c => Assert.False(c.IsA || c.IsB));
        model.GuideFilter = "胎压";
        Assert.True(model.HasGuide);
        model.GuideFilter = Guid.NewGuid().ToString();
        Assert.Empty(model.GuideEntries);
        Assert.False(model.HasGuide);
    }
}
