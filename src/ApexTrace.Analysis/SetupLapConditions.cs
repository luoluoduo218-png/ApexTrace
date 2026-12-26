using ApexTrace.Core;

namespace ApexTrace.Analysis;

public sealed partial class EvidenceRecommendationEngine
{
    internal static bool Clean(TelemetrySample sample) =>
        sample.Quality is { IsConsistentSnapshot: true, IsPlayerResolved: true, IsLapValid: true }
        && TelemetryPathBuilder.HasReliableTrackCoordinate(sample)
        && sample.Scoring?.InPits != true && double.IsFinite(sample.SpeedMetersPerSecond)
        && sample.Brake is >= 0 and <= 1 && sample.Throttle is >= 0 and <= 1
        && sample.Steering is >= -1 and <= 1;

    public static SetupLapConditions InspectLap(TelemetrySession session, LapRecord lap)
    {
        SetupLapConditions profile = new(lap, "", 0, 0, -1, -1, "", "", null, 0);
        SetupLapConditions Reject(string reason) => profile with { Exclusion = reason };
        if (!UsableLap(lap)) return Reject(lap.StatusText.Length > 0 ? lap.StatusText : "缺少有效圈时");
        if (!session.Laps.Contains(lap)) return Reject("圈次不属于本记录");
        var samples = LapSampleSelector.Select(session.Samples, lap);
        if (samples.Count < 20) return Reject("缺少连续遥测");
        if (Math.Abs(samples[0].SessionElapsedSeconds - lap.StartedAtSeconds) > 1 ||
            Math.Abs(samples[^1].SessionElapsedSeconds - lap.EndedAtSeconds) > 1) return Reject("圈次与遥测时钟不符");
        var mid = samples.FirstOrDefault(s => s.SessionElapsedSeconds >= lap.StartedAtSeconds + .5 * lap.LapTimeSeconds)
            ?? samples[samples.Count / 2];
        if (mid.Environment == null) return Reject("缺少环境数据");
        profile = new(lap, "", mid.FuelLiters, mid.Environment.TrackTemperatureCelsius,
            mid.Environment.RainFraction, mid.Environment.PathWetnessFraction,
            mid.FrontTireCompound?.Trim() ?? "", mid.RearTireCompound?.Trim() ?? "", mid.Controls, mid.BrakeBiasRear)
        {
            TrackGrip = mid.Environment.TrackGripLevel,
            VehicleId = mid.Scoring is { VehicleId: >= 0 } midScore ? midScore.VehicleId : null,
            LengthMeters = lap.Timing?.TrackLengthMeters ?? mid.Scoring?.TrackLengthMeters,
            TireWear = mid.Wheels is { Length: 4 } && mid.Wheels.All(w => w is { WearFraction: > 0 and <= 1 })
                ? mid.Wheels.Select(w => w.WearFraction).ToArray() : null,
            CarcassCelsius = mid.Wheels is { Length: 4 } && mid.Wheels.All(w => w is { CarcassTemperatureCelsius: > 0 and < 200 })
                ? mid.Wheels.Select(w => w.CarcassTemperatureCelsius).ToArray() : null
        };
        if (samples.Any(s => s.Scoring?.InPits == true)) return Reject("含维修区样本");
        if (samples.LastOrDefault(x => x.Scoring != null)?.Scoring?.CountLapFlag is 0 or 1)
            return Reject("计分未确认有效圈");
        if (samples.Any(s => s.Quality is not { IsLapValid: true })) return Reject("含无效圈标记");
        if (samples.Any(s => s.Wheels?.Any(w => w is { Flat: true } or { Detached: true }) == true))
            return Reject("轮胎损伤");
        if (profile.Controls is null || samples.Any(s => s.Controls == null)) return Reject("缺少车载设置");
        if (samples.Any(s => s.Controls.Abs != profile.Controls.Abs)) return Reject("圈内 ABS 设置变化");
        if (samples.Any(s => s.Controls.TractionControl != profile.Controls.TractionControl ||
            s.Controls.TractionControlCut != profile.Controls.TractionControlCut ||
            s.Controls.TractionControlSlip != profile.Controls.TractionControlSlip)) return Reject("圈内 TC 设置变化");
        if (samples.Any(s => s.Controls != profile.Controls)) return Reject("圈内车载设置变化");
        if (samples.Any(s => s.BrakeBiasRear is not (>= 0 and <= 1) || Math.Abs(s.BrakeBiasRear - profile.BrakeBiasRear) > .0005))
            return Reject("制动偏置变化或缺失");
        if (Unknown(profile.FrontCompound) || Unknown(profile.RearCompound)) return Reject("缺少轮胎配方");
        if (samples.Any(s => !Same(s.FrontTireCompound, profile.FrontCompound)
                              || !Same(s.RearTireCompound, profile.RearCompound))) return Reject("轮胎配方变化");
        if (samples.Any(s => !double.IsFinite(s.FuelLiters) || s.FuelLiters <= 0)) return Reject("缺少油量数据");
        if (samples.Any(s => s.Environment is not { TrackTemperatureCelsius: > 0 and < 100,
                RainFraction: >= 0 and <= 1, PathWetnessFraction: >= 0 and <= 1 }))
            return Reject("缺少赛道温度或雨湿数据");
        if (Range(samples, x => x.Environment.TrackTemperatureCelsius) > 3 ||
            Range(samples, x => x.Environment.RainFraction) > .05 ||
            Range(samples, x => x.Environment.PathWetnessFraction) > .05)
            return Reject("圈内路况变化");
        double covered = 0;
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        for (int i = 1; i < samples.Count; i++)
        {
            var a = samples[i - 1]; var b = samples[i];
            var dt = b.SessionElapsedSeconds - a.SessionElapsedSeconds;
            if (dt < 0 || !double.IsFinite(dt)) return Reject("时间轴异常");
            if (b.FuelLiters > a.FuelLiters + .5) return Reject("加油或车辆重置");
            if (a.Scoring is { } previous && b.Scoring is { } score && score.VehicleId != previous.VehicleId)
                return Reject("计分车辆变化");
            if (dt > .25 || !Clean(a) || !Clean(b)) continue;
            covered += dt;
            min = Math.Min(min, a.LapDistanceMeters);
            max = Math.Max(max, b.LapDistanceMeters);
        }
        if (covered < lap.LapTimeSeconds * .97 || covered > lap.LapTimeSeconds * 1.03)
            return Reject("有效遥测时长与圈时不符");
        var length = profile.LengthMeters is > 0 ? profile.LengthMeters.Value :
            session.Track.CenterLine.Count > 0 ? Math.Max(max, session.Track.CenterLine[^1].DistanceMeters) : max;
        if (length < 100 || !double.IsFinite(length) || min > .1 * length || max < .9 * length)
            return Reject("距离覆盖不足");
        return profile;
    }

    public static string CompareConditions(IReadOnlyList<SetupLapConditions> group, bool requireSameControls = true,
        bool requireConsistentPace = true, bool sameRun = true)
    {
        if (group.Count == 0) return "未选择圈次";
        if (group.FirstOrDefault(x => !x.Eligible) is { } excluded) return excluded.Exclusion;
        if (group.Any(x => !UsableLap(x.Lap) || Unknown(x.FrontCompound) || Unknown(x.RearCompound) ||
            !double.IsFinite(x.FuelLiters) || x.FuelLiters <= 0 || x.TrackCelsius is not (> 0 and < 100) ||
            x.Rain is not (>= 0 and <= 1) || x.Wetness is not (>= 0 and <= 1))) return "缺少可比条件";
        if (group.Any(x => x.Controls == null || x.BrakeBiasRear is not (>= 0 and <= 1)))
            return "缺少车载设置或制动偏置";
        var first = group[0];
        if (sameRun && group.Any(x => x.Lap.Stint != first.Lap.Stint)) return "驾驶段不同";
        if (sameRun && group.Select(x => x.VehicleId).OfType<int>().Distinct().Skip(1).Any()) return "计分车辆变化";
        if (sameRun && group.DistinctBy(x => x.Lap.LapNumber).Count() != group.Count) return "圈次重复";
        if (group.Any(x => !Same(x.FrontCompound, first.FrontCompound) || !Same(x.RearCompound, first.RearCompound)))
            return "轮胎配方不同";
        // Compare the same wheel at the halfway time of every lap. Differences
        // are direction-independent (wear consumed vs. life remaining).
        var measuredWear = group.Where(x => x.TireWear?.Count == 4).ToArray();
        var measuredCarcass = group.Where(x => x.CarcassCelsius?.Count == 4).ToArray();
        for (int wheel = 0; wheel < 4; wheel++)
        {
            if (measuredWear.Length > 1 && Range(measuredWear, x => x.TireWear![wheel]) > .06)
                return "单轮磨损相差超过 6 个百分点";
            if (measuredCarcass.Length > 1 && Range(measuredCarcass, x => x.CarcassCelsius![wheel]) > 15)
                return "单轮胎体温差超过 15 °C";
        }
        if (Range(group, x => x.FuelLiters) > 12) return "油量相差超过 12 L";
        if (Range(group, x => x.TrackCelsius) > 3) return "赛道温差超过 3 °C";
        if (Range(group, x => x.Rain) > .05 || Range(group, x => x.Wetness) > .05 ||
            group.Any(x => x.TrackGrip != first.TrackGrip)) return "雨量、湿度或抓地等级不同";
        var lengths = group.Where(x => x.LengthMeters.HasValue).Select(x => x.LengthMeters!.Value).ToArray();
        if (lengths.Length > 1 && lengths.Max() - lengths.Min() > 10) return "布局长度不一致";
        if (requireSameControls && (group.Any(x => x.Controls != first.Controls) ||
                Range(group, x => x.BrakeBiasRear) > .0005)) return "车载设置不同";
        if (requireConsistentPace && Range(group, x => x.Lap.LapTimeSeconds) > group.Min(x => x.Lap.LapTimeSeconds) * .03)
            return "圈时跨度超过 3%";
        return "";
    }

    private static bool Same(string? a, string b) => string.Equals(a?.Trim(), b, StringComparison.OrdinalIgnoreCase);
    private static bool Unknown(string value) => string.IsNullOrWhiteSpace(value) ||
        value.ToUpperInvariant() is "UNKNOWN" or "N/A" or "-" or "--" or "未知";
    private static double Range<T>(IReadOnlyList<T> values, Func<T, double> field) => values.Max(field) - values.Min(field);
}
