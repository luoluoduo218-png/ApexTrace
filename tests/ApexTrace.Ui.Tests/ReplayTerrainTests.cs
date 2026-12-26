using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using ApexTrace.Core;
using ApexTrace.Rendering;
using Panel = ApexTrace.Rendering.ReplayTerrain.Panel;
using Vec = System.Windows.Media.Media3D.Vector3D;

namespace ApexTrace.Ui.Tests;

public sealed class ReplayTerrainTests
{
    [Theory]
    [InlineData(0.17, 0.61, false)]
    [InlineData(-0.18, -0.51, false)]
    [InlineData(0.07, -0.48, true)]
    public void BankedPavement_StaysAboveTheGroundAcrossItsEntireWidth(double pitch, double bank, bool thumbnail)
    {
        Point3D At(double x, double z) => new(0.8 * x - 0.6 * z, pitch * x + bank * z, 0.6 * x + 0.8 * z);
        var panels = Enumerable.Range(-12, 24)
            .Select(i => new Panel(At(i * 5, -6), At(i * 5, 6), At(i * 5 + 5, 6), At(i * 5 + 5, -6))).ToArray();
        var terrain = new ReplayTerrain(panels, thumbnail);
        for (double x = -60; x <= 60; x += 0.5)
        for (double z = -6; z <= 6; z += 0.5)
        {
            var p = At(x, z);
            Assert.True(terrain.HeightAt(p.X, p.Z) <= p.Y - 0.15);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Crossing_PreservesTheLowerLaneRegardlessOfOrder(bool reverse)
    {
        Panel lower = new(new(-45, 0, -5), new(-45, 0, 5), new(45, 0, 5), new(45, 0, -5));
        Panel upper = new(new(-4, 8, -45), new(-4, 8, 45), new(4, 8, 45), new(4, 8, -45));
        var terrain = new ReplayTerrain(reverse ? [upper, lower] : [lower, upper]);
        for (int x = -4; x <= 4; x++)
        for (int z = -5; z <= 5; z++)
            Assert.InRange(terrain.HeightAt(x, z), -0.3, -0.15);
        Assert.InRange(terrain.HeightAt(0, 32), 7, 7.85);
    }

    [Fact]
    public void Valley_ConnectsTwoDifferentElevationsWithAGradualSlope()
    {
        var terrain = new ReplayTerrain([Strip(-30, 0), Strip(25, 110)]);
        Assert.InRange(terrain.HeightAt(0, 0), -31, -30);
        Assert.InRange(terrain.HeightAt(0, 55), -25, 20);
        Assert.InRange(terrain.HeightAt(0, 110), 24, 25);
        for (int z = 1; z <= 110; z++)
            Assert.InRange(Math.Abs(terrain.HeightAt(0, z) - terrain.HeightAt(0, z - 1)), 0, 2);
    }

    [Theory]
    [InlineData(220, false)]
    [InlineData(7500, true)]
    [InlineData(16000, false)]
    public void FineAndCoarsePatches_ShareEveryEdgeUpToTheHorizon(double span, bool thumbnail)
    {
        Panel[] panels = [Strip(-15, 0), Strip(15, span)];
        var mesh = new ReplayTerrain(panels, thumbnail).Mesh;
        Assert.True(mesh.IsFrozen);
        Assert.Equal(mesh.Positions.Count, mesh.TextureCoordinates.Count);
        if (!thumbnail)
            Assert.True(new ReplayTerrain(panels, thumbnail: true).Mesh.Positions.Count < mesh.Positions.Count);
        var edges = new Dictionary<(int, int), int>();
        var indices = mesh.TriangleIndices;
        for (int i = 0; i < indices.Count; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            var p = mesh.Positions[a];
            Assert.True(double.IsFinite(p.Y));
            Assert.True(Vec.CrossProduct(mesh.Positions[b] - p, mesh.Positions[c] - p).Y > 0);
            Count(a, b); Count(b, c); Count(c, a);
        }
        foreach (var ((a, b), count) in edges)
        {
            if (count == 2) continue;
            Assert.Equal(1, count);
            Assert.True(IsHorizon(mesh.Positions[a]) && IsHorizon(mesh.Positions[b]));
        }

        bool IsHorizon(Point3D p) => Math.Abs(p.X) > 4000 || p.Z < -4000 || p.Z > span + 4000;
        void Count(int a, int b)
        {
            var edge = a < b ? (a, b) : (b, a);
            edges[edge] = edges.GetValueOrDefault(edge) + 1;
        }
    }

    [Fact]
    public void EnvironmentSwitch_RetainsPavementMarkingsAndPitWhileRespectingImportedGround() => OnSta(() =>
    {
        var road = Enumerable.Range(0, 21).Select(i => new TrackPoint(i, i, 0, HasLeftCurb: i == 6)
            { Surface = new(5, 6, LeftMeasured: true), IsTimingLine = i == 10 }).ToArray();
        var control = new TrackReplay3DControl
        {
            RoadPoints = road, TrackPoints = road,
            PitLanePaths = [road.Select(p => p with { Y = 15 }).ToArray()]
        };
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var scene = (Model3DGroup)typeof(TrackReplay3DControl).GetField("_scene", flags)!.GetValue(control)!;
        var rebuild = typeof(TrackReplay3DControl).GetMethod("RebuildScene", flags)!;
        GeometryModel3D[] Draw()
        {
            rebuild.Invoke(control, null);
            return scene.Children.OfType<GeometryModel3D>().Where(m => !m.Bounds.IsEmpty).ToArray();
        }

        var on = Draw();
        Assert.Same(ReplayBackdrop.Sky, control.Background);
        var ground = Assert.Single(on, model => model.Material == ReplayMaterials.Ground);
        Assert.Contains(on, model => model.Material == ReplayMaterials.Verge);
        control.ShowEnvironment = false;
        var off = Draw();
        Assert.Same(ReplayBackdrop.Dark, control.Background);
        Assert.Contains(off, model => model.Material == ReplayMaterials.Asphalt);
        Assert.Contains(off, model => model.Material == ReplayMaterials.Pit);
        Assert.Equal(on.Where(m => m.Material != ReplayMaterials.Ground && m.Material != ReplayMaterials.Verge)
            .Select(m => m.Bounds), off.Select(m => m.Bounds));
        control.ShowEnvironment = true;
        Assert.Contains(Draw(), model => model.Geometry == ground.Geometry);

        control.TrackPoints = [];
        var preview = Draw();
        Assert.DoesNotContain(preview, model => model.Material == ReplayMaterials.Ground || model.Material == ReplayMaterials.Verge);
        Assert.Contains(preview, model => model.Material == ReplayMaterials.MapGround && model.Geometry == ground.Geometry);
        control.TrackPoints = road;

        control.Scenery = new([new(1, -90, 0), new(1, 0, 1), new(0, 0, 1)], [new("terrain", [0, 1, 2])], true);
        var imported = Draw();
        Assert.DoesNotContain(imported, model => model.Material == ReplayMaterials.Ground || model.Material == ReplayMaterials.Verge);
        Assert.Contains(imported, model => model.Geometry is MeshGeometry3D { TriangleIndices.Count: 3 });
        Assert.True(Assert.Single(imported, model => model.Bounds.SizeX > 8000).Bounds.Y < -90);
    });

    private static Panel Strip(double height, double center) => new(
        new(-60, height, center - 6), new(-60, height, center + 6),
        new(60, height, center + 6), new(60, height, center - 6));

    [Fact]
    public void GroundTexture_StaysMetricAcrossTheApronAndHorizon()
    {
        var terrain = new ReplayTerrain([Strip(12, 0)]);
        var shoulder = terrain.HeightAt(0, 6);
        Assert.InRange(shoulder, 11.70, 11.85);
        Assert.Equal(terrain.HeightAt(0, 0), shoulder, 8);
        Assert.InRange(terrain.HeightAt(0, 55) - shoulder, -1.1, -1);
        var mesh = terrain.Mesh;
        for (int i = 0; i < mesh.Positions.Count; i++)
        {
            var position = mesh.Positions[i];
            var uv = mesh.TextureCoordinates[i];
            Assert.Equal(position.X, ReplayMaterials.GroundPeriod * uv.X, 8);
            Assert.Equal(position.Z, ReplayMaterials.GroundPeriod * uv.Y, 8);
        }
    }

    [Fact]
    public void DistanceHaze_IsFrozenDrawnFarToNearAndKeepsTheNearRoadClear()
    {
        var haze = TrackReplay3DControl.BuildAtmosphere();
        Assert.True(haze.IsFrozen);
        var mesh = Assert.IsType<MeshGeometry3D>(haze.Geometry);
        Assert.Equal(mesh.Positions.Count, mesh.TextureCoordinates.Count);
        Assert.InRange(mesh.TriangleIndices.Count, 6, 96);
        Assert.True(mesh.Positions[0].Z > 1000);
        var last = double.PositiveInfinity;
        foreach (var p in mesh.Positions)
        {
            Assert.InRange(p.Z, 45, last);
            last = p.Z;
        }
        Assert.Equal(45, last);
        foreach (var uv in mesh.TextureCoordinates)
        {
            Assert.InRange(uv.X, 0, 1);
            Assert.InRange(uv.Y, 0, 1);
        }
    }

    [Fact]
    public void DaylightWrapsTheEyeWithoutDrawingOverNearGeometry() => OnSta(() =>
    {
        var sky = ReplaySky.Model;
        Assert.Same(sky, ReplaySky.Model);
        Assert.True(sky.IsFrozen);
        var mesh = Assert.IsType<MeshGeometry3D>(sky.Geometry);
        Assert.InRange(mesh.Positions.Count, 64, 1500);
        Assert.Equal(mesh.Positions.Count, mesh.TextureCoordinates.Count);
        for (int i = 0; i < mesh.TriangleIndices.Count; i += 3)
        {
            var a = mesh.Positions[mesh.TriangleIndices[i]];
            var b = mesh.Positions[mesh.TriangleIndices[i + 1]];
            var c = mesh.Positions[mesh.TriangleIndices[i + 2]];
            Assert.True(Vec.DotProduct(Vec.CrossProduct(b - a, c - a), (Vec)a) < 0);
            Assert.True(double.Hypot(a.X, a.Z) > 4500);
        }
        var seam = mesh.Positions.Zip(mesh.TextureCoordinates).Where(p => p.Second.X is 0 or 1).ToArray();
        foreach (var pair in seam.Chunk(2))
        {
            Assert.Equal(0, pair[0].Second.X);
            Assert.Equal(1, pair[1].Second.X);
            Assert.InRange((pair[0].First - pair[1].First).Length, 0, .00001);
        }
    });

    [Fact]
    public void SkyFollowsOnlyTranslationAndReusesItsMeshesAfterOverviewAndEnvironmentSwitches() => OnSta(() =>
    {
        var points = Enumerable.Range(0, 21).Select(i => new TrackPoint(i, i, 0)
            { Surface = new(5, 6, LeftMeasured: true) }).ToArray();
        var control = new TrackReplay3DControl { TrackPoints = points, RoadPoints = points };
        var ground = Assert.Single(Rebuild(control), m => m.Material == ReplayMaterials.Ground);
        var type = typeof(TrackReplay3DControl);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var update = type.GetMethod("UpdateAtmosphere", flags)!;
        var camera = (PerspectiveCamera)type.GetField("_camera", flags)!.GetValue(control)!;
        var atmosphere = (ModelVisual3D)type.GetField("_atmosphere", flags)!.GetValue(control)!;
        camera.LookDirection = new(0, -1, 12);
        update.Invoke(control, null);
        var original = atmosphere.Content;
        Assert.NotNull(original);
        camera.Position = new(80, 14, -12);
        camera.LookDirection = new(10, -2, 2);
        update.Invoke(control, null);
        Assert.Same(original, atmosphere.Content);
        Assert.Equal(camera.Position, atmosphere.Transform.Transform(new Point3D()));
        Assert.Equal(new Vec(1, 0, 0), atmosphere.Transform.Transform(new Vec(1, 0, 0)));
        camera.LookDirection = new(0, -100, 180);
        update.Invoke(control, null);
        Assert.Null(atmosphere.Content);
        Assert.Same(ReplayMaterials.MapGround, ground.Material);
        camera.LookDirection = new(8, -1, 5);
        update.Invoke(control, null);
        Assert.Same(original, atmosphere.Content);
        Assert.Same(ReplayMaterials.Ground, ground.Material);
        control.ShowEnvironment = false;
        update.Invoke(control, null);
        Assert.Null(atmosphere.Content);
    });

    [Fact]
    public void FinishesAreSharedFrozenAndTheOuterVergeFadesIntoItsLocalGround() => OnSta(() =>
    {
        Material[] materials = [ReplayMaterials.Asphalt, ReplayMaterials.Pit, ReplayMaterials.MeasuredEdge,
            ReplayMaterials.EstimatedEdge, ReplayMaterials.Contact, ReplayMaterials.Verge, ReplayMaterials.Ground,
            ReplayMaterials.ImportedEarth, ReplayMaterials.ImportedGrass, ReplayMaterials.Gravel];
        Assert.All(materials, material => Assert.True(material.IsFrozen));
        Assert.Equal(materials.Length, materials.Distinct().Count());
        Assert.Same(materials[0], ReplayMaterials.Asphalt);
        Assert.Same(materials[5], ReplayMaterials.Verge);
        var brush = Assert.IsType<ImageBrush>(Assert.IsType<DiffuseMaterial>(ReplayMaterials.Verge).Brush);
        var image = Assert.IsAssignableFrom<BitmapSource>(brush.ImageSource);
        int stride = image.PixelWidth * 4;
        var pixels = new byte[image.PixelHeight * stride];
        image.CopyPixels(pixels, stride, 0);
        for (int i = 0; i < pixels.Length; i += stride)
        {
            Assert.Equal(255, pixels[i + 3]);
            Assert.Equal(0, pixels[i + stride - 1]);
        }
    });

    [Fact]
    public void OnlyObservedContactsGetPaintAndInferredWidthsRemainDistinct() => OnSta(() =>
    {
        var points = Enumerable.Range(0, 21).Select(i => new TrackPoint(i, i, 0)
            { Surface = new(5, 6, LeftMeasured: true) }).ToArray();
        var control = new TrackReplay3DControl { TrackPoints = points, RoadPoints = points };
        var models = Rebuild(control);
        Assert.DoesNotContain(models, m => m.Material == ReplayMaterials.Contact);
        Assert.Contains(models, m => m.Material == ReplayMaterials.MeasuredEdge);
        Assert.Contains(models, m => m.Material == ReplayMaterials.EstimatedEdge);

        control.RoadPoints = points.Select((p, i) => p with { HasLeftCurb = i == 6 }).ToArray();
        var contact = Assert.Single(Rebuild(control), m => m.Material == ReplayMaterials.Contact);
        // Ten metres of origin offset. Only the observed half of each
        // neighbouring interval may be marked, even with a fitted surface.
        Assert.InRange(contact.Bounds.X + 10, 5.49, 5.51);
        Assert.InRange(contact.Bounds.SizeX, .99, 1.01);
        Assert.True(contact.Bounds.Z + contact.Bounds.SizeZ <= -5);
        control.ShowEnvironment = false;
        Assert.Equal(contact.Bounds, Assert.Single(Rebuild(control), m => m.Material == ReplayMaterials.Contact).Bounds);
    });

    [Fact]
    public void ImportedMaterialsReuseTrianglesUntilTheSourceOrSceneOriginChanges() => OnSta(() =>
    {
        var points = new TrackPoint[] { new(0, 0, 0), new(10, 10, 0) };
        var control = new TrackReplay3DControl
        {
            TrackPoints = points, RoadPoints = points,
            Scenery = new([new(0, -1, 1), new(9, -1, 0), new(9, -1, 2), new(0, -1, 2)],
                [new("terrain", [0, 1, 2]), new("gravel", [0, 2, 3])], true)
        };
        var models = Rebuild(control);
        var earth = Assert.Single(models, m => m.Material == ReplayMaterials.ImportedEarth);
        var gravel = Assert.Single(models, m => m.Material == ReplayMaterials.Gravel);
        var geometry = Assert.IsType<MeshGeometry3D>(earth.Geometry);
        var other = Assert.IsType<MeshGeometry3D>(gravel.Geometry);
        Assert.True(earth.IsFrozen && gravel.IsFrozen);
        Assert.Same(geometry.Positions, other.Positions);
        Assert.Same(geometry.TextureCoordinates, other.TextureCoordinates);
        Assert.Equal([0, 2, 3], other.TriangleIndices);
        Assert.Equal(ReplayTerrain.GroundUv(9, -2), other.TextureCoordinates[2]);
        Assert.Same(earth, Assert.Single(Rebuild(control), m => m.Material == ReplayMaterials.ImportedEarth));
        control.TrackPoints = [new(0, 0, 0), new(20, 20, 0)];
        var moved = Assert.Single(Rebuild(control), m => m.Material == ReplayMaterials.ImportedEarth);
        Assert.Equal(earth.Bounds.X - 5, moved.Bounds.X);
        Assert.Same(earth.Material, moved.Material);
    });

    private static GeometryModel3D[] Rebuild(TrackReplay3DControl control)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(TrackReplay3DControl);
        type.GetMethod("RebuildScene", flags)!.Invoke(control, null);
        var scene = (Model3DGroup)type.GetField("_scene", flags)!.GetValue(control)!;
        return scene.Children.OfType<GeometryModel3D>().Where(m => !m.Bounds.IsEmpty).ToArray();
    }

    private static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
