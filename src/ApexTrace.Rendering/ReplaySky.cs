using System.Windows.Media.Media3D;

namespace ApexTrace.Rendering;

/// <summary>
/// World-aligned daylight backdrop. Only the eye position is inherited from
/// the camera. Distant colour layers have no collision or track coordinates.
/// </summary>
internal static class ReplaySky
{
    internal const double Radius = 7800;
    private static readonly Lazy<GeometryModel3D> Panorama = new(Build);
    public static GeometryModel3D Model => Panorama.Value;

    // Allocate most vertical texels to low cloud and haze at the horizon.
    private static double Height(double v) => -.022 + v * (.24 + .8 * v * v);

    private static GeometryModel3D Build()
    {
        const int sides = 64, bands = 16;
        var mesh = new MeshGeometry3D();
        for (int j = 0; j <= bands; j++)
        {
            double v = j / (double)bands;
            for (int i = 0; i <= sides; i++)
            {
                double u = i / (double)sides;
                var (x, z) = Math.SinCos(u * Math.Tau);
                int p = mesh.Positions.Count;
                mesh.Positions.Add(new(x * Radius, Height(v) * Radius, z * Radius));
                mesh.Normals.Add(ScenePose.Vertical);
                mesh.TextureCoordinates.Add(new(u, v));
                if (i == 0 || j == 0) continue;
                int previous = p - sides - 1;
                mesh.TriangleIndices.Add(previous - 1);
                mesh.TriangleIndices.Add(p - 1);
                mesh.TriangleIndices.Add(p);
                mesh.TriangleIndices.Add(previous - 1);
                mesh.TriangleIndices.Add(p);
                mesh.TriangleIndices.Add(previous);
            }
        }
        const int width = 2048, height = 320;
        var brush = ReplayTexture.Brush(width, height, Daylight(width, height));
        var model = new GeometryModel3D(mesh, new DiffuseMaterial(brush));
        model.Freeze();
        return model;
    }

    private static byte[] Daylight(int width, int height)
    {
        var field = ReplayTexture.Noise(width, height, 21, 9, 8721, .58f);
        var bytes = new byte[width * height * 4];
        var rng = new Random(4261);
        for (int x = 0; x < width; x++)
        {
            double theta = Math.Tau * (x + .5) / width;
            var (sx, sz) = Math.SinCos(theta);
            // Warm scattered light in the same direction as the pavement key.
            double sun = Math.Max(0, .84 * sx + .54 * sz);
            sun *= sun * sun;
            int wind = (int)(5 * Math.Sin(3 * theta) + 3 * Math.Sin(7 * theta));
            // Soft silhouettes in the sky texture give a depth cue beyond
            // the terrain without adding landmarks or trackside objects.
            double rear = .026 + .009 * field[12 * width + x] + .006 * Math.Cos(theta * 5);
            double middle = .013 + .006 * field[158 * width + x] + .003 * Math.Cos(theta * 9);
            double near = .004 + .0035 * field[242 * width + x] + .0007 * rng.NextDouble();
            for (int y = 0; y < height; y++)
            {
                double h = Height((y + .5) / height);
                double ray = 1 / (1 + 9 * Math.Max(h, 0));
                double air = ray * (.15 + .85 * ray);
                double r = 53 + 149 * air + sun * (14 + 15 * air);
                double g = 107 + 110 * air + sun * (9 + 6 * air);
                double b = 162 + 63 * air + sun * 2;
                int index = Math.Clamp(y + wind, 0, height - 1) * width + x;
                double density = field[index] + .2 * field[(index + 37 * width) % field.Length];
                double cloud = Smooth((density + .04) * 1.16) * Smooth((h - .017) * 24)
                    * Smooth((.66 - h) * 2.4);
                double light = 219 + 13 * density + 10 * sun;
                Wash(cloud * .7, light, light + 6, light + 9);

                Wash(Smooth((rear - h) * 310), 152 + 21 * sun, 175 + 16 * sun, 190 + 8 * sun);
                Wash(Smooth((middle - h) * 480), 122 + 16 * sun, 153 + 13 * sun, 166 + 8 * sun);
                Wash(Smooth((near - h) * 660), 88 + 13 * sun, 119 + 10 * sun, 122 + 7 * sun);
                double dither = rng.NextDouble() - .5;
                int p = 4 * (y * width + x);
                bytes[p] = (byte)Math.Clamp(b + dither, 0, 255);
                bytes[p + 1] = (byte)Math.Clamp(g + dither, 0, 255);
                bytes[p + 2] = (byte)Math.Clamp(r + dither, 0, 255);
                bytes[p + 3] = 255;

                void Wash(double t, double red, double green, double blue)
                {
                    r += t * (red - r);
                    g += t * (green - g);
                    b += t * (blue - b);
                }
            }
        }
        return bytes;

        static double Smooth(double x)
        {
            x = Math.Clamp(x, 0, 1);
            return x * x * (3 - 2 * x);
        }
    }
}
