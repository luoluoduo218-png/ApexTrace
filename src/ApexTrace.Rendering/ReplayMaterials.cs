using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace ApexTrace.Rendering;

internal static class ReplayBackdrop
{
    public static readonly Brush Dark = Gradient(Color.FromRgb(11, 24, 42), Color.FromRgb(57, 94, 118), 1);
    public static readonly Brush Sky = Gradient(Color.FromRgb(62, 114, 162), Color.FromRgb(174, 199, 213), .3);

    private static Brush Gradient(Color top, Color horizon, double span)
    {
        var brush = new LinearGradientBrush(top, horizon, new Point(0.5, 0), new Point(0.5, span));
        brush.Freeze();
        return brush;
    }
}

/// <summary>Deterministic in-memory materials, shared across the replay controls.</summary>
internal static class ReplayMaterials
{
    private enum Surface { Road, Pit, Verge, Ground, Measured, Estimated, Gravel, Contact }
    private static readonly Lazy<Material> RoadTile = new(() => Create(Surface.Road, 768, 768));
    private static readonly Lazy<Material> PitTile = new(() => Create(Surface.Pit, 256, 256));
    private static readonly Lazy<Material> VergeTile = new(() => Create(Surface.Verge, 192, 512));
    private static readonly Lazy<Material> GroundTile = new(() => Create(Surface.Ground, 768, 768));
    private static readonly Lazy<Material> GravelTile = new(() => Create(Surface.Gravel, 256, 256));
    private static readonly Lazy<Material> PaintTile = new(() => Create(Surface.Measured, 32, 256));
    private static readonly Lazy<Material> EstimateTile = new(() => Create(Surface.Estimated, 32, 256));
    private static readonly Lazy<Material> ContactTile = new(() => Create(Surface.Contact, 80, 256));
    private static readonly Lazy<Material> ImportedEarthTile = new(() => TintGround(Color.FromRgb(213, 214, 204)));
    private static readonly Lazy<Material> ImportedGrassTile = new(() => TintGround(Color.FromRgb(195, 255, 188)));

    // A visual ground reference. These colours imply no measured land cover.
    internal const int GroundPeriod = 42;
    public static Material Ground => GroundTile.Value;
    public static Material Asphalt => RoadTile.Value;
    public static Material Pit => PitTile.Value;
    public static Material Verge => VergeTile.Value;
    public static Material Gravel => GravelTile.Value;
    public static Material MeasuredEdge => PaintTile.Value;
    public static Material EstimatedEdge => EstimateTile.Value;
    public static Material Contact => ContactTile.Value;
    public static Material ImportedEarth => ImportedEarthTile.Value;
    public static Material ImportedGrass => ImportedGrassTile.Value;
    public static readonly Material MapGround = MakeMapGround();

    // Feather a rounded rectangular footprint once. One textured quad per
    // section avoids self-interference between coplanar shadow triangles.
    internal static Material Shadow(byte alpha)
    {
        const int size = 96;
        var bytes = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            double u = (2 * x + 1d) / size - 1, v = (2 * y + 1d) / size - 1;
            var fade = Math.Clamp((1 - Math.Pow(u * u * u * u + v * v * v * v, .25)) / .29, 0, 1);
            int i = (y * size + x) * 4;
            bytes[i] = 15; bytes[i + 1] = 8; bytes[i + 2] = 3;
            bytes[i + 3] = (byte)(alpha * fade * fade * (3 - 2 * fade));
        }
        var tile = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, bytes, size * 4);
        var material = new DiffuseMaterial(new ImageBrush(tile));
        material.Freeze();
        return material;
    }

    private static Material MakeMapGround()
    {
        var material = new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(17, 28, 37)));
        material.Freeze();
        return material;
    }

    private static Material TintGround(Color tint)
    {
        var material = new DiffuseMaterial(((DiffuseMaterial)Ground).Brush) { Color = tint };
        material.Freeze();
        return material;
    }

    private static Material Create(Surface kind, int width, int height)
    {
        var bytes = new byte[width * height * 4];
        bool edge = kind is Surface.Measured or Surface.Estimated;
        var rng = new Random(8501 + (int)kind);
        int columns = edge ? 3 : kind == Surface.Ground ? 4 : 7;
        int rows = edge ? 11 : kind == Surface.Ground ? 5 : 6;
        var field = ReplayTexture.Noise(width, height, columns, rows, 1257 + (int)kind, .71f);
        var grain = Enumerable.Range(0, width).Select(_ => rng.NextDouble() - .5).ToArray();
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            double u = (x + .5) / width;
            int index = y * width + x;
            double fleck = rng.NextDouble() - .5;
            double patch = field[index];
            double r, g, b;
            byte alpha = 255;
            if (kind == Surface.Ground)
            {
                // Independent coarse and fine structure keeps the near field
                // legible without a repeating pattern of man-made features.
                double dry = field[y * width + (x + y + 351) % width];
                double stalk = field[y * width + (x * 11 + 3 * y) % width];
                double grit = 6.5 * patch + 3.2 * stalk + 15 * fleck;
                r = 80 + 7 * dry + grit;
                g = 99 + 4 * dry + grit;
                b = 73 - 2 * dry + .82 * grit;
            }
            else if (kind == Surface.Verge)
            {
                // The inner lip, contact shade and loose aggregate occupy
                // only a few centimetres. The rest grades into the ground.
                double rim = Math.Max(0, 1 - Math.Abs(u - .055) * 21);
                double shade = Math.Max(0, 1 - Math.Abs(u - .17) * 9);
                double earth = Math.Clamp((u - .22 + .048 * patch) * 3.8, 0, 1);
                double sand = Math.Clamp((u - .16) * 11, 0, 1) * (1 - earth);
                double grit = (17 + 32 * sand) * fleck + 8 * patch + 16 * rim - 16 * shade;
                r = 72 + 43 * sand + 9 * earth + grit;
                g = 73 + 29 * sand + 28 * earth + grit;
                b = 73 + 5 * sand - 3 * earth + .85 * grit;
                // Fade to the world-aligned ground underneath. A hard join
                // here would suggest a continuous off-track strip.
                double fade = Math.Clamp((u - .29 + patch * .04) * 2.4, 0, 1);
                alpha = (byte)(255 * (1 - fade * fade * (3 - 2 * fade)));
            }
            else if (kind == Surface.Gravel)
            {
                double grit = 11 * patch + 60 * fleck;
                r = 151 + grit;
                g = 134 + grit;
                b = 103 + .82 * grit;
            }
            else if (edge)
            {
                // A muted blue edge always denotes an estimate. Only verified
                // widths get the brighter weathered paint.
                bool measured = kind == Surface.Measured;
                double lip = Math.Clamp(1 - Math.Min(u, 1 - u) * 8, 0, 1);
                double wear = 9 * patch + 12 * fleck - 30 * lip;
                if (fleck < -.44) wear -= 16;
                r = (measured ? 219 : 99) + wear;
                g = (measured ? 220 : 135) + wear;
                b = (measured ? 211 : 154) + wear;
            }
            else if (kind == Surface.Contact)
            {
                // Red and off-white identify an observed tyre contact.
                // Darken only the side faces and the painted outer lip.
                bool red = y < height / 2;
                double shade = u < .09 || u > .91 ? .68 : 1 - .30 * Math.Abs(u - .38);
                double wear = 8 * patch + 21 * fleck - (fleck < -.46 ? 16 : 0);
                r = (red ? 202 : 220) * shade + wear;
                g = (red ? 55 : 219) * shade + wear;
                b = (red ? 47 : 206) * shade + wear;
            }
            else
            {
                // Aggregate and binder variation are independent of the driver.
                // A broad, lightly weathered edge avoids implying a racing line.
                double shoulder = Math.Max(0, 1 - Math.Min(u, 1 - u) * 6);
                double chips = fleck > .459 ? 12 : fleck < -.472 ? -8 : 0;
                double stone = 15 * fleck + 4 * grain[x] + 4 * patch + chips + 10 * shoulder * shoulder;
                bool pit = kind == Surface.Pit;
                r = (pit ? 70 : 79) + stone;
                g = (pit ? 83 : 82) + stone;
                b = (pit ? 92 : 85) + stone;
            }
            bytes[4 * index] = (byte)Math.Clamp(b, 0, 255);
            bytes[4 * index + 1] = (byte)Math.Clamp(g, 0, 255);
            bytes[4 * index + 2] = (byte)Math.Clamp(r, 0, 255);
            bytes[4 * index + 3] = alpha;
        }
        Material material = new DiffuseMaterial(ReplayTexture.Brush(width, height, bytes));
        if (kind is Surface.Road or Surface.Pit)
        {
            var surface = new MaterialGroup();
            surface.Children.Add(material);
            surface.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromRgb(16, 20, 23)), 10));
            material = surface;
        }
        material.Freeze();
        return material;
    }
}
