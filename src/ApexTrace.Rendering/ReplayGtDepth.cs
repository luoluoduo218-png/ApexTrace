using System.Windows.Media.Media3D;

namespace ApexTrace.Rendering;

/// <summary>
/// Break depth ties between opaque liveries, without shifting the measured
/// transforms, shadows or any point on the projected silhouette. The renderer
/// has no polygon offset, so scale *about the perspective eye*, not the car.
/// Each vertex stays on its original viewing ray. At exact coincidence the
/// driver's left paint belongs to the primary, the right to the reference.
/// </summary>
internal sealed class ReplayGtDepth
{
    public MatrixTransform3D Far { get; } = new();
    public MatrixTransform3D Near { get; } = new();

    public void Update(PerspectiveCamera camera, Matrix3D body, Point3D? current, Point3D? reference)
    {
        // Both shells fit inside a sphere of radius 2.8 m. Outside that
        // envelope, or without a comparison, leave every part unmodified.
        if (current is not { } a || reference is not { } b || (a - b).LengthSquared > 5.6 * 5.6 ||
            !body.HasInverse)
        {
            if (!Far.Matrix.IsIdentity) Far.Matrix = Near.Matrix = Matrix3D.Identity;
            return;
        }

        body.Invert();
        var eye = body.Transform(camera.Position);
        double distance = Math.Max(1, ((Vector3D)eye).Length);
        // Allow several depth-buffer units at trackside distances. Limit
        // the difference to a few millimetres even in the overview.
        double depth = distance * distance / (Math.Max(.1, camera.NearPlaneDistance) * (1 << 21));
        double epsilon = Math.Clamp(depth, .0015, .008) / distance;
        Far.Matrix = AboutEye(1 + epsilon);
        Near.Matrix = AboutEye(1 - epsilon);

        Matrix3D AboutEye(double factor)
        {
            var matrix = Matrix3D.Identity;
            matrix.ScaleAt(new(factor, factor, factor), eye);
            return matrix;
        }
    }
}
