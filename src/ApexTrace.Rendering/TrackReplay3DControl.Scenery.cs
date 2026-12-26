using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using ApexTrace.Core;

namespace ApexTrace.Rendering;

public sealed partial class TrackReplay3DControl
{
    public static readonly DependencyProperty SceneryProperty =
        RegisterSceneProperty(nameof(Scenery), typeof(TrackScenery), null!);

    public TrackScenery? Scenery
    {
        get => (TrackScenery?)GetValue(SceneryProperty);
        set => SetValue(SceneryProperty, value);
    }

    private bool HasExternalScene => Scenery?.ContainsTerrain == true;
    private sealed record SceneryCache(TrackScenery Source, Point3D Origin, GeometryModel3D[] Parts);
    private SceneryCache? _sceneryCache;

    public static readonly DependencyProperty ShowBankCoverageProperty =
        RegisterSceneProperty(nameof(ShowBankCoverage), typeof(bool), false);

    public bool ShowBankCoverage
    {
        get => (bool)GetValue(ShowBankCoverageProperty);
        set => SetValue(ShowBankCoverageProperty, value);
    }

    private void AddBankCoverage(IReadOnlyList<TrackPoint> road)
    {
        // This is a map annotation only. The displayed width is independent
        // of the lane width. Use the same interval test as the coverage number.
        Color[] palette = [Color.FromRgb(145, 167, 191), Color.FromRgb(56, 182, 255),
            Color.FromRgb(57, 236, 151), Color.FromRgb(255, 180, 71)];
        var groups = palette.Select(_ => new MeshBuilder()).ToArray();
        var closed = road[0].Surface?.AllowClosure == true;
        var (positions, normals) = ConformRibbon(road, closed);
        double half = Math.Clamp(_sceneSpan / 180, 4.5, 11);
        for (var i = closed ? 0 : 1; i < road.Count; i++)
        {
            var prev = i == 0 ? road.Count - 1 : i - 1;
            var a = road[prev]; var b = road[i];
            if (a.Surface is not { } from || b.Surface is not { BreakBefore: false } to
                || double.Hypot(a.X - b.X, a.Y - b.Y) > 35) continue;
            int layer = from.BankSlope == null || to.BankSlope == null ? 0
                : from.ExternalGeometry || to.ExternalGeometry ? 3
                : from.LearnedBank || to.LearnedBank ? 2 : 1;
            AddBand(groups[layer], positions[prev], positions[i], normals[prev], normals[i], -half, half, .35);
        }
        for (var layer = 0; layer < palette.Length; layer++)
        {
            var material = new MaterialGroup();
            material.Children.Add(new DiffuseMaterial(Brushes.Black));
            material.Children.Add(new EmissiveMaterial(new SolidColorBrush(palette[layer])));
            var model = new GeometryModel3D(groups[layer].ToMesh(), material) { BackMaterial = material };
            model.Freeze();
            _scene.Children.Add(model);
        }
    }

    private void AddScenery()
    {
        if (_sceneryCache != null && (!ReferenceEquals(_sceneryCache.Source, Scenery) ||
            _sceneryCache.Origin != SceneOrigin)) _sceneryCache = null;
        if (!ShowEnvironment || Scenery is not { } data) return;
        _sceneryCache ??= new(data, SceneOrigin, BuildScenery(data));
        foreach (var part in _sceneryCache.Parts) _scene.Children.Add(part);
    }

    private GeometryModel3D[] BuildScenery(TrackScenery data)
    {
        // Preserve imported triangles and labels. All horizontal materials
        // can share one texture-coordinate buffer without remeshing the OBJ.
        var vertices = new Point3DCollection(data.Vertices.Length);
        PointCollection? ground = data.Parts.Any(p => p.Name is "terrain" or "grass" or "gravel")
            ? new PointCollection(data.Vertices.Length) : null;
        foreach (var p in data.Vertices)
        {
            vertices.Add(new(p.X - _originX, p.Y - _originElevation, -p.Z - _originY));
            ground?.Add(ReplayTerrain.GroundUv(p.X, -p.Z));
        }
        vertices.Freeze();
        ground?.Freeze();
        var models = new List<GeometryModel3D>(data.Parts.Length);
        foreach (var part in data.Parts)
        {
            var material = part.Name switch
            {
                "terrain" => ReplayMaterials.ImportedEarth,
                "grass" => ReplayMaterials.ImportedGrass,
                "gravel" => ReplayMaterials.Gravel,
                "barrier" => CreateMaterial(Color.FromRgb(147, 159, 165), .12),
                "curb" => CreateMaterial(Color.FromRgb(195, 57, 51), .08),
                "building" => CreateMaterial(Color.FromRgb(108, 127, 142), .14),
                "runoff" => CreateMaterial(Color.FromRgb(72, 84, 92), .11),
                _ => CreateMaterial(Color.FromRgb(79, 98, 111), .18)
            };
            var mesh = new MeshGeometry3D { Positions = vertices, TriangleIndices = new Int32Collection(part.Indices) };
            if (ground != null && part.Name is "terrain" or "grass" or "gravel")
                mesh.TextureCoordinates = ground;
            var model = new GeometryModel3D(mesh, material) { BackMaterial = material };
            model.Freeze();
            models.Add(model);
        }
        return models.ToArray();
    }
}
