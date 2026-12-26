using ApexTrace.Core;

namespace ApexTrace.Analysis;

public static partial class DrivingCoach
{
    private static CoachPlan Insufficient() => new(CoachLevel.Insufficient,
        "暂时没有可核对的弯组差异",
        "同一驾驶段保持车载设置、胎况和油量相近，连续完成至少 4 个有效圈，确保制动、油门和圈内距离记录完整。",
        [], []);

    private static CoachPlan ObservationPlan(CoachCard card, string issue) => new(CoachLevel.Observation,
        "双圈观察 · 尚未证实能够重复",
        issue.Length == 0 ? "尚未找到两圈接近的参考和两圈重复出现的动作差异。"
            : $"{issue}。两圈只用于回看，无法据此判断原因。",
        [card.CurrentLap, card.ReferenceLap], [card]);

    private static CoachPlan RepeatedPlan(LapRecord[] laps, CoachCard[] cards) => new(CoachLevel.Repeated,
        $"{laps.Length} 个可比圈中有 {cards.Length} 个弯组值得练习",
        "按证据圈相对实跑参考的弯组用时差中位数排序。一次只练一项，实测差距不能当作预计收益。",
        laps, cards);

    private static string ZoneName(int number) => $"弯组 {number}";

    private static string PhaseName(int phase) => phase switch
    {
        0 => "入弯",
        1 => "弯中",
        2 => "出弯",
        _ => "整个弯组"
    };

    private static string Name(Cue cue) => cue switch
    {
        Cue.Brake => "制动起点",
        Cue.Release => "松刹结束点",
        Cue.TurnIn => "转向起点",
        Cue.Throttle => "补油起点",
        Cue.FullThrottle => "持续全油门起点",
        Cue.MinimumSpeed => "最低车速",
        _ => "出口车速"
    };

    private static string Title(Cue cue, CoachLevel level)
    {
        if (level == CoachLevel.Observation) return $"核对{Name(cue)}";
        return cue switch
        {
            Cue.MinimumSpeed => "练习稳定松刹",
            Cue.ExitSpeed => "练习稳定补油",
            _ => $"稳定{Name(cue)}"
        };
    }

    private static string Metric(Difference difference)
    {
        var name = Name(difference.Cue);
        var magnitude = Math.Abs(difference.Delta);
        return difference.Cue is Cue.MinimumSpeed or Cue.ExitSpeed
            ? $"{name}{(difference.Delta > 0 ? "高" : "低")} {magnitude:F1} km/h"
            : $"{name}{(difference.Delta > 0 ? "晚" : "早")} {magnitude:F1} m";
    }

    private static IReadOnlyList<string> Evidence(Zone zone, Pass[] references, Pass[] evidence,
        Difference difference, double? straight, string issue)
    {
        var reference = references[0];
        string laps = string.Join("、", evidence.Select(p => p.Lap.LapNumber).Order());
        var lines = new List<string>();
        if (references.Length == 1)
        {
            lines.Add(issue.Length == 0 ? "仅有一组双圈对照，动作与时间差是否重复仍待验证。"
                : $"{issue}。此处只展示两次实跑的差异。");
            lines.Add($"圈 {laps} 用时 {evidence[0].Time:F3} s，参考圈 {reference.Lap.LapNumber} 用时 {reference.Time:F3} s。");
        }
        else
        {
            var other = references[1];
            lines.Add($"参考圈 {reference.Lap.LapNumber} 用时 {reference.Time:F3} s，圈 {other.Lap.LapNumber} 用时 {other.Time:F3} s。圈 {laps} 的中位数为 {Median(evidence, p => p.Time):F3} s。");
        }
        var from = evidence.Length > 1 ? "证据圈中位数" : "当前圈";
        var unit = difference.Cue is Cue.MinimumSpeed or Cue.ExitSpeed ? "km/h" : "m";
        lines.Add($"{Name(difference.Cue)} · {from} {difference.Value:F1} {unit}，参考圈 {difference.Target:F1} {unit}。");
        if (difference.Phase >= 0)
        {
            string Gap(int part) => (Median(evidence, p => p.Phases[part]) - reference.Phases[part])
                .ToString("+0.000;-0.000;0.000");
            lines.Add($"同一位置分段 · 入弯 {Gap(0)} s，弯中 {Gap(1)} s，出弯 {Gap(2)} s。");
        }
        string Speeds(Func<CornerLapMetrics, double> read) =>
            $"{Median(evidence, p => read(p.Metrics)):F1} / {read(reference.Metrics):F1}";
        lines.Add($"{from} / 参考圈 · 入弯 {Speeds(m => m.EntrySpeedKph)}，最低 {Speeds(m => m.MinimumSpeedKph)}，出口 {Speeds(m => m.ExitSpeedKph)} km/h。");
        if (straight.HasValue)
            lines.Add($"后续直道 {zone.End:F0}–{zone.StraightEnd:F0} m 另计 {straight.Value:+0.000;-0.000;0.000} s。");
        return lines;
    }

    private static string Practice(Difference difference, CoachLevel level)
    {
        if (level == CoachLevel.Observation)
            return "可在同一赛道位置回看两圈的踏板和车速，检查差距从哪里开始。单次差异不足以决定该提前还是推迟动作。";
        var direction = difference.Delta > 0 ? "稍早" : "稍晚";
        var target = $"{difference.Target:F0} m";
        return difference.Cue switch
        {
            Cue.Brake => $"保持接近的来速，参照 {target} 附近的路标，只尝试{direction}开始制动。若入弯不稳，回到原来的制动点。",
            Cue.Release => $"制动起点保持不变，只尝试{direction}完成松刹。参考圈在 {target} 附近松完刹车。",
            Cue.TurnIn => $"保持相近的制动节奏，只尝试{direction}开始转向。以 {target} 附近的路标核对位置。",
            Cue.Throttle => $"只练第一次持续补油，参考圈从 {target} 附近开始。抓地稳定时尝试{direction}补油，出现打滑就回到原节奏。",
            Cue.FullThrottle => $"只练从部分油门过渡到持续全油门的节奏。参考圈在 {target} 附近达到，抓地稳定时尝试{direction}完成过渡。",
            Cue.MinimumSpeed => "车速差还不能说明松刹有误。保持制动起点不变，只练在同一处平顺松完刹车，检查最低车速是否稳定。",
            _ => "出口速度差还不能说明补油有误。只练在同一处平顺补油，观察相似方向盘角度下的出口车速。"
        };
    }

    private static string Validation(Cue cue, CoachLevel level, bool straight)
    {
        if (level == CoachLevel.Observation)
            return "保持设置和胎况一致，在同一驾驶段至少跑 4 个有效圈，核对动作差异和弯组时间差是否一起重现。";
        var marker = cue == Cue.MinimumSpeed ? "最低车速" : "出口车速";
        var check = straight ? "另看后续直道是否损失时间。" : "";
        return $"同条件再跑至少 3 个有效圈。比较此弯组的用时中位数和{marker}，检查差距能否反复缩小。{check}";
    }
}
