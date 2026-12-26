using System.Globalization;
using System.Text;
using ApexTrace.Core;

namespace ApexTrace.Track.Tests;

public sealed class ExternalRoadImporterTests
{
    [Theory]
    [InlineData("lmu", "m")]
    [InlineData("track", "mm")]
    [InlineData("lmu", "cm")]
    public void ParseAndFit_KeepTheMeasuredReferenceIndependentOfTheEdgeMidpoint(string axes, string units)
    {
        var road = Local();
        var csv = Edges(axes, units, phase: 21, left: 4, right: 7, datum: 12.7, includeEnd: true);
        var data = ExternalRoadImporter.Parse(csv);
        Assert.Equal(Count, data.Count);
        Assert.Equal("Fixture", data.Layout);
        Assert.Equal("An independent survey", data.Source);
        var preview = ExternalRoadImporter.CreateRoad(data);
        Assert.Equal(Count, preview.Count);
        Assert.All(preview, p =>
        {
            Assert.False(p.IsTimingLine);
            Assert.True(p.Surface!.ExternalGeometry && p.Surface.AllowClosure);
            Assert.Equal(5.5, p.Surface.LeftWidthMeters, 7);
        });

        var fit = ExternalRoadImporter.Fit(data, road);
        Assert.True(fit.Accepted, fit.Diagnostic);
        // The discrete tangent on a sampled ellipse is not exactly analytic.
        Assert.Equal(1.5, fit.MedianMeters, 4);
        Assert.Equal(1.5, fit.P95Meters, 4);
        Assert.Equal(road.Select(p => (p.DistanceMeters, p.X, p.Y, p.IsTimingLine)),
            fit.Points.Select(p => (p.DistanceMeters, p.X, p.Y, p.IsTimingLine)));
        for (int i = 0; i < Count; i++)
        {
            var section = fit.Points[i].Surface!;
            Assert.True(section.ExternalGeometry && section.LeftMeasured && !section.RightMeasured);
            Assert.Null(section.HoldoutErrorMeters);
            Assert.Null(section.ResidualMeters);
            Assert.False(section.LearnedRight || section.LearnedBank);
            Assert.Equal(4, section.LeftWidthMeters, 4);
            Assert.Equal(7, section.RightWidthMeters, 4);
            Assert.InRange(Math.Abs(Bank(i) - section.BankSlope!.Value), 0, 0.00001);
            Assert.InRange(Math.Abs(road[i].ElevationMeters - fit.Points[i].ElevationMeters), 0, 0.0001);
            Assert.False(road[i].Surface!.ExternalGeometry);
        }
    }

    [Theory]
    [InlineData(0.86, 203)]
    [InlineData(0.0, 1.0)]
    public void Fit_RegistersRotationTranslationVerticalDatumAndDifferentLoopStart(double rotation, double translation)
    {
        var road = Local();
        var data = ExternalRoadImporter.Parse(Edges(rotation: rotation, translation: translation, datum: 74, phase: 51));
        var fit = ExternalRoadImporter.Fit(data, road);
        Assert.True(fit.Accepted, fit.Diagnostic);
        Assert.InRange(fit.P95Meters, 0, 0.04);
        for (int i = 0; i < Count; i++)
        {
            var p = fit.Points[i];
            Assert.InRange(Math.Abs(p.ElevationMeters - road[i].ElevationMeters), 0, 0.01);
            Assert.InRange(Math.Abs(p.Surface!.BankSlope!.Value - Bank(i)), 0, 0.001);
        }
    }

    [Fact]
    public void PairedObjFollowsTheSameRotationTranslationAndHeightCorrectionAsSurvey()
    {
        var csv = Edges(rotation: .86, translation: 203, datum: 74, phase: 51);
        var fit = ExternalRoadImporter.Fit(ExternalRoadImporter.Parse(csv), Local());
        Assert.True(fit.Accepted, fit.Diagnostic);
        var obj = new StringBuilder("g road\n");
        foreach (var line in csv.Split('\n').Where(line => line.Length > 0 && char.IsDigit(line[0])))
        {
            var row = line.Trim().Split(',');
            obj.AppendLine("v " + string.Join(' ', row[1..4]));
            obj.AppendLine("v " + string.Join(' ', row[4..]));
        }
        for (int i = 0; i < Count; i++)
        {
            var a = 2 * i + 1;
            var b = 2 * ((i + 1) % Count) + 1;
            obj.AppendLine($"f {a} {a+1} {b+1} {b}");
        }
        obj.AppendLine("g barrier").AppendLine("v 203 76 284.2").AppendLine("f 1 2 -1");
        var input = obj.ToString();
        Assert.Throws<InvalidDataException>(() => WavefrontRoad.Parse(input).Fit(fit.Points));
        var match = WavefrontRoad.Parse(input, fit.Frame).Fit(fit.Points);
        Assert.True(match.Coverage > .99);
        var actual = match.Scenery!.Vertices[^1];
        Assert.InRange(double.Hypot(actual.X, actual.Z), 0, .04);
        Assert.InRange(actual.Y, 1.98, 2.02);
    }

    [Fact]
    public void Parse_DefaultsToLmuMetresAndAcceptsNumericWhitespace()
    {
        var csv = Edges().Replace("# axes=lmu", "# optional comment").Replace("# units=m", "")
            .Replace("s,lx,ly,lz,rx,ry,rz", "S, LX ,LY , LZ, RX,RY,RZ");
        var data = ExternalRoadImporter.Parse(csv);
        var point = ExternalRoadImporter.CreateRoad(data)[0];
        Assert.Equal(100, point.X, 8);
        Assert.Equal(0, point.Y, 8);
        Assert.Equal(12, point.ElevationMeters, 8);
        Assert.Equal(Bank(0), point.Surface!.BankSlope!.Value, 7);
    }

    [Theory]
    [InlineData("# axes=lmu", "# axes=unknown")]
    [InlineData("# units=m", "# units=feet")]
    [InlineData("s,lx,ly,lz,rx,ry,rz", "s,lx,ly,lz,rx,rz,ry")]
    [InlineData("# source=", "# layout=")]
    [InlineData("0,105,","0,NaN,")]
    [InlineData("0,105,","0,Infinity,")]
    [InlineData("0,105,","0,0,")]
    [InlineData("0,105,","99999,105,")]
    public void Parse_RejectsMalformedSurvey(string find, string replace)
    {
        var csv = Edges();
        Assert.Contains(find, csv);
        Assert.Throws<InvalidDataException>(() => ExternalRoadImporter.Parse(csv.Replace(find, replace)));
    }

    [Fact]
    public void Parse_RejectsSwappedSidesAndIncompleteLoops()
    {
        Assert.Throws<InvalidDataException>(() => ExternalRoadImporter.Parse(Edges(left: -5, right: -5)));
        var csv = Edges();
        Assert.Throws<InvalidDataException>(() => ExternalRoadImporter.Parse(csv[..(csv.Length / 2)]));
        Assert.Throws<InvalidDataException>(() => ExternalRoadImporter.Parse(string.Join('\n', csv.Split('\n').Take(90))));
        Assert.Throws<InvalidDataException>(() => ExternalRoadImporter.Parse(Edges(left: 0.15, right: 0.15)));
        var loop = Edges(includeEnd: true).TrimEnd();
        var end = loop.LastIndexOf('\n') + 1;
        Assert.Throws<InvalidDataException>(() => ExternalRoadImporter.Parse(loop[..end] + "999999" + loop[loop.IndexOf(',', end)..]));
    }

    [Fact]
    public void Parse_RejectsLevelCrossingButKeepsBothDecksOfAnOverpass()
    {
        Assert.Throws<InvalidDataException>(() => ExternalRoadImporter.Parse(FigureEight(0)));
        var data = ExternalRoadImporter.Parse(FigureEight(5));
        var preview = ExternalRoadImporter.CreateRoad(data);
        var fit = ExternalRoadImporter.Fit(data, preview);
        Assert.True(fit.Accepted, fit.Diagnostic);
        Assert.Equal(5, fit.Points[0].ElevationMeters, 6);
        Assert.Equal(-5, fit.Points[data.Count / 2].ElevationMeters, 6);

        static string FigureEight(double height)
        {
            var sb = new StringBuilder("# axes=track\ns,lx,ly,lz,rx,ry,rz\n");
            double along = 0, px = 0, py = 0;
            for (int i = 0; i < 256; i++)
            {
                var t = Math.Tau * i / 256;
                double x = 180 * Math.Sin(t), y = 80 * Math.Sin(2 * t), h = height * Math.Cos(t);
                double dx = 180 * Math.Cos(t), dy = 160 * Math.Cos(2 * t), k = 5 / double.Hypot(dx, dy);
                along += double.Hypot(x - px, y - py);
                (px, py) = (x, y);
                sb.AppendLine(FormattableString.Invariant($"{along},{x + dy * k},{y - dx * k},{h},{x - dy * k},{y + dx * k},{h}"));
            }
            return sb.ToString();
        }
    }

    [Fact]
    public void Fit_UnrelatedLayoutsDirectionsAndMissingReferenceStayUntouched()
    {
        var road = Local();
        foreach (var csv in new[] { Edges(reverse: true), Edges(warp: 15), Edges(heightError: 5), Edges(scale: 1.07) })
        {
            var fit = ExternalRoadImporter.Fit(ExternalRoadImporter.Parse(csv), road);
            Assert.False(fit.Accepted);
            Assert.Same(road, fit.Points);
        }
        var data = ExternalRoadImporter.Parse(Edges());
        Assert.False(ExternalRoadImporter.Fit(data, []).Accepted);
        foreach (var missing in new RoadCrossSection?[] { null, new(5, 5, AllowClosure: false),
                     new(5, 5, HasElevation: false, AllowClosure: true), new(5, 5, BreakBefore: true, AllowClosure: true) })
        {
            var partial = Local();
            partial[4] = partial[4] with { Surface = missing };
            var fit = ExternalRoadImporter.Fit(data, partial);
            Assert.False(fit.Accepted);
            Assert.Same(partial, fit.Points);
        }
    }

    private const int Count = 192;
    private static double Bank(int i) => 0.16 + 0.1 * Math.Cos(Math.Tau * i / Count);
    private static TrackPoint[] Local() => Enumerable.Range(0, Count).Select(i =>
    {
        var t = Math.Tau * i / Count;
        return new TrackPoint(300 + i * 3, 100 * Math.Cos(t), 72 * Math.Sin(t),
            12 + 2 * Math.Sin(t) + 0.45 * Math.Sin(3 * t))
        {
            IsTimingLine = i == 34,
            Surface = new RoadCrossSection(5.4, 6.1, AllowClosure: true, LeftMeasured: true, LapCount: 4,
                ResidualMeters: 0.04, HoldoutErrorMeters: 0.1) { LearnedRight = true, LearnedBank = true }
        };
    }).ToArray();

    private static string Edges(string axes = "lmu", string units = "m", int phase = 0, double left = 5,
        double right = 5, double datum = 0, bool includeEnd = false, double rotation = 0,
        double translation = 0, bool reverse = false, double warp = 0, double heightError = 0, double scale = 1)
    {
        var sb = new StringBuilder($"\uFEFF# layout=Fixture\n# source=An independent survey\n# axes={axes}\n# units={units}\ns,lx,ly,lz,rx,ry,rz\n");
        var multiplier = units switch { "mm" => 1000, "cm" => 100, _ => 1 };
        string N(double n) => (n * multiplier).ToString("G17", CultureInfo.InvariantCulture);
        var path = Local();
        var (s, c) = Math.SinCos(rotation);
        int dir = reverse ? -1 : 1;
        double along = 0, px = 0, py = 0;
        for (int j = 0; j < Count + (includeEnd ? 1 : 0); j++)
        {
            int i = (Count + phase + dir * j) % Count;
            var p = path[i];
            double t = Math.Tau * i / Count;
            double cx = p.X * scale + warp * Math.Cos(2 * t), cy = p.Y * scale;
            if (j > 0) along += double.Hypot(cx - px, cy - py);
            (px, py) = (cx, cy);
            double dx = -100 * Math.Sin(t) * scale - 2 * warp * Math.Sin(2 * t);
            double dy = 72 * Math.Cos(t) * scale;
            var length = double.Hypot(dx, dy);
            string Point(double d)
            {
                double x = cx - dir * dy * d / length, y = cy + dir * dx * d / length;
                double h = p.ElevationMeters + datum + d * Bank(i) + heightError * Math.Cos(2 * t);
                var a = c * x - s * y + translation;
                var b = s * x + c * y - translation * 1.4;
                return axes == "track" ? $"{N(a)},{N(b)},{N(h)}" : $"{N(a)},{N(h)},{N(-b)}";
            }
            sb.AppendLine($"{N(along)},{Point(-left)},{Point(right)}");
        }
        return sb.ToString();
    }
}
