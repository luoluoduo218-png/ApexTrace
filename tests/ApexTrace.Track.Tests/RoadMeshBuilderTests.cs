using ApexTrace.Core;
using ApexTrace.Track;

namespace ApexTrace.Track.Tests;

public sealed class RoadMeshBuilderTests
{
    [Fact]
    public void BankedLoop_ClosesWithIdenticalEdgesAndSingleTimingLine()
    {
        var points = Ring(40, 48);
        points[0] = points[0] with { IsTimingLine = true };
        var mesh = Assert.Single(RoadMeshBuilder.Build(points, true));
        Assert.Equal(mesh[0] with { IsTimingLine = false }, mesh[^1]);
        Assert.Equal(mesh[0], Assert.Single(mesh, p => p.IsTimingLine));
        Assert.True(mesh.Count > points.Length);
        Assert.All(mesh, slice =>
        {
            Assert.Equal(1, double.Hypot(slice.RightX, slice.RightY), 9);
            Assert.InRange(double.Hypot(slice.X, slice.Y), 39.99, 40.01);
            Assert.InRange(slice.ElevationMeters, -2, 2);
            Assert.Equal(0.18, slice.BankSlope, 9);
            Assert.True(slice.LeftMeasured && slice.RightMeasured);
            Assert.Equal(1.8, (slice.LeftWidthMeters + slice.RightWidthMeters) * slice.BankSlope, 9);
        });
        Assert.Equal(-1, mesh[0].RightX, 6);
        Assert.Equal(0, mesh[0].RightY, 6);
        Assert.True(mesh[1].ElevationMeters > mesh[0].ElevationMeters);
        AssertConvex(mesh);
    }

    [Fact]
    public void AdaptiveDensity_ProtectsCrestTimingAndCurbEvidence()
    {
        var points = Enumerable.Range(0, 61).Select(i => Road(i, 0, i == 50 ? 0.3 : 0)).ToArray();
        points[7] = points[7] with { IsTimingLine = true };
        points[15] = points[15] with { HasLeftCurb = true };
        var mesh = Assert.Single(RoadMeshBuilder.Build(points, false));
        Assert.True(mesh.Count < points.Length / 2);
        Assert.Equal(7, Assert.Single(mesh, p => p.IsTimingLine).X);
        Assert.Equal(15, Assert.Single(mesh, p => p.HasLeftCurb).X);
        Assert.Equal(0.3, mesh.Max(p => p.ElevationMeters));
        Assert.Equal(0, mesh.Min(p => p.ElevationMeters));
        Assert.True(mesh.Count(p => p.X is >= 48 and <= 52) >= 3);
        Assert.All(mesh, p =>
        {
            Assert.Equal(0, p.RightX, 6);
            Assert.Equal(1, p.RightY, 6);
        });
        AssertConvex(mesh);
    }

    [Fact]
    public void BroadCrest_AddsIntermediateSectionsWithoutOvershooting()
    {
        TrackPoint[] points = [Road(0, 0), Road(10, 0, 1), Road(20, 0)];
        var mesh = Assert.Single(RoadMeshBuilder.Build(points, false));
        Assert.True(mesh.Count > 8);
        Assert.Equal(10, Assert.Single(mesh, p => p.ElevationMeters == 1).X);
        Assert.All(mesh, p => Assert.InRange(p.ElevationMeters, 0, 1));
        AssertConvex(mesh);
    }

    [Fact]
    public void TightHairpin_ClipsOnlyTheInsideAndKeepsTrianglesFacingUp()
    {
        var points = Ring(5, 24).Select(p => p with
        {
            ElevationMeters = 0,
            Surface = new(9, 9, BankSlope: -0.17, LeftMeasured: true, RightMeasured: true)
        }).ToArray();
        foreach (var clockwise in new[] { false, true })
        {
            var order = clockwise ? points.Reverse().ToArray() : points;
            var mesh = Assert.Single(RoadMeshBuilder.Build(order, true));
            Assert.Equal(mesh[0], mesh[^1]);
            Assert.All(mesh, p =>
            {
                Assert.Equal(9, clockwise ? p.RightWidthMeters : p.LeftWidthMeters);
                Assert.InRange(clockwise ? p.LeftWidthMeters : p.RightWidthMeters, 4.3, 5);
                Assert.True(clockwise ? p.RightMeasured : p.LeftMeasured);
                Assert.False(clockwise ? p.LeftMeasured : p.RightMeasured);
            });
            AssertConvex(mesh);
        }
    }

    [Fact]
    public void MissingMeasurements_RespectDisplaySlopeBridgeShortHolesAndFadeToUnknown()
    {
        var points = Enumerable.Range(0, 27).Select(i => Road(i * 2, 0) with
            { Surface = new(4, 6, BankSlope: i is 1 or 5 ? 0.16 : null, DisplayBankSlope: i == 25 ? -0.12 : null) }).ToArray();
        points[3] = points[3] with { IsTimingLine = true };
        var mesh = Assert.Single(RoadMeshBuilder.Build(points, false));
        Assert.Equal(0.16, Assert.Single(mesh, p => p.IsTimingLine).BankSlope, 6);
        Assert.Contains(mesh, p => p.X is > 17 and < 42 && p.BankSlope == 0);
        Assert.Contains(mesh, p => p.X == 50 && p.BankSlope == -0.12);
        Assert.False(points[3].Surface!.BankSlope.HasValue);
        Assert.All(mesh, p => Assert.False(p.LeftMeasured || p.RightMeasured));
        AssertConvex(mesh);
    }

    [Fact]
    public void GapsTeleportsAndDuplicateSamples_NeverProduceSpanningFaces()
    {
        TrackPoint[] points =
        [
            Road(0, 0), Road(1, 0), Road(1.001, 0) with { IsTimingLine = true },
            Road(2, 0) with { Surface = new(4, 6, BreakBefore: true) }, Road(3, 0),
            Road(4, 0, 8), Road(5, 0, 8), Road(double.NaN, 0),
            Road(6, 0), Road(7, 0), Road(90, 0), Road(91, 0)
        ];
        var paths = RoadMeshBuilder.Build(points, true);
        Assert.Equal(5, paths.Count);
        Assert.Equal(1.001, Assert.Single(paths.SelectMany(path => path), p => p.IsTimingLine).X, 6);
        Assert.All(paths, path =>
        {
            Assert.Equal(2, path.Count);
            AssertConvex(path);
        });
    }

    [Fact]
    public void ProximityAlone_DoesNotClosePartialOrBrokenLoops()
    {
        var points = Ring(40, 48);
        var partial = Assert.Single(RoadMeshBuilder.Build(points, false));
        Assert.NotEqual(partial[0], partial[^1]);
        var duplicateEnd = points.Append(points[0]).ToArray();
        var closed = Assert.Single(RoadMeshBuilder.Build(duplicateEnd, true));
        Assert.Equal(closed[0], closed[^1]);
        AssertConvex(closed);
        points[16] = points[16] with { Surface = new(4, 6, BreakBefore: true) };
        var split = RoadMeshBuilder.Build(points, true);
        Assert.Equal(2, split.Count);
        Assert.All(split, part => Assert.NotEqual(part[0], part[^1]));
        var reversed = Enumerable.Range(0, 11).Select(i => Road(i * 2, 0))
            .Concat(Enumerable.Range(1, 10).Select(i => Road(20 - 2 * i, 2))).ToArray();
        Assert.DoesNotContain(RoadMeshBuilder.Build(reversed, true), part => part[0] == part[^1]);
    }

    [Fact]
    public void InvalidSurveyValues_AreNotLabelledAsMeasuredOrPassedToGeometry()
    {
        var bad = new RoadCrossSection(double.NaN, double.PositiveInfinity,
            BankSlope: double.NaN, LeftMeasured: true, RightMeasured: true,
            DisplayBankSlope: double.NegativeInfinity);
        var mesh = Assert.Single(RoadMeshBuilder.Build(
            [Road(0, 0) with { Surface = bad }, Road(2, 0) with { Surface = bad }], false));
        Assert.All(mesh, p =>
        {
            Assert.Equal(0, p.BankSlope);
            Assert.Equal(5.6, p.LeftWidthMeters);
            Assert.Equal(5.6, p.RightWidthMeters);
            Assert.False(p.LeftMeasured || p.RightMeasured);
        });
        AssertConvex(mesh);
    }

    [Fact]
    public void LegacyPoints_DefaultWidthAndFlatCrossFallDoNotClaimMeasurements()
    {
        var mesh = Assert.Single(RoadMeshBuilder.Build([new(0, 0, 0), new(3, 3, 0, 0.2)], false));
        Assert.All(mesh, p =>
        {
            Assert.Equal(5.6, p.LeftWidthMeters);
            Assert.Equal(5.6, p.RightWidthMeters);
            Assert.Equal(0, p.BankSlope);
            Assert.False(p.LeftMeasured || p.RightMeasured);
        });
        AssertConvex(mesh);
    }

    private static TrackPoint Road(double x, double y, double elevation = 0) => new TrackPoint(0, x, y, elevation)
    {
        Surface = new(4, 6, BankSlope: 0.18, LeftMeasured: true, RightMeasured: true)
    };

    private static TrackPoint[] Ring(double radius, int count) => Enumerable.Range(0, count)
        .Select(i =>
        {
            var phase = Math.Tau * i / count;
            return Road(radius * Math.Cos(phase), radius * Math.Sin(phase), 2 * Math.Sin(phase));
        }).ToArray();

    private static void AssertConvex(IReadOnlyList<RoadSlice> mesh)
    {
        static (double x, double y) Edge(RoadSlice p, double d) => (p.X + d * p.RightX, p.Y + d * p.RightY);
        for (var i = 1; i < mesh.Count; i++)
        {
            var a = mesh[i - 1];
            var b = mesh[i];
            var quad = new[] { Edge(a, -a.LeftWidthMeters), Edge(a, a.RightWidthMeters),
                Edge(b, b.RightWidthMeters), Edge(b, -b.LeftWidthMeters) };
            for (var j = 0; j < 4; j++)
            {
                var p = quad[j];
                var q = quad[(j + 1) % 4];
                var r = quad[(j + 2) % 4];
                var signedArea = (q.x - p.x) * (r.y - q.y) - (q.y - p.y) * (r.x - q.x);
                Assert.True(signedArea < -1e-6, $"Degenerate or reversed triangle at station {i}, corner {j}");
            }
        }
    }
}
