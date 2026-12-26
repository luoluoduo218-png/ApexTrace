using System.Windows.Media;
using System.Windows.Media.Media3D;
using ApexTrace.Core;
using ApexTrace.Track;
using Vec = System.Windows.Media.Media3D.Vector3D;

namespace ApexTrace.Rendering;

public sealed partial class TrackReplay3DControl
{
    private ReplayTerrain? _terrain;
    private GeometryModel3D? _terrainGround;
    private ReplayTerrain.Panel[] _terrainPanels = [];
    private bool _thumbnail;
    private bool IsCatalogPreview => TrackPoints.Count == 0 && RoadPoints.Count > 1
        && LapTraces.Count == 0 && DynamicTrackPoints.Count == 0;

    private void AddGround(IReadOnlyList<TrackPoint> points, bool reserveDynamicElevation)
    {
        // Fallback for the first live lap and externally supplied terrain.
        var half = Math.Max(4500, _sceneSpan + 250);
        var min = points.Count == 0 ? 0 : points.Min(point => ToScene(point).Y);
        if (Scenery is { ContainsTerrain: true, Vertices.Length: > 0 } scene)
            min = Math.Min(min, scene.Vertices.Min(p => p.Y) - _originElevation);
        var height = min - (reserveDynamicElevation ? 300 : 40);
        var mesh = new MeshBuilder();
        mesh.AddPanel(new(-half, height, -half), new(-half, height, half),
            new(half, height, half), new(half, height, -half), half / 20);
        _scene.Children.Add(CreateModel(mesh, Color.FromRgb(68, 85, 67), 0));
    }

    private void AddRoad(IReadOnlyList<TrackPoint> points, List<ReplayTerrain.Panel> panels)
    {
        if (points[0].Surface != null)
        {
            DrawRoad(RoadMeshBuilder.Build(points, points[0].Surface!.AllowClosure), panels);
            return;
        }

        // First live lap, thumbnails and isolated corner traces have no fitted
        // road. Apply the signed lateral offset once and keep the width estimated.
        var paths = new List<IReadOnlyList<RoadSlice>>();
        foreach (var path in RenderableSections(points))
        {
            var closed = IsClosedLoop(path);
            var normals = SmoothNormals(path.Select(ToScene).ToArray(), closed);
            var route = path.Select((p, i) =>
            {
                var shift = p.PathLateralMeters is >= -25 and <= 25 ? p.PathLateralMeters.Value : 0;
                var left = p.LeftTrackEdgeMeters is > 0.3 and <= 30 ? p.LeftTrackEdgeMeters : null;
                var right = p.RightTrackEdgeMeters is > 0.3 and <= 30 ? p.RightTrackEdgeMeters : null;
                return p with
                {
                    X = p.X + normals[i].X * shift, Y = p.Y + normals[i].Z * shift,
                    Surface = new(left ?? 5.6, right ?? 5.6, LeftMeasured: left.HasValue, RightMeasured: right.HasValue)
                };
            }).ToArray();
            paths.AddRange(RoadMeshBuilder.Build(route, closed));
        }
        DrawRoad(paths, panels);
    }

    private ReplayTerrain? AddTerrain(IReadOnlyList<IReadOnlyList<RoadSlice>> roads, List<ReplayTerrain.Panel> panels)
    {
        if (!ShowEnvironment || HasExternalScene) return null;
        foreach (var path in roads)
        for (int i = 1; i < path.Count; i++)
        {
            var a = path[i - 1];
            var b = path[i];
            panels.Add(new(At(a, -a.LeftWidthMeters), At(a, a.RightWidthMeters),
                At(b, b.RightWidthMeters), At(b, -b.LeftWidthMeters)));
        }
        if (panels.Count == 0) return null;
        // Reuse the frozen mesh while inspecting different laps of the same road.
        bool thumbnail = !IsHitTestVisible && ActualWidth < 450;
        if (_terrain is null || _thumbnail != thumbnail || !_terrainPanels.SequenceEqual(panels))
        {
            _terrain = new ReplayTerrain(panels, thumbnail);
            _terrainPanels = panels.ToArray();
            _thumbnail = thumbnail;
        }
        // The bare road preview is an inspection map. A quiet, untextured
        // surface leaves narrow coverage marks readable at the scale of a lap.
        bool quiet = IsCatalogPreview || thumbnail;
        var ground = new GeometryModel3D(_terrain.Mesh, quiet || CameraMode == Track3DCameraMode.Overview
            ? ReplayMaterials.MapGround : ReplayMaterials.Ground);
        if (quiet) ground.Freeze();
        else _terrainGround = ground;
        _scene.Children.Add(ground);
        // Narrow verge geometry would be subpixel at the scale of a preview.
        return quiet ? null : _terrain;
    }

    private void DrawRoad(IReadOnlyList<IReadOnlyList<RoadSlice>> roads, List<ReplayTerrain.Panel> panels)
    {
        int pits = panels.Count;
        var terrain = AddTerrain(roads, panels);
        var asphalt = new MeshBuilder();
        var measured = new MeshBuilder();
        var estimated = new MeshBuilder();
        var verge = new MeshBuilder();
        MeshBuilder? contacts = null;
        var white = new MeshBuilder();
        var black = new MeshBuilder();

        foreach (var path in roads)
        {
            double arc = 0;
            for (int i = 0; i < path.Count; i++)
            {
                var a = path[i];
                if (a.IsTimingLine) AddTimingMark(a, path[Math.Max(0, i - 1)], path[Math.Min(i + 1, path.Count - 1)], white, black);
                if (i == 0) continue;
                var b = a;
                a = path[i - 1];
                var al = At(a, -a.LeftWidthMeters);
                var ar = At(a, a.RightWidthMeters);
                var bl = At(b, -b.LeftWidthMeters);
                var br = At(b, b.RightWidthMeters);
                double next = arc + double.Hypot(b.X - a.X, b.Y - a.Y);
                asphalt.AddStrip(al, ar, br, bl, arc / 17, next / 17);
                for (int side = -1; side <= 1; side += 2)
                {
                    var start = side == -1 ? al : ar;
                    var end = side == -1 ? bl : br;
                    var known = side == -1 ? a.LeftMeasured && b.LeftMeasured : a.RightMeasured && b.RightMeasured;
                    var startCurb = side == -1 ? a.HasLeftCurb : a.HasRightCurb;
                    var endCurb = side == -1 ? b.HasLeftCurb : b.HasRightCurb;
                    var acrossA = side * Across(a);
                    var acrossB = side * Across(b);
                    var lift = new Vec(0, 0.024, 0);
                    var line = known ? measured : estimated;
                    var innerA = start - acrossA * .15 + lift;
                    var innerB = end - acrossB * .15 + lift;
                    if (side > 0) line.AddStrip(innerA, start + lift, end + lift, innerB, arc / 3, next / 3);
                    else line.AddStrip(start + lift, innerA, innerB, end + lift, arc / 3, next / 3);

                    // A contact marks only the observed portion, never a continuous
                    // curb extrapolated around a turn. Stripe dimensions are symbolic.
                    if (startCurb || endCurb)
                        AddContact(contacts ??= new(), start, end, acrossA, acrossB, startCurb, endCurb);
                    if (terrain != null)
                        AddVerge(verge, terrain, start, end, acrossA, acrossB, arc, next, side);
                }
                arc = next;
            }
        }
        if (terrain != null)
        {
            double arc = 0;
            for (int i = 0; i < pits; i++)
            {
                var panel = panels[i];
                var acrossA = (panel.B - panel.A) / 8;
                var acrossB = (panel.C - panel.D) / 8;
                double next = arc + (panel.D - panel.A).Length;
                AddVerge(verge, terrain, panel.A, panel.D, -acrossA, -acrossB, arc, next, -1, 0.75);
                AddVerge(verge, terrain, panel.B, panel.C, acrossA, acrossB, arc, next, 1, 0.75);
                arc = next;
            }
            _scene.Children.Add(Textured(verge, ReplayMaterials.Verge));
        }
        _scene.Children.Add(Textured(asphalt, ReplayMaterials.Asphalt));
        _scene.Children.Add(Textured(measured, ReplayMaterials.MeasuredEdge));
        _scene.Children.Add(Textured(estimated, ReplayMaterials.EstimatedEdge));
        if (contacts != null) _scene.Children.Add(Textured(contacts, ReplayMaterials.Contact));
        _scene.Children.Add(CreateModel(white, Color.FromRgb(214, 216, 209), 0.05));
        _scene.Children.Add(CreateModel(black, Color.FromRgb(9, 16, 26), 0.1));
    }

    private static void AddVerge(MeshBuilder mesh, ReplayTerrain terrain, Point3D a, Point3D b,
        Vec acrossA, Vec acrossB, double arc, double next, int side, double width = 1.35)
    {
        Point3D Edge(Point3D p, Vec outward)
        {
            var rim = p + outward * width;
            var h = terrain.HeightAt(rim.X, rim.Z);
            // An upper deck remains separate from the lower lane beneath it.
            if (rim.Y - h > 2.8) return p + outward * 0.75 - new Vec(0, 0.12, 0);
            rim.Y = Math.Min(p.Y + Math.Max(0, outward.Y * width), h + 0.03);
            return rim;
        }
        var c = Edge(b, acrossB);
        var d = Edge(a, acrossA);
        if (Vec.DotProduct(b - a, c - d) <= 0) return;
        // Keep the asphalt edge on its exact measured coordinate. A narrow
        // bevel catches the key light, the shallow cut below it is shaded,
        // and only the outermost band blends into the surrounding ground.
        var topA = a + acrossA * .055;
        var topB = b + acrossB * .055;
        var baseA = topA + acrossA * .055 - new Vec(0, .045, 0);
        var baseB = topB + acrossB * .055 - new Vec(0, .045, 0);
        Band(a, topA, topB, b, .01, .10);
        Band(topA, baseA, baseB, topB, .10, .21);
        Band(baseA, d, c, baseB, .21, .86);

        void Band(Point3D p, Point3D q, Point3D r, Point3D s, double u, double v)
        {
            if (side > 0) mesh.AddStrip(p, q, r, s, arc / 5, next / 5, u, v);
            else mesh.AddStrip(q, p, s, r, arc / 5, next / 5, v, u);
        }
    }

    private static Vec Across(RoadSlice s) => new(s.RightX, s.BankSlope, s.RightY);

    private Point3D At(RoadSlice s, double offset) =>
        new Point3D(s.X - _originX, s.ElevationMeters - _originElevation, s.Y - _originY) + Across(s) * offset;

    private void AddTimingMark(RoadSlice s, RoadSlice prev, RoadSlice next, MeshBuilder white, MeshBuilder black)
    {
        var span = double.Hypot(next.X - prev.X, next.Y - prev.Y);
        var grade = span > 0.02 ? (next.ElevationMeters - prev.ElevationMeters) / span : 0;
        var width = s.LeftWidthMeters + s.RightWidthMeters;
        var count = Math.Max(4, (int)Math.Round(width / 0.54));
        var cell = width / count;
        var step = new Vec(s.RightY, grade, -s.RightX) * cell;
        var lift = new Vec(0, 0.056, 0);
        for (var i = 0; i < count; i++)
        {
            var p = At(s, i * cell - s.LeftWidthMeters) + lift;
            var q = p + Across(s) * cell;
            (i % 2 == 0 ? black : white).AddQuad(p - step, q - step, q, p);
            (i % 2 == 0 ? white : black).AddQuad(p, q, q + step, p + step);
        }
    }

    private static void AddContact(MeshBuilder patch, Point3D a, Point3D b, Vec da, Vec db, bool start, bool end)
    {
        double from = start ? 0 : 0.5, to = end ? 1 : 0.5;
        var repeats = Math.Max(1, Math.Round((b - a).Length * (to - from) / 2.25));
        var lip = new Vec(0, .035, 0);
        var p = a + (b - a) * from + lip;
        var q = a + (b - a) * to + lip;
        var x = p + (da + (db - da) * from) * .66 + lip;
        var y = q + (da + (db - da) * to) * .66 + lip;
        var bottomX = x - lip * 7;
        var bottomY = y - lip * 7;
        // One surface for the whole observed interval. Paint is periodic in
        // texture space. Caps stop at the evidence boundary, including gaps.
        patch.AddStrip(p, x, y, q, 0, repeats, .1, .9);
        patch.AddStrip(x, bottomX, bottomY, y, 0, repeats, .92, .99);
        patch.AddStrip(p - lip, p, q, q - lip, 0, repeats, .01, .08);
        if (!start) patch.AddStrip(p - lip, bottomX, x, p, .10, .30, .10, .90);
        if (!end) patch.AddStrip(q, y, bottomY, q - lip, .70, .90, .10, .90);
    }

    private List<ReplayTerrain.Panel> AddPitLanes(IReadOnlyList<IReadOnlyList<TrackPoint>> paths)
    {
        var panels = new List<ReplayTerrain.Panel>();
        if (paths.Count == 0) return panels;
        var lane = new MeshBuilder();
        var edges = new MeshBuilder();
        foreach (var path in paths)
        foreach (var section in RenderableSections(path))
        {
            var p = section.Select(ToScene).ToArray();
            var n = SmoothNormals(p, false);
            var down = new Vec(0, 0.05, 0);
            double arc = 0;
            for (var i = 1; i < p.Length; i++)
            {
                double next = arc + (p[i] - p[i - 1]).Length;
                var panel = new ReplayTerrain.Panel(
                    p[i - 1] + n[i - 1] * 4 - down, p[i - 1] - n[i - 1] * 4 - down,
                    p[i] - n[i] * 4 - down, p[i] + n[i] * 4 - down);
                lane.AddStrip(panel.A, panel.B, panel.C, panel.D, arc / 8, next / 8);
                if (ShowEnvironment && !HasExternalScene) panels.Add(panel);
                arc = next;
                foreach (var side in new[] { -1, 1 })
                    AddBand(edges, p[i - 1], p[i], n[i - 1], n[i], side * 3.75 - 0.06, side * 3.75 + 0.06, -0.02);
            }
        }
        _scene.Children.Add(Textured(lane, ReplayMaterials.Pit));
        _scene.Children.Add(CreateModel(edges, Color.FromRgb(126, 167, 186), 0.45));
        return panels;
    }

    private (Point3D[], Vec[]) ConformRibbon(IReadOnlyList<TrackPoint> points, bool closed)
    {
        var positions = points.Select(ToScene).ToArray();
        var normals = SmoothNormals(positions, closed);
        if (_surfaceIndex is null) return (positions, normals);
        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i];
            if (!_surfaceIndex.TrySample(p.X, p.Y, p.ElevationMeters, out var hit)
                || Math.Abs(p.ElevationMeters - hit.ElevationMeters) > 0.85) continue;
            var tx = hit.ForwardX;
            var tz = hit.ForwardY;
            var grade = hit.Surface.Grade ?? 0;
            var bank = hit.Surface.DisplayBankSlope ?? hit.Surface.BankSlope ?? 0;
            // Preserve both horizontal coordinates even through a slide.
            positions[i].Y = hit.ElevationMeters - _originElevation;
            normals[i].Y = (normals[i].X * tx + normals[i].Z * tz) * grade
                + (normals[i].Z * tx - normals[i].X * tz) * bank;
        }
        return (positions, normals);
    }

    private static GeometryModel3D Textured(MeshBuilder builder, Material material)
    {
        var model = new GeometryModel3D(builder.ToMesh(), material) { BackMaterial = material };
        model.Freeze();
        return model;
    }
}
