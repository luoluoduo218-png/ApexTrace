using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using ApexTrace.Analysis;
using ApexTrace.Core;

namespace ApexTrace.Storage.Tests;

public sealed class ReviewReportTests
{
    private readonly SessionAnalysisEngine _engine = new();
    private readonly EvidenceRecommendationEngine _setup = new();
    private readonly ApexTracePackageService _packages = new();

    [Fact]
    public void LocalGarageRechecksRecordingIdentityAndNativeLimitsOnEveryLoad()
    {
        var session = Drive();
        var metadata = session.Metadata;
        var directory = Directory.CreateTempSubdirectory("ApexTrace-Garage-");
        try
        {
            var store = new SetupGarageStore(directory.FullName);
            var setting = new SetupRange(SetupParameter.ColdPressureFL, true, true, 172, 176);
            var garage = new SetupGarage(metadata.SessionId, metadata.VehicleName, false, [setting]);
            Assert.Null(store.Load(session));
            store.Save(session, garage);
            Assert.Equal(setting, Assert.Single(store.Load(session)!.Ranges));
            Assert.Throws<InvalidDataException>(() => store.Save(session, garage with { Vehicle = "Other" }));
            foreach (var different in new[]
            {
                metadata with { SessionId = Guid.NewGuid() },
                metadata with { VehicleName = "Other" },
                metadata with { StartedAtUtc = metadata.StartedAtUtc.AddSeconds(1) },
                metadata with { TrackLayout = "Other" },
                metadata with { TrackName = "Other" }
            }) Assert.Null(store.Load(session with { Metadata = different }));
            var limited = session with { Metadata = metadata with
            {
                SetupJson = """{"WM_PRESSURE-W_FL":{"available":false}}"""
            }};
            Assert.Empty(store.Load(limited)!.Ranges);
            var locked = session with { Metadata = metadata with { SetupJson = """{"fixedSetup":true}""" } };
            Assert.True(store.Load(locked)!.FixedSetup);
            store.Save(session, garage with { FixedSetup = true });
            Assert.Empty(store.Load(session)!.Ranges);
            File.WriteAllText(Assert.Single(directory.GetFiles()).FullName, "{invalid");
            Assert.Null(store.Load(session));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task ComparisonPackageRecordsConfirmedDirectionButNotAnUnsubstantiatedChange()
    {
        var session = Drive();
        var pair = _engine.Compare(session);
        var garage = new SetupGarage(session.Metadata.SessionId, session.Metadata.VehicleName, false,
            [new(SetupParameter.ColdPressureFR, false, true, 170, 174)]);
        var path = NewPath();
        try
        {
            await _packages.ExportComparisonAsync(session, path, pair, _engine.AnalyzeCorners(session, pair), garage: garage);
            using var zip = ZipFile.OpenRead(path);
            var diagnosis = Json(zip, "setup/diagnosis.json");
            var range = Assert.Single(diagnosis.GetProperty("garage").GetProperty("ranges").EnumerateArray());
            Assert.Equal("ColdPressureFR", range.GetProperty("parameter").GetString());
            Assert.True(range.GetProperty("canIncrease").GetBoolean());
            Assert.False(range.GetProperty("canDecrease").GetBoolean());
            Assert.Equal(170, range.GetProperty("targetMinKpa").GetDouble());
            Assert.Equal(174, range.GetProperty("targetMaxKpa").GetDouble());
            Assert.False(Assert.Single(diagnosis.GetProperty("findings").EnumerateArray()).GetProperty("actionable").GetBoolean());
            Assert.Equal("Observation", Assert.Single(diagnosis.GetProperty("recommendations").EnumerateArray()).GetProperty("type").GetString());
            Assert.Equal(0, Json(zip, "analysis/summary.json").GetProperty("actionableCount").GetInt32());
            var report = Read(zip, "analysis/review.md");
            Assert.Contains("已确认 1 项可调。可试调 0 项，仅观察 1 项", report);
            Assert.DoesNotContain("**对照试验**", report);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ManualExportKeepsReversedLapsAndRefreshesEveryCopyOfAdvice()
    {
        var session = Drive();
        var original = _engine.Compare(session);
        Assert.True(original.IsAvailable);
        var pair = _engine.Compare(session, original.ReferenceLap, original.CurrentLap);
        var zones = _engine.AnalyzeCorners(session, pair);
        var zone = Assert.Single(zones);
        Assert.Equal(3, zone.Phases.Count);
        var path = NewPath();
        try
        {
            await _packages.ExportComparisonAsync(session, path, pair, zones);
            var reopened = await _packages.OpenAsync(path);
            Assert.Equal("legacy-prediction", Assert.Single(session.Recommendations).Title);
            var advice = Assert.Single(reopened.Recommendations);
            Assert.Contains("ABS", advice.Title);
            Assert.Null(advice.EstimatedGainMinSeconds);
            Assert.Null(advice.Confidence);

            using var zip = ZipFile.OpenRead(path);
            var report = Read(zip, "analysis/review.md");
            Assert.Contains("当前圈 L1", report);
            Assert.Contains("参考圈 L3", report);
            Assert.Contains("整圈差 -0.200 s", report);
            Assert.Contains("入口至转向", report);
            Assert.Contains("转向至低速点", report);
            Assert.Contains("低速点至出口", report);
            Assert.Contains("同驾驶段其他圈 L2", report);
            Assert.Contains("走线覆盖 100.0%", report);
            Assert.Contains("横向偏移峰值 +2.00 m", report);
            Assert.Contains("风险", report);
            Assert.Contains("验证", report);
            Assert.Contains("回退", report);
            Assert.DoesNotContain("## A/B", report);
            Assert.DoesNotContain("legacy-prediction", report);

            var details = Json(zip, "corners/details.json");
            Assert.Equal(1, details.GetProperty("currentLap").GetInt32());
            Assert.Equal(3, details.GetProperty("referenceLap").GetInt32());
            Assert.Equal(1, details.GetProperty("guideLap").GetInt32());
            var saved = Assert.Single(details.GetProperty("zones").EnumerateArray());
            Assert.False(saved.TryGetProperty("trackPoints", out _));
            Assert.Equal(zone.DeltaSeconds!.Value, saved.GetProperty("deltaSeconds").GetDouble());
            Assert.Equal(100, saved.GetProperty("currentMetrics").GetProperty("brakeStartMeters").GetDouble());
            Assert.Equal(160, saved.GetProperty("referenceMetrics").GetProperty("minimumDistanceMeters").GetDouble());
            Assert.Equal(3, saved.GetProperty("phases").GetArrayLength());
            Assert.Equal(2, saved.GetProperty("context").GetProperty("otherLaps")[0].GetInt32());
            Assert.Equal(2, saved.GetProperty("line").GetProperty("points")[20].GetProperty("offsetMeters").GetDouble(), 6);
            Assert.Equal(3, Json(zip, "analysis/reference-line.json").GetProperty("lap").GetProperty("lapNumber").GetInt32());
            var comparison = Json(zip, "analysis/comparison.json");
            Assert.Equal(1, comparison.GetProperty("currentLap").GetProperty("lapNumber").GetInt32());
            Assert.Equal(0, comparison.GetProperty("currentQuality").GetProperty("missingTelemetrySeconds").GetDouble());
            Assert.False(comparison.GetProperty("referenceQuality").GetProperty("hasDistanceGaps").GetBoolean());
            Assert.False(comparison.GetProperty("currentQuality").TryGetProperty("samples", out _));
            Assert.Contains(",1,3,", Read(zip, "corners/corners.csv"));

            var diagnosis = Json(zip, "setup/diagnosis.json");
            Assert.Equal(3, diagnosis.GetProperty("comparableLaps").GetArrayLength());
            Assert.Equal(3, diagnosis.GetProperty("screening").GetArrayLength());
            Assert.Equal(advice.Id, Assert.Single(diagnosis.GetProperty("recommendations").EnumerateArray()).GetProperty("id").GetGuid());
            var finding = Assert.Single(diagnosis.GetProperty("findings").EnumerateArray());
            Assert.Equal(advice.Title, finding.GetProperty("title").GetString());
            Assert.Contains(finding.GetProperty("rollback").GetString()!, report);
            Assert.Equal(1, Json(zip, "analysis/summary.json").GetProperty("recommendationCount").GetInt32());
            var exported = Assert.Single(Json(zip, "analysis/recommendations.json").EnumerateArray());
            Assert.Equal(advice.Id, exported.GetProperty("id").GetGuid());
            var manifest = Json(zip, "manifest.json").GetProperty("files");
            foreach (var file in new[] { "analysis/review.md", "setup/diagnosis.json", "corners/details.json",
                         "analysis/coach.json", "analysis/target-line.json" })
            {
                using var raw = zip.GetEntry(file)!.Open();
                Assert.Equal(Convert.ToHexString(SHA256.HashData(raw)), manifest.GetProperty(file).GetString());
            }
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task LegacySessionAloneReopensAndReexportsWithoutUnsubstantiatedAdvice(int laps)
    {
        var session = Drive(laps);
        var path = NewPath();
        try
        {
            using (var old = ZipFile.Open(path, ZipArchiveMode.Create))
            await using (var stream = old.CreateEntry("session.json").Open())
                await JsonSerializer.SerializeAsync(stream, session, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            var loaded = await _packages.OpenAsync(path);
            Assert.Equal("legacy-prediction", Assert.Single(loaded.Recommendations).Title);
            await _packages.ExportAsync(loaded, path);
            Assert.Empty((await _packages.OpenAsync(path)).Recommendations);
            using var zip = ZipFile.OpenRead(path);
            Assert.Equal(0, Json(zip, "analysis/recommendations.json").GetArrayLength());
            Assert.Equal(0, Json(zip, "analysis/summary.json").GetProperty("recommendationCount").GetInt32());
            Assert.Equal(0, Json(zip, "setup/diagnosis.json").GetProperty("findings").GetArrayLength());
            var report = Read(zip, "analysis/review.md");
            Assert.DoesNotContain("legacy-prediction", report);
            Assert.Contains("暂缓调校", report);
            Assert.Contains("## 驾驶教练", report);
            Assert.Contains("## 个人目标线", report);
            var target = Json(zip, "analysis/target-line.json");
            Assert.Equal(2, target.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(laps > 0, target.GetProperty("available").GetBoolean());
            Assert.False(target.GetProperty("isComposite").GetBoolean());
            if (laps == 0)
            {
                Assert.Equal(JsonValueKind.Null, target.GetProperty("targetSeconds").ValueKind);
                Assert.Equal(0, target.GetProperty("trajectory").GetArrayLength());
                Assert.Equal("Insufficient", Json(zip, "analysis/coach.json").GetProperty("level").GetString());
            }
            else
            {
                Assert.Equal(20, target.GetProperty("targetSeconds").GetDouble());
                Assert.Equal(20, target.GetProperty("sectorSumSeconds").GetDouble());
                Assert.Equal(201, target.GetProperty("trajectory").GetArrayLength());
                Assert.False(target.GetProperty("trajectory")[0].TryGetProperty("throttle", out _));
                Assert.Equal(20, target.GetProperty("trajectory")[200].GetProperty("timeSeconds").GetDouble());
                Assert.Equal(1, Assert.Single(target.GetProperty("segments").EnumerateArray())
                    .GetProperty("lap").GetProperty("lapNumber").GetInt32());
            }
            var details = Json(zip, "corners/details.json");
            Assert.Equal(laps == 2, details.GetProperty("isAvailable").GetBoolean());
            if (laps < 2)
            {
                Assert.Contains("无法进行双圈对比", report);
                Assert.DoesNotContain("整圈差", report);
                Assert.Equal(0, details.GetProperty("zones").GetArrayLength());
                Assert.Equal(JsonValueKind.Null, details.GetProperty("currentLap").ValueKind);
            }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task UnavailableManualComparisonNeverFallsBackToDefaultPairOrStaleCorners()
    {
        var session = Drive();
        var same = _engine.Compare(session, session.Laps[1], session.Laps[1]);
        var previous = _engine.AnalyzeCorners(session, _engine.Compare(session));
        Assert.NotEmpty(previous);
        var path = NewPath();
        try
        {
            await _packages.ExportComparisonAsync(session, path, same, previous);
            using var zip = ZipFile.OpenRead(path);
            var details = Json(zip, "corners/details.json");
            Assert.False(details.GetProperty("isAvailable").GetBoolean());
            Assert.Equal(0, details.GetProperty("zones").GetArrayLength());
            var report = Read(zip, "analysis/review.md");
            Assert.Contains(same.Diagnostic, report);
            Assert.Contains("当前圈 L2", report);
            Assert.Contains("参考圈 L2", report);
            Assert.DoesNotContain("整圈差", report);
            Assert.Contains("调校复核", report);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void MissingWorldPositionsDoNotBecomeZeroOffsetsAndLostTimingDoesNotBecomeACompleteZone()
    {
        var session = Drive();
        var partial = session with
        {
            Samples = session.Samples.Select(s => s.LapNumber == 3 && s.LapDistanceMeters == 160
                ? s with { Quality = s.Quality with { IsWorldPositionValid = false } } : s).ToArray()
        };
        var report = Report(partial);
        Assert.Contains("走线网格共", report);
        Assert.Contains("低速点 — m", report);
        Assert.Contains("走线长度 (m) | — | — | — |", report);
        Assert.Contains("入口至转向", report);
        var missing = session with
        {
            Samples = session.Samples.Where(s => s.LapNumber != 3 || s.LapDistanceMeters is < 156 or > 164).ToArray(),
            Laps = [session.Laps[0], session.Laps[1], session.Laps[2] with { SampleCount = 196 }]
        };
        report = Report(missing);
        Assert.Contains("采样断档 (s)", report);
        Assert.Contains("| L3 | 0.606 |", report);
        Assert.Contains("计时网格共", report);
        Assert.Contains("已跳过弯组指标", report);
        Assert.DoesNotContain("入口至转向", report);
        Assert.DoesNotContain("NaN", report);
    }

    [Fact]
    public void TrialIdentifiesBothSourcesUsesMediansAndEscapesExternalMarkdown()
    {
        const string malicious = "Circuit | <img>\r\n### Extra [link](https://host) & *italic*";
        var a = Drive(name: malicious);
        var b = Drive(name: malicious, shift: -.2, abs: 5);
        var baseline = Trial(a);
        var test = Trial(b);
        var report = Report(b, baseline, test);
        Assert.Contains($"记录 {a.Metadata.SessionId} · L1、L2、L3", report);
        Assert.Contains($"记录 {b.Metadata.SessionId} · L1、L2、L3", report);
        Assert.Contains("ABS  4 → 5", report);
        Assert.Contains("圈时中位数 (s) | 20.100 | 19.900 | -0.200", report);
        Assert.Contains("制动时 ABS 介入", report);
        Assert.Contains("不能单独证明", report);
        Assert.DoesNotContain("### Extra", report);
        Assert.DoesNotContain("Circuit |", report);
        Assert.DoesNotContain("<img>", report);
        Assert.DoesNotContain("[link]", report);
        Assert.DoesNotContain("https://", report);
        Assert.Contains("Circuit &#124; &#60;img&#62;", report);
        var refused = Report(b, test, test);
        Assert.Contains("同一圈", refused);
        Assert.DoesNotContain("B − A", refused);
        var incomplete = Report(b, baseline, []);
        Assert.Contains("B 组 未选圈", incomplete);
        Assert.DoesNotContain("B − A", incomplete);
    }

    [Fact]
    public void ScreeningDistinguishesTheSelectedGroupFromOtherRunsAndInvalidLaps()
    {
        var session = Drive(5);
        session = session with
        {
            Samples = session.Samples.Select(s => s.LapNumber == 1
                ? s with { Controls = s.Controls with { Abs = 7 } } : s).ToArray(),
            Laps = session.Laps.Select(l => l.LapNumber == 2 ? l with { IsValid = false } : l).ToArray()
        };
        var report = Report(session);
        Assert.Contains("入组 L3、L4、L5", report);
        Assert.Contains("L1 | 20.000 | 车载设置不同", report);
        Assert.Contains("L2 | 20.100 | 无效", report);
    }

    [Fact]
    public async Task CoachExportRetainsTheSessionSnapshotWhenTheDisplayedComparisonChanges()
    {
        var session = Drive(2);
        var pair = _engine.Compare(session);
        var zones = _engine.AnalyzeCorners(session, pair);
        var diagnosis = _setup.Diagnose(session);
        var review = PracticeReview.Build(session, diagnosis, pair, zones);
        var changed = _engine.Compare(session, session.Laps[0], session.Laps[1]);
        var reversed = _engine.AnalyzeCorners(session, changed);
        var path = NewPath();
        try
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => _packages.ExportComparisonAsync(session, path, changed,
                reversed, practice: review with { SessionId = Guid.NewGuid() }));
            Assert.False(File.Exists(path));
            await _packages.ExportComparisonAsync(session, path, changed, reversed, practice: review);
            using var zip = ZipFile.OpenRead(path);
            var coach = Json(zip, "analysis/coach.json");
            var report = Read(zip, "analysis/review.md");
            Assert.Equal(ReviewReport.Write(session, changed, reversed, diagnosis, [], [], review), report);
            Assert.Equal(session.Metadata.SessionId, coach.GetProperty("sessionId").GetGuid());
            Assert.Equal(review.Coach.Level.ToString(), coach.GetProperty("level").GetString());
            Assert.Equal(review.Coach.Cards.Count, coach.GetProperty("cards").GetArrayLength());
            Assert.Contains("当前圈 L1", report);
            Assert.Contains("实跑参考 20.000 s", report);
            Assert.DoesNotContain("NaN", report);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void StintBestRemainsVisibleWithAReasonForExclusionFromTheTarget()
    {
        var s = Drive(5);
        s = s with { Samples = s.Samples.Select(p => p.LapNumber == 1 ? p with { FuelLiters = 21 } : p).ToArray() };
        var diagnosis = _setup.Diagnose(s);
        var comparison = _engine.Compare(s);
        var zones = _engine.AnalyzeCorners(s, comparison);
        var review = PracticeReview.Build(s, diagnosis, comparison, zones);
        Assert.Equal(s.Laps[0], review.Fastest);
        Assert.Equal(s.Laps[1], review.Target.AnchorLap);
        Assert.Equal("油量相差超过 12 L", review.FastestExclusion(diagnosis));
        Assert.Contains("本段最快圈未进入目标组 · 油量相差超过 12 L",
            ReviewReport.Write(s, comparison, zones, diagnosis, [], [], review));
    }

    [Fact]
    public void TheoryOnlyUsesCompleteSplitsThatMatchTheirOwnLapTime()
    {
        var first = Drive(1).Laps.Single();
        var timing = first.Timing!;
        var second = first with { Timing = timing with { Sector1Seconds = 4, Sector2Seconds = 10 } };
        var bad = new[] { first with { Timing = null }, first with { Timing = timing with { Sector3Seconds = null } },
            first with { Timing = timing with { Sector1Seconds = 1 } },
            first with { Timing = timing with { Sector1Seconds = double.NaN } },
            first with { Timing = timing with { InPits = true } },
            first with { IsComplete = false }, first with { IsValid = false } };
        Assert.Null(PracticeReview.SectorSum(bad));
        Assert.Equal(19, PracticeReview.SectorSum([first, second, .. bad]));
    }

    private SetupTrialLap[] Trial(TelemetrySession s) => _setup.Diagnose(s).Screening.Select(c => SetupTrialLap.Read(s, c)).ToArray();

    private string Report(TelemetrySession s, SetupTrialLap[]? a = null, SetupTrialLap[]? b = null)
    {
        var comparison = _engine.Compare(s);
        return ReviewReport.Write(s, comparison, _engine.AnalyzeCorners(s, comparison), _setup.Diagnose(s), a ?? [], b ?? []);
    }

    private static string NewPath() => Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.apextrace");

    private static string Read(ZipArchive archive, string name)
    {
        using var reader = new StreamReader(archive.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    private static JsonElement Json(ZipArchive archive, string name) => JsonSerializer.Deserialize<JsonElement>(Read(archive, name));

    private static TelemetrySession Drive(int laps = 3, string name = "Test circuit", double shift = 0, byte abs = 4)
    {
        var samples = new List<TelemetrySample>();
        var records = new List<LapRecord>();
        var epoch = DateTimeOffset.UnixEpoch.AddHours(abs);
        double start = 0;
        for (int n = 1; n <= laps; n++)
        {
            double duration = 20 + (n - 1) / 10d + shift;
            for (int i = 0; i <= 200; i++)
            {
                double d = 2 * i, time = start + duration * i / 200;
                samples.Add(new(1, samples.Count, epoch.AddSeconds(time), time, n, d,
                    new(d, 0, n), Orientation3D.Identity, default, default,
                    18 + Math.Min(2, Math.Abs(d - 160) / 20), 3, 4000, d > 166 ? 1 : 0,
                    d is >= 100 and < 150 ? .65 : 0, d is >= 130 and <= 190 ? .15 : 0, 0, 55, .5,
                    d is >= 110 and < 140, false, new(4, 5, 4, abs, 0, 0, 0, 0),
                    [WheelSample.Empty, WheelSample.Empty, WheelSample.Empty, WheelSample.Empty],
                    new(20, 30, 0, 0, default, 1), new(true, true, true, true, samples.Count, 0, 0), 0, "Medium", "Medium"));
            }
            records.Add(new(1, n, start, start + duration, duration, true, true, 201)
            {
                Timing = new(TimingSource.SharedMemory, start, 5, 9, duration - 14, 400)
            });
            start += duration;
        }
        var metadata = new SessionMetadata(1, Guid.NewGuid(), name, "", "GT", "GT", "Practice", epoch,
            epoch.AddSeconds(start), TelemetryDataSource.LmuSharedMemory, "", null, null, true, "", null);
        return new(1, metadata, samples, records, new(1, name, "", TrackGeometrySource.RuntimeReconstruction, null, "", [], ""),
            [], [new(1, Guid.NewGuid(), "Setup", "", "legacy-prediction", [], 1, 2, "s", 1, 2, .99, [])]);
    }
}
