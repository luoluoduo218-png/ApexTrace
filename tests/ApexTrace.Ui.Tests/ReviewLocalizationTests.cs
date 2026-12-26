using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Controls;
using ApexTrace.Analysis;
using ApexTrace.App;
using static ApexTrace.App.LocalizationManager;

namespace ApexTrace.Ui.Tests;

// The selected language is shared with the rest of the WPF application.
[CollectionDefinition("Review languages", DisableParallelization = true)]
public sealed class ReviewLanguageCollection;

[Collection("Review languages")]
public sealed class ReviewLocalizationTests : IDisposable
{
    private readonly string _previous = CurrentLanguage;
    public void Dispose() => SetLanguage(_previous, notify: false);

    [Fact]
    public void LeavingAPageDetachesItsLabelsAndReturningPreservesTheSource()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var root = new Grid();
                var label = new TextBlock { Text = "距离" };
                var type = typeof(LocalizationBehavior);
                const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
                var state = Activator.CreateInstance(type.GetNestedType("WindowState", BindingFlags.NonPublic)!, true);
                void Scan() => type.GetMethod("Scan", flags)!.Invoke(null, [root, state]);
                SetLanguage(EnglishLanguage, notify: false);
                root.Children.Add(label);
                Scan();
                Assert.Equal("Distance", label.Text);
                root.Children.Clear();
                Scan();
                SetLanguage(GermanLanguage, notify: false);
                type.GetMethod("RefreshTracked", flags)!.Invoke(null, [state]);
                Assert.Equal("Distance", label.Text);
                root.Children.Add(label);
                Scan();
                Assert.Equal("Distanz", label.Text);
                root.Children.Clear();
                Scan();
                label.Text = "距离";
                Assert.Equal("距离", label.Text);
            }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void GridHeader_TracksTheColumnBeforeAnyCellsAreRendered()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var grid = new DataGrid();
                var column = new DataGridTextColumn { Header = "距离" };
                grid.Columns.Add(column);
                var type = typeof(LocalizationBehavior);
                const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
                var state = Activator.CreateInstance(type.GetNestedType("WindowState", BindingFlags.NonPublic)!, true);
                SetLanguage(EnglishLanguage, notify: false);
                type.GetMethod("Visit", flags)!.Invoke(null, [grid, state]);
                Assert.Equal("Distance", column.Header);
                var refresh = type.GetMethod("RefreshTracked", flags)!;
                SetLanguage(GermanLanguage, notify: false);
                refresh.Invoke(null, [state]);
                Assert.Equal("Distanz", column.Header);
                SetLanguage(ChineseLanguage, notify: false);
                refresh.Invoke(null, [state]);
                Assert.Equal("距离", column.Header);
            }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Theory]
    [InlineData(EnglishLanguage)]
    [InlineData(GermanLanguage)]
    public void Guide_CoversEveryConditionAndValidationStep(string language)
    {
        SetLanguage(language, notify: false);
        var guide = SetupAdviceCatalog.Create(5);
        Assert.NotEmpty(guide);
        foreach (var item in guide)
        {
            AssertLocalized(item.Scope);
            AssertLocalized(item.Title);
            Assert.All(item.ValidationSteps, source => AssertLocalized(source));
            Assert.All(item.Evidence, source => AssertLocalized(source));
        }
        Assert.Contains("2 °C", Translate(guide.Single(i => i.Scope == "前轮胎压").ValidationSteps[0]));
    }

    [Theory]
    [InlineData(EnglishLanguage, "FL", "FR", "reduce", "raise")]
    [InlineData(GermanLanguage, "VL", "VR", "senken", "erhöhen")]
    public void Diagnosis_KeepsWheelLocationsDirectionsAndMeasuredValues(
        string language, string left, string right, string lower, string higher)
    {
        SetLanguage(language, notify: false);
        AssertLocalized("驾驶段 2 · 圈 3、4、5 · 3/4 圈复现", "2", "3, 4, 5", "3/4");
        AssertLocalized("弯组 5 · 1510–1590 m   ·   介入 15.9%", "Z5", "1510–1590 m", "15.9");
        AssertLocalized("3 圈满足油门 ≥65%、刹车 <5%的时长共 5.82 s，TC 介入 0.24 s。",
            "3", "≥65", "<5", "5.82 s", "TC", "0.24 s");
        AssertLocalized("5 圈满足刹车 ≥15%的时长共 3,37 s，ABS 介入 2,02 s。", "≥15", "3,37 s", "ABS", "2,02 s");
        AssertLocalized("各圈该阶段平均刹车开度相差 2.4 个百分点，平均车速相差 1.7 km/h。", "2.4", "1.7 km/h");
        AssertLocalized("左前轮胎面中部重复偏热", left);
        AssertLocalized("转向区间累计 1.30 s。左前轮行驶胎压均值 157.7 kPa。", left, "1.30 s", "157.7 kPa");
        AssertLocalized("胎面中部相对两肩均温偏热 3.4 °C，和右前轮的同一温差平均相差 2.1 °C。",
            right, "3.4 °C", "2.1 °C");
        AssertLocalized("若暖胎后热压也高于该轮目标范围且车库允许，仅试验降低左前轮冷态胎压。目标未知或固定设置时保持原值。",
            left, lower);
        AssertLocalized("若暖胎后热压也低于该轮目标范围且车库允许，仅试验提高右前轮冷态胎压。目标未知或固定设置时保持原值。",
            right, higher);
        AssertLocalized("缺少车载设置或制动偏置，近期有效圈暂时无法合并比较。开启 LMU 实时采集。保持车载设置、轮胎和天气一致，在同一驾驶段连续完成至少 3 个节奏相近的有效圈。", "LMU", "3");
    }

    [Theory]
    [InlineData(EnglishLanguage, "Group A")]
    [InlineData(GermanLanguage, "Gruppe A")]
    public void Trial_KeepsGroupIdsLimitsAndSettings(string language, string groupA)
    {
        SetLanguage(language, notify: false);
        AssertLocalized(SetupTrialResult.Compare([], []).Status, "A", "B", "3");
        AssertLocalized("至少各选 3 个有效圈。A 还差 1 圈，B 还差 2 圈。", "A · 1", "B · 2");
        AssertLocalized("A 组 · 单轮磨损相差超过 6 个百分点", groupA, "6");
        AssertLocalized("两组条件不匹配 · 油量相差超过 12 L", "12 L");
        AssertLocalized("Medium · 油量 16.2–22.6 L · 赛道 24.0 °C", "Medium", "16.2–22.6 L", "24.0 °C");
        AssertLocalized("后制动偏置  41.0% → 41.5%   /   前防倾杆  5 → 7", "41.0% → 41.5%", "5 → 7");
        AssertLocalized("#2 计时冲突", "#2");
        AssertLocalized("同段对比");
        AssertLocalized("正值在右，每个弯组独立缩放。");
        foreach (var input in new[] { "TC 介入占比", "ABS 介入时长", "ABS 制动均值", "TC 高油门时长", "TC 油门均值",
            "左前 出口车速", "右前 入口车速", "左后 中部相对两肩温差", "右后 区间用时",
            "右后 胎压", "左前 左肩温度", "右前 右肩温度", "左前 中部温度" })
            AssertLocalized($"1550–1600 m · {input}", "1550–1600 m");
    }

    [Theory]
    [InlineData(EnglishLanguage, "Setup advice", "Lap")]
    [InlineData(GermanLanguage, "Setup-Tipps", "Runde")]
    public void Review_PreservesLayoutAndChannelNames(string language, string setup, string lap)
    {
        SetLanguage(language, notify: false);
        Assert.Equal(setup, Translate("调校建议"));
        Assert.Equal($"{lap} 4", Translate("圈 4"));
        AssertLocalized("已打开 Track of the Americas，3 个有效完整圈。", "Track of the Americas", "3");
        AssertLocalized("从原生车辆设置元数据读取 2 个 VM_/WM_ 调校字段；ApexTrace 不修改游戏调教文件。 原始游戏数据已完整归档：2 个遥测/事件表，16,700 行。本次记录包含：Brake、TC。未找到同目录 config.json，无法核对关闭的通道；游戏未写入原始记录的数据不能事后恢复。",
            "VM_/WM_", "16,700", "Brake, TC", "config.json");
        AssertLocalized("先进入 LMU 赛道并启用 Enable Plugins，或从记录库打开之前的驾驶记录。", "LMU", "Enable Plugins");
        AssertLocalized("当前相对参考 · 上右 / 下左");
        AssertLocalized("晚 4.9 m", "4.9 m");
        AssertLocalized("同位置入弯速度");
        Assert.Equal("未收录布局 · 1208", Translate("未收录布局 · 1208"));
        Assert.Equal("v0.5.0 · ApexTrace", Translate("v0.5.0 · ApexTrace"));
    }

    private static void AssertLocalized(string source, params string[] retained)
    {
        var text = Translate(source);
        Assert.False(string.IsNullOrWhiteSpace(text));
        Assert.DoesNotMatch(@"[\p{IsCJKUnifiedIdeographs}]", text);
        Assert.DoesNotContain("Untranslated system text", text);
        Assert.DoesNotContain("Nicht übersetzter Systemtext", text);
        foreach (var value in retained) Assert.Contains(value, text);
    }
}
