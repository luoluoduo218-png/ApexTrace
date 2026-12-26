using ApexTrace.Core;

namespace ApexTrace.Analysis.Tests;

public sealed class SetupDiagnosisTests
{
    private static readonly EvidenceRecommendationEngine Engine = new();

    [Fact]
    public void DurationNotFrameCountDeterminesAbsRateAndFocus()
    {
        var fixedRate = Engine.Diagnose(Drive());
        var variable = Engine.Diagnose(Drive(denseDuringActivation: true));
        var fixedHit = Assert.Single(fixedRate.Findings);
        var hit = Assert.Single(variable.Findings);
        Assert.Equal("ABS", hit.Signal);
        Assert.Equal(fixedHit.Metric, hit.Metric);
        Assert.Contains(60d.ToString("F1") + "%", hit.Metric);
        Assert.Equal(200, hit.StartMeters);
        Assert.Equal(250, hit.EndMeters);
        Assert.Equal(225, hit.FocusMeters!.Value, 5);
        Assert.Equal(new[] { 1, 2, 3 }, hit.Laps.Select(l => l.LapNumber));
        Assert.Equal(40, variable.MedianLapSeconds);
        Assert.Equal(0, variable.SpreadSeconds);
        var item = Assert.Single(variable.Recommendations);
        Assert.Null(item.Confidence);
        Assert.Null(item.EstimatedGainMinSeconds);
        Assert.Null(item.EstimatedGainMaxSeconds);
        Assert.Null(item.SuggestedValue);
        Assert.Contains(hit.Risk, item.ValidationSteps);
        Assert.Contains(hit.Rollback, item.ValidationSteps);
        Assert.Contains("3", hit.Validation);
    }

    [Fact]
    public void DistinctLocationsAndSparseActivationDoNotBecomeARepeatedEvent()
    {
        var session = Drive(sample => sample with
        {
            AbsActive = Math.Abs(sample.LapDistanceMeters - 100 * sample.LapNumber) < 10,
            Brake = .5
        });
        Assert.Empty(Engine.Analyze(session));
        var sparse = Drive(sample => sample with { AbsActive = sample.LapDistanceMeters == 225 });
        Assert.Empty(Engine.Analyze(sparse));
    }

    [Fact]
    public void MissingOrInconsistentPacketsInsideEventPreventAttribution()
    {
        var session = Drive(sample => sample.LapNumber == 3 && sample.LapDistanceMeters == 225
            ? sample with { Quality = sample.Quality with { IsConsistentSnapshot = false } } : sample);
        Assert.Empty(Engine.Analyze(session));
        session = Drive();
        var missing = session.Samples.Where(x => x.LapNumber != 2 || x.LapDistanceMeters is < 219 or > 232).ToArray();
        Assert.Empty(Engine.Analyze(session with { Samples = missing }));
    }

    [Fact]
    public void ConsistentTcMeasuredDuringAccelerationAndVariablePedalsFavorPractice()
    {
        var data = Drive(s => s with
        {
            Brake = 0, Throttle = s.LapNumber == 1 ? .7 : 1,
            TcActive = s.AbsActive, AbsActive = false
        });
        var hit = Assert.Single(Engine.Diagnose(data).Findings);
        Assert.Equal("TC", hit.Signal);
        Assert.Contains("统一", hit.Experiment);
        Assert.Contains("设置不变", hit.Experiment);
        Assert.Empty(Engine.Analyze(Drive(s => s with { Throttle = .2, TcActive = true, AbsActive = false })));
    }

    [Fact]
    public void RepeatedTreadContrastIsPerWheelAndRequiresAMatchedAxleReading()
    {
        WheelSample Tire(double bias) => WheelSample.Empty with
        {
            PressureKpa = 174, SurfaceCenterCelsius = 80 + bias, SurfaceLeftCelsius = 78, SurfaceRightCelsius = 82
        };
        var data = Drive(s => s with { Brake = 0, AbsActive = false, Wheels = [Tire(5), Tire(1), Tire(2), Tire(2)] });
        var hit = Assert.Single(Engine.Diagnose(data).Findings);
        Assert.Equal("轮胎", hit.Signal);
        Assert.Contains("左前", hit.Title);
        Assert.Contains("5", hit.Metric);
        Assert.Contains("目标未知", hit.Experiment);
        var common = Drive(s => s with { Brake = 0, AbsActive = false, Wheels = [Tire(5), Tire(5), Tire(5), Tire(5)] });
        Assert.Empty(Engine.Analyze(common));
        var missing = Drive(s => s with { Brake = 0, AbsActive = false, Wheels = [Tire(5), WheelSample.Empty, Tire(2), Tire(2)] });
        Assert.Empty(Engine.Analyze(missing));
    }

    [Theory]
    [InlineData("stint")]
    [InlineData("pits")]
    [InlineData("unscored")]
    [InlineData("invalid")]
    [InlineData("conflict")]
    [InlineData("pace")]
    [InlineData("duplicate")]
    public void IndependentValidLapsAreRequired(string cause)
    {
        var data = Drive();
        var last = data.Laps[^1];
        var altered = cause switch
        {
            "stint" => last with { Stint = 2 },
            "pits" => last with { Timing = last.Timing! with { InPits = true } },
            "unscored" => last with { Timing = last.Timing! with { Unscored = true } },
            "invalid" => last with { IsValid = false },
            "conflict" => last with { Timing = last.Timing! with { ConflictingResultSeconds = 20 } },
            "pace" => last with { LapTimeSeconds = 43 },
            _ => data.Laps[1]
        };
        var result = Engine.Diagnose(data with { Laps = [data.Laps[0], data.Laps[1], altered] });
        Assert.Empty(result.Findings);
        Assert.InRange(result.ComparableLaps.Count, 0, 2);
    }

    [Theory]
    [InlineData("fuel")]
    [InlineData("control")]
    [InlineData("compound")]
    [InlineData("unavailable")]
    [InlineData("weather")]
    [InlineData("wet")]
    [InlineData("temp")]
    [InlineData("bias")]
    [InlineData("player")]
    [InlineData("in-lap change")]
    [InlineData("in-lap TC")]
    public void ConditionsAndCaptureIntegrityAreCheckedBeforeAnyAdvice(string cause)
    {
        var data = Drive(s => s.LapNumber != 2 ? s : cause switch
        {
            "fuel" => s with { FuelLiters = 86 },
            "control" => s with { Controls = s.Controls with { Abs = 8 } },
            "compound" => s with { RearTireCompound = "Wet" },
            "unavailable" => s with { FrontTireCompound = "" },
            "weather" => s with { Environment = s.Environment with { RainFraction = -1 } },
            "wet" => s with { Environment = s.Environment with { PathWetnessFraction = .3 } },
            "temp" => s with { Environment = s.Environment with { TrackTemperatureCelsius = 38 } },
            "bias" => s with { BrakeBiasRear = .48 },
            "player" => s with { Quality = s.Quality with { IsPlayerResolved = false } },
            "in-lap TC" => s with { Controls = s.Controls with { TractionControl = s.LapDistanceMeters < 500 ? (byte)7 : (byte)3 } },
            _ => s with { Controls = s.Controls with { Abs = s.LapDistanceMeters < 500 ? (byte)4 : (byte)6 } }
        });
        var result = Engine.Diagnose(data);
        Assert.Empty(result.Findings);
        Assert.NotEmpty(EvidenceRecommendationEngine.CompareConditions(result.Screening));
        if (cause == "control") Assert.Empty(EvidenceRecommendationEngine.CompareConditions(result.Screening, false));
        if (cause == "unavailable") Assert.Contains("实时采集", result.NextStep);
        if (cause == "fuel") Assert.Contains("油量", result.NextStep);
        if (cause == "in-lap change") Assert.Contains("圈内 ABS 设置变化", result.NextStep);
        if (cause == "in-lap TC") Assert.Contains("圈内 TC 设置变化", result.NextStep);
    }

    [Fact]
    public void LatestCoherentRunSuppliesBothActionAndEvidenceLaps()
    {
        var session = Drive(s => s.LapNumber == 3 ? s with { FuelLiters = 25 } : s, laps: 6);
        var result = Engine.Diagnose(session);
        Assert.Equal(new[] { 4, 5, 6 }, result.ComparableLaps.Select(x => x.LapNumber));
        Assert.Equal(result.ComparableLaps, Assert.Single(result.Findings).Laps);
    }

    [Fact]
    public void CrossRunComparisonStillChecksWeatherAndControlsWhenRequested()
    {
        var baseline = Engine.Diagnose(Drive()).Screening;
        var second = baseline.Select(x => x with { Lap = x.Lap with { Stint = 2 },
            Controls = x.Controls! with { Abs = 8 } });
        var both = baseline.Concat(second).ToArray();
        Assert.NotEmpty(EvidenceRecommendationEngine.CompareConditions(both, false, false));
        Assert.Empty(EvidenceRecommendationEngine.CompareConditions(both, false, false, false));
        Assert.NotEmpty(EvidenceRecommendationEngine.CompareConditions(both, true, false, false));
        both[^1] = both[^1] with { Rain = .1 };
        Assert.NotEmpty(EvidenceRecommendationEngine.CompareConditions(both, false, false, false));
    }

    [Fact]
    public void PerWheelMidLapWearAndCarcassDifferencesAreSymmetric()
    {
        var tire = WheelSample.Empty with { WearFraction = .8, CarcassTemperatureCelsius = 75 };
        var baseline = Engine.Diagnose(Drive(s => s with { Wheels = [tire, tire, tire, tire] })).Screening;
        Assert.Empty(EvidenceRecommendationEngine.CompareConditions(baseline));
        var last = baseline[^1];
        Assert.Equal(.8, last.TireWear![1]);
        Assert.Equal(75, last.CarcassCelsius![3]);
        foreach (var other in new[]
        {
            last with { TireWear = [.8, .7, .8, .8] },
            last with { TireWear = [.8, .9, .8, .8] },
            last with { CarcassCelsius = [75, 75, 75, 92] }
        })
            Assert.NotEmpty(EvidenceRecommendationEngine.CompareConditions([baseline[0], baseline[1], other]));
    }

    [Fact]
    public void DisabledOrStuckChannelsDoNotGenerateAdvice()
    {
        Assert.Empty(Engine.Analyze(Drive(s => s with { AbsActive = true })));
        Assert.Empty(Engine.Analyze(Drive(s => s with { Controls = s.Controls with { Abs = 0 } })));
        Assert.Empty(Engine.Analyze(Drive(s => s with { Throttle = .8, Brake = 0, TcActive = true })));
    }

    internal static TelemetrySession Drive(Func<TelemetrySample, TelemetrySample>? edit = null, int laps = 3,
        bool denseDuringActivation = false)
    {
        var samples = new List<TelemetrySample>();
        var records = new List<LapRecord>();
        for (int number = 1; number <= laps; number++)
        {
            int start = (number - 1) * 40;
            int initial = samples.Count;
            for (int tick = 0; tick <= 4000;)
            {
                var distance = tick * .25;
                var time = start + tick / 100d;
                bool brake = distance is >= 200 and < 250;
                bool active = distance is >= 210 and < 240;
                var sample = new TelemetrySample(1, samples.Count, DateTimeOffset.UnixEpoch.AddSeconds(time), time,
                    number, distance, new(distance, 0, 0), Orientation3D.Identity, default, default, 25, 3, 4000, 0,
                    brake ? .65 : 0, brake ? .18 : 0, 0, 55, .5, active, false, new(4, 5, 4, 6, 0, 0, 0, 0),
                    [WheelSample.Empty, WheelSample.Empty, WheelSample.Empty, WheelSample.Empty],
                    new(20, 30, 0, 0, default, 1), new(true, true, true, true, samples.Count, 0, 0), 0, "Medium", "Medium");
                samples.Add(edit?.Invoke(sample) ?? sample);
                tick += active && denseDuringActivation ? 1 : 5;
            }
            records.Add(new(1, number, start, start + 40, 40, true, true, samples.Count - initial)
            {
                Timing = new(TimingSource.SharedMemory, start, null, null, null, 1000)
            });
        }
        var metadata = new SessionMetadata(1, Guid.NewGuid(), "Test", "", "GT", "GT", "P", DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddSeconds(laps * 40), TelemetryDataSource.DesignTimeSimulation, "", null, null,
            true, "", null);
        return new TelemetrySession(1, metadata, samples, records,
            new(1, "Test", "", TrackGeometrySource.RuntimeReconstruction, null, "", [], ""), [], []);
    }
}
