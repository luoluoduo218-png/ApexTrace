using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ApexTrace.Core;
using ApexTrace.Track;

namespace ApexTrace.Storage;

public sealed record LayoutChoice(string Name, RoadRecord? Anchor, int Sessions)
{
    public override string ToString() => Name;
}

public sealed partial class RoadCatalog
{
    private sealed record Survey(string Digest, ExternalRoadData Data, IReadOnlyList<TrackPoint> Road);
    private sealed record Asset(string Name, string File, bool IsCsv, DateTime Updated, Survey? Survey = null);
    private Asset[] _assets = [];
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private const string EstimatedTag = "# apextrace-estimated=true";

    public string? SourceWarning { get; private set; }

    public void ScanSources()
    {
        var assets = new List<Asset>();
        var previous = Volatile.Read(ref _assets).Where(a => a.Survey != null)
            .ToDictionary(a => a.File, a => a.Survey!, StringComparer.OrdinalIgnoreCase);
        int surveyBudget = 150_000;
        SourceWarning = null;
        try
        {
            Directory.CreateDirectory(SourceDirectory);
            foreach (var path in Directory.EnumerateFiles(SourceDirectory).Order(StringComparer.OrdinalIgnoreCase))
            {
                var extension = Path.GetExtension(path).ToLowerInvariant();
                if (extension is not (".csv" or ".obj")) continue;
                try
                {
                    var file = new FileInfo(path);
                    CheckSize(file, extension == ".csv");
                    string header;
                    if (extension == ".csv") header = Content(path, true);
                    else
                    {
                        using var reader = new StreamReader(path, Utf8, detectEncodingFromByteOrderMarks: true);
                        var buffer = new char[8192];
                        header = new string(buffer, 0, reader.ReadBlock(buffer));
                    }
                    var name = ReadLayout(header) ?? Path.GetFileNameWithoutExtension(path);
                    Survey? survey = null;
                    if (extension == ".csv" && surveyBudget > 0)
                    {
                        // Construct newly discovered loops even with no open
                        // recording. Keep large OBJ scenes on demand.
                        try
                        {
                            var digest = Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(header)));
                            if (previous.TryGetValue(path, out var known) && known.Digest == digest) survey = known;
                            else
                            {
                                var data = ReadSurvey(header);
                                survey = new(digest, data, ExternalRoadImporter.CreateRoad(data));
                            }
                            surveyBudget -= survey.Data.Count;
                        }
                        catch (InvalidDataException) { /* Keep the entry so its diagnostic can be shown. */ }
                    }
                    assets.Add(new(name, path, extension == ".csv", file.LastWriteTimeUtc, survey));
                }
                catch (Exception ex) when (FileProblem(ex)) { SourceWarning = $"{Path.GetFileName(path)} · {ex.Message}"; }
            }
        }
        catch (Exception ex) when (FileProblem(ex)) { SourceWarning = ex.Message; }
        Volatile.Write(ref _assets, assets.OrderByDescending(a => a.Updated).ToArray());
    }

    public IReadOnlyList<LayoutChoice> Layouts(RoadRecord? active = null)
    {
        var records = Records.AsEnumerable();
        if (active != null) records = records.Prepend(active);
        var layouts = records.Where(r => r.Learning.Road.Count > 1 && r.Basis.Name.Length > 0)
            .GroupBy(r => r.Basis.Name.Trim(), StringComparer.OrdinalIgnoreCase).Select(g =>
            {
                var sources = g.DistinctBy(r => r.Learning.SessionId).ToArray();
                var best = sources.OrderByDescending(r => r.Learning.Road[0].Surface?.AllowClosure == true)
                    .ThenByDescending(r => r.Learning.IsOfficial)
                    .ThenByDescending(r => r.Entry?.ValidLapCount ?? 0)
                    .ThenByDescending(r => r.Entry?.Metadata.StartedAtUtc).First();
                return new LayoutChoice(g.Key, best, sources.Length);
            });
        var pending = Volatile.Read(ref _assets).Select(a => new LayoutChoice(a.Name, null, 0));
        return layouts.Concat(pending).DistinctBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public RoadView Preview(LayoutChoice choice, bool external = true)
    {
        if (choice.Anchor != null) return Compose(choice.Anchor, external);
        var empty = new RoadView([], null, 0, 0, null, null, "");
        return external ? Overlay(choice.Name, empty) : empty;
    }

    private RoadView Overlay(string layout, RoadView baseline, bool surveyOnly = false)
    {
        var selected = Volatile.Read(ref _assets).Where(a =>
            string.Equals(a.Name, layout.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        var view = baseline;
        var messages = new List<string>();
        // A bad or partially written replacement must not demote the last valid
        // survey. Validate in newest-first order, independently for the two layers.
        foreach (var csv in surveyOnly ? new[] { true } : new[] { true, false })
        foreach (var asset in selected.Where(a => a.IsCsv == csv))
        {
            try
            {
                var content = asset.Survey == null ? Content(asset.File, csv) : "";
                var currentLabel = asset.Survey?.Data.Layout ?? ReadLayout(content);
                if (currentLabel != null && !currentLabel.Equals(layout.Trim(), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("来源标注的布局已变更。");
                var applied = Apply(view, asset.File, content, csv, asset.Survey);
                view = applied;
                messages.Add(applied.Diagnostic);
                break;
            }
            catch (Exception ex) when (FileProblem(ex))
            {
                messages.Add($"{Path.GetFileName(asset.File)} · {ex.Message}");
            }
        }
        return view with { Diagnostic = string.Join("  ", messages) };
    }

    private static ExternalRoadData ReadSurvey(string content)
    {
        if (content.Contains(EstimatedTag, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("这是导出的估算模板，不能作为独立观测。请用外部实测断面替换后移除模板标记。");
        return ExternalRoadImporter.Parse(content);
    }

    private static RoadView Apply(RoadView input, string file, string content, bool csv, Survey? survey = null)
    {
        if (csv)
        {
            var data = survey?.Data ?? ReadSurvey(content);
            if (input.Points.Count == 0)
                return input with { Points = survey?.Road ?? ExternalRoadImporter.CreateRoad(data), SurveyFile = file,
                    Diagnostic = $"独立 CSV · {data.Count:N0} 个断面，等待对应遥测验证。{data.Source}" };
            var fit = ExternalRoadImporter.Fit(data, input.Points);
            if (!fit.Accepted) throw new InvalidDataException(fit.Diagnostic);
            return input with { Points = fit.Points, SurveyFile = file, SurveyFrame = fit.Frame,
                Diagnostic = $"CSV · {data.Count:N0} 个断面。{fit.Diagnostic} {data.Source}" };
        }

        // A model from the same source as the edge survey can share its
        // verified frame. A model already in game coordinates must fit on its own.
        if (input.SurveyFrame != null)
        {
            try { return ApplyMesh(input.SurveyFrame); }
            catch (InvalidDataException) { /* Try native LMU coordinates below. */ }
        }
        return ApplyMesh(null);

        RoadView ApplyMesh(SurveyFrame? frame)
        {
            var model = WavefrontRoad.Parse(content, frame);
            var result = model.Fit(input.Points);
            return input with { Points = result.Road, Scenery = result.Scenery, ModelFile = file,
                Diagnostic = $"OBJ · {model.RoadTriangleCount:N0} 个路面三角形，沿程匹配 {result.Coverage:P1}。"
                    + (frame == null ? "" : "采用 CSV 坐标配准。") };
        }
    }

    /// <summary>Validate before publishing an immutable local copy. The original
    /// file and all older compatible revisions remain available.</summary>
    public string Import(string source, LayoutChoice? target)
    {
        var extension = Path.GetExtension(source).ToLowerInvariant();
        if (extension is not (".csv" or ".obj")) throw new InvalidDataException("请选择 CSV 或 OBJ。");
        var csv = extension == ".csv";
        var content = Content(source, csv);
        var declared = ReadLayout(content);
        string layout = (declared ?? target?.Name ?? Path.GetFileNameWithoutExtension(source)).Trim();
        if (layout.Length is < 1 or > 180 || layout.Any(char.IsControl)) throw new InvalidDataException("布局名称无效。");
        if (target != null && !target.Name.Equals(layout, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"文件标注的布局为 {layout}，与所选赛道不符。");
        target ??= Layouts().FirstOrDefault(l => l.Name.Equals(layout, StringComparison.OrdinalIgnoreCase));
        var baseline = target?.Anchor is { } anchor ? Compose(anchor, external: false)
            : new RoadView([], null, 0, 0, null, null, "");
        if (!csv) baseline = Overlay(layout, baseline, surveyOnly: true);
        _ = Apply(baseline, source, content, csv);
        if (declared == null) content = $"# layout={layout}\n" + content;
        var bytes = Utf8.GetBytes(content);
        var name = new string(layout.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').Take(40).ToArray());
        var id = Convert.ToHexString(SHA256.HashData(bytes))[..16];
        Directory.CreateDirectory(SourceDirectory);
        var installed = Path.Combine(SourceDirectory, $"road-{name}-{id}{extension}");
        if (!File.Exists(installed)) WriteAtomic(installed, bytes, overwrite: false);
        else if (!File.ReadAllBytes(installed).AsSpan().SequenceEqual(bytes))
            throw new InvalidDataException("本地同名版本已被修改，原文件保持不变。");
        else if (!string.Equals(Path.GetFullPath(source), installed, StringComparison.OrdinalIgnoreCase))
            File.SetLastWriteTimeUtc(installed, DateTime.UtcNow);
        ScanSources();
        return layout;
    }

    private static string? ReadLayout(string content)
    {
        using var reader = new StringReader(content.TrimStart('\uFEFF'));
        while (reader.ReadLine() is { } raw)
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (!line.StartsWith('#')) break;
            var meta = line[1..].Split('=', 2, StringSplitOptions.TrimEntries);
            if (meta.Length == 2 && meta[0].Equals("layout", StringComparison.OrdinalIgnoreCase))
            {
                if (meta[1].Length is < 1 or > 180 || meta[1].Any(char.IsControl))
                    throw new InvalidDataException("布局名称无效。");
                return meta[1];
            }
        }
        return null;
    }

    private static bool FileProblem(Exception ex) => ex is InvalidDataException or IOException
        or UnauthorizedAccessException or ArgumentException or FormatException or OverflowException;

    private static void CheckSize(FileInfo info, bool csv)
    {
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("请使用普通本地文件。");
        if (info.Length <= 0 || info.Length > (csv ? 16 : 64) * 1024 * 1024)
            throw new InvalidDataException(csv ? "CSV 为空或超过 16 MiB。" : "OBJ 为空或超过 64 MiB。");
    }

    private static string Content(string path, bool csv)
    {
        CheckSize(new FileInfo(path), csv);
        return File.ReadAllText(path, Utf8);
    }

    public static string Template(string layout, IReadOnlyList<TrackPoint> points)
    {
        var output = new StringBuilder();
        output.AppendLine($"# layout={layout.ReplaceLineEndings(" ")}").AppendLine("# axes=lmu")
            .AppendLine("# units=m").AppendLine(EstimatedTag)
            .AppendLine("# source=ApexTrace reference only. Replace rows with paired surveyed edges before removing the tag.")
            .AppendLine("s,lx,ly,lz,rx,ry,rz");
        if (points.Count == 0 || points[0].Surface?.AllowClosure != true) return output.ToString();
        var mesh = RoadMeshBuilder.Build(points, true);
        if (mesh.Count != 1) return output.ToString();
        double s = 0;
        for (int i = 0; i < mesh[0].Count; i++)
        {
            var p = mesh[0][i];
            if (i > 0) s += double.Hypot(p.X - mesh[0][i - 1].X, p.Y - mesh[0][i - 1].Y);
            string Side(double d) => FormattableString.Invariant(
                $"{p.X + p.RightX * d:F6},{p.ElevationMeters + p.BankSlope * d:F6},{-p.Y - p.RightY * d:F6}");
            output.Append(s.ToString("F6", CultureInfo.InvariantCulture)).Append(',').Append(Side(-p.LeftWidthMeters))
                .Append(',').AppendLine(Side(p.RightWidthMeters));
        }
        return output.ToString();
    }
}
