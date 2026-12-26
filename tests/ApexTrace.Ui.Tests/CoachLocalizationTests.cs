using ApexTrace.Analysis;
using static ApexTrace.App.LocalizationManager;

namespace ApexTrace.Ui.Tests;

[Collection("Review languages")]
public sealed class CoachLocalizationTests : IDisposable
{
    private readonly string _original = CurrentLanguage;
    public void Dispose() => SetLanguage(_original, notify: false);

    [Theory]
    [InlineData(EnglishLanguage, "Driving coach")]
    [InlineData(GermanLanguage, "Fahrtrainer")]
    public void PageNavigationAndExerciseLabels(string language, string navigation)
    {
        SetLanguage(language, notify: false);
        Assert.Equal(navigation, Translate("驾驶教练"));
        foreach (string label in new[]
        {
            "弯道练习", "个人目标线", "导出复盘报告", "俯视", "追车", "该位置有缺口，拖动下方曲线继续",
            "循环播放", "暂停", "返回起点", "动作位置", "区间时间差", "实跑车速", "刹车", "油门",
            "拖动曲线定位，正值表示当前圈慢。方向键微调，空格播放。", "打开记录库", "同段对比",
            "回放证据圈", "下一圈只练一项", "如何验证", "实跑证据", "下一组练习", "本场诊断",
            "回放来源圈", "对比实跑圈", "本段实跑最快", "分段理论值", "基准圈", "候选圈", "走线来源",
            "双圈观察 · 尚未证实能够重复", "整个弯组", "入弯", "弯中", "出弯", "练习稳定补油", "练习稳定松刹",
            "按证据圈相对实跑参考的弯组用时差中位数排序。一次只练一项，实测差距不能当作预计收益。"
        }) Localized(label);
        Localized("5 个可比圈中有 2 个弯组值得练习", "5", "2");
        Localized("弯组 7", "Z7");
        foreach (string cue in new[] { "制动起点", "松刹结束点", "转向起点", "补油起点", "持续全油门起点" })
        {
            Localized($"稳定{cue}");
            Localized($"核对{cue}");
            Localized($"{cue} · 证据圈中位数 2320.7 m，参考圈 2334.9 m。", "2320.7 m", "2334.9 m");
        }
    }

    [Theory]
    [InlineData(EnglishLanguage, "earlier", "later", "lower", "higher")]
    [InlineData(GermanLanguage, "früher", "später", "niedriger", "höher")]
    public void TimingSpeedAndPracticePreserveDirection(string language, string early, string late, string lower, string higher)
    {
        SetLanguage(language, notify: false);
        Localized("制动起点早 14.2 m", "14.2 m", early);
        Localized("补油起点晚 52,0 m", "52,0 m", late);
        Localized("最低车速低 7.4 km/h", "7.4 km/h", lower);
        Localized("出口车速高 1,5 km/h", "1,5 km/h", higher);
        Localized("保持接近的来速，参照 2335 m 附近的路标，只尝试稍晚开始制动。若入弯不稳，回到原来的制动点。", late, "2335 m");
        Localized("制动起点保持不变，只尝试稍早完成松刹。参考圈在 3190 m 附近松完刹车。", early, "3190 m");
        Localized("保持相近的制动节奏，只尝试稍晚开始转向。以 1900 m 附近的路标核对位置。", late, "1900 m");
        Localized("只练第一次持续补油，参考圈从 1906 m 附近开始。抓地稳定时尝试稍早补油，出现打滑就回到原节奏。",
            early, "1906 m");
        Localized("只练从部分油门过渡到持续全油门的节奏。参考圈在 1570 m 附近达到，抓地稳定时尝试稍晚完成过渡。",
            late, "1570 m");
        Localized("同条件再跑至少 3 个有效圈。比较此弯组的用时中位数和出口车速，检查差距能否反复缩小。另看后续直道是否损失时间。", "3");
        Localized("同条件再跑至少 3 个有效圈。比较此弯组的用时中位数和最低车速，检查差距能否反复缩小。", "3");
    }

    [Theory]
    [InlineData(EnglishLanguage)]
    [InlineData(GermanLanguage)]
    public void EvidenceKeepsLapNumbersSignsAndMixedDecimalFormats(string language)
    {
        SetLanguage(language, notify: false);
        Localized("圈内 TC 设置变化。两圈只用于回看，无法据此判断原因。", "TC");
        Localized("圈时跨度超过 3%。此处只展示两次实跑的差异。", "3");
        Localized("圈 4 用时 8.705 s，参考圈 5 用时 8.580 s。", "4", "8.705 s", "5", "8.580 s");
        Localized("参考圈 19 用时 15.410 s，圈 17 用时 15.389 s。圈 18、20 的中位数为 15.840 s。",
            "19", "17", "18, 20", "15.410 s", "15.389 s", "15.840 s");
        Localized("同一位置分段 · 入弯 -0.016 s，弯中 +0.143 s，出弯 -0.003 s。", "-0.016 s", "+0.143 s", "-0.003 s");
        Localized("后续直道 2052–2252 m 另计 +0,103 s。", "2052–2252 m", "+0,103 s");
        Localized("最低车速 · 当前圈 85.6 km/h，参考圈 92.9 km/h。", "85.6 km/h", "92.9 km/h");
        Localized("证据圈中位数 / 参考圈 · 入弯 200.1 / 195.5，最低 71.9 / 70.5，出口 170.0 / 173.9 km/h。",
            "200.1 / 195.5", "71.9 / 70.5", "170.0 / 173.9 km/h");
    }

    [Theory]
    [InlineData(EnglishLanguage, "estimate")]
    [InlineData(GermanLanguage, "geschätzt")]
    public void PersonalTargetExplainsEstimateAndFallback(string language, string estimated)
    {
        SetLanguage(language, notify: false);
        Localized(PersonalTarget.Empty.Diagnostic);
        Localized("按 3 圈实跑片段组合，含 2 段直道平滑过渡。圈时为估算，仍需实跑验证。", "3", "2", estimated);
        Localized("本驾驶段仅一个有效整圈。保留实跑 L7。圈时取遥测估算。缺口处不推算时间和位置。", "L7", estimated);
        Localized("没有独立的同条件圈。保留实跑 L4。", "L4");
        Localized("缺少同条件圈。圈内 TC 设置变化。保留实跑 L3。", "TC", "L3");
        Localized("缺少同条件圈。L4 圈内 TC 设置变化。保留实跑 L5。", "L4", "TC", "L5");
        Localized("缺少同条件圈。L10 圈内距离或定位不一致。保留实跑 L8。", "L10", "L8");
        foreach (string reason in new[]
        {
            "缺少可信的左右路面边界", "速度或高程不足以验证过渡", "过线附近有缺口，无法保证首尾连续",
            "过线处位置、车速或行驶方向无法连续衔接", "直道上没有同时符合边界、位置、航向和车速要求的过渡区",
            "连续组合未能在计入过渡和测量余量后明显改善整圈"
        }) Localized($"5 个可比圈。{reason}。保留实跑 L16。缺口处不推算时间和位置。", "5", "L16");
    }

    [Fact]
    public void OriginalChineseTextIsUnchanged()
    {
        SetLanguage(ChineseLanguage, notify: false);
        const string text = "同一位置分段 · 入弯 -0.016 s，弯中 +0.143 s，出弯 -0.003 s。";
        Assert.Equal(text, Translate(text));
        Assert.Equal("驾驶教练", Translate("驾驶教练"));
    }

    private static void Localized(string value, params string[] retained)
    {
        var translated = Translate(value);
        Assert.False(string.IsNullOrWhiteSpace(translated), value);
        Assert.DoesNotMatch(@"[\p{IsCJKUnifiedIdeographs}]", translated);
        Assert.DoesNotContain("Untranslated system text", translated);
        Assert.DoesNotContain("Nicht übersetzter Systemtext", translated);
        foreach (var term in retained) Assert.Contains(term, translated);
    }
}
