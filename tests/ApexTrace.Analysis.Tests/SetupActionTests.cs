using ApexTrace.Core;
using static ApexTrace.Analysis.SetupParameter;

namespace ApexTrace.Analysis.Tests;

public sealed class SetupActionTests
{
    private readonly EvidenceRecommendationEngine _engine = new();
    private static SetupGarage Open(TelemetrySession s, params SetupRange[] ranges) =>
        new(s.Metadata.SessionId, s.Metadata.VehicleName, false, ranges);

    private static readonly WheelSample Baseline = WheelSample.Empty with
    {
        SurfaceLeftCelsius = 80, SurfaceCenterCelsius = 81, SurfaceRightCelsius = 82,
        PressureKpa = 173, CarcassTemperatureCelsius = 79, WearFraction = .95,
        RideHeightMeters = .05, SuspensionDeflectionMeters = .04, SuspensionForceNewtons = 3500,
        LateralPatchVelocity = .5, LongitudinalPatchVelocity = .25
    };

    private static TelemetrySession Live(Func<TelemetrySample, TelemetrySample> edit, bool second = false,
        int laps = 3, bool dense = false)
    {
        var s = SetupDiagnosisTests.Drive(x => edit(x with
        {
            Brake = 0, Steering = 0, AbsActive = false, Wheels = [Baseline, Baseline, Baseline, Baseline],
            CapturedAtUtc = x.CapturedAtUtc.AddDays(second ? 2 : 1)
        }), laps, dense);
        return s with { Metadata = s.Metadata with { DataSource = TelemetryDataSource.LmuSharedMemory } };
    }

    private static SetupTrialLap[] Trial(TelemetrySession s, IReadOnlyList<SetupFinding> targets) =>
        s.Laps.Select(l => SetupTrialLap.Read(s, EvidenceRecommendationEngine.InspectLap(s, l), targets)).ToArray();

    [Fact]
    public void PressureNeedsAConfirmedTargetMatchingWheelDirectionAndStableHotReadings()
    {
        var s = Live(x => x with
        {
            Wheels = [Baseline with { PressureKpa = 180 }, Baseline, Baseline, Baseline with { PressureKpa = 165 }]
        });
        var range = new SetupRange(ColdPressureFL, true, true, 170, 175);
        var controlled = Open(s, range, new(ColdPressureRR, false, true, 170, 175));
        var diagnosis = _engine.Diagnose(s, controlled);
        var front = Assert.Single(diagnosis.Findings, f => f.Parameter == ColdPressureFL);
        Assert.False(front.Increase);
        Assert.Equal(0, front.WheelIndex);
        Assert.Contains("降低", front.Experiment);
        Assert.Contains("180", string.Join(" ", front.Evidence));
        Assert.True(Assert.Single(diagnosis.Findings, f => f.Parameter == ColdPressureRR).Increase);
        Assert.All(diagnosis.Recommendations, x =>
        {
            Assert.Equal("Setup", x.Type);
            Assert.Null(x.EstimatedGainMinSeconds);
            Assert.Null(x.SuggestedValue);
        });
        foreach (var missing in new SetupGarage?[]
        {
            null, controlled with { FixedSetup = true }, controlled with { Vehicle = "Other" },
            controlled with { SessionId = Guid.NewGuid() }, Open(s, range with { CanDecrease = false }),
            Open(s, range with { TargetMinKpa = null }), Open(s, range with { TargetMinKpa = 190 }),
            Open(s, range with { TargetMaxKpa = double.NaN }), Open(s, range with { TargetMaxKpa = 182 })
        })
            Assert.DoesNotContain(_engine.Diagnose(s, missing).Findings, x => x.Actionable);
        var warming = Live(x => x with
        {
            Wheels = [Baseline with { PressureKpa = 180 + .015 * x.LapDistanceMeters }, Baseline, Baseline, Baseline]
        });
        Assert.DoesNotContain(_engine.Diagnose(warming, Open(warming, range)).Findings, x => x.Actionable);
        var cold = Live(x => x with
        {
            Wheels = [Baseline with { PressureKpa = 180, CarcassTemperatureCelsius = 24 }, Baseline, Baseline, Baseline]
        });
        Assert.Empty(_engine.Diagnose(cold, Open(cold, range)).Findings);
    }

    [Fact]
    public void SymmetricPressureRequiresEvidenceAndAnOpenDirectionOnBothSides()
    {
        var s = Live(x => x with
            { Wheels = [Baseline with { PressureKpa = 180 }, Baseline with { PressureKpa = 179 }, Baseline, Baseline] });
        s = s with { Metadata = s.Metadata with { SetupJson = """{"symmetric":true}""" } };
        var left = new SetupRange(ColdPressureFL, true, false, 170, 175);
        var right = left with { Parameter = ColdPressureFR };
        Assert.Empty(_engine.Diagnose(s, Open(s, left)).Findings);
        Assert.Empty(_engine.Diagnose(s, Open(s, left, right with { TargetMaxKpa = 185 })).Findings);
        var finding = Assert.Single(_engine.Diagnose(s, Open(s, left, right)).Findings);
        Assert.True(finding.Paired && finding.Actionable);
        Assert.Contains("前轴两轮", finding.Experiment);
        Assert.Contains(finding.Evidence, x => x.Contains("右前"));
        var b = Live(x => x, true);
        var comparison = SetupTrialResult.Compare(Trial(s, [finding]), Trial(b, [finding]));
        Assert.True(comparison.Comparable, comparison.Status);
        Assert.Contains(comparison.Metrics, m => m.Label.Contains("左前 热压") && Math.Abs(m.Change + 7) < .001);
        Assert.Contains(comparison.Metrics, m => m.Label.Contains("右前 热压") && Math.Abs(m.Change + 6) < .001);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InterventionsNeedMeasuredLongitudinalSlipBeforeChangingAssistance(bool abs)
    {
        TelemetrySession Run(double patch) => Live(x =>
        {
            bool active = x.LapDistanceMeters is >= 210 and < 240;
            return x with
            {
                Brake = abs && x.LapDistanceMeters is >= 200 and < 250 ? .5 : 0, Throttle = abs ? 0 : .8,
                AbsActive = abs && active, TcActive = !abs && active,
                Wheels = [Baseline, Baseline, Baseline, Baseline with { LongitudinalPatchVelocity = active ? patch : .3 }]
            };
        });
        var parameter = abs ? Abs : TractionControl;
        var permission = new SetupRange(parameter, true, true);
        var s = Run(5);
        var missing = Run(.5);
        foreach (var diagnosis in new[]
        {
            _engine.Diagnose(s), _engine.Diagnose(s, Open(s, permission with { CanIncrease = false })),
            _engine.Diagnose(missing, Open(missing, permission))
        })
        {
            var observed = Assert.Single(diagnosis.Findings);
            Assert.False(observed.Actionable);
            Assert.Contains("保持设置不变", observed.Experiment);
            Assert.Equal("Observation", Assert.Single(diagnosis.Recommendations).Type);
        }
        var available = Assert.Single(_engine.Diagnose(s, Open(s, permission)).Findings);
        Assert.Equal(parameter, available.Parameter);
        Assert.True(available.Increase);
        Assert.Contains(available.Evidence, x => x.Contains("滑速"));
    }

    private static TelemetrySample Turn(TelemetrySample s, int axis, bool weak, bool low, bool aero)
    {
        var corner = s.LapDistanceMeters is >= 200 and < 250;
        if (!corner && s.LapDistanceMeters is < 400 or > 650) return s;
        var wheels = s.Wheels.ToArray();
        for (int i = 0; i < 4; i++)
        {
            bool selected = i / 2 == axis && corner;
            var force = i % 2 != 0 ? 6000 : selected && weak ? 500 : 3300;
            wheels[i] = wheels[i] with
            {
                SuspensionForceNewtons = force,
                RideHeightMeters = selected && low ? .017 : .05,
                SuspensionDeflectionMeters = selected && low ? .063 : .04,
                LateralPatchVelocity = selected && aero ? 3.8 : .5
            };
        }
        return s with { Wheels = wheels, Steering = .17, LocalAcceleration = new(11, 0, 0),
            SpeedMetersPerSecond = corner ? 52 : 25 };
    }

    [Theory]
    [InlineData(0, FrontWing, FrontAntiRollBar, FrontRideHeight)]
    [InlineData(1, RearWing, RearAntiRollBar, RearRideHeight)]
    public void SeparateSuspensionPlatformAndAeroEvidenceSurviveTheControlRun(
        int axle, SetupParameter wing, SetupParameter roll, SetupParameter height)
    {
        var s = Live(x => Turn(x, axle, true, true, true), dense: true);
        var diagnosis = _engine.Diagnose(s, Open(s, new(wing, false, true),
            new(roll, true, false), new(height, false, true)));
        Assert.Equal(3, diagnosis.Findings.Count);
        Assert.All(diagnosis.Findings, item =>
        {
            Assert.True(item.Actionable);
            Assert.Equal(3, item.Laps.Count);
            Assert.Equal(200, item.StartMeters);
            Assert.Equal(250, item.EndMeters);
            Assert.Equal(item.Parameter != roll, item.Increase);
        });
        var blocked = _engine.Diagnose(s, Open(s, new(wing, true, false), new(roll, false, true), new(height, true, false)));
        Assert.All(blocked.Findings, item => Assert.False(item.Actionable));
        var b = Live(x => Turn(x, axle, false, false, false), second: true);
        Assert.Empty(_engine.Diagnose(b).Findings);
        var comparison = SetupTrialResult.Compare(Trial(s, diagnosis.Findings), Trial(b, diagnosis.Findings));
        Assert.True(comparison.Comparable, comparison.Status);
        Assert.Contains(comparison.Metrics, m => m.Label.Contains("动态车高") && Math.Abs(m.Change - 33) < .001);
        Assert.Contains(comparison.Metrics, m => m.Label.Contains("悬挂受力占比") && m.Change > 20);
        Assert.Contains(comparison.Metrics, m => m.Label.Contains("横向滑速差") && m.Change < -5);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("curb")]
    [InlineData("opposite")]
    [InlineData("different speed")]
    [InlineData("low sample")]
    public void AnUnreliableOrInconsistentTurnIsNotAnAdjustment(string cause)
    {
        var s = Live(x =>
        {
            var sample = Turn(x, 0, true, true, true);
            if (x.LapNumber != 2 || x.LapDistanceMeters is < 200 or >= 250) return sample;
            return cause switch
            {
                "missing" => sample with { Wheels = [WheelSample.Empty, .. sample.Wheels[1..]] },
                "curb" => sample with { Wheels = [Baseline with { SurfaceType = 5 }, .. sample.Wheels[1..]] },
                "opposite" => sample with { Steering = -.5, Wheels = [Baseline, Baseline, Baseline, Baseline] },
                "different speed" => sample with { SpeedMetersPerSecond = 28 },
                _ => sample with { Quality = sample.Quality with { IsConsistentSnapshot = false } }
            };
        });
        var result = _engine.Diagnose(s, Open(s, new(FrontAntiRollBar, true, true),
            new(FrontRideHeight, true, true), new(FrontWing, true, true)));
        Assert.DoesNotContain(result.Findings, f => f.Actionable);
    }

    [Fact]
    public void AeroNeedsAnIndependentLowerSpeedCornerOfSimilarDirectionAndLateralAcceleration()
    {
        var s = Live(x =>
        {
            var sample = Turn(x, 1, false, false, true);
            return x.LapDistanceMeters > 300 ? sample with { Steering = -.2 } : sample;
        });
        Assert.Empty(_engine.Diagnose(s, Open(s, new SetupRange(RearWing, false, true))).Findings);
    }

    [Fact]
    public void CompoundNeedsRepeatedWearAndPaceLossPlusAnExplicitLegalAlternative()
    {
        TelemetrySession Run(string compound, bool test, bool wet = false) => Live(x => x with
        {
            FrontTireCompound = compound, RearTireCompound = compound,
            Environment = x.Environment with { RainFraction = wet ? .2 : 0 },
            Wheels = Enumerable.Repeat(Baseline with { WearFraction = .99 - .0002 * x.SessionElapsedSeconds }, 4).ToArray()
        }, test, 4);
        var s = Run("Medium", false);
        var target = new SetupRange(TireCompound, false, true, Alternative: "Hard");
        Assert.Empty(_engine.Diagnose(s, Open(s, target)).Findings);
        TelemetrySession Loss(TelemetrySession session) => session with
            { Laps = session.Laps.Select((l, i) => l with { LapTimeSeconds = 40 + i * .12 }).ToArray() };
        s = Loss(s);
        Assert.False(Assert.Single(_engine.Diagnose(s).Findings).Actionable);
        foreach (string name in new[] { "Medium", "  med ", "M", "中性胎", "Medium slick", "Mittel", "N/A", "n.a.",
                     "Medium (M)", "中性胎（Medium）", "not applicable",
                     "未知", "Wet", "半雨胎", "Soft", " " })
            Assert.False(Assert.Single(_engine.Diagnose(s, Open(s, target with { Alternative = name })).Findings).Actionable);
        var wet = Loss(Run("Wet", false, true));
        Assert.Empty(_engine.Diagnose(wet, Open(wet, target)).Findings);
        var finding = Assert.Single(_engine.Diagnose(s, Open(s, target)).Findings);
        Assert.Equal(TireCompound, finding.Parameter);
        var control = Trial(Run("Hard", true), [finding]);
        Assert.False(SetupTrialResult.Compare(Trial(s, []), control).Comparable);
        var result = SetupTrialResult.Compare(Trial(s, [finding]), control);
        Assert.True(result.Comparable, result.Status);
        Assert.Contains("Medium → Hard", result.Controls);
        Assert.Contains(result.Metrics, m => m.Label == "末圈相对首圈" && Math.Abs(m.Change + .36) < .001);
        Assert.False(SetupTrialResult.Compare(Trial(s, [finding]), Trial(Run("Soft", true), [finding])).Comparable);
    }

    [Fact]
    public void DifferentScoringVehiclesCannotProduceARepeatedSetupSignal()
    {
        var session = Live(x => Turn(x, 0, true, true, true) with
        {
            Scoring = new(x.LapNumber, x.SessionElapsedSeconds, (x.LapNumber - 1) * 40, 1000, false, 2, null, null, null)
        });
        var diagnosis = _engine.Diagnose(session, Open(session, new SetupRange(FrontWing, true, true)));
        Assert.Empty(diagnosis.Findings);
        Assert.Contains("计分车辆变化", diagnosis.NextStep);
    }
}
