using ApexTrace.Core;

namespace ApexTrace.Analysis;

public sealed partial class EvidenceRecommendationEngine
{
    // Fixed overlapping windows avoid dropping an intervention on a bin boundary.
    // Summaries are ranked independently per signal; no overlapping durations are summed.
    private const double Window = 50;
    private const int MinimumLaps = 3;
    private static readonly string[] WheelNames = ["左前", "右前", "左后", "右后"];

    // Trial medians and the local evidence windows use the same definitions.
    // A flag stuck at true (or one reported while the aid is off) is unusable.
    internal static bool ChannelAvailable(IReadOnlyList<TelemetrySample> samples, bool abs) =>
        samples.Any(s => Clean(s) && (abs
            ? s.Controls is { Abs: > 0 } && !s.AbsActive
            : s.Controls is { TractionControl: > 0 } && !s.TcActive));

    internal static bool Braking(TelemetrySample s) => s.SpeedMetersPerSecond >= 8 && s.Brake >= .15;
    internal static bool Accelerating(TelemetrySample s) =>
        s.SpeedMetersPerSecond >= 8 && s.Throttle >= .65 && s.Brake < .05;

    private sealed class Observation(LapRecord lap)
    {
        public LapRecord Lap { get; } = lap;
        public bool Gap;
        public double Meters, Duration, TurnDuration, EntrySpeed, ExitSpeed;
        public double MinimumSpeed = double.PositiveInfinity;
        public Phase Abs = new();
        public Phase Tc = new();
        public Tire[] Tires = [new(), new(), new(), new()];
        public Motion Motion = new();
        public RunReference Reference = null!;
    }

    private sealed class Phase
    {
        public double Duration, Active, ActiveLocation, Pedal, Speed;
        public int ActiveIntervals;
        public void Add(double dt, double location, double input, double speed, bool active)
        {
            Duration += dt;
            Pedal += input * dt;
            Speed += speed * dt;
            if (!active) return;
            Active += dt;
            ActiveLocation += dt * location;
            ActiveIntervals++;
        }
    }

    private sealed class Tire
    {
        public double Duration, Left, Center, Right, Pressure, Position;
        public double Bias => Center - (Left + Right) * .5;

        public static bool Usable(WheelSample? w) =>
            w is { PressureKpa: > 0 and < 500, SurfaceCenterCelsius: > 0 and < 200,
                SurfaceLeftCelsius: > 0 and < 200, SurfaceRightCelsius: > 0 and < 200 };

        public void Add(double dt, double position, WheelSample w)
        {
            Duration += dt;
            Pressure += w.PressureKpa * dt;
            Left += w.SurfaceLeftCelsius * dt;
            Center += w.SurfaceCenterCelsius * dt;
            Right += w.SurfaceRightCelsius * dt;
            Position += position * dt;
        }
    }

    private sealed record Candidate(SetupFinding Finding, double Strength);

    private static void FindSignals(TelemetrySession session, LapRecord[] laps, List<SetupFinding> findings,
        SetupGarage? garage)
    {
        var series = laps.Select(lap => SessionAnalysisEngine.AlignLap(session, lap)).ToArray();
        double length = series.Min(s => s.Length);
        if (!double.IsFinite(length) || length is < 100 or > 100000) return;
        // Use the same guide as the comparison view so e.g. "弯组 5" is reproducible.
        var guideLap = session.Laps.Where(l => l.Stint == laps[0].Stint && UsableLap(l)).MinBy(l => l.LapTimeSeconds)!;
        int guideIndex = Array.IndexOf(laps, guideLap);
        var guide = guideIndex < 0 ? SessionAnalysisEngine.AlignLap(session, guideLap) : series[guideIndex];
        var zones = CornerZones.Detect(guide).ToArray();

        var positions = new int[laps.Length];
        var absAvailable = series.Select(s => ChannelAvailable(s.Samples, true)).ToArray();
        var tcAvailable = series.Select(s => ChannelAvailable(s.Samples, false)).ToArray();
        var references = series.Select(ReferenceFor).ToArray();
        var best = new Dictionary<string, Candidate>();
        Consider(Compound(laps, references, garage));
        for (double start = 0; start + Window <= length; start += Window / 2)
        {
            var rows = new Observation[laps.Length];
            for (int i = 0; i < laps.Length; i++)
                rows[i] = Measure(series[i], laps[i], start, ref positions[i], absAvailable[i], tcAvailable[i], references[i]);
            if (rows.Count(r => !r.Gap) < MinimumLaps) continue;
            string Scope(double focus)
            {
                int turn = Array.FindIndex(zones, z => z.Start <= focus && z.End > focus);
                string position = $"{start:F0}–{start + Window:F0} m";
                return turn < 0 ? position : $"弯组 {turn + 1} · {position}";
            }

            Consider(Intervention(rows, start, Scope, true, garage));
            Consider(Intervention(rows, start, Scope, false, garage));
            for (int wheel = 0; wheel < 4; wheel++)
            {
                Consider(Tread(rows, start, Scope, wheel));
                Consider(Pressure(rows, start, Scope, wheel, garage));
            }
            for (int axle = 0; axle < 2; axle++)
            {
                Consider(Roll(rows, start, Scope, axle, garage));
                Consider(Height(rows, start, Scope, axle, garage));
                Consider(Aero(rows, start, Scope, axle, garage));
            }
        }
        findings.AddRange(best.Values.OrderByDescending(x => x.Finding.Actionable)
            .ThenBy(x => x.Finding.Signal == "轮胎")
            .ThenByDescending(x => x.Finding.Laps.Count)
            .ThenByDescending(x => x.Strength).Select(x => x.Finding with { EvidenceSessionId = session.Metadata.SessionId }));

        void Consider(Candidate? item)
        {
            if (item == null) return;
            var signal = item.Finding.Signal + (item.Finding.Signal == "悬挂"
                ? item.Finding.WheelIndex / 2 : item.Finding.WheelIndex);
            if (!best.TryGetValue(signal, out var prior) ||
                item.Finding.Actionable && !prior.Finding.Actionable ||
                item.Finding.Actionable == prior.Finding.Actionable && (
                item.Finding.Laps.Count > prior.Finding.Laps.Count ||
                item.Finding.Laps.Count == prior.Finding.Laps.Count && item.Strength > prior.Strength))
                best[signal] = item;
        }
    }

    private static Observation Measure(LapDistanceSeries series, LapRecord lap, double start, ref int cursor,
        bool absAvailable, bool tcAvailable, RunReference? reference = null)
    {
        var p = series.Samples;
        var result = new Observation(lap) { Reference = reference! };
        while (cursor + 1 < p.Count && p[cursor + 1].LapDistanceMeters <= start) cursor++;
        var end = start + Window;
        for (int j = cursor; j + 1 < p.Count && p[j].LapDistanceMeters < end; j++)
        {
            var a = p[j]; var b = p[j + 1];
            var span = b.LapDistanceMeters - a.LapDistanceMeters;
            var dt = b.SessionElapsedSeconds - a.SessionElapsedSeconds;
            // A missing interval never counts towards a duration or as a negative observation.
            if (series.Gaps[j + 1] || dt is < 0 or > .25 || !Clean(a) || !Clean(b))
            {
                result.Gap = true;
                return result;
            }
            if (dt == 0 || span <= 0) continue;
            var from = Math.Max(a.LapDistanceMeters, start);
            var to = Math.Min(b.LapDistanceMeters, end);
            double seconds = dt * ((to - from) / span);
            var location = (from + to) * .5;
            if (seconds <= 0 || a.SpeedMetersPerSecond < 8) continue;
            double SpeedAt(double distance) => a.SpeedMetersPerSecond +
                (b.SpeedMetersPerSecond - a.SpeedMetersPerSecond) * ((distance - a.LapDistanceMeters) / span);
            var speed = SpeedAt(from);
            if (result.Meters == 0) result.EntrySpeed = speed;
            result.ExitSpeed = SpeedAt(to);
            result.MinimumSpeed = Math.Min(result.MinimumSpeed, Math.Min(speed, result.ExitSpeed));
            result.Meters += to - from;
            result.Duration += seconds;

            // The state flags are discrete telemetry. Clip the duration for
            // which a state is held to the common [start,end) metres interval.
            if (absAvailable && Braking(a))
                result.Abs.Add(seconds, location, a.Brake, a.SpeedMetersPerSecond, a.AbsActive);
            if (tcAvailable && Accelerating(a))
                result.Tc.Add(seconds, location, a.Throttle, a.SpeedMetersPerSecond, a.TcActive);
            result.Motion.Add(a, seconds);
            if (Math.Abs(a.Steering) < .08 || a.Brake > .2) continue;
            result.TurnDuration += seconds;
            if (a.Wheels is not { Length: >= 4 }) continue;
            for (int left = 0; left < 4; left += 2)
            {
                if (!Tire.Usable(a.Wheels[left]) || !Tire.Usable(a.Wheels[left + 1])
                    || a.Wheels[left].SurfaceType != 0 || a.Wheels[left + 1].SurfaceType != 0) continue;
                result.Tires[left].Add(seconds, location, a.Wheels[left]);
                result.Tires[left + 1].Add(seconds, location, a.Wheels[left + 1]);
            }
        }
        return result;
    }

    private static bool Repeated(int count, int total) => count >= MinimumLaps && count * 5 >= total * 3;

    internal static IReadOnlyDictionary<TrialWindowMetric, double> TrialWindows(LapDistanceSeries series,
        IReadOnlyList<SetupFinding> targets, bool hasAbs, bool hasTc)
    {
        var values = new Dictionary<TrialWindowMetric, double>();
        var windows = targets.Where(t => t.StartMeters >= 0 && t.EndMeters <= series.Length &&
            t.EndMeters - t.StartMeters == Window).DistinctBy(t => (t.Signal, t.WheelIndex, t.StartMeters)).ToArray();
        var rows = new Dictionary<double, Observation>();
        int cursor = 0;
        foreach (var start in windows.Select(t => t.StartMeters).Distinct().Order())
        {
            var row = Measure(series, series.Lap, start, ref cursor, hasAbs, hasTc);
            var elapsed = series.TimeAt(start + Window) - series.TimeAt(start);
            if (row.Gap || row.Meters < Window - .001 || !double.IsFinite(elapsed) ||
                elapsed <= 0 || Math.Abs(row.Duration - elapsed) > .03) continue;
            rows.Add(start, row);
        }

        // Iterate targets in A's presentation order even though samples were
        // traversed by distance. B need not have triggered the original finding.
        foreach (var target in windows)
        {
            if (!rows.TryGetValue(target.StartMeters, out var row)) continue;
            var label = target.Signal;
            void Add(string name, string unit, double value) =>
                values[new(target.Signal, target.WheelIndex, target.StartMeters, target.EndMeters,
                    $"{label} {name}", unit)] = value;

            if (target.Signal is "胎压" or "悬挂" or "车高" or "空力" && target.WheelIndex is >= 0 and < 4 and var wheel)
            {
                if (!Reliable(row)) continue;
                var m = row.Motion;
                int axle = wheel / 2;
                label = axle == 0 ? "前轴" : "后轴";
                bool Enough(TimeMean mean) => mean.Seconds >= .97 * row.Duration;
                if (target.Signal == "胎压")
                {
                    if (!Enough(m.Pressure[wheel]) || !Enough(m.Carcass[wheel])) continue;
                    void PressureAt(int i)
                    {
                        label = WheelNames[i];
                        Add("热压", "kPa", m.Pressure[i].Mean);
                        Add("胎体温度", "°C", m.Carcass[i].Mean);
                    }
                    if (target.Paired && Enough(m.Pressure[wheel ^ 1]) && Enough(m.Carcass[wheel ^ 1]))
                        PressureAt(wheel ^ 1);
                    PressureAt(wheel);
                }
                else if (target.Signal == "悬挂")
                {
                    if (!Enough(m.LeftForceShare[axle]) || m.CornerSpeed.Seconds < .8 * row.Duration) continue;
                    label = WheelNames[wheel];
                    var share = m.LeftForceShare[axle].Mean;
                    Add("悬挂受力占比", "%", 100 * ((wheel & 1) == 0 ? share : 1 - share));
                }
                else if (target.Signal == "车高")
                {
                    if (!Enough(m.Height[axle]) || !Enough(m.Deflection[axle])) continue;
                    Add("动态车高", "mm", m.Height[axle].Mean);
                    Add("悬挂压缩", "mm", m.Deflection[axle].Mean);
                }
                else
                {
                    if (m.LateralSlip.Any(x => x.Seconds < .8 * row.Duration)) continue;
                    Add("横向滑速差", "pp", 100 * (m.LateralSlip[axle].Mean - m.LateralSlip[axle ^ 1].Mean));
                    Add("侧向加速度", "g", m.CornerG.Mean);
                }
                Add("区间用时", "s", row.Duration);
                Add("出口车速", "km/h", row.ExitSpeed * 3.6);
                continue;
            }
            if (target.Signal == "轮胎" && target.WheelIndex is >= 0 and < 4 and var index)
            {
                var tire = row.Tires[index];
                if (tire.Duration < .4 || tire.Duration < .97 * row.TurnDuration) continue;
                label = WheelNames[index];
                Add("区间用时", "s", row.Duration);
                Add("出口车速", "km/h", row.ExitSpeed * 3.6);
                Add("胎压", "kPa", tire.Pressure / tire.Duration);
                Add("中部相对两肩温差", "°C", tire.Bias / tire.Duration);
                Add("左肩温度", "°C", tire.Left / tire.Duration);
                Add("中部温度", "°C", tire.Center / tire.Duration);
                Add("右肩温度", "°C", tire.Right / tire.Duration);
                continue;
            }
            if (target.Signal is not ("ABS" or "TC")) continue;
            bool abs = target.Signal == "ABS";
            var phase = abs ? row.Abs : row.Tc;
            if (phase.Duration < .25) continue;
            Add("区间用时", "s", row.Duration);
            Add("入口车速", "km/h", row.EntrySpeed * 3.6);
            if (abs) Add("最低车速", "km/h", row.MinimumSpeed * 3.6);
            Add("出口车速", "km/h", row.ExitSpeed * 3.6);
            Add(abs ? "制动时长" : "高油门时长", "s", phase.Duration);
            Add(abs ? "制动均值" : "油门均值", "%", 100 * phase.Pedal / phase.Duration);
            if (phase.ActiveIntervals == 1) continue;
            Add("介入时长", "s", phase.Active);
            Add("介入占比", "%", 100 * phase.Active / phase.Duration);
        }
        return values;
    }

    private static Candidate? Intervention(Observation[] rows, double start, Func<double, string> scope, bool abs,
        SetupGarage? garage)
    {
        Phase Channel(Observation r) => abs ? r.Abs : r.Tc;
        var eligible = rows.Where(x => !x.Gap && Channel(x).Duration >= .25).ToArray();
        var hits = eligible.Where(x => Channel(x) is { ActiveIntervals: >= 2, Active: >= .1 }
            && Channel(x).Active >= .15 * Channel(x).Duration).ToArray();
        if (!Repeated(hits.Length, rows.Length) ||
            Range(hits, x => Channel(x).ActiveLocation / Channel(x).Active) > Window / 2) return null;

        var laps = hits.Select(x => x.Lap).ToArray();
        var channels = eligible.Select(Channel).ToArray();
        var active = channels.Sum(p => p.Active);
        var total = channels.Sum(p => p.Duration);
        var focus = hits.Sum(x => Channel(x).ActiveLocation) / hits.Sum(x => Channel(x).Active);
        double pedalRange = Range(channels, p => p.Pedal / p.Duration) * 100;
        double speedRange = Range(channels, p => p.Speed / p.Duration) * 3.6;
        bool variable = pedalRange > 15 || speedRange > 15;
        var signal = abs ? "ABS" : "TC";
        var phase = abs ? "制动" : "加速";
        var pedal = abs ? "刹车" : "油门";
        string state = abs ? "刹车 ≥15%" : "油门 ≥65%、刹车 <5%";
        var title = variable ? $"{signal} 反复介入，先统一{phase}动作" : $"{phase}时 {signal} 反复介入";
        string driving = abs
            ? "先检查刹车起点和松刹节奏。保持走线一致，核对压路肩、重刹和转向重叠的位置。"
            : "先核对开油点、挡位和方向盘回正进度。压路肩或过早大油门也可能触发 TC。";
        string experiment = variable
            ? $"保持车辆设置不变，只统一{pedal}起点。若差异仍大，先不改车。" : ObservationOnly;
        string risk = abs ? "介入也可能是正常保护。削弱干预可能增加锁轮，干预过强可能影响减速。"
            : "介入本身不能证明损失。过低的削减可能加剧空转，过高可能限制加速。";
        string evaluation = abs ? "制动距离、区间用时和最低速度" : "区间用时、出口速度和 TC 介入时长";
        var value = new SetupFinding(signal, title, scope(focus), start, start + Window, laps,
            $"介入 {100 * active / total:F1}%",
            [
                EvidenceLaps(laps, rows.Length),
                $"{eligible.Length} 圈满足{state}的时长共 {total:F2} s，{signal} 介入 {active:F2} s。",
                $"各圈该阶段平均{pedal}开度相差 {pedalRange:F1} 个百分点，平均车速相差 {speedRange:F1} km/h。"
            ], driving, experiment, risk,
            $"A、B 各至少 3 个相近条件的有效圈。比较同一区间的{evaluation}，再核对整圈中位数。",
            $"若{phase}稳定性或区间用时变差，恢复 A 组的设置和动作。") { FocusMeters = focus };
        if (!variable) value = Assist(value, hits, abs, garage);
        return new(value, hits.Average(x => Channel(x).Active));
    }

    private static Candidate? Tread(Observation[] rows, double start, Func<double, string> scope, int wheel)
    {
        var supported = rows.Where(r => !r.Gap && r.Tires[wheel].Duration >= .4 && r.Tires[wheel ^ 1].Duration >= .4)
            .ToArray();
        if (supported.Length < MinimumLaps) return null;
        double Bias(Observation row, int index) => row.Tires[index].Bias / row.Tires[index].Duration;
        var direction = Math.Sign(Median(supported.Select(r => Bias(r, wheel)).Order().ToArray()));
        if (direction == 0) return null;
        // A common shoulder profile on both sides is not enough to single
        // out a wheel. Require a recurring difference from its axle mate.
        var hits = supported.Where(r => Bias(r, wheel) * direction >= 3 &&
            (Bias(r, wheel) - Bias(r, wheel ^ 1)) * direction >= 1.5).ToArray();
        if (!Repeated(hits.Length, rows.Length)) return null;
        var laps = hits.Select(r => r.Lap).ToArray();
        var readings = hits.Select(r => r.Tires[wheel]).ToArray();
        var duration = readings.Sum(t => t.Duration);
        var pressure = readings.Sum(t => t.Pressure) / duration;
        var bias = readings.Sum(t => t.Bias) / duration;
        var focus = readings.Sum(t => t.Position) / duration;
        var contrast = hits.Average(r => Math.Abs(Bias(r, wheel) - Bias(r, wheel ^ 1)));
        var label = WheelNames[wheel];
        var sign = direction > 0 ? "偏热" : "偏冷";
        var value = new SetupFinding("轮胎", $"{label}轮胎面中部重复{sign}", scope(focus), start, start + Window, laps,
            $"{bias:+0.0;-0.0;0.0} °C",
            [
                EvidenceLaps(laps, rows.Length),
                $"转向区间累计 {duration:F2} s。{label}轮行驶胎压均值 {pressure:F1} kPa。",
                $"胎面中部相对两肩均温{sign} {Math.Abs(bias):F1} °C，和{WheelNames[wheel ^ 1]}轮的同一温差平均相差 {contrast:F1} °C。"
            ],
            "先排除压路肩、滑移和暖胎进度差异。核对同弯走线与转向角，再检查热态胎压。",
            TreadObservation,
            "转向负荷和外倾角也会影响胎温。只凭胎温调整可能损失抓地力。",
            "A、B 各至少 3 个相近条件的有效圈。比较同一弯的三段胎温、热压和区间用时。",
            "若热压偏差增大、抓地变差或区间用时变长，恢复 A 组胎压。") { FocusMeters = focus, WheelIndex = wheel };
        return new(value, contrast);
    }

    private static string EvidenceLaps(LapRecord[] laps, int total)
    {
        var stint = laps[0].Stint > 0 ? $"驾驶段 {laps[0].Stint} · " : "";
        return $"{stint}圈 {string.Join("、", laps.Select(l => l.LapNumber))} · {laps.Length}/{total} 圈复现";
    }
}
