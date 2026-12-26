using System.Collections.Concurrent;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using P = System.Windows.Media.Media3D.Point3D;

namespace ApexTrace.Rendering;

public sealed partial class TrackReplay3DControl
{
    /// <summary>One mutable set of joints per car. All geometry and materials are shared.</summary>
    internal sealed class GtCarRig
    {
        private readonly TranslateTransform3D _lift = new();
        private readonly MatrixTransform3D[] _hubs = new MatrixTransform3D[4];
        private readonly Model3DGroup _shell;
        private bool _braking;
        internal Model3DGroup Body { get; } = new();
        internal Model3DGroup RightPaint { get; }

        internal GtCarRig(Color color)
        {
            var livery = GtCarModel.ForColor(color);
            // At an exact overlap, each visible half keeps the brake signal
            // of its own livery under the existing depth tie-break.
            _shell = new() { Transform = _lift, Children = { livery.Body, GtCarModel.LeftTail.Dim } };
            RightPaint = new() { Transform = _lift, Children = { livery.RightPaint, GtCarModel.RightTail.Dim } };
            Body.Children.Add(_shell);
            for (int i = 0; i < _hubs.Length; i++)
            {
                _hubs[i] = new MatrixTransform3D(default(ReplayGtFrame).Wheel(i));
                var wheel = (i & 1) == 0 ? GtCarModel.LeftWheel : GtCarModel.RightWheel;
                Body.Children.Add(new Model3DGroup { Transform = _hubs[i], Children = { wheel } });
            }
        }

        internal void Update(ReplayGtFrame frame, Matrix3D body, Matrix3D surface)
        {
            if (_braking != frame.Braking)
            {
                _braking = frame.Braking;
                _shell.Children[1] = _braking ? GtCarModel.LeftTail.Lit : GtCarModel.LeftTail.Dim;
                RightPaint.Children[1] = _braking ? GtCarModel.RightTail.Lit : GtCarModel.RightTail.Dim;
            }
            var plane = ScenePose.WheelPlane(body, surface);
            var lift = frame.BodyLift(plane);
            if (_lift.OffsetY != lift) _lift.OffsetY = lift;
            for (int i = 0; i < _hubs.Length; i++)
            {
                var hub = frame.Wheel(i) * plane;
                if (_hubs[i].Matrix != hub) _hubs[i].Matrix = hub;
            }
        }
    }

    /// <summary>
    /// Original metre-scale GT silhouette lofted from transverse sections. A fixed
    /// set of replay colours shares immutable geometry; only transforms animate.
    /// </summary>
    private sealed class GtCarModel
    {
        private const double Axle = ReplayGtFrame.Axle;
        private const double Radius = ReplayGtFrame.Radius;
        public sealed record Livery(Model3DGroup Body, Model3DGroup RightPaint);
        private sealed record Panel(MeshGeometry3D Mesh, Func<Color, Color> Tint, double Glow, byte Gloss, bool Right);
        private static readonly Lazy<Panel[]> Panels = new(() => new GtCarModel().BuildPanels());
        private static readonly ConcurrentDictionary<Color, Livery> Cars = new();
        public static Model3DGroup Shadow { get; } = BuildShadow();
        public static Model3DGroup CastShadow { get; } = BuildCastShadow();
        public static Model3DGroup LeftWheel { get; } = new GtCarModel().BuildWheel(1);
        public static Model3DGroup RightWheel { get; } = new GtCarModel().BuildWheel(-1);
        public static (GeometryModel3D Dim, GeometryModel3D Lit) LeftTail { get; } = BuildTail(1);
        public static (GeometryModel3D Dim, GeometryModel3D Lit) RightTail { get; } = BuildTail(-1);
        public static Livery ForColor(Color color) => Cars.GetOrAdd(color, BuildLivery);

        private readonly MeshBuilder _paint = new(), _shoulder = new(), _lower = new(), _stripe = new();
        private readonly MeshBuilder _glass = new(), _carbon = new(), _rubber = new(), _alloy = new();
        private readonly MeshBuilder _headlight = new();

        private static GeometryModel3D Part(MeshGeometry3D mesh, Color color, double glow = 0, byte gloss = 0)
        {
            var material = (MaterialGroup)CreateMaterial(color, glow);
            if (gloss > 0)
            {
                var highlight = Color.FromRgb(gloss, gloss, gloss);
                material.Children.Add(new SpecularMaterial(new SolidColorBrush(highlight), 34));
            }
            var model = new GeometryModel3D(mesh, material) { BackMaterial = material };
            model.Freeze();
            return model;
        }

        private static Livery BuildLivery(Color color)
        {
            var body = new Model3DGroup();
            var right = new Model3DGroup();
            foreach (var panel in Panels.Value)
            {
                var model = Part(panel.Mesh, panel.Tint(color), panel.Glow, panel.Gloss);
                (panel.Right ? right : body).Children.Add(model);
            }
            body.Freeze();
            right.Freeze();
            return new(body, right);
        }

        private Panel[] BuildPanels()
        {
            Body();
            Cockpit();
            Aero();
            foreach (var side in new[] { -1, 1 }) Lamps(side);

            // Every livery references these same frozen meshes. Only the
            // paint is split along the existing centre seam for depth ties.
            var panels = new List<Panel>();
            Finish(_paint, c => c, .10, 88, split: true);
            Finish(_shoulder, c => Blend(c, Colors.White, .24), .08, 92, split: true);
            Finish(_lower, c => Blend(c, Color.FromRgb(8, 14, 28), .48), 0, 42, split: true);
            Finish(_stripe, c => c.R > c.B ? Color.FromRgb(27, 34, 44) : Color.FromRgb(227, 244, 251),
                .05, 64, split: true);
            Finish(_glass, _ => Color.FromRgb(17, 39, 57), 0, 126);
            Finish(_carbon, _ => Color.FromRgb(12, 17, 24), 0, 27);
            Finish(_rubber, _ => Color.FromRgb(30, 34, 39), 0, 0);
            Finish(_alloy, _ => Color.FromRgb(147, 163, 175), 0, 140);
            Finish(_headlight, _ => Color.FromRgb(187, 236, 255), .7, 0);
            return panels.ToArray();

            void Finish(MeshBuilder part, Func<Color, Color> tint, double glow, byte gloss, bool split = false)
            {
                var mesh = part.ToMesh();
                if (split || part == _glass) SmoothPanels(mesh);
                if (split)
                {
                    var left = new Int32Collection();
                    var right = new Int32Collection();
                    var source = mesh.TriangleIndices;
                    for (int i = 0; i < source.Count; i += 3)
                    {
                        int a = source[i], b = source[i + 1], c = source[i + 2];
                        // Local +X points towards the driver's left.
                        var target = mesh.Positions[a].X <= 0 && mesh.Positions[b].X <= 0 &&
                            mesh.Positions[c].X <= 0 ? right : left;
                        target.Add(a); target.Add(b); target.Add(c);
                    }
                    mesh.TriangleIndices = left;
                    var other = new MeshGeometry3D
                        { Positions = mesh.Positions, Normals = mesh.Normals, TriangleIndices = right };
                    other.Freeze();
                    panels.Add(new(other, tint, glow, gloss, true));
                }
                mesh.Freeze();
                panels.Add(new(mesh, tint, glow, gloss, false));
            }
        }

        // The strip builder emits separate vertices at every station. Average
        // shallow joins before splitting the paint, preserving sharp creases
        // and the same highlight across the centreline on both liveries.
        private static void SmoothPanels(MeshGeometry3D mesh)
        {
            var positions = mesh.Positions;
            var indices = mesh.TriangleIndices;
            var normals = new Vector3D[positions.Count];
            var atPoint = new Dictionary<P, List<int>>();
            for (int i = 0; i < indices.Count; i += 3)
            {
                int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                var normal = Vector3D.CrossProduct(positions[b] - positions[a], positions[c] - positions[a]);
                normals[a] += normal;
                normals[b] += normal;
                normals[c] += normal;
            }
            for (int i = 0; i < normals.Length; i++)
            {
                normals[i] = ScenePose.Unit(normals[i], ScenePose.Vertical);
                if (!atPoint.TryGetValue(positions[i], out var joined)) atPoint[positions[i]] = joined = [];
                joined.Add(i);
            }
            var result = new Vector3DCollection(normals.Length);
            for (int i = 0; i < normals.Length; i++)
            {
                var sum = new Vector3D();
                foreach (var j in atPoint[positions[i]])
                    if (Vector3D.DotProduct(normals[i], normals[j]) >= .8) sum += normals[j];
                result.Add(ScenePose.Unit(sum, normals[i]));
            }
            mesh.Normals = result;
        }

        private void Body()
        {
            // Add extra stations around each wheel so the arches follow the tyres.
            double[] stations = [-2.29, -2.12, -1.88, -1.81, -1.77, -1.69, -1.56,
                -Axle, -1.30, -1.17, -1.09, -1.05, -0.96, -0.63, 0.1,
                0.92, 1.05, 1.09, 1.17, 1.30, Axle, 1.56, 1.69, 1.77, 1.81, 1.88, 2.18, 2.30];
            foreach (var side in new[] { -1, 1 })
            {
                P[] Section(double z)
                {
                    var delta = Math.Abs(Math.Abs(z) - Axle);
                    var bottom = delta <= 0.405 ? Radius + Math.Sqrt(Math.Max(0, 0.405 * 0.405 - delta * delta)) : 0.14;
                    var arch = Math.Max(0, 1 - delta * delta * 1.3);
                    var taper = Math.Max(0, Math.Abs(z) - 1.85);
                    var width = 0.955 + 0.095 * arch - 0.20 * taper;
                    var deck = 0.84 - Math.Pow(Math.Max(0, z - 0.24), 1.45) * 0.09;
                    var crest = Math.Max(deck + 0.04, 0.69 + 0.18 * arch);
                    P At(double x, double y) => new(side * x, y, z);
                    return [
                        At(width - 0.03, bottom), At(width, (crest + bottom) * 0.5),
                        At(width - 0.015, crest - 0.07), At(width * 0.91, crest),
                        At(width * 0.82, crest + 0.008), At(width * 0.63, deck - 0.019),
                        At(0.15, deck), At(0.033, deck + 0.002), At(0, deck + 0.002)
                    ];
                }
                var sections = stations.Select(Section).ToArray();
                for (var i = 1; i < sections.Length; i++)
                    Join(side, sections[i - 1], sections[i], [_lower, _paint, _paint, _shoulder, _paint, _paint, _stripe, _paint]);
                foreach (var end in new[] { sections[0], sections[^1] })
                {
                    var center = new P(0, 0.36, end[0].Z);
                    for (var i = 1; i < end.Length; i++)
                        _paint.AddTriangle(center, end[i - 1], end[i]);
                    _lower.AddTriangle(center, end[0], new P(0, end[0].Y, end[0].Z));
                }
                Box(_carbon, side * 0.955, 0.105, 0, 0.15, 0.10, 2.08);
                Box(_shoulder, side * 1.023, 0.141, 0, 0.015, 0.028, 2.03);
                // Recessed side inlet and wing mirrors.
                _carbon.AddQuad(new(side * 0.989, 0.22, -0.93), new(side * 1.007, 0.59, -0.95),
                    new(side * 0.97, 0.52, -0.49), new(side * 0.954, 0.29, -0.16));
                Box(_carbon, side * 0.88, 0.94, 0.46, 0.30, 0.033, 0.046);
                Box(_paint, side * 1.03, 0.978, 0.46, 0.176, 0.096, 0.14);
                Box(_glass, side * 1.03, 0.978, 0.384, 0.145, 0.065, 0.016);
            }
            Box(_carbon, 0, 0.152, 0, 1.47, 0.16, 4.56);
        }

        private void Cockpit()
        {
            foreach (var side in new[] { -1, 1 })
            {
                P[] Roof(double z, double width, double top)
                {
                    P At(double x, double y) => new(side * x, y, z);
                    return [At(0.79, 0.802), At(width + 0.027, top - 0.054),
                        At(width, top - 0.01), At(0.15, top), At(0.033, top + 0.002), At(0, top + 0.002)];
                }

                var sections = new[]
                {
                    Roof(-1.64, 0.73, 0.88), Roof(-0.78, 0.589, 1.195),
                    Roof(-0.63, 0.566, 1.246), Roof(-0.51, 0.56, 1.268),
                    Roof(0.085, 0.57, 1.265), Roof(0.23, 0.59, 1.209), Roof(1.06, 0.72, 0.81)
                };
                for (var i = 1; i < sections.Length; i++)
                {
                    var sidePanel = i is 1 or 2 or 3 ? _paint : _glass;
                    var top = i is 1 or 6 ? _glass : _paint;
                    Join(side, sections[i - 1], sections[i], [sidePanel, _paint, top,
                        top == _glass ? _glass : _stripe, top]);
                }
                // Slender windshield pillar between the side and front glass.
                _paint.AddQuad(new(side * 0.79, 0.823, 0.88), new(side * 0.626, 1.162, 0.209),
                    new(side * 0.627, 1.162, 0.277), new(side * 0.79, 0.823, 0.98));
            }
        }

        private void Aero()
        {
            // Splitter, grille, diffuser, fins and twin exhaust outlets.
            Box(_carbon, 0, 0.091, 2.18, 1.99, 0.067, 0.47);
            Box(_carbon, 0, 0.296, 2.304, 1.48, 0.29, 0.026);
            Box(_carbon, 0, 0.203, -2.242, 1.84, 0.24, 0.21);
            for (var i = -3; i <= 3; i++)
                Box(_rubber, i * 0.23, 0.201, -2.28, 0.024, 0.27, 0.224);
            Box(_carbon, 0, 0.61, -2.298, 1.78, 0.24, 0.025);
            for (var i = 0; i < 3; i++)
                Box(_rubber, 0, .538 + .055 * i, -2.316, .475, .02, .014);

            foreach (var side in new[] { -1, 1 })
            {
                Exhaust(side);
                // Lower valance rises into the rear haunch, above the fins.
                _lower.AddQuad(new(side * .05, .31, -2.352), new(side * .87, .31, -2.352),
                    new(side * .89, .486, -2.316), new(side * .05, .374, -2.316));
                _shoulder.AddQuad(new(side * .13, .743, -2.309), new(side * .859, .74, -2.309),
                    new(side * .81, .785, -2.295), new(side * .22, .764, -2.295));
                for (int slot = 0; slot < 4; slot++)
                    Box(_carbon, side * .34, .852, -1.72 - .089 * slot, .37, .023, .05);
                Box(_carbon, side * 0.492, 1.038, -2.002, 0.036, 0.47, 0.19);
                Box(_carbon, side * 1.034, 1.242, -2.06, 0.029, 0.252, 0.532);
                Box(_paint, side * 1.051, 1.31, -2.06, 0.008, 0.044, 0.493);
            }
            Box(_carbon, 0, 1.254, -2.06, 2.049, 0.058, 0.352);
            Box(_carbon, 0, 1.296, -2.23, 2.053, 0.068, 0.031);
            Box(_shoulder, 0, 1.294, -2.254, 2.05, 0.018, 0.018);
        }

        private void Exhaust(int side)
        {
            const int steps = 16;
            P Ring(int step, double radius, double z)
            {
                var (s, c) = Math.SinCos(step * Math.Tau / steps);
                return new(side * .46 + c * radius, .349 + s * radius, z);
            }
            for (int i = 0; i < steps; i++)
            {
                var a = Ring(i, .071, -2.387);
                var b = Ring(i + 1, .071, -2.387);
                var c = Ring(i + 1, .055, -2.387);
                var d = Ring(i, .055, -2.387);
                _alloy.AddQuad(a, b, c, d);
                _rubber.AddQuad(b, a, Ring(i, .08, -2.297), Ring(i + 1, .08, -2.297));
                _carbon.AddTriangle(c, d, Ring(i, 0, -2.366));
            }
        }

        private void Lamps(int side)
        {
            Box(_headlight, side * 0.636, 0.515, 2.305, 0.393, 0.06, 0.03);
            Box(_headlight, side * 0.803, 0.426, 2.305, 0.054, 0.153, 0.03);
        }

        private static (GeometryModel3D, GeometryModel3D) BuildTail(int side)
        {
            var tail = new MeshBuilder();
            if (side > 0) Box(tail, 0, 0.424, -2.324, 0.079, 0.097, 0.028);
            P At(double x, double y) => new(side * x, y, -2.335);
            tail.AddQuad(At(.265, .647), At(.745, .659), At(.772, .702), At(.306, .686));
            tail.AddQuad(At(.745, .659), At(.789, .616), At(.848, .627), At(.772, .702));
            tail.AddQuad(At(.789, .616), At(.751, .524), At(.808, .545), At(.848, .627));
            for (var i = 0; i < 4; i++)
            {
                var x = .36 + .098 * i;
                tail.AddQuad(At(x, .548), At(x + .062, .548), At(x + .088, .6), At(x + .026, .6));
            }
            var mesh = tail.ToMesh();
            return (Part(mesh, Color.FromRgb(143, 15, 22), .26),
                Part(mesh, Color.FromRgb(255, 46, 28), 1));
        }

        private Model3DGroup BuildWheel(int side)
        {
            const int steps = 24;
            P At(double offset, double radius, double step)
            {
                var (sin, cos) = Math.SinCos(Math.Tau * step / steps);
                return new P(side * (offset - ReplayGtFrame.HalfTrack), radius * cos, radius * sin);
            }
            for (var i = 0; i < steps; i++)
            {
                void Band(MeshBuilder part, double inner, double outer, double r0, double r1) =>
                    part.AddQuad(At(inner, r0, i), At(inner, r0, i + 1),
                        At(outer, r1, i + 1), At(outer, r1, i));
                Band(_rubber, 0.705, 0.987, Radius, Radius);
                Band(_rubber, 0.987, 1.013, Radius, 0.315);
                Band(_rubber, 1.013, 1.013, 0.315, 0.245);
                Band(_alloy, 1.013, 1.013, 0.245, 0.221);
                _carbon.AddTriangle(At(1.009, 0, i), At(1.009, 0.226, i), At(1.009, 0.226, i + 1));
                _rubber.AddTriangle(At(0.705, 0, i), At(0.705, Radius, i), At(0.705, Radius, i + 1));
                if (i % 3 == 0)
                    _alloy.AddQuad(At(1.015, 0.036, i), At(1.015, 0.036, i + 2),
                        At(1.015, 0.228, i + 1.25), At(1.015, 0.228, i + 0.78));
            }
            Box(_alloy, side * (1.016 - ReplayGtFrame.HalfTrack), 0, 0, 0.012, 0.079, 0.079);
            var wheel = new Model3DGroup();
            wheel.Children.Add(Part(_rubber.ToMesh(), Color.FromRgb(30, 34, 39)));
            wheel.Children.Add(Part(_carbon.ToMesh(), Color.FromRgb(12, 17, 24), gloss: 27));
            wheel.Children.Add(Part(_alloy.ToMesh(), Color.FromRgb(147, 163, 175), gloss: 140));
            wheel.Freeze();
            return wheel;
        }

        private static void Join(int side, P[] a, P[] b, MeshBuilder[] materials)
        {
            if (side == -1) (a, b) = (b, a);
            for (var i = 0; i < materials.Length; i++)
                materials[i].AddQuad(a[i], a[i + 1], b[i + 1], b[i]);
        }

        private static void Box(MeshBuilder mesh, double x, double y, double z, double width, double height, double depth)
        {
            P At(int a, int b, int c) => new(x + a * width / 2, y + b * height / 2, z + c * depth / 2);
            var a = At(-1, -1, -1); var b = At(1, -1, -1); var c = At(1, 1, -1); var d = At(-1, 1, -1);
            var e = At(-1, -1,  1); var f = At(1, -1,  1); var g = At(1, 1,  1); var h = At(-1, 1,  1);
            mesh.AddQuad(d, c, b, a); mesh.AddQuad(e, f, g, h);
            mesh.AddQuad(a, e, h, d); mesh.AddQuad(b, c, g, f);
            mesh.AddQuad(d, h, g, c); mesh.AddQuad(a, b, f, e);
        }

        private static Model3DGroup BuildCastShadow()
        {
            var group = new Model3DGroup();
            var mesh = new MeshBuilder();
            AddFootprint(mesh, 1.14, 2.43, .71, -.09);
            AddFootprint(mesh, .87, 1.05, 1.18, -.21);
            group.Children.Add(Textured(mesh, ReplayMaterials.Shadow(88)));
            group.Freeze();
            return group;
        }

        private static Model3DGroup BuildShadow()
        {
            var group = new Model3DGroup();
            var mesh = new MeshBuilder();
            AddFootprint(mesh, 1.26, 2.66, .026, 0);
            group.Children.Add(Textured(mesh, ReplayMaterials.Shadow(180)));
            group.Freeze();
            return group;
        }

        private static void AddFootprint(MeshBuilder mesh, double halfWidth, double halfLength,
            double height, double center)
        {
            mesh.AddPanel(new(-halfWidth, height, center - halfLength), new(-halfWidth, height, center + halfLength),
                new(halfWidth, height, center + halfLength), new(halfWidth, height, center - halfLength));
        }
    }
}
