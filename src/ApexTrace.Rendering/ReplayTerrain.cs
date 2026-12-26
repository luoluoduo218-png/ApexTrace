using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace ApexTrace.Rendering;

/// <summary>
/// Visual-only terrain. The same triangles that are drawn for asphalt and pit lanes
/// constrain the ground. No synthetic height is used for vehicle pose or analysis.
/// </summary>
internal sealed class ReplayTerrain
{
    // Keep the diagonal identical to MeshBuilder.AddQuad.
    internal readonly record struct Panel(Point3D A, Point3D B, Point3D C, Point3D D);
    private const int Patch = 4;
    private const double Clearance = 0.24;
    private readonly double _x, _z, _step;
    private readonly int _cols, _rows;
    private readonly double[] _field;
    public MeshGeometry3D Mesh { get; }

    internal ReplayTerrain(IReadOnlyList<Panel> panels, bool thumbnail = false)
    {
        double minX = double.PositiveInfinity, minZ = minX, maxX = double.NegativeInfinity, maxZ = maxX;
        foreach (var p in panels)
        {
            Include(p.A); Include(p.B); Include(p.C); Include(p.D);
        }
        void Include(Point3D p)
        {
            minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
            minZ = Math.Min(minZ, p.Z); maxZ = Math.Max(maxZ, p.Z);
        }
        // Hard bounds even for a very long circuit. The mesh is finer near pavement.
        var span = Math.Max(maxX - minX, maxZ - minZ);
        if (!double.IsFinite(span)) throw new ArgumentException("Expected a finite road.", nameof(panels));
        // Leave at least one coarse patch all around the grid, including in
        // long-circuit thumbnails. The horizon joins only coarse boundary edges.
        const int borderCells = Patch + 2; // Allow for rounding down to the neighbouring cell.
        const int margin = 96;
        int budget = thumbnail ? 200 : 512;
        _step = Math.Max(thumbnail ? 7.5 : 3, (span + 2 * margin) / (budget - 2 * borderCells));
        double padding = Math.Max(margin, borderCells * _step);
        _x = minX - padding;
        _z = minZ - padding;
        _cols = Patch * (int)Math.Ceiling((maxX - minX + 2 * padding) / (_step * Patch)) + 1;
        _rows = Patch * (int)Math.Ceiling((maxZ - minZ + 2 * padding) / (_step * Patch)) + 1;
        var ceilings = new double[_cols * _rows];
        Array.Fill(ceilings, double.PositiveInfinity);
        foreach (var p in panels)
        {
            Constrain(ceilings, p.A, p.B, p.C);
            Constrain(ceilings, p.A, p.C, p.D);
        }
        _field = Interpolate(ceilings, _cols, _rows);
        if (!thumbnail) RecessGround(ceilings);
        Mesh = Triangulate(ceilings);
    }

    // Give the surveyed ribbon a shallow plinth. The falloff is purely a
    // presentation offset in unobserved space. Never raise a vertex, change a
    // road contact or introduce a slope across a pit lane or a second deck.
    private void RecessGround(double[] ceilings)
    {
        // A two-pass distance transform also handles roads that fold back
        // on themselves. The taper meets the closer of any two shoulders.
        var distances = new double[_field.Length];
        for (int i = 0; i < distances.Length; i++)
            distances[i] = double.IsFinite(ceilings[i]) ? 0 : 22;
        Sweep(1);
        Sweep(-1);
        for (int i = 0; i < _field.Length; i++)
        {
            var d = distances[i] / 22;
            _field[i] -= 1.05 * d * d * (3 - 2 * d);
        }

        void Sweep(int step)
        {
            int firstRow = step > 0 ? 1 : _rows - 2;
            for (int r = firstRow; r >= 0 && r < _rows; r += step)
            for (int c = step > 0 ? 1 : _cols - 2; c > 0 && c < _cols - 1; c += step)
            {
                var i = r * _cols + c;
                var previous = i - step * _cols;
                var along = Math.Min(distances[i - step], distances[previous]) + _step;
                var diagonal = Math.Min(distances[previous - 1], distances[previous + 1]) + _step * Math.Sqrt(2);
                distances[i] = Math.Min(distances[i], Math.Min(along, diagonal));
            }
        }
    }

    private void Constrain(double[] ceilings, Point3D a, Point3D b, Point3D c)
    {
        // Every terrain triangle that could overlap this face has its three
        // vertices below the supporting plane, including on a banked surface.
        // At a bridge the lower deck wins, never their average.
        var normal = Vector3D.CrossProduct(b - a, c - a);
        var dx = -normal.X / normal.Y;
        var dz = -normal.Z / normal.Y;
        var usePlane = dx * dx + dz * dz <= 1.6;
        var lowest = Math.Min(a.Y, Math.Min(b.Y, c.Y));
        var highest = Math.Max(a.Y, Math.Max(b.Y, c.Y));
        // A rotated, steeply banked strip can span a much larger rectangle than
        // its actual footprint. Exclude a node only if all adjacent grid cells
        // are outside one of the projected triangle's half-planes.
        bool Outside(Point3D start, Point3D end, double x, double z)
        {
            double ex = end.X - start.X, ez = end.Z - start.Z;
            double distance = ez * (x - start.X) - ex * (z - start.Z);
            double radius = _step * (Math.Abs(ex) + Math.Abs(ez));
            return normal.Y > 0 ? distance < -radius : distance > radius;
        }

        int c0 = (int)Math.Floor((Math.Min(a.X, Math.Min(b.X, c.X)) - _x) / _step);
        int c1 = (int)Math.Ceiling((Math.Max(a.X, Math.Max(b.X, c.X)) - _x) / _step);
        int r0 = (int)Math.Floor((Math.Min(a.Z, Math.Min(b.Z, c.Z)) - _z) / _step);
        int r1 = (int)Math.Ceiling((Math.Max(a.Z, Math.Max(b.Z, c.Z)) - _z) / _step);
        for (int row = r0; row <= r1; row++)
        for (int col = c0; col <= c1; col++)
        {
            var x = _x + col * _step;
            var z = _z + row * _step;
            if (usePlane && (Outside(a, b, x, z) || Outside(b, c, x, z) || Outside(c, a, x, z))) continue;
            var height = usePlane ? Math.Min(highest + 0.2, a.Y + dx * (x - a.X) + dz * (z - a.Z)) : lowest;
            int index = row * _cols + col;
            ceilings[index] = Math.Min(ceilings[index], height - Clearance);
        }
    }

    // Build a harmonic extension of the known heights from coarse to fine. This
    // avoids propagating a nearest-lane discontinuity across an entire valley.
    private static double[] Interpolate(double[] ceiling, int cols, int rows)
    {
        if (cols == 1 && rows == 1) return [ceiling[0]];
        int halfCols = (cols + 1) / 2, halfRows = (rows + 1) / 2;
        var coarse = new double[halfCols * halfRows];
        var count = new byte[coarse.Length];
        for (int row = 0; row < rows; row++)
        for (int col = 0; col < cols; col++)
        {
            var h = ceiling[row * cols + col];
            if (!double.IsFinite(h)) continue;
            int parent = row / 2 * halfCols + col / 2;
            coarse[parent] += h;
            count[parent]++;
        }
        for (int i = 0; i < count.Length; i++)
            coarse[i] = count[i] > 0 ? coarse[i] / count[i] : double.PositiveInfinity;

        var low = Interpolate(coarse, halfCols, halfRows);
        var field = new double[ceiling.Length];
        for (int r = 0; r < rows; r++)
        for (int c = 0; c < cols; c++)
        {
            int i = r * cols + c;
            field[i] = double.IsFinite(ceiling[i]) ? ceiling[i] : low[r / 2 * halfCols + c / 2];
        }
        for (int sweep = 0; sweep < 5; sweep++)
        for (int r = 0; r < rows; r++)
        for (int c = 0; c < cols; c++)
        {
            int i = r * cols + c;
            var average = (field[c > 0 ? i - 1 : i] + field[c < cols - 1 ? i + 1 : i]
                + field[r > 0 ? i - cols : i] + field[r < rows - 1 ? i + cols : i]) * 0.25;
            if (double.IsFinite(ceiling[i]))
                field[i] = Math.Min(ceiling[i], 0.60 * ceiling[i] + 0.40 * average);
            else field[i] = average;
        }
        return field;
    }

    // For transitioning the outer shoulder into the high-resolution terrain.
    internal double HeightAt(double x, double z)
    {
        var u = Math.Clamp((x - _x) / _step, 0, _cols - 1);
        var v = Math.Clamp((z - _z) / _step, 0, _rows - 1);
        int c = Math.Min((int)u, _cols - 2), r = Math.Min((int)v, _rows - 2);
        double fx = u - c, fz = v - r;
        int i = r * _cols + c;
        return _field[i] * (1 - Math.Max(fx, fz)) + _field[i + _cols + 1] * Math.Min(fx, fz)
            + (fx > fz ? _field[i + 1] : _field[i + _cols]) * Math.Abs(fx - fz);
    }

    private MeshGeometry3D Triangulate(double[] ceilings)
    {
        var positions = new Point3DCollection();
        var tex = new PointCollection();
        var triangles = new Int32Collection();
        var ids = new int[ceilings.Length];
        var nx = (_cols - 1) / Patch;
        var nz = (_rows - 1) / Patch;
        var detailed = new bool[nz * nx];
        for (int r = 0; r < nz; r++)
        for (int c = 0; c < nx; c++)
        {
            bool occupied = false;
            for (int z = r * Patch; z <= (r + 1) * Patch && !occupied; z++)
            for (int x = c * Patch; x <= (c + 1) * Patch; x++)
                if (double.IsFinite(ceilings[z * _cols + x])) { occupied = true; break; }
            detailed[r * nx + c] = occupied;
        }

        int Vertex(int c, int r)
        {
            int i = r * _cols + c;
            if (ids[i] > 0) return ids[i] - 1;
            var x = _x + c * _step;
            var z = _z + r * _step;
            var id = positions.Count;
            positions.Add(new Point3D(x, _field[i], z));
            tex.Add(GroundUv(x, z));
            ids[i] = id + 1;
            return id;
        }
        void Triangle(int a, int b, int c)
        {
            triangles.Add(a); triangles.Add(b); triangles.Add(c);
        }

        for (int r = 0; r < nz; r++)
        for (int c = 0; c < nx; c++)
        {
            int x = c * Patch, z = r * Patch, id = r * nx + c;
            if (detailed[id])
            {
                for (int j = z; j < z + Patch; j++)
                for (int i = x; i < x + Patch; i++)
                {
                    int a = Vertex(i, j), b = Vertex(i, j + 1);
                    int e = Vertex(i + 1, j + 1), d = Vertex(i + 1, j);
                    Triangle(a, b, e); Triangle(a, e, d);
                }
                continue;
            }
            // A coarse patch uses every boundary vertex of a finer neighbour.
            // Joining them in a fan eliminates cracks without skirts or walls.
            int middle = Vertex(x + Patch / 2, z + Patch / 2);
            Fan(x, z, 0, 1, c > 0 && detailed[id - 1]);
            Fan(x, z + Patch, 1, 0, r < nz - 1 && detailed[id + nx]);
            Fan(x + Patch, z + Patch, 0, -1, c < nx - 1 && detailed[id + 1]);
            Fan(x + Patch, z, -1, 0, r > 0 && detailed[id - nx]);
            void Fan(int u, int v, int du, int dv, bool split)
            {
                int step = split ? 1 : Patch;
                for (int i = 0; i < Patch; i += step)
                    Triangle(middle, Vertex(u + i * du, v + i * dv), Vertex(u + (i + step) * du, v + (i + step) * dv));
            }
        }

        // Carry the outside edge to a level, distant horizon. The perimeter is
        // beyond all road sections, so it cannot replace or cover measured data.
        var center = new Point3D(_x + (_cols - 1) * _step / 2, _field.Min() - 3, _z + (_rows - 1) * _step / 2);
        var perimeter = new List<int>();
        for (int z = 0; z < _rows - 1; z += Patch) perimeter.Add(Vertex(0, z));
        for (int x = 0; x < _cols - 1; x += Patch) perimeter.Add(Vertex(x, _rows - 1));
        for (int z = _rows - 1; z > 0; z -= Patch) perimeter.Add(Vertex(_cols - 1, z));
        for (int x = _cols - 1; x > 0; x -= Patch) perimeter.Add(Vertex(x, 0));
        double factor = 1 + 4500 / Math.Min(center.X - _x, center.Z - _z);
        int outer = positions.Count;
        for (int i = 0; i < perimeter.Count; i++)
        {
            int next = (i + 1) % perimeter.Count;
            var p = positions[perimeter[i]];
            var q = new Point3D(center.X + (p.X - center.X) * factor, center.Y, center.Z + (p.Z - center.Z) * factor);
            positions.Add(q);
            tex.Add(GroundUv(q.X, q.Z));
            Triangle(perimeter[i], outer + i, outer + next);
            Triangle(perimeter[i], outer + next, perimeter[next]);
        }
        var mesh = new MeshGeometry3D { Positions = positions, TextureCoordinates = tex, TriangleIndices = triangles };
        mesh.Freeze();
        return mesh;
    }

    internal static Point GroundUv(double x, double z) =>
        new(x / ReplayMaterials.GroundPeriod, z / ReplayMaterials.GroundPeriod);
}
