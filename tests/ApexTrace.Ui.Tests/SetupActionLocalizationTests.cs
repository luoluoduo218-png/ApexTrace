using static ApexTrace.App.LocalizationManager;

namespace ApexTrace.Ui.Tests;

[Collection("Review languages")]
public sealed class SetupActionLocalizationTests : IDisposable
{
    private readonly string _previous = CurrentLanguage;
    public void Dispose() => SetLanguage(_previous, notify: false);

    [Theory]
    [InlineData(EnglishLanguage, "FR", "raise", "rear")]
    [InlineData(GermanLanguage, "VR", "erhöhen", "hinteren")]
    public void DirectionWheelAndExactMeasurementsSurviveTranslation(
        string language, string frontRight, string raise, string rear)
    {
        SetLanguage(language, notify: false);
        string Check(string source, params string[] values)
        {
            string translated = Translate(source);
            Assert.DoesNotMatch(@"[\p{IsCJKUnifiedIdeographs}]", translated);
            Assert.All(values, token => Assert.Contains(token, translated));
            return translated;
        }
        Check("只将右前冷压提高一个可用档位。", frontRight, raise);
        Check("只将前轴两轮冷压降低一个可用档位。");
        Check("后轴两轮热压持续高于目标");
        Check("右前热压均值 176.4 kPa，确认的目标为 170.0–175.0 kPa。", frontRight, "176.4", "170.0", "175.0");
        Check("右前悬挂受力占比反复偏低", frontRight);
        Check("该轮占同轴悬挂受力的 12.7%，另一轴同侧占 39.2%。", "12.7", "39.2");
        Check("只把后防倾杆调软一个可用档位。", rear);
        Check("只把前车高提高一个可用档位。");
        Check("前轴动态车高反复偏低");
        Check("左右车高均值 16,5 mm，直线参考 42,4 mm，悬挂压缩同步增加。", "16,5", "42,4");
        Check("后轴高速弯横向滑速反复偏大");
        Check("按车速归一的两轴横向滑速差为 3.7 个百分点（168 km/h），同向相近侧向加速度的参考为 -0.8 个百分点（125 km/h）。",
            "3.7", "168 km/h", "-0.8", "125 km/h");
        Check("只试验增加前翼下压力的相邻档位。");
        Check("只试验增加后翼下压力的相邻档位。");
        Check("前后四分之一圈的平均磨耗读数相差 0.25 个百分点，末圈比首圈慢 0.93 s。", "0.25", "0.93 s");
        Check("只对照已确认可用的耐久配方 Hard。", "Hard");
        Check("轮胎配方  Medium → Hard", "Medium → Hard");
        Check("介入时最大纵向胎面滑速与车速之比均值为 12.1%，直线参考为 0.7%。", "12.1", "0.7");
        Check("只试验干预更强的相邻 ABS 映射。", "ABS");
        Check("只试验干预更强的相邻 TC 映射。", "TC");
        Check("100–150 m · 前轴 横向滑速差", "100–150 m");
        Check("100–150 m · 右前 悬挂受力占比", "100–150 m", frontRight);
        Check("单凭胎温不能确定冷压方向。目标未知或证据不足时保持原值。");
        Check("保持设置不变，在同一位置复测并检查驾驶动作。");
        Check("若稳定性、区间用时或圈时变差，恢复 A 组基线。", "A");
    }
}
