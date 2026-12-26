using System.Windows;
using System.Windows.Media.Media3D;
using Vec = System.Windows.Media.Media3D.Vector3D;

namespace ApexTrace.Rendering;

/// <summary>
/// Manual camera, expressed relative to a single world point. The last automatic
/// view is sampled only once, never refitted during a gesture. In particular the
/// subject can be away from the centre of a circuit overview.
/// </summary>
internal readonly record struct ReplayOrbit(double Azimuth, double Elevation, double Depth,
    double Horizontal, double Vertical, double Roll)
{
    private const double Degree = Math.PI / 180;
    private static readonly Vec Sky = ScenePose.Vertical;

    public static ReplayOrbit Capture(ReplayCamera view, Point3D subject, double aspect, double fov)
    {
        var back = ScenePose.Unit(view.Eye - view.Target, new(0, 0, 1));
        var levelRight = ScenePose.Unit(Vec.CrossProduct(Sky, back), new(1, 0, 0));
        var right = ScenePose.Unit(Vec.CrossProduct(view.Up, back), levelRight);
        var up = Vec.CrossProduct(back, right);
        var roll = Math.Atan2(Vec.DotProduct(right, Vec.CrossProduct(back, levelRight)), Vec.DotProduct(right, levelRight));
        var delta = subject - view.Eye;
        var depth = -Vec.DotProduct(delta, back);
        if (depth <= .1) return new(0, 35, 35, 0, 0, 0);
        var halfWidth = depth * Math.Tan(fov * Degree * .5);
        var horizontal = Vec.DotProduct(right, delta) / halfWidth;
        var vertical = Vec.DotProduct(up, delta) * aspect / halfWidth;
        // A subject that has already left the frame should come back into view.
        if (Math.Abs(horizontal) > 1 || Math.Abs(vertical) > 1) horizontal = vertical = 0;
        return new(Math.Atan2(back.X, back.Z) / Degree, Math.Asin(Math.Clamp(back.Y, -1, 1)) / Degree,
            depth, horizontal, vertical, roll);
    }

    public ReplayOrbit Rotate(double dx, double dy) => this with
    {
        // Drag the visible near side of the scene in the same direction as the mouse.
        Azimuth = Math.IEEERemainder(Azimuth - dx * .32, 360),
        Elevation = Math.Clamp(Elevation + dy * .28, 3, 89.8)
    };

    public ReplayOrbit Zoom(double factor, double limit) =>
        this with { Depth = Math.Clamp(Depth / factor, 5.5, Math.Max(6, limit)) };

    public ReplayOrbit Center(double range) => this with
    {
        Horizontal = 0, Vertical = 0, Roll = 0, Depth = range,
        Elevation = Math.Clamp(Elevation, 12, 78)
    };

    public ReplayCamera Frame(Point3D subject, double aspect, double fov, Vec? surfaceUp = null)
    {
        var (sin, cos) = Math.SinCos(Azimuth * Degree);
        var levelRight = new Vec(cos, 0, -sin);
        var (sr, cr) = Math.SinCos(Roll);
        var halfWidth = Depth * Math.Tan(fov * Degree * .5);
        var heightOffset = Vertical * halfWidth / aspect;
        var widthOffset = Horizontal * halfWidth;
        double elevation = Elevation;
        // Constrain the eye, not the car. At a bank or a low grazing angle,
        // increase elevation just enough to place the eye above the ground.
        Vec normal = surfaceUp ?? Sky;
        for (int step = 0; ; step++)
        {
            var (s, c) = Math.SinCos(elevation * Degree);
            var back = new Vec(sin * c, s, cos * c);
            var right = levelRight * cr + Vec.CrossProduct(back, levelRight) * sr;
            var up = Vec.CrossProduct(back, right);
            var target = subject - right * widthOffset - up * heightOffset;
            var eye = target + back * Depth;
            var clearance = Vec.DotProduct(eye - subject, normal);
            if (step == 4 || elevation >= 89.8 || clearance >= Math.Min(.8, Depth * .07))
                return new(eye, target, up);
            elevation = Math.Min(89.8, elevation + Math.Max(.2,
                (Math.Min(.85, Depth * .08) - clearance) / Depth / Degree * 1.1));
        }
    }

    // Intersect both cursor rays with the same horizontal plane. This keeps
    // the grabbed ground point under the cursor in an oblique view.
    public static Vec Pan(ReplayCamera view, Size size, double fov, Point from, Point to)
    {
        if (size.Width < 1 || size.Height < 1) return default;
        var forward = ScenePose.Unit(view.Target - view.Eye, -Sky);
        var right = ScenePose.Unit(Vec.CrossProduct(forward, view.Up), new(1, 0, 0));
        var up = Vec.CrossProduct(right, forward);
        var scale = 2 * Math.Tan(fov * Degree * .5) / size.Width;
        Vec Ray(Point p) => forward + right * ((p.X - size.Width / 2) * scale) - up * ((p.Y - size.Height / 2) * scale);
        var a = Ray(from);
        var b = Ray(to);
        var depth = (view.Target - view.Eye).Length;
        if (a.Y < -.14 && b.Y < -.14)
            return (a / a.Y - b / b.Y) * (view.Target.Y - view.Eye.Y);
        // Above the horizon the ground intersection is unbounded.
        var north = ScenePose.Unit(new(forward.X, 0, forward.Z), new(0, 0, -1));
        var east = Vec.CrossProduct(north, Sky);
        return (east * (from.X - to.X) + north * (to.Y - from.Y)) * (depth * scale);
    }
}
