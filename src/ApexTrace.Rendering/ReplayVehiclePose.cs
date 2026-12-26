using System.Runtime.CompilerServices;
using System.Windows.Media.Media3D;
using ApexTrace.Core;
using Vec = System.Windows.Media.Media3D.Vector3D;

[assembly: InternalsVisibleTo("ApexTrace.Ui.Tests")]

namespace ApexTrace.Rendering;

/// <summary>Scene-space road contact. Grade and rightward bank are rises per horizontal metre.</summary>
internal readonly record struct RoadContact(double Height, double Grade, double Bank, Vec Forward = default);

/// <summary>
/// Model axes are +Z nose, +X driver's left, +Y roof. Keep the measured chassis
/// orientation separate from the road plane so the shadow stays on the asphalt.
/// </summary>
internal readonly record struct ScenePose(Point3D Position, Vec Direction, Vec Up, Vec SurfaceUp)
{
    internal ReplaySamplePair Samples { get; init; }
    internal static readonly Vec Vertical = new(0, 1, 0);
    private static readonly Vec Forward = new(0, 0, 1);

    public static ScenePose Resolve(Point3D position, Vec tangent, RoadContact? contact,
        Orientation3D? first, Orientation3D? second, double fraction)
    {
        var from = ReadAttitude(first);
        var to = ReadAttitude(second);
        var attitude = from ?? to;
        if (from is { } a && to is { } b)
        {
            // Interpolate the basis, not Euler angles. A turn through north must not
            // spin backwards through 360 degrees. Re-orthogonalize after interpolation.
            var f = a.Nose + (b.Nose - a.Nose) * fraction;
            var u = a.Roof + (b.Roof - a.Roof) * fraction;
            attitude = f.LengthSquared > 0.01 ? (Unit(f, a.Nose), Unit(u, a.Roof))
                : fraction < 0.5 ? a : b;
        }

        var heading = attitude?.Nose ?? Forward;
        var travel = Unit(new(tangent.X, 0, tangent.Z), Unit(new(heading.X, 0, heading.Z), Forward));
        Vec surface;
        if (contact is { } road && Math.Abs(road.Height - position.Y) <= 0.85
            && Math.Abs(road.Grade) <= 0.65 && Math.Abs(road.Bank) <= 1)
        {
            position.Y = road.Height;
            var roadHeading = Unit(road.Forward, travel);
            var right = Vec.CrossProduct(roadHeading, Vertical);
            surface = Unit(Vertical - roadHeading * road.Grade - right * road.Bank, Vertical);
        }
        else
        {
            // No contact or another deck of a bridge. Never shift the trajectory to the
            // nearest road. With no attitude, use the grade of the actual motion.
            var grade = Math.Clamp(tangent.Y / Math.Max(0.01, double.Hypot(tangent.X, tangent.Z)), -0.65, 0.65);
            surface = attitude?.Roof ?? Unit(Vertical - travel * grade, Vertical);
        }

        // Preserve the measured suspension's pitch and roll. Bound disagreement with
        // a reconstructed surface to avoid visibly sinking wheels at gaps in the data.
        var up = attitude?.Roof ?? surface;
        var residual = up - surface;
        if (residual.Length > 0.035) up = Unit(surface + residual * (0.035 / residual.Length), surface);
        var forward = attitude?.Nose ?? travel;
        return new(position, Project(forward, up), up, surface);
    }

    public Matrix3D Transform(bool onSurface = false)
    {
        var up = onSurface ? SurfaceUp : Up;
        var front = Project(Direction, up);
        var left = Vec.CrossProduct(up, front);
        return new Matrix3D(
            left.X, left.Y, left.Z, 0,
            up.X, up.Y, up.Z, 0,
            front.X, front.Y, front.Z, 0,
            Position.X, Position.Y, Position.Z, 1);
    }

    // Both transforms share a contact point. Keep the wheel hubs aligned
    // with the road while the measured chassis rolls and pitches above them.
    internal static Matrix3D WheelPlane(Matrix3D body, Matrix3D surface)
    {
        if (body == surface) return Matrix3D.Identity;
        body.OffsetX = body.OffsetY = body.OffsetZ = 0;
        surface.OffsetX = surface.OffsetY = surface.OffsetZ = 0;
        body.Invert();
        return surface * body;
    }

    public static ScenePose Interpolate(ScenePose a, ScenePose b, double amount)
    {
        var up = Unit(a.Up + (b.Up - a.Up) * amount, b.Up);
        return new ScenePose(
            a.Position + (b.Position - a.Position) * amount,
            Project(a.Direction + (b.Direction - a.Direction) * amount, up), up,
            Unit(a.SurfaceUp + (b.SurfaceUp - a.SurfaceUp) * amount, b.SurfaceUp))
            { Samples = b.Samples };
    }

    private static (Vec Nose, Vec Roof)? ReadAttitude(Orientation3D? orientation)
    {
        // LMU world velocity = mOri * local velocity; forward is local -Z.
        // Reflect the world Z coordinate for TrackPoint's (X, -Z) map plane.
        // Native imports without a matrix carry an identity placeholder.
        if (orientation is not { } m || m == Orientation3D.Identity) return null;
        var nose = new Vec(-m.Row0.Z, -m.Row1.Z, m.Row2.Z);
        var roof = new Vec(m.Row0.Y, m.Row1.Y, -m.Row2.Y);
        var left = new Vec(m.Row0.X, m.Row1.X, -m.Row2.X);
        if (!(roof.Y > 0.45 && Math.Abs(nose.LengthSquared - 1) < 0.015
            && Math.Abs(roof.LengthSquared - 1) < 0.015 && Math.Abs(Vec.DotProduct(nose, roof)) < 0.01
            && (Vec.CrossProduct(roof, nose) - left).LengthSquared < 0.0004)) return null;
        return (Unit(nose, Forward), Unit(roof, Vertical));
    }

    private static Vec Project(Vec direction, Vec up)
    {
        // Lift the horizontal heading onto the plane. An orthogonal projection
        // also changes yaw when the surface has both grade and bank.
        var flat = new Vec(direction.X, 0, direction.Z);
        if (flat.LengthSquared < 1e-8) flat = Forward;
        flat.Y = -Vec.DotProduct(flat, up) / up.Y;
        return Unit(flat, Forward);
    }

    internal static Vec Unit(Vec vector, Vec fallback) =>
        double.IsFinite(vector.LengthSquared) && vector.LengthSquared > 1e-10
            ? vector / vector.Length : fallback;
}
