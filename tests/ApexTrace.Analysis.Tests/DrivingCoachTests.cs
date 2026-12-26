using ApexTrace.Core;

namespace ApexTrace.Analysis.Tests;

public sealed class DrivingCoachTests
{
    [Fact]
    public void TwoSourcesAndThreeRepeatsRankRealBrakeAndThrottlePracticeByCornerLoss()
    {
        var session = Record([(0, 0), (0, 0), (9, 7), (10, 8), (11, 9)]);
        var plan = Analyze(session);
        Assert.Equal(CoachLevel.Repeated, plan.Level);
        Assert.Equal(5, plan.PracticeLaps.Count);
        Assert.Equal(2, plan.Cards.Count);
        var exit = plan.Cards[0];
        var braking = plan.Cards[1];
        Assert.True(exit.LossSeconds > braking.LossSeconds);
        Assert.Equal("出弯", exit.Phase);
        Assert.Contains("补油起点晚", exit.Metric);
        Assert.Contains(8d.ToString("F1") + " m", exit.Metric);
        Assert.Contains("制动起点早", braking.Metric);
        Assert.Contains(10d.ToString("F1") + " m", braking.Metric);
        Assert.True(exit.StraightDeltaSeconds > 0);
        foreach (var card in plan.Cards)
        {
            Assert.Equal(CoachLevel.Repeated, card.Level);
            Assert.Equal(4, card.CurrentLap.LapNumber);
            Assert.Equal(new[] { 3, 4, 5 }, card.EvidenceLaps.Select(l => l.LapNumber));
            Assert.Equal(new[] { 1, 2 }, card.ReferenceLaps.Select(l => l.LapNumber).Order());
            Assert.Contains(card.ReferenceLap, card.ReferenceLaps);
            Assert.Empty(card.EvidenceLaps.Intersect(card.ReferenceLaps));
            Assert.InRange(card.FocusMeters, card.StartMeters, card.EndMeters);
            Assert.Contains(card.Evidence, text => text.Contains("km/h"));
            Assert.Contains(card.Evidence, text => text.Contains("弯中") && text.Contains("出弯"));
            Assert.Contains("3", card.Validation);
            // Straight time must not leak into the observed corner loss.
            double Time(LapRecord lap)
            {
                var s = SessionAnalysisEngine.AlignLap(session, lap);
                return s.TimeAt(card.EndMeters) - s.TimeAt(card.StartMeters);
            }
            Assert.Equal(card.EvidenceLaps.Select(Time).Order().ElementAt(1) - Time(card.ReferenceLap),
                card.LossSeconds, 6);
        }
    }

    [Fact]
    public void IsolatedBestOrWorstCannotDefinePractice()
    {
        var single = Analyze(Record([(0, 0), (0, 20), (0, 20), (0, 20)]));
        Assert.NotEqual(CoachLevel.Repeated, single.Level);
        var other = Analyze(Record([(0, 0), (0, 20), (0, 20), (0, 28), (0, 29), (0, 50)]));
        var card = Assert.Single(other.Cards);
        Assert.Equal(CoachLevel.Repeated, card.Level);
        Assert.Equal(new[] { 2, 3 }, card.ReferenceLaps.Select(l => l.LapNumber).Order());
        Assert.Equal(new[] { 4, 5 }, card.EvidenceLaps.Select(l => l.LapNumber));
    }

    [Theory]
    [InlineData("weather")]
    [InlineData("fuel")]
    [InlineData("stint")]
    [InlineData("setting")]
    [InlineData("changed")]
    [InlineData("invalid")]
    [InlineData("pit")]
    [InlineData("gap")]
    [InlineData("position")]
    public void ACompromisedFourthLapCannotSupportRepeatedAdvice(string cause)
    {
        var session = Record([(0, 0), (0, 0), (0, 8), (0, 8)], s =>
        {
            if (s.LapNumber != 4) return s;
            return cause switch
            {
                "weather" => s with { Environment = s.Environment with { TrackTemperatureCelsius = 40 } },
                "fuel" => s with { FuelLiters = 85 },
                "changed" when s.LapDistanceMeters > 950 => s with { Controls = s.Controls with { Abs = 8 } },
                "setting" => s with { Controls = s.Controls with { TractionControl = 2 } },
                "position" when s.LapDistanceMeters == 1250 =>
                    s with { Quality = s.Quality with { IsLapDistanceValid = false } },
                _ => s
            };
        });
        var laps = session.Laps.ToArray();
        laps[3] = cause switch
        {
            "stint" => laps[3] with { Stint = 2 },
            "invalid" => laps[3] with { IsValid = false },
            "pit" => laps[3] with { Timing = laps[3].Timing! with { InPits = true } },
            _ => laps[3]
        };
        session = session with { Laps = laps };
        if (cause == "gap")
            session = session with { Samples = session.Samples.Where(s =>
                s.LapNumber != 4 || s.LapDistanceMeters is < 1330 or > 1340).ToArray() };
        Assert.NotEqual(CoachLevel.Repeated, Analyze(session).Level);
    }

    [Fact]
    public void AFollowingStraightGapHidesOnlyTheSeparateStraightDelta()
    {
        var data = Record([(0, 0), (0, 0), (0, 8), (0, 8)]);
        var missing = data.Samples.Where(s => s.LapNumber != 4 || s.LapDistanceMeters is < 1500 or > 1515).ToArray();
        var result = Analyze(data with { Samples = missing });
        var card = Assert.Single(result.Cards);
        Assert.Equal(CoachLevel.Repeated, card.Level);
        Assert.Null(card.StraightDeltaSeconds);
        Assert.DoesNotContain(card.Evidence, item => item.Contains("后续直道"));
    }

    [Fact]
    public void TwoLapsWithASettingChangeRemainAnExplicitObservation()
    {
        var session = Record([(0, 0), (0, 8)], s => s.LapNumber == 2 && s.LapDistanceMeters > 700
            ? s with { Controls = s.Controls with { TractionControl = 7 } } : s);
        var plan = Analyze(session);
        Assert.Equal(CoachLevel.Observation, plan.Level);
        Assert.Contains("TC", plan.NextStep);
        var card = Assert.Single(plan.Cards);
        Assert.Equal(CoachLevel.Observation, card.Level);
        Assert.Single(card.EvidenceLaps);
        Assert.Single(card.ReferenceLaps);
        Assert.Contains(card.Evidence, s => s.Contains("圈内 TC 设置变化"));
        Assert.DoesNotContain("尝试", card.Practice);
    }

    [Fact]
    public void NoisyPedalSpikesAtIdenticalPaceAndAnUnusablePairProduceNoExercise()
    {
        var data = Record([(0, 0), (0, 0), (0, 0), (0, 0)], s => s.LapDistanceMeters == 265
            ? s with { Brake = 1 } : s);
        Assert.Empty(Analyze(data).Cards);
        var firstOnly = data with { Laps = [data.Laps[0]] };
        var result = Analyze(firstOnly);
        Assert.Equal(CoachLevel.Insufficient, result.Level);
        Assert.Contains("4", result.NextStep);
        Assert.Empty(result.PracticeLaps);
        Assert.Empty(result.Cards);
    }

    private static CoachPlan Analyze(TelemetrySession session)
    {
        var engine = new SessionAnalysisEngine();
        var diagnosis = new EvidenceRecommendationEngine().Diagnose(session);
        var comparison = engine.Compare(session, session.Laps[^1], session.Laps[0]);
        return DrivingCoach.Analyze(session, diagnosis, comparison, engine.AnalyzeCorners(session, comparison));
    }

    // Synthetic circuit with two fixed steering windows. Time follows speed
    // at each metre. The first brake point and second sustained throttle
    // application can be displaced independently, with a short exit carry.
    private static TelemetrySession Record((int EarlyBrake, int LateThrottle)[] actions,
        Func<TelemetrySample, TelemetrySample>? edit = null)
    {
        var samples = new List<TelemetrySample>();
        var laps = new List<LapRecord>();
        double clock = 0;
        for (int i = 0; i < actions.Length; i++)
        {
            var start = clock;
            var index = samples.Count;
            for (int d = 0; d <= 2000; d++)
            {
                int brake = d < 1000 ? 300 - actions[i].EarlyBrake : 1160;
                int low = d < 1000 ? 460 : 1300;
                int gas = d < 1000 ? 465 : 1305 + actions[i].LateThrottle;
                double speed = d < brake ? 40 : d <= low ? 40 - 20d * (d - brake) / (low - brake)
                    : 20 + 20 * Math.Clamp((d - gas) / 180d, 0, 1);
                var pedal = d < brake ? 1 : d < gas ? 0 : Math.Min(1, .06 * (d - gas + 1));
                var load = d >= brake && d < low - 10 ? Math.Min(.7, .1 * (d - brake + 1)) : 0;
                var steering = d is >= 380 and <= 520 or >= 1220 and <= 1380 ? .20 : 0;
                var sample = new TelemetrySample(1, samples.Count, DateTimeOffset.UnixEpoch.AddSeconds(clock),
                    clock, i + 1, d, new(d, 0, 0), Orientation3D.Identity, default, default, speed, 3, 5000,
                    pedal, load, steering, 0, 50, .5, false, false, new(4, 4, 4, 4, 0, 0, 0, 0),
                    [WheelSample.Empty, WheelSample.Empty, WheelSample.Empty, WheelSample.Empty],
                    new(20, 30, 0, 0, default, 1), new(true, true, true, true, samples.Count, 0, 0), 0, "Medium", "Medium");
                samples.Add(edit?.Invoke(sample) ?? sample);
                if (d != 2000) clock += 1 / speed;
            }
            laps.Add(new(1, i + 1, start, clock, clock - start, true, true, samples.Count - index)
            {
                Timing = new(TimingSource.SharedMemory, start, null, null, null, 2000)
            });
        }
        var metadata = new SessionMetadata(1, Guid.NewGuid(), "Circuit", "", "GT", "GT", "P", DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddSeconds(clock), TelemetryDataSource.DesignTimeSimulation, "", null, null,
            true, "", null);
        return new(1, metadata, samples, laps,
            new(1, "Circuit", "", TrackGeometrySource.RuntimeReconstruction, null, "", [], ""), [], []);
    }
}
