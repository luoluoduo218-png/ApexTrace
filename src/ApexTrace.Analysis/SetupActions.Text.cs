using ApexTrace.Core;

namespace ApexTrace.Analysis;

public sealed partial class EvidenceRecommendationEngine
{
    private const string ObservationOnly = "保持设置不变，在同一位置复测并检查驾驶动作。";
    private const string TreadObservation = "单凭胎温不能确定冷压方向。目标未知或证据不足时保持原值。";
    private const string StrongerAbs = "只试验干预更强的相邻 ABS 映射。";
    private const string StrongerTc = "只试验干预更强的相邻 TC 映射。";
    private const string SofterFront = "只把前防倾杆调软一个可用档位。";
    private const string SofterRear = "只把后防倾杆调软一个可用档位。";
    private const string RaiseFront = "只把前车高提高一个可用档位。";
    private const string RaiseRear = "只把后车高提高一个可用档位。";
    private const string FrontLoad = "只试验增加前翼下压力的相邻档位。";
    private const string RearLoad = "只试验增加后翼下压力的相邻档位。";
    private const string Revert = "若稳定性、区间用时或圈时变差，恢复 A 组基线。";
    private static string CompareCompound(string other) => $"只对照已确认可用的耐久配方 {other}。";

    private static string SlipEvidence(double slip, double rolling) =>
        $"介入时最大纵向胎面滑速与车速之比均值为 {100 * slip:F1}%，直线参考为 {100 * rolling:F1}%。";

    private static SetupFinding Action(SetupFinding finding, SetupParameter parameter, bool increase, string test) =>
        finding with { Parameter = parameter, Increase = increase, Experiment = test };

    private static SetupFinding Finding(string signal, string title, Observation[] rows, int count, double start,
        Func<double, string> scope, int wheel, string metric, string detail, string check, string risk, string compare)
    {
        var laps = rows.Select(r => r.Lap).ToArray();
        var focus = start + Window / 2;
        return new(signal, title, scope(focus), start, start + Window, laps, metric,
            [EvidenceLaps(laps, count), detail], check, ObservationOnly, risk, compare, Revert)
            { FocusMeters = focus, WheelIndex = wheel };
    }

    private static SetupFinding PressureFinding(Observation[] hits, int count, double start, Func<double, string> scope,
        int wheel, double pressure, double min, double max, SetupRange? pair, bool increase)
    {
        string name = pair == null ? WheelNames[wheel] : wheel == 0 ? "前轴两轮" : "后轴两轮";
        string state = increase ? "低于" : "高于";
        string direction = increase ? "提高" : "降低";
        string Reading(int i, double low, double high) =>
            $"{WheelNames[i]}热压均值 {hits.Average(r => r.Motion.Pressure[i].Mean):F1} kPa，确认的目标为 {low:F1}–{high:F1} kPa。";
        var value = Finding("胎压", $"{name}热压持续{state}目标", hits, count, start, scope, wheel,
            $"{pressure:F1} kPa", Reading(wheel, min, max),
            "先复核热压目标、暖胎过程和相同位置的读数。排除长时间滑移。",
            "冷压变化会影响升温速度和接地状态。不得超出赛事允许范围。",
            "A、B 各至少 3 圈。比较同位置的热压、胎体温度和区间用时。");
        if (pair != null)
            value = value with { Paired = true, Evidence = [.. value.Evidence, Reading(wheel + 1, pair.TargetMinKpa!.Value, pair.TargetMaxKpa!.Value)] };
        return Action(value, (SetupParameter)wheel, increase, $"只将{name}冷压{direction}一个可用档位。");
    }

    private static SetupFinding RollFinding(Observation[] hits, int count, double start, Func<double, string> scope,
        int wheel, double share, double other) => Finding("悬挂", $"{WheelNames[wheel]}悬挂受力占比反复偏低",
            hits, count, start, scope, wheel, $"{100 * share:F1}%",
            $"该轮占同轴悬挂受力的 {100 * share:F1}%，另一轴同侧占 {100 * other:F1}%。",
            "核对同弯转向、压路肩和制动重叠。先用一致的入弯动作复测。",
            "悬挂受力不能证明车轮离地。防倾杆变化也会改变另一轴的平衡。",
            "A、B 各至少 3 圈。比较该轮受力占比、出口车速和区间用时。");

    private static SetupFinding HeightFinding(Observation[] hits, int count, double start, Func<double, string> scope,
        int axle, double height, double normal) => Finding("车高", $"{(axle == 0 ? "前轴" : "后轴")}动态车高反复偏低",
            hits, count, start, scope, axle * 2, $"{height:F1} mm",
            $"左右车高均值 {height:F1} mm，直线参考 {normal:F1} mm，悬挂压缩同步增加。",
            "核对路面起伏和制动点。保持走线一致，检查是否仍出现明显压缩。",
            "轮端车高不能证明底板触地。提高车高可能改变气动平衡。",
            "A、B 各至少 3 圈。比较动态车高、悬挂压缩、区间用时和出口车速。");

    private static SetupFinding AeroFinding(Observation[] hits, int count, double start, Func<double, string> scope,
        int axle, double fast, double slow, double speed) => Finding("空力", $"{(axle == 0 ? "前轴" : "后轴")}高速弯横向滑速反复偏大",
            hits, count, start, scope, axle * 2, $"{100 * fast:F1} pp",
            $"按车速归一的两轴横向滑速差为 {100 * fast:F1} 个百分点（{hits.Average(r => r.Motion.CornerSpeed.Mean) * 3.6:F0} km/h），同向相近侧向加速度的参考为 {100 * slow:F1} 个百分点（{speed * 3.6:F0} km/h）。",
            "先核对转向幅度、走线、风向和轮胎状态。排除跟车及突然修正。",
            "横向滑速差不能证明空力不足。翼面变化可能增加阻力或改变另一轴的稳定性。",
            "A、B 各至少 3 圈。比较同一高速弯的两轴横向滑速差、区间用时和后续直道速度。");

    private static SetupFinding CompoundFinding(LapRecord[] laps, double wear, double loss) =>
        new("配方", "磨耗持续变化且圈速逐圈下降", "整圈", 0, 0, laps, $"+{loss:F2} s",
            [EvidenceLaps(laps, laps.Length),
                $"前后四分之一圈的平均磨耗读数相差 {100 * wear:F2} 个百分点，末圈比首圈慢 {loss:F2} s。"],
            "核对交通、驾驶节奏和暖胎进度。确认不是跟车或失误造成的连续掉速。", ObservationOnly,
            "磨耗不能单独解释掉速。耐久配方可能升温较慢，短距离抓地力也可能下降。",
            "保持起步油量和胎龄相近。比较相同长度驾驶段的圈时趋势和磨耗变化。",
            "若升温、稳定性或长距离圈速变差，恢复原配方。");
}
