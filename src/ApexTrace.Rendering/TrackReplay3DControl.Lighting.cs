using System.Windows.Media;
using System.Windows.Media.Media3D;
using Vec = System.Windows.Media.Media3D.Vector3D;

namespace ApexTrace.Rendering;

public sealed partial class TrackReplay3DControl
{
    // Fixed in world space, shared by the pavement light and the vehicle shadow.
    private static readonly Vec SunDirection = new(-1.05, -1, -.68);
    private readonly ModelVisual3D _atmosphere = new() { Transform = new MatrixTransform3D() };
    private static readonly Lazy<GeometryModel3D> DistanceHaze = new(BuildAtmosphere);
    private readonly MatrixTransform3D _hazeYaw = new();
    private readonly ScaleTransform3D _skyScale = new();
    private Model3DGroup? _horizon;
    private Model3DGroup? _daylight;

    // Local +Y is height above the road. Project that axis down the light
    // direction onto the current bank, independently of chassis pitch and roll.
    internal static Matrix3D CastProjection(ScenePose pose, Matrix3D contact)
    {
        var up = pose.SurfaceUp;
        var incidence = -Vec.DotProduct(SunDirection, up);
        var projected = SunDirection + up * incidence;
        projected /= Math.Max(.72, incidence);
        projected += up * .003;
        contact.M21 = projected.X;
        contact.M22 = projected.Y;
        contact.M23 = projected.Z;
        contact.Translate(up * .017);
        return contact;
    }

    private void UpdateAtmosphere()
    {
        var forward = _camera.LookDirection;
        bool detail = forward.LengthSquared is >= .01 and <= 140 * 140;
        if (_terrainGround != null)
        {
            var material = detail ? ReplayMaterials.Ground : ReplayMaterials.MapGround;
            if (_terrainGround.Material != material) _terrainGround.Material = material;
        }
        forward.Y = 0;
        if (!ShowEnvironment || !detail || _cameraPath.Points.Count < 2 || forward.LengthSquared < 1e-6 ||
            !IsHitTestVisible && ActualWidth < 450)
        {
            if (_atmosphere.Content != null) _atmosphere.Content = null;
            return;
        }

        // The sky translates without yaw. Only the haze follows the heading.
        // Pitch and roll affect both through the same camera as the road.
        var eye = _camera.Position;
        var transform = (MatrixTransform3D)_atmosphere.Transform;
        transform.Matrix = new Matrix3D(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, eye.X, eye.Y, eye.Z, 1);
        // The sky must also stay beyond distant road sectors on unusually
        // long tracks. Scale once per size range without rebuilding the mesh.
        var scale = Math.Ceiling((1.5 * _sceneSpan + 300) / ReplaySky.Radius);
        if (_skyScale.ScaleX != scale)
            _skyScale.ScaleX = _skyScale.ScaleY = _skyScale.ScaleZ = scale;
        _horizon ??= new Model3DGroup { Transform = _skyScale, Children = { ReplaySky.Model } };
        if (RenderCapability.Tier == 0)
        {
            if (_atmosphere.Content != _horizon) _atmosphere.Content = _horizon;
            return;
        }

        _daylight ??= new Model3DGroup
        {
            Children = { _horizon, new Model3DGroup { Transform = _hazeYaw, Children = { DistanceHaze.Value } } }
        };
        forward.Normalize();
        var left = Vec.CrossProduct(ScenePose.Vertical, forward);
        _hazeYaw.Matrix = new Matrix3D(left.X, 0, left.Z, 0, 0, 1, 0, 0, forward.X, 0, forward.Z, 0, 0, 0, 0, 1);
        if (_atmosphere.Content != _daylight) _atmosphere.Content = _daylight;
    }

    // Depth-tested translucent planes are composited from far to near. They
    // start beyond the near 45 m, leaving close vehicles and telemetry clear.
    internal static GeometryModel3D BuildAtmosphere()
    {
        const int columns = 14, rows = 128;
        var bytes = new byte[columns * rows * 4];
        var mesh = new MeshGeometry3D();
        for (int layer = columns - 1; layer >= 0; layer--)
        {
            double z = 45 * Math.Pow(1.32, layer);
            double x = 1.25 * z;
            double bottom = -.24 * z, top = 3.5 + z * .006;
            // Integrate only the extinction of this interval. Fade above
            // the optical horizon to retain the form of clouds and crests.
            double opacity = 1 - Math.Exp(-.26 * z / 415);
            for (int y = 0; y < rows; y++)
            {
                double height = double.Lerp(bottom, top, y / (rows - 1d));
                double fade = Math.Clamp(height / top, 0, 1);
                fade = 1 - fade * fade * (3 - 2 * fade);
                double low = Math.Clamp((height - bottom) / (-.3 * bottom), 0, 1);
                fade *= low * low * (3 - 2 * low);
                int i = (y * columns + layer) * 4;
                bytes[i] = 166;
                bytes[i + 1] = 159;
                bytes[i + 2] = 133;
                bytes[i + 3] = (byte)Math.Round(255 * opacity * fade);
            }
            int index = mesh.Positions.Count;
            mesh.Positions.Add(new(-x, bottom, z)); mesh.Positions.Add(new(-x, top, z));
            mesh.Positions.Add(new(x, top, z)); mesh.Positions.Add(new(x, bottom, z));
            for (int i = 0; i < 4; i++) mesh.Normals.Add(ScenePose.Vertical);
            double u = (layer + .5) / columns;
            mesh.TextureCoordinates.Add(new(u, 0)); mesh.TextureCoordinates.Add(new(u, 1));
            mesh.TextureCoordinates.Add(new(u, 1)); mesh.TextureCoordinates.Add(new(u, 0));
            mesh.TriangleIndices.Add(index); mesh.TriangleIndices.Add(index + 1); mesh.TriangleIndices.Add(index + 2);
            mesh.TriangleIndices.Add(index); mesh.TriangleIndices.Add(index + 2); mesh.TriangleIndices.Add(index + 3);
        }
        var model = new GeometryModel3D(mesh, new DiffuseMaterial(ReplayTexture.Brush(columns, rows, bytes, tiled: false)));
        model.Freeze();
        return model;
    }
}
