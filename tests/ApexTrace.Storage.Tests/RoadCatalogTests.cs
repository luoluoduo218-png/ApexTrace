using System.Text;
using ApexTrace.Core;
using ApexTrace.Track;

namespace ApexTrace.Storage.Tests;

public sealed class RoadCatalogTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ApexTrace-roads-").FullName;
    public void Dispose() => Directory.Delete(_root, true);
    private const int Count = 128;
    private const double Radius = 80;

    private static (string Csv, string Obj) Loop(string layout = "Circuit", double offset = 0)
    {
        var csv = new StringBuilder($"# layout={layout}\n# axes=track\n# units=m\ns,lx,ly,lz,rx,ry,rz\n");
        var obj = new StringBuilder($"# layout={layout}\nmtllib unavailable.mtl\ng road_001\n");
        for (var i = 0; i < Count; i++)
        {
            var a = Math.Tau * i / Count;
            var c = Math.Cos(a); var s = Math.Sin(a);
            double h = 1.8 * s;
            double x1 = 86 * c, x2 = 74 * c, y1 = 86 * s, y2 = 74 * s;
            csv.AppendLine(FormattableString.Invariant($"{Radius*a},{x1},{y1},{h-.6},{x2},{y2},{h+.6}"));
            obj.AppendLine(FormattableString.Invariant($"v {x1+offset} {h-.6} {-y1}"));
            obj.AppendLine(FormattableString.Invariant($"v {x2+offset} {h+.6} {-y2}"));
        }
        for (var i = 0; i < Count; i++)
        {
            int a = 2 * i + 1, b = 2 * ((i + 1) % Count) + 1;
            obj.AppendLine($"f {a}/1 {a+1}/1 {b+1}/1 {b}/1");
        }
        obj.AppendLine("g barrier").AppendLine("v 88 1 0").AppendLine("v 88 0 0").AppendLine("v 88 0 -3").AppendLine("f -1 -2 -3");
        return (csv.ToString(), obj.ToString());
    }

    [Fact]
    public void IndependentCsvReopensWithSceneAndCanBeDisabledWithoutChangingSources()
    {
        var catalog = new RoadCatalog(Path.Combine(_root, "Tracks"));
        var (csv, obj) = Loop();
        var survey = Path.Combine(_root, "survey.csv");
        var model = Path.Combine(_root, "scene.obj");
        File.WriteAllText(survey, csv);
        File.WriteAllText(model, obj);
        Assert.Throws<InvalidDataException>(() => catalog.Import(model, null));
        Assert.Equal("Circuit", catalog.Import(survey, null));
        var layout = Assert.Single(catalog.Layouts());
        Assert.Null(layout.Anchor);
        Assert.Equal("Circuit", catalog.Import(model, layout));
        catalog.Import(model, layout);
        Assert.Equal(2, Directory.GetFiles(catalog.SourceDirectory).Length);
        var reopened = new RoadCatalog(catalog.Root);
        reopened.ScanSources();
        var after = Assert.Single(reopened.Layouts());
        var view = reopened.Preview(after);
        reopened.ScanSources();
        Assert.Same(view.Points[0], reopened.Preview(after).Points[0]);
        Assert.NotNull(view.SurveyFile);
        Assert.NotNull(view.ModelFile);
        Assert.Equal(Count, view.Points.Count);
        var part = Assert.Single(view.Scenery!.Parts);
        Assert.Equal("barrier", part.Name);
        Assert.Equal(3, part.Indices.Length);
        Assert.All(view.Points, p =>
        {
            Assert.True(p.Surface!.ExternalGeometry);
            Assert.Equal(.1, p.Surface.BankSlope!.Value, 6);
            Assert.False(p.Surface.LeftMeasured);
        });
        Assert.Empty(reopened.Preview(after, false).Points);
        Assert.Equal(csv, File.ReadAllText(survey));
        Assert.Equal(obj, File.ReadAllText(model));
    }

    [Fact]
    public void BadReplacementAndGeneratedTemplateCannotOverrideValidRevision()
    {
        var catalog = new RoadCatalog(Path.Combine(_root, "Tracks"));
        var (csv, _) = Loop();
        var survey = Path.Combine(_root, "survey.csv");
        File.WriteAllText(survey, csv);
        catalog.Import(survey, null);
        var choice = Assert.Single(catalog.Layouts());
        var valid = catalog.Preview(choice);
        var path = Path.Combine(catalog.SourceDirectory, "broken.csv");
        File.WriteAllText(path, "# layout=Circuit\ns,lx,ly,lz,rx,ry,rz\n0,1,2");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(2));
        catalog.ScanSources();
        var next = catalog.Preview(choice);
        Assert.Equal(valid.SurveyFile, next.SurveyFile);
        Assert.Contains("broken.csv", next.Diagnostic);
        Assert.Equal(Count, next.Points.Count);
        File.WriteAllText(survey, RoadCatalog.Template("Circuit", next.Points));
        Assert.Throws<InvalidDataException>(() => catalog.Import(survey, choice));
        File.WriteAllText(survey, Loop("Mismatched").Csv);
        Assert.Throws<InvalidDataException>(() => catalog.Import(survey, choice));
        File.Delete(valid.SurveyFile!);
        catalog.ScanSources();
        Assert.False(catalog.Preview(choice).External);
    }

    [Fact]
    public void ObjCutsRoadSectionsAtEdgesAndRejectsWrongFrame()
    {
        var (csv, obj) = Loop();
        var local = ExternalRoadImporter.CreateRoad(ExternalRoadImporter.Parse(csv)).Select(p => p with
        {
            Surface = new RoadCrossSection(4, 4, AllowClosure:true)
        }).ToArray();
        var fitted = WavefrontRoad.Parse(obj).Fit(local);
        Assert.Equal(1, fitted.Coverage, 6);
        Assert.All(fitted.Road, p =>
        {
            Assert.True(p.Surface!.ExternalGeometry);
            Assert.Equal(6, p.Surface.LeftWidthMeters, 5);
            Assert.Equal(6, p.Surface.RightWidthMeters, 5);
            Assert.Equal(.1, p.Surface.BankSlope!.Value, 5);
        });
        Assert.All(local, p => Assert.False(p.Surface!.ExternalGeometry));
        Assert.Throws<InvalidDataException>(() => WavefrontRoad.Parse(Loop(offset: 300).Obj).Fit(local));
        Assert.Throws<InvalidDataException>(() => WavefrontRoad.Parse(obj.Replace("g road_001", "g grass")));
        Assert.Throws<InvalidDataException>(() => WavefrontRoad.Parse("v NaN 0 1"));
        Assert.Throws<InvalidDataException>(() => WavefrontRoad.Parse(obj + "\nf 1 2 99999"));
    }

    [Fact]
    public async Task MonitorAcceptsAtomicMovesAndSignalsReplacementsAndRemoval()
    {
        string sessions = Path.Combine(_root, "Sessions");
        string sources = Path.Combine(_root, "Sources");
        var events = System.Threading.Channels.Channel.CreateUnbounded<bool>();
        using var monitor = new RoadDirectoryMonitor(sessions, sources, changed => events.Writer.TryWrite(changed), 120);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var catalog = new RoadCatalog(_root);
        string tmp = Path.Combine(_root, "upload.tmp");
        string installed = Path.Combine(sources, "Test.CSV");
        File.WriteAllText(tmp, Loop().Csv);
        File.Move(tmp, installed);
        Assert.False(await events.Reader.ReadAsync(timeout.Token));
        catalog.ScanSources();
        Assert.Equal(Count, catalog.Preview(Assert.Single(catalog.Layouts())).Points.Count);
        File.Move(installed, tmp);
        Assert.False(await events.Reader.ReadAsync(timeout.Token));
        catalog.ScanSources();
        Assert.Empty(catalog.Layouts());
        File.Move(tmp, Path.Combine(sessions, "new.apextrace"));
        Assert.True(await events.Reader.ReadAsync(timeout.Token));
    }
}
