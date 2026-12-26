using ApexTrace.Core;

namespace ApexTrace.Analysis.Tests;

public sealed class SetupTrialTests
{
    [Fact]
    public void ValidNewRunUsesMediansAndSignedTestMinusBaselineDifferences()
    {
        var a = Run(false, 101, 100, 100.5);
        var b = Run(true, 99.8, 99.5, 99.9);
        var result = SetupTrialResult.Compare(a, b);
        Assert.True(result.Comparable, result.Status);
        Assert.Contains("ABS", result.Controls);
        var total = result.Metrics.Single(x => x.Label == "圈时中位数");
        Assert.Equal(100.5, total.Baseline);
        Assert.Equal(99.8, total.Test);
        Assert.Equal(-.7, total.Change, 6);
        Assert.StartsWith("-", total.Difference);
        Assert.Equal(-.6, result.Metrics.Single(x => x.Label == "圈时跨度").Change, 6);
        Assert.Equal(-.7, result.Metrics.Single(x => x.Label == "S3").Change, 6);
        Assert.Contains("分离", result.Status);
        var reversed = SetupTrialResult.Compare(b, a);
        Assert.StartsWith("+", reversed.Metrics.Single(x => x.Label == "圈时中位数").Difference);
    }

    [Fact]
    public void OneMissingChannelOrSectorHidesOnlyTheUnsupportedMetrics()
    {
        var a = Run(false, 100, 101, 100.5);
        var b = Run(true, 100.2, 100.4, 100.3);
        var missing = b[1];
        b[1] = missing with
        {
            TcSeconds = null,
            Conditions = missing.Conditions with
            {
                Lap = missing.Lap with { Timing = missing.Lap.Timing! with { Sector2Seconds = null } }
            }
        };
        var result = SetupTrialResult.Compare(a, b);
        Assert.True(result.Comparable, result.Status);
        Assert.Contains("重叠", result.Status);
        Assert.DoesNotContain(result.Metrics, m => m.Label == "S2" || m.Label.Contains("TC"));
        Assert.Contains(result.Metrics, m => m.Label == "S1");
        Assert.Contains(result.Metrics, m => m.Label.Contains("ABS"));
        Assert.Contains(result.Metrics, m => m.Label.Contains("高油门"));
    }

    [Fact]
    public void UnchangedControlsAndImpossibleInterventionTimesDoNotJustifyASetupClaim()
    {
        var a = Run(false, 100, 101, 100.5);
        var b = Run(true, 100, 100.2, 100.3).Select(x => x with
        {
            Conditions = x.Conditions with { Controls = a[0].Conditions.Controls },
            AbsSeconds = 21, TcSeconds = -1
        }).ToArray();
        var result = SetupTrialResult.Compare(a, b);
        Assert.True(result.Comparable);
        Assert.Contains("车库改动需自行核实", result.Controls);
        Assert.DoesNotContain(result.Metrics, m => m.Label.Contains("介入"));
    }

    [Fact]
    public void ShortGroupAndDuplicateLapsCannotManufactureAnIndependentComparison()
    {
        var a = Run(false, 100, 100, 100);
        Assert.False(SetupTrialResult.Compare(a[..2], a).Comparable);
        Assert.NotEmpty(SetupTrialResult.CheckGroup([a[0], a[1], a[0]]));
        Assert.False(SetupTrialResult.Compare(a, a).Comparable);
        var imported = Guid.NewGuid();
        var copy = a.Select(x => x with
        {
            SessionId = imported,
            Conditions = x.Conditions with
            {
                Lap = x.Lap with { LapNumber = x.Lap.LapNumber + 10, SampleCount = x.Lap.SampleCount + 1 }
            }
        }).ToArray();
        Assert.True(SetupTrialResult.SameLap(a[1], copy[1]));
        Assert.False(SetupTrialResult.Compare(a, copy).Comparable);
    }

    [Theory]
    [InlineData("conditions")]
    [InlineData("controls")]
    [InlineData("unreadable")]
    [InlineData("rain")]
    [InlineData("fuel")]
    [InlineData("tire")]
    [InlineData("vehicle")]
    [InlineData("track")]
    [InlineData("length")]
    [InlineData("unknown")]
    [InlineData("session")]
    [InlineData("stint")]
    [InlineData("pace")]
    [InlineData("multiple")]
    public void InvalidComparisonsHaveAnExplanationAndNoMetrics(string cause)
    {
        var a = Run(false, 100, 101, 100.5);
        var b = Run(true, 99, 100, 101);
        for (int i = 0; i < b.Length; i++)
        {
            var x = b[i];
            var c = x.Conditions;
            b[i] = cause switch
            {
                "conditions" => x with { Conditions = c with { Exclusion = "圈内 TC 设置变化" } },
                "controls" when i == 1 => x with { Conditions = c with { Controls = c.Controls! with { Abs = 6 } } },
                "unreadable" => x with { Conditions = c with { Controls = null } },
                "rain" => x with { Conditions = c with { Rain = .3 } },
                "fuel" => x with { Conditions = c with { FuelLiters = 70 } },
                "tire" => x with { Conditions = c with { FrontCompound = "Soft" } },
                "vehicle" => x with { Vehicle = "Different car" },
                "track" => x with { Track = "Different layout" },
                "length" => x with { Conditions = c with { LengthMeters = 5800 } },
                "unknown" => x with { Vehicle = "Unknown vehicle" },
                "session" when i == 1 => x with { SessionId = Guid.NewGuid() },
                "stint" when i == 1 => x with { Conditions = c with { Lap = x.Lap with { Stint = 4 } } },
                "pace" when i == 1 => x with { Conditions = c with { Lap = x.Lap with { LapTimeSeconds = 105 } } },
                "multiple" => x with { Conditions = c with { BrakeBiasRear = .48 } },
                _ => x
            };
        }
        var result = SetupTrialResult.Compare(a, b);
        Assert.False(result.Comparable);
        Assert.NotEmpty(result.Status);
        Assert.Empty(result.Metrics);
        if (cause == "multiple")
        {
            Assert.Contains("ABS", result.Controls);
            Assert.Contains("偏置", result.Controls);
        }
    }

    [Fact]
    public void ReadUsesElapsedTimeAndMatchingPedalSpeedAndOverlapThresholds()
    {
        var session = SetupDiagnosisTests.Drive(s => s.LapDistanceMeters is >= 300 and < 400 ? s with
        {
            Throttle = .65,
            Brake = s.LapDistanceMeters is >= 325 and < 350 ? .05 : 0,
            SpeedMetersPerSecond = s.LapDistanceMeters is >= 350 and < 375 ? 5 : 25,
            TcActive = s.LapDistanceMeters < 375
        } : s, denseDuringActivation: true);
        session = session with { Metadata = session.Metadata with { DataSource = TelemetryDataSource.LmuSharedMemory } };
        var profile = EvidenceRecommendationEngine.InspectLap(session, session.Laps[0]);
        var trial = SetupTrialLap.Read(session, profile);
        Assert.Equal(2, trial.BrakeSeconds!.Value, 6);
        Assert.Equal(1.2, trial.AbsSeconds!.Value, 6);
        Assert.Equal(2, trial.ThrottleSeconds!.Value, 6);
        Assert.Equal(1, trial.TcSeconds!.Value, 6);
        Assert.Null(SetupTrialLap.Read(session with { Metadata = session.Metadata with
            { DataSource = TelemetryDataSource.LmuNativeDuckDb } }, profile).TcSeconds);
        var empty = SetupTrialLap.Read(session with { Samples = [] }, profile);
        Assert.Null(empty.AbsSeconds);
        Assert.False(empty.Conditions.Eligible);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DisabledOrStuckAidIsMissingRatherThanZeroSeconds(bool stuck)
    {
        var session = SetupDiagnosisTests.Drive(s => stuck ? s with { AbsActive = true }
            : s with { Controls = s.Controls with { Abs = 0 } });
        session = session with { Metadata = session.Metadata with { DataSource = TelemetryDataSource.LmuSharedMemory } };
        var trial = SetupTrialLap.Read(session, EvidenceRecommendationEngine.InspectLap(session, session.Laps[0]));
        Assert.Null(trial.AbsSeconds);
        Assert.Equal(2, trial.BrakeSeconds!.Value, 6);
    }

    [Fact]
    public void IdenticalVenueNamesDoNotHideDistinctExplicitLayouts()
    {
        var data = SetupDiagnosisTests.Drive();
        var screening = new EvidenceRecommendationEngine().Diagnose(data).Screening;
        SetupTrialLap[] Read(string layout)
        {
            var record = data with { Metadata = data.Metadata with { TrackLayout = layout } };
            return screening.Select(l => SetupTrialLap.Read(record, l)).ToArray();
        }
        var result = SetupTrialResult.Compare(Read("GP"), Read("Short"));
        Assert.False(result.Comparable);
        Assert.Contains("布局", result.Status);
    }

    [Theory]
    [InlineData("ABS")]
    [InlineData("TC")]
    public void LockedTargetStillMeasuresTheSameWindowAfterInterventionDisappears(string signal)
    {
        TelemetrySample Phase(TelemetrySample s) => signal == "ABS" ? s : s with
            { Throttle = .8, Brake = 0, TcActive = s.AbsActive, AbsActive = false };
        var a = Live(false, Phase);
        var b = Live(true, s => Phase(s) with { AbsActive = false, TcActive = false, SpeedMetersPerSecond = 24 });
        var engine = new EvidenceRecommendationEngine();
        var target = Assert.Single(engine.Diagnose(a).Findings);
        Assert.Empty(engine.Diagnose(b).Findings);
        var baseline = Read(a, [target]);
        var result = SetupTrialResult.Compare(baseline, Read(b, [target, target]));
        Assert.True(result.Comparable, result.Status);
        TrialMetric Metric(string name) => Assert.Single(result.Metrics,
            m => m.Label == $"200–250 m · {signal} {name}");
        Assert.Equal(2, Metric("区间用时").Baseline, 6);
        Assert.Equal(1.2, Metric("介入时长").Baseline, 6);
        Assert.Equal(0, Metric("介入时长").Test);
        Assert.Equal(-60, Metric("介入占比").Change, 6);
        Assert.Equal(-3.6, Metric("出口车速").Change, 6);
        if (signal == "ABS")
        {
            Assert.Equal(90, Metric("最低车速").Baseline, 6);
            Assert.Equal(65, Metric("制动均值").Baseline, 6);
        }
        else Assert.Equal(80, Metric("油门均值").Baseline, 6);
        Assert.DoesNotContain(SetupTrialResult.Compare(baseline, Read(b, [])).Metrics,
            m => m.Label.Contains(" m · "));
    }

    [Theory]
    [InlineData("missing packets")]
    [InlineData("invalid position")]
    [InlineData("disabled")]
    [InlineData("different window")]
    public void OneUnreliableOrUnmatchedWindowCannotEnterTheComparison(string cause)
    {
        var a = Live(false, s => s);
        var target = Assert.Single(new EvidenceRecommendationEngine().Diagnose(a).Findings);
        var b = Live(true, s => cause switch
        {
            "invalid position" when s.LapNumber == 2 && s.LapDistanceMeters == 225 =>
                s with { Quality = s.Quality with { IsLapDistanceValid = false } },
            "disabled" => s with { Controls = s.Controls with { Abs = 0 } },
            _ => s
        });
        if (cause == "missing packets")
            b = b with { Samples = b.Samples.Where(s => s.LapNumber != 2 || s.LapDistanceMeters is < 219 or > 231).ToArray() };
        var other = cause == "different window" ? target with { StartMeters = 175, EndMeters = 225 } : target;
        var result = SetupTrialResult.Compare(Read(a, [target]), Read(b, [other]));
        Assert.True(result.Comparable, result.Status);
        Assert.DoesNotContain(result.Metrics, m => m.Label.Contains(" m · "));
    }

    [Fact]
    public void TireWindowMatchesTheMeasuredWheelAndKeepsItsPressureAndTreadZones()
    {
        WheelSample Tire(double center, double pressure) => WheelSample.Empty with
        {
            PressureKpa = pressure, SurfaceLeftCelsius = 78, SurfaceCenterCelsius = center, SurfaceRightCelsius = 82
        };
        TelemetrySample Wheels(TelemetrySample s, WheelSample front) => s with
        {
            Brake = 0, AbsActive = false, Wheels = [front, Tire(80, 173), Tire(80, 173), Tire(80, 173)]
        };
        var a = Live(false, s => Wheels(s, Tire(85, 175)));
        var b = Live(true, s => Wheels(s, Tire(80, 172)));
        var engine = new EvidenceRecommendationEngine();
        var target = Assert.Single(engine.Diagnose(a).Findings);
        Assert.Equal(0, target.WheelIndex);
        Assert.Empty(engine.Diagnose(b).Findings);
        var baseline = Read(a, [target]);
        var result = SetupTrialResult.Compare(baseline, Read(b, [target]));
        Assert.True(result.Comparable, result.Status);
        TrialMetric Metric(string name) => Assert.Single(result.Metrics,
            m => m.Label.EndsWith($" · 左前 {name}", StringComparison.Ordinal));
        Assert.Equal(-3, Metric("胎压").Change, 6);
        Assert.Equal(-5, Metric("中部相对两肩温差").Change, 6);
        Assert.Equal(78, Metric("左肩温度").Test, 6);
        Assert.Equal(80, Metric("中部温度").Test, 6);
        Assert.Equal(82, Metric("右肩温度").Test, 6);
        var other = SetupTrialResult.Compare(baseline, Read(b, [target with { WheelIndex = 1 }]));
        Assert.DoesNotContain(other.Metrics, m => m.Label.Contains(" m · "));
        var missing = Live(true, s => Wheels(s, WheelSample.Empty));
        Assert.DoesNotContain(SetupTrialResult.Compare(baseline, Read(missing, [target])).Metrics,
            m => m.Label.Contains(" m · "));
    }

    private static TelemetrySession Live(bool test, Func<TelemetrySample, TelemetrySample> edit)
    {
        var session = SetupDiagnosisTests.Drive(s => edit(s) with
            { CapturedAtUtc = s.CapturedAtUtc.AddDays(test ? 2 : 1) }, denseDuringActivation: test);
        return session with { Metadata = session.Metadata with { DataSource = TelemetryDataSource.LmuSharedMemory } };
    }

    private static SetupTrialLap[] Read(TelemetrySession data, IReadOnlyList<SetupFinding> targets) =>
        data.Laps.Select(l => SetupTrialLap.Read(data, EvidenceRecommendationEngine.InspectLap(data, l), targets)).ToArray();

    private static SetupTrialLap[] Run(bool test, params double[] times)
    {
        var id = Guid.NewGuid();
        var stamp = DateTimeOffset.UnixEpoch.AddDays(test ? 2 : 1);
        return times.Select((time, i) =>
        {
            var lap = new LapRecord(1, i + 1, i * 110, i * 110 + time, time, true, true, 2000)
            {
                Stint = test ? 1 : 2,
                Timing = new(TimingSource.SharedMemory, i * 110, 35, 25, time - 60, 5500)
            };
            var conditions = new SetupLapConditions(lap, "", 50, 30, 0, 0, "Medium", "Medium",
                new(5, 4, 3, test ? (byte)7 : (byte)5, 0, 0, 0, 0), .5) { LengthMeters = 5500 };
            return new SetupTrialLap(id, "WEC GP", "LMGT3", conditions, stamp.AddSeconds(i * 110), 2.5, 1.2)
                { BrakeSeconds = 20, ThrottleSeconds = 60 };
        }).ToArray();
    }
}
