using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ApexTrace.Rendering;

// Shared by the ground, road finishes and cylindrical sky. Every octave wraps
// in both axes, including the derivative at the wrap. No per-frame sampling.
internal static class ReplayTexture
{
    public static float[] Noise(int width, int height, int columns, int rows, int seed, float decay = .62f)
    {
        var rng = new Random(seed);
        var field = new float[width * height];
        var indices = new int[width];
        var weights = new float[width];
        float weight = 1;
        for (; columns < width && rows < height; columns *= 2, rows *= 2)
        {
            var stride = columns + 1;
            var cells = new float[stride * rows];
            for (int y = 0; y < rows; y++)
            {
                int start = y * stride;
                for (int x = 0; x < columns; x++) cells[start + x] = weight * (rng.NextSingle() * 2 - 1);
                cells[start + columns] = cells[start];
            }
            for (int x = 0; x < width; x++)
            {
                float u = (x + .5f) * columns / width;
                indices[x] = (int)u;
                weights[x] = Ease(u - indices[x]);
            }
            for (int y = 0; y < height; y++)
            {
                float v = (y + .5f) * rows / height;
                int row = (int)v * stride, next = (row + stride) % cells.Length;
                float fy = Ease(v - (int)v);
                int index = y * width;
                for (int x = 0; x < width; x++)
                {
                    int a = row + indices[x], b = next + indices[x];
                    float lo = cells[a] + weights[x] * (cells[a + 1] - cells[a]);
                    float hi = cells[b] + weights[x] * (cells[b + 1] - cells[b]);
                    field[index + x] += lo + fy * (hi - lo);
                }
            }
            weight *= decay;
        }
        return field;

        static float Ease(float t) => t * t * (3 - 2 * t);
    }

    public static ImageBrush Brush(int width, int height, byte[] bgra, bool tiled = true)
    {
        var tile = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgra, width * 4);
        tile.Freeze();
        var brush = new ImageBrush(tile)
        {
            TileMode = tiled ? TileMode.Tile : TileMode.None,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, 1, 1)
        };
        brush.Freeze();
        return brush;
    }
}
