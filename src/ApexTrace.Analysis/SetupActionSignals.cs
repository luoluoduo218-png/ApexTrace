using ApexTrace.Core;

namespace ApexTrace.Analysis;

public sealed partial class EvidenceRecommendationEngine
{
    private struct TimeMean
    {
        private double _sum;
        public double Seconds;
        public readonly double Mean => Seconds > 0 ? _sum / Seconds : double.NaN;
        public void Add(double dt, double value)
        {
            if (!double.IsFinite(value)) return;
            Seconds += dt;
            _sum += value * dt;
        }
    }

    // Both diagnostics and A/B use these time-weighted measurements. No
    // suspension force is ever described as contact-patch load or wheel lift.
    private sealed class Motion
    {
        public readonly TimeMean[] Pressure = new TimeMean[4], Carcass = new TimeMean[4];
        public readonly TimeMean[] Height = new TimeMean[2], Deflection = new TimeMean[2],
            LeftForceShare = new TimeMean[2], LateralSlip = new TimeMean[2];
        public TimeMean Brake, Throttle, Steering, CornerSpeed, CornerG, BrakingSlip, DriveSlip, RollingSlip, Wear;
        public double CleanSeconds;

        public void Add(TelemetrySample s, double dt)
        {
            var w = s.Wheels;
            if (w is not { Length: 4 }) return;
            for (int j = 0; j < 4; j++)
                if (w[j] is not { Flat: false, Detached: false, SurfaceType: 0 }) return;
            CleanSeconds += dt;
            Brake.Add(dt, s.Brake);
            Throttle.Add(dt, s.Throttle);
            var speed = s.SpeedMetersPerSecond;
            double wear = 0, maxLong = 0;
            bool wearKnown = true;
            for (int i = 0; i < 4; i++)
            {
                var wheel = w[i];
                if (wheel.PressureKpa is > 0 and < 500) Pressure[i].Add(dt, wheel.PressureKpa);
                if (wheel.CarcassTemperatureCelsius is > 0 and < 200) Carcass[i].Add(dt, wheel.CarcassTemperatureCelsius);
                wearKnown &= wheel.WearFraction is > 0 and <= 1;
                wear += wheel.WearFraction;
                maxLong = Math.Max(maxLong, Math.Abs(wheel.LongitudinalPatchVelocity));
            }
            if (wearKnown) Wear.Add(dt, wear * .25);
            if (speed >= 15 && maxLong > 0 && maxLong < speed)
            {
                if (Braking(s) && s.AbsActive) BrakingSlip.Add(dt, maxLong / speed);
                if (Accelerating(s) && s.TcActive) DriveSlip.Add(dt, maxLong / speed);
                if (s.Brake < .05 && !s.AbsActive && !s.TcActive && Math.Abs(s.Steering) < .05)
                    RollingSlip.Add(dt, maxLong / speed);
            }
            for (int i = 0; i < 2; i++)
            {
                var l = w[i * 2];
                var r = w[i * 2 + 1];
                if (l.RideHeightMeters is > 0 and < .4 && r.RideHeightMeters is > 0 and < .4)
                    Height[i].Add(dt, (l.RideHeightMeters + r.RideHeightMeters) * 500);
                if (Math.Abs(l.SuspensionDeflectionMeters) is > 0 and < .5 &&
                    Math.Abs(r.SuspensionDeflectionMeters) is > 0 and < .5)
                    Deflection[i].Add(dt, (l.SuspensionDeflectionMeters + r.SuspensionDeflectionMeters) * 500);
                if (l.SuspensionForceNewtons is > 0 and < 100000 && r.SuspensionForceNewtons is > 0 and < 100000)
                    LeftForceShare[i].Add(dt, l.SuspensionForceNewtons / (l.SuspensionForceNewtons + r.SuspensionForceNewtons));
            }
            double g = Math.Abs(s.LocalAcceleration.X) / 9.80665;
            if (speed < 15 || Math.Abs(s.Steering) < .025 || s.Brake > .08 || s.TcActive || s.AbsActive
                || g is not (>= .5 and <= 5)) return;
            Steering.Add(dt, s.Steering);
            CornerSpeed.Add(dt, speed);
            CornerG.Add(dt, g);
            for (int i = 0; i < 2; i++)
            {
                double l = Math.Abs(w[2 * i].LateralPatchVelocity);
                double r = Math.Abs(w[2 * i + 1].LateralPatchVelocity);
                if (l > 0 && r > 0 && l < speed && r < speed) LateralSlip[i].Add(dt, (l + r) / (2 * speed));
            }
        }
    }

    private sealed class RunReference
    {
        public Motion All = new(), Straight = new(), First = new(), Last = new();
        public Dictionary<(int Side, int Band), Motion> Turns = [];
        public double Fast, Fuel, Wet, TrackTemperature;
        public string Front = "", Rear = "";
        public bool Stable(int wheel) =>
            All.Pressure[wheel].Seconds >= .95 * All.CleanSeconds &&
            First.Pressure[wheel].Seconds >= 2 && Last.Pressure[wheel].Seconds >= 2 &&
            First.Carcass[wheel].Seconds >= 2 && Last.Carcass[wheel].Seconds >= 2 &&
            Math.Min(First.Carcass[wheel].Mean, Last.Carcass[wheel].Mean) > TrackTemperature &&
            Math.Abs(First.Pressure[wheel].Mean - Last.Pressure[wheel].Mean) < .02 * All.Pressure[wheel].Mean &&
            Math.Abs(First.Carcass[wheel].Mean - Last.Carcass[wheel].Mean) < 5;
    }

    private static RunReference ReferenceFor(LapDistanceSeries series)
    {
        var result = new RunReference();
        var p = series.Samples;
        if (p.Count == 0) return result;
        // A sustained speed percentile avoids letting a single spike select
        // the high-speed turns. Bucket weights are seconds, not frame counts.
        Span<double> bins = stackalloc double[151];
        bins.Clear();
        double duration = 0;
        for (int i = 1; i < p.Count; i++)
        {
            var s = p[i - 1];
            var dt = p[i].SessionElapsedSeconds - s.SessionElapsedSeconds;
            if (series.Gaps[i] || dt is not (> 0 and <= .25) || !Clean(s) || !Clean(p[i]) ||
                s.SpeedMetersPerSecond is not (>= 8 and < 150)) continue;
            bins[(int)s.SpeedMetersPerSecond] += dt;
            duration += dt;
            result.All.Add(s, dt);
            result.Wet = Math.Max(result.Wet, Math.Max(s.Environment.RainFraction, s.Environment.PathWetnessFraction));
            if (s.LapDistanceMeters < series.Length * .25) result.First.Add(s, dt);
            if (s.LapDistanceMeters > series.Length * .75) result.Last.Add(s, dt);
            if (Math.Abs(s.Steering) < .05 && s.Brake < .05 && Math.Abs(s.LocalAcceleration.X) < 3)
                result.Straight.Add(s, dt);
        }
        result.Fuel = p[p.Count / 2].FuelLiters;
        result.TrackTemperature = p[p.Count / 2].Environment.TrackTemperatureCelsius;
        result.Front = p[0].FrontTireCompound;
        result.Rear = p[0].RearTireCompound;
        double remaining = duration * .9;
        for (int i = 0; i < bins.Length; i++)
            if ((remaining -= bins[i]) <= 0) { result.Fast = i; break; }
        // A high-speed test window never supplies its own reference.
        for (int i = 1; i < p.Count; i++)
        {
            var s = p[i - 1];
            var dt = p[i].SessionElapsedSeconds - s.SessionElapsedSeconds;
            if (s.SpeedMetersPerSecond >= Math.Max(38, .7 * result.Fast)
                || Math.Abs(s.Steering) < .025 || Math.Abs(s.LocalAcceleration.X) is not (>= 4.9 and < 50)
                || series.Gaps[i] || dt is not (> 0 and <= .25) || !Clean(s) || !Clean(p[i])) continue;
            var key = (Math.Sign(s.Steering), (int)(Math.Abs(s.LocalAcceleration.X) / 4.903325));
            if (!result.Turns.TryGetValue(key, out var turn)) result.Turns[key] = turn = new();
            turn.Add(s, dt);
        }
        return result;
    }

    private static bool Reliable(Observation r) => !r.Gap && r.Meters >= Window - .001
        && r.Duration >= .3 && r.Motion.CleanSeconds >= r.Duration * .97;

    private static bool Consistent(Observation[] hits, bool corner) =>
        Range(hits, r => r.EntrySpeed) <= hits.Min(r => r.EntrySpeed) * .12 &&
        Range(hits, r => r.Motion.Brake.Mean) <= .15 && Range(hits, r => r.Motion.Throttle.Mean) <= .18 &&
        (!corner || hits.All(r => r.Motion.CornerSpeed.Seconds >= .7 * r.Duration &&
            Math.Sign(r.Motion.Steering.Mean) == Math.Sign(hits[0].Motion.Steering.Mean)) &&
            Range(hits, r => r.Motion.Steering.Mean) <= .12);

    private static SetupFinding Assist(SetupFinding value, Observation[] hits, bool abs, SetupGarage? garage)
    {
        var parameter = abs ? SetupParameter.Abs : SetupParameter.TractionControl;
        if (garage?.Allowed(parameter, true) == null) return value;
        TimeMean Slip(Observation r) => abs ? r.Motion.BrakingSlip : r.Motion.DriveSlip;
        if (!hits.All(r => Reliable(r) && r.Reference.All.RollingSlip.Seconds >= 2 &&
            Slip(r).Seconds >= .8 * (abs ? r.Abs : r.Tc).Active &&
            Slip(r).Mean > Math.Max(.09, 2 * r.Reference.All.RollingSlip.Mean))) return value;
        return Action(value with { Evidence = [.. value.Evidence, SlipEvidence(hits.Average(r => Slip(r).Mean),
            hits.Average(r => r.Reference.All.RollingSlip.Mean))] }, parameter, true, abs ? StrongerAbs : StrongerTc);
    }

    private static Candidate? Pressure(Observation[] rows, double start, Func<double, string> scope, int wheel,
        SetupGarage? garage)
    {
        if (garage == null || garage.Symmetric && (wheel & 1) != 0) return null;
        var parameter = (SetupParameter)wheel;
        foreach (bool increase in new[] { false, true })
        {
            var range = garage.Allowed(parameter, increase);
            if (range is not { TargetMinKpa: { } low, TargetMaxKpa: { } high }) continue;
            bool Outside(Observation r, int i)
            {
                if (garage.Allowed((SetupParameter)i, increase) is not
                    { TargetMinKpa: { } min, TargetMaxKpa: { } max }) return false;
                var q = r.Reference;
                var p = r.Motion.Pressure[i];
                var mean = q.All.Pressure[i].Mean;
                var guard = Math.Max(.5, Math.Abs(q.Last.Pressure[i].Mean - q.First.Pressure[i].Mean));
                bool Beyond(double value) => increase ? value < min - guard : value > max + guard;
                return q.Stable(i) && q.All.CleanSeconds >= r.Lap.LapTimeSeconds * .75 &&
                    p.Seconds >= .97 * r.Duration && Beyond(p.Mean) && Beyond(mean);
            }
            var hits = rows.Where(r => Reliable(r) && Outside(r, wheel) && (!garage.Symmetric || Outside(r, wheel + 1))).ToArray();
            if (!Repeated(hits.Length, rows.Length) || !Consistent(hits, false)) continue;
            double mean = hits.Average(r => r.Motion.Pressure[wheel].Mean);
            if (Range(hits, r => r.Reference.All.Pressure[wheel].Mean) > .03 * mean ||
                garage.Symmetric && Range(hits, r => r.Reference.All.Pressure[wheel + 1].Mean) >
                    .03 * hits.Average(r => r.Motion.Pressure[wheel + 1].Mean)) continue;
            var pair = garage.Symmetric ? garage.Allowed((SetupParameter)(wheel + 1), increase) : null;
            var finding = PressureFinding(hits, rows.Length, start, scope, wheel, mean, low, high, pair, increase);
            return new(finding, Math.Abs(mean - (increase ? low : high)));
        }
        return null;
    }

    private static Candidate? Roll(Observation[] rows, double start, Func<double, string> scope, int axle,
        SetupGarage? garage)
    {
        var parameter = axle == 0 ? SetupParameter.FrontAntiRollBar : SetupParameter.RearAntiRollBar;
        foreach (bool left in new[] { true, false })
        {
            double Share(Motion m, int i) => left ? m.LeftForceShare[i].Mean : 1 - m.LeftForceShare[i].Mean;
            var hits = rows.Where(r => Reliable(r) && r.Motion.CornerSpeed.Seconds >= .8 * r.Duration &&
                r.Motion.LeftForceShare.All(p => p.Seconds >= .97 * r.Duration) &&
                r.Reference.Straight.LeftForceShare[axle].Seconds >= 2 &&
                Share(r.Motion, axle) < .4 * Share(r.Reference.Straight, axle) &&
                Share(r.Motion, axle) + .12 < Share(r.Motion, axle ^ 1) &&
                Share(r.Motion, axle ^ 1) < .5).ToArray();
            if (!Repeated(hits.Length, rows.Length) || !Consistent(hits, true)) continue;
            double own = hits.Average(r => Share(r.Motion, axle)), other = hits.Average(r => Share(r.Motion, axle ^ 1));
            var finding = RollFinding(hits, rows.Length, start, scope, axle * 2 + (left ? 0 : 1), own, other);
            if (garage?.Allowed(parameter, false) != null)
                finding = Action(finding, parameter, false, axle == 0 ? SofterFront : SofterRear);
            return new(finding, other - own);
        }
        return null;
    }

    private static Candidate? Height(Observation[] rows, double start, Func<double, string> scope, int axle,
        SetupGarage? garage)
    {
        var parameter = axle == 0 ? SetupParameter.FrontRideHeight : SetupParameter.RearRideHeight;
        var hits = rows.Where(r =>
        {
            var baseline = r.Reference.Straight;
            var m = r.Motion;
            double height = m.Height[axle].Mean, normal = baseline.Height[axle].Mean;
            return Reliable(r) && baseline.Height[axle].Seconds >= 2 && baseline.Deflection[axle].Seconds >= 2 &&
                m.Height[axle].Seconds >= .97 * r.Duration && m.Deflection[axle].Seconds >= .97 * r.Duration &&
                height < normal * .55 && m.Deflection[axle].Mean - baseline.Deflection[axle].Mean > (normal - height) * .25;
        }).ToArray();
        if (!Repeated(hits.Length, rows.Length) || !Consistent(hits, false)) return null;
        double low = hits.Average(r => r.Motion.Height[axle].Mean), normal = hits.Average(r => r.Reference.Straight.Height[axle].Mean);
        var finding = HeightFinding(hits, rows.Length, start, scope, axle, low, normal);
        if (garage?.Allowed(parameter, true) != null)
            finding = Action(finding, parameter, true, axle == 0 ? RaiseFront : RaiseRear);
        return new(finding, normal - low);
    }

    private static Candidate? Aero(Observation[] rows, double start, Func<double, string> scope, int axle,
        SetupGarage? garage)
    {
        var parameter = axle == 0 ? SetupParameter.FrontWing : SetupParameter.RearWing;
        double Gap(Motion m) => m.LateralSlip[axle].Mean - m.LateralSlip[axle ^ 1].Mean;
        var pairs = new List<(Observation Row, Motion Reference)>();
        foreach (var r in rows)
        {
            var m = r.Motion;
            if (!Reliable(r) || m.CornerSpeed.Seconds < .85 * r.Duration ||
                m.CornerSpeed.Mean < Math.Max(38, .70 * r.Reference.Fast) ||
                m.LateralSlip.Any(x => x.Seconds < .8 * r.Duration) || Gap(m) < .015) continue;
            var key = (Math.Sign(m.Steering.Mean), (int)(m.CornerG.Mean * 2));
            if (!r.Reference.Turns.TryGetValue(key, out var other) ||
                other.CornerSpeed.Seconds < 2 || other.CornerSpeed.Mean >= .8 * m.CornerSpeed.Mean ||
                Math.Abs(other.CornerG.Mean - m.CornerG.Mean) > .25 ||
                other.LateralSlip.Any(x => x.Seconds < .95 * other.CornerSpeed.Seconds) ||
                Gap(m) - Gap(other) < .012) continue;
            pairs.Add((r, other));
        }
        if (!Repeated(pairs.Count, rows.Length)) return null;
        var hits = pairs.Select(p => p.Row).ToArray();
        if (!Consistent(hits, true)) return null;
        double fast = hits.Average(r => Gap(r.Motion)), slow = pairs.Average(p => Gap(p.Reference));
        var finding = AeroFinding(hits, rows.Length, start, scope, axle, fast, slow,
            pairs.Average(p => p.Reference.CornerSpeed.Mean));
        if (garage?.Allowed(parameter, true) != null)
            finding = Action(finding, parameter, true, axle == 0 ? FrontLoad : RearLoad);
        return new(finding, fast - slow);
    }

    private static Candidate? Compound(LapRecord[] laps, RunReference[] runs, SetupGarage? garage)
    {
        if (laps.Length < 4 || runs.Zip(laps).Any(x => x.First.All.Wear.Seconds < x.Second.LapTimeSeconds * .75)
            || runs.Any(r => r.Wet > .01 || r.First.Wear.Seconds < 2 || r.Last.Wear.Seconds < 2 ||
                !Same(r.Front, r.Rear) || !Enumerable.Range(0, 4).All(r.Stable))
            || laps.Zip(laps.Skip(1)).Any(p => p.Second.LapTimeSeconds <= p.First.LapTimeSeconds)
            || runs.Zip(runs.Skip(1)).Any(p => p.Second.Fuel > p.First.Fuel + .2)) return null;
        var delta = runs.Select(r => r.Last.Wear.Mean - r.First.Wear.Mean).ToArray();
        if (!delta.All(d => d <= -.001) && !delta.All(d => d >= .001)) return null;
        if (runs.Zip(runs.Skip(1)).Any(p =>
            (p.Second.First.Wear.Mean - p.First.First.Wear.Mean) * Math.Sign(delta[0]) <= 0)) return null;
        var loss = laps[^1].LapTimeSeconds - laps[0].LapTimeSeconds;
        if (loss < .005 * laps[0].LapTimeSeconds) return null;
        var value = CompoundFinding(laps, Math.Abs(delta.Average()), loss);
        if (garage?.Allowed(SetupParameter.TireCompound, true)?.Alternative is { Length: > 0 } other
            && SetupGarage.MoreDurable(runs[0].Front, other))
            value = Action(value with { Alternative = other }, SetupParameter.TireCompound, true, CompareCompound(other));
        return new(value, loss);
    }
}
