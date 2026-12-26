using System.Windows;
using System.Windows.Media.Media3D;
using Vec = System.Windows.Media.Media3D.Vector3D;

namespace ApexTrace.Rendering;

/// <summary>Camera geometry in metres. WPF's field of view is horizontal.</summary>
internal readonly record struct ReplayCamera(Point3D Eye, Point3D Target, Vec Up)
{
    // WPF uses horizontal FOV. Use the same view basis for the point and
    // its off-screen cue. A point behind the camera must never mirror onto
    // the visible road as if the car were in front of the lens.
    public (Point Pixel, double Depth, double Angle, bool Visible) Project(Point3D point, Size size,
        double fov, double inset = 12)
    {
        var forward = ScenePose.Unit(Target - Eye, new(0, 0, -1));
        var right = ScenePose.Unit(Vec.CrossProduct(forward, Up), new(1, 0, 0));
        var up = Vec.CrossProduct(right, forward);
        var relative = point - Eye;
        var depth = Vec.DotProduct(relative, forward);
        var cx = size.Width / 2;
        var cy = size.Height / 2;
        var scale = cx / (Math.Max(.01, depth) * Math.Tan(fov * Math.PI / 360));
        var x = scale * Vec.DotProduct(relative, right);
        var y = -scale * Vec.DotProduct(relative, up);
        if (depth > .1 && Math.Abs(x) < cx && Math.Abs(y) < cy)
            return (new(cx + x, cy + y), depth, 0, true);
        if (depth <= .1) y = Math.Abs(y) + Math.Abs(depth) * scale;
        if (Math.Abs(x) + Math.Abs(y) < .001) y = 1;
        var factor = Math.Max(Math.Abs(x) / Math.Max(1, cx - inset), Math.Abs(y) / Math.Max(1, cy - inset));
        return (new(cx + x / factor, cy + y / factor), depth, Math.Atan2(y, x) * 180 / Math.PI, false);
    }

    public static ReplayCamera Overview(IReadOnlyList<Point3D> path, double aspect, double fov,
        double yaw, double pitch, double scale, bool allowRotation)
    {
        // WPF's horizontal field of view alone cannot guarantee that a long
        // circuit fits the short edge of the expanded inspector. Project each
        // route into camera space and include the closest crest in the fit.
        aspect = Math.Clamp(aspect, 0.35, 8);
        var tilt = Math.Clamp(35 + Math.Clamp(aspect - 1.8, 0, 2) * 9 + pitch, 3, 72) * Math.PI / 180;
        var (sinTilt, cosTilt) = Math.SinCos(tilt);
        var tangent = Math.Tan(fov * Math.PI / 360);
        var best = double.PositiveInfinity;
        var heading = 0d;
        var count = allowRotation ? 18 : 1;
        for (int j = 0; j < count; j++)
        {
            var candidate = j * Math.PI / count;
            var (s, c) = Math.SinCos(candidate);
            var horizontal = new Vec(c, 0, s);
            var vertical = new Vec(s * cosTilt, sinTilt, -c * cosTilt);
            var (w, _) = Span(horizontal);
            var (h, _) = Span(vertical);
            var extent = Math.Max(w, h * aspect);
            if (extent >= best) continue;
            best = extent;
            heading = candidate;
        }
        var (sn, cs) = Math.SinCos(heading + yaw * Math.PI / 180);
        var right = new Vec(cs, 0, sn);
        var up = new Vec(sn * cosTilt, sinTilt, -cs * cosTilt);
        var back = Vec.CrossProduct(right, up);
        var center = right * Span(right).Mid + up * Span(up).Mid + back * Span(back).Mid;
        var radius = 30d;
        foreach (var p in path)
        {
            var delta = (Vec)p - center;
            var halfWidth = Math.Abs(Vec.DotProduct(delta, right)) + 16;
            var halfHeight = Math.Abs(Vec.DotProduct(delta, up)) + 16;
            radius = Math.Max(radius, Math.Max(halfWidth, halfHeight * aspect) * 1.13 / tangent + Vec.DotProduct(delta, back));
        }
        return new((Point3D)(center + back * (radius * scale)), (Point3D)center, up);

        (double Width, double Mid) Span(Vec axis)
        {
            double min = double.PositiveInfinity, max = double.NegativeInfinity;
            foreach (var p in path)
            {
                var coord = Vec.DotProduct((Vec)p, axis);
                min = Math.Min(min, coord);
                max = Math.Max(max, coord);
            }
            return (max - min, (max + min) * 0.5);
        }
    }

    public static ReplayCamera Chase(ScenePose car, double aspect, double horizontalFov,
        double yaw, double pitch, double scale)
    {
        // Fit the angle to the *vertical* field. A wide inspector needs a
        // lower eye than a dashboard to retain the horizon and next turn.
        var halfWidth = Math.Tan(horizontalFov * Math.PI / 360);
        var halfHeight = halfWidth / Math.Clamp(aspect, .35, 8);
        var elevation = Math.Min(27, 3 + .80 * Math.Atan(halfHeight) * 180 / Math.PI);
        var behind = Orbit(car.Direction, yaw);
        var angle = Math.Clamp(elevation + pitch * 0.72, 7, 65) * Math.PI / 180;
        var distance = 7.75 / halfWidth * Math.Pow(scale, 0.66) * Math.Max(1, aspect / 2.1);
        var horizontal = distance * Math.Cos(angle);
        var rise = -Vec.DotProduct(behind, car.SurfaceUp) / car.SurfaceUp.Y;
        var height = Math.Max(0.15 * distance, distance * Math.Sin(angle)
            + horizontal * Math.Clamp(rise, -0.38, 0.38));
        var center = car.Position + car.SurfaceUp * 0.58;
        var eye = center + behind * horizontal + ScenePose.Vertical * height;
        var look = center - eye;
        var up = ScenePose.Unit(ScenePose.Vertical * 0.82 + car.SurfaceUp * 0.18, ScenePose.Vertical);
        var right = Vec.CrossProduct(look, up);
        var imageUp = ScenePose.Unit(Vec.CrossProduct(right, look), up);
        var verticalHalfSpan = look.Length * halfHeight;
        // Keep the roof below the midpoint without pushing the rear wing out
        // of shot at narrow vertical fields of view or very close zoom.
        var target = center + imageUp * (verticalHalfSpan * 0.32 * Math.Min(1, scale));
        return new(eye, target, up);
    }

    // Widen and raise the chase shot as two real laps separate. The camera
    // alone moves. Neither vehicle position participates in a collision test.
    public ReplayCamera FramePair(ScenePose current, ScenePose reference, double aspect, double fov)
    {
        var delta = reference.Position - current.Position;
        var gap = delta.Length;
        if (gap <= 1.25 || gap >= 120) return this;
        static double Ease(double t)
        {
            t = Math.Clamp(t, 0, 1);
            return t * t * (3 - 2 * t);
        }
        // At very large time offsets preserve the driver's view. Direction
        // arrows and the reference locator remain available in this case.
        var weight = Ease((gap - 1.25) / 4.5) * Ease((120 - gap) / 45);
        var back = ScenePose.Unit(Eye - Target, new(0, 0, 1));
        var center = current.Position + delta * .5 + ScenePose.Vertical * .72;
        var offset = ScenePose.Unit(back + ScenePose.Vertical * (.18 + .50 * Ease(gap / 24)), back);
        var right = ScenePose.Unit(Vec.CrossProduct(Up, offset), new(1, 0, 0));
        var up = Vec.CrossProduct(offset, right);
        var tan = Math.Tan(fov * Math.PI / 360);
        var halfWidth = Math.Abs(Vec.DotProduct(delta, right)) / 2 + 2.4;
        var halfHeight = Math.Abs(Vec.DotProduct(delta, up)) / 2 + 1.6;
        var depth = Math.Abs(Vec.DotProduct(delta, offset)) / 2 + 2.4;
        var range = Math.Max((Eye - Target).Length, depth + 1.22 * Math.Max(halfWidth, halfHeight * aspect) / tan);
        return new(Eye + (center + offset * range - Eye) * weight, Target + (center - Target) * weight, Up);
    }

    public static ReplayCamera Corner(ScenePose anchor, double yaw, double pitch, double scale)
    {
        // Fixed trackside viewpoint. Both eye and aim point use the immutable
        // anchor chosen on entry, so a car can pass through the frame.
        var direction = Orbit(anchor.Direction, 66 + yaw);
        // Viewing from the high side of an oval can put a world-horizontal
        // camera below the pavement. Reserve clearance above the local plane.
        var incline = Math.Atan2(-Vec.DotProduct(direction, anchor.SurfaceUp), anchor.SurfaceUp.Y);
        var angle = Math.Clamp(24 + pitch * 0.7 + Math.Max(0, incline * 180 / Math.PI), 10, 78) * Math.PI / 180;
        var distance = 45 * scale;
        var target = anchor.Position + ScenePose.Vertical * 0.5;
        var eye = target + direction * (distance * Math.Cos(angle))
            + ScenePose.Vertical * (distance * Math.Sin(angle));
        return new(eye, target, ScenePose.Vertical);
    }

    private static Vec Orbit(Vec direction, double degrees)
    {
        var horizontal = ScenePose.Unit(new Vec(direction.X, 0, direction.Z), new Vec(0, 0, 1));
        var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
        return -horizontal * cos + Vec.CrossProduct(horizontal, ScenePose.Vertical) * sin;
    }
}
