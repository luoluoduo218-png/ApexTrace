using System.Globalization;
using ApexTrace.Analysis;
using ApexTrace.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using static ApexTrace.Analysis.SetupParameter;

namespace ApexTrace.App;

/// <summary>Directions are physical changes in the user's garage. A checkbox
/// does not imply a recommendation or a numerical step size.</summary>
public sealed partial class GarageOption : ObservableObject
{
    private readonly SetupCapability _capability;
    private readonly Action<GarageOption> _changed;
    public SetupParameter Parameter => _capability.Parameter;
    public bool AllowsLess { get; }
    public bool AllowsMore { get; }
    public bool IsPressure => Parameter is >= ColdPressureFL and <= ColdPressureRR;
    public bool IsCompound => Parameter == TireCompound;
    public bool Locked => !AllowsLess && !AllowsMore;
    public bool Selected => AllowsLess && Less || AllowsMore && More;
    public string Name => Parameter switch
    {
        ColdPressureFL => "左前冷胎压", ColdPressureFR => "右前冷胎压",
        ColdPressureRL => "左后冷胎压", ColdPressureRR => "右后冷胎压",
        FrontAntiRollBar => "前防倾杆", RearAntiRollBar => "后防倾杆",
        FrontRideHeight => "前轴车高", RearRideHeight => "后轴车高",
        FrontWing => "前翼下压力", RearWing => "尾翼下压力",
        TireCompound => "轮胎配方", Abs => "ABS 干预", TractionControl => "TC 干预",
        _ => "—"
    };
    public string Value => string.IsNullOrWhiteSpace(_capability.NativeValue) ? "—" : _capability.NativeValue;
    public string Source => Locked ? "不可确认可调范围" : _capability.DirectionKnown ? "LMU 已识别" : "需车库确认";
    public string LessTitle => Parameter switch
    {
        FrontAntiRollBar or RearAntiRollBar => "可调软",
        Abs or TractionControl => "可减弱",
        _ => "可降低"
    };
    public string MoreTitle => Parameter switch
    {
        FrontAntiRollBar or RearAntiRollBar => "可调硬",
        Abs or TractionControl => "可增强",
        TireCompound => "有更耐久配方",
        _ => "可提高"
    };
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Selected))] private bool _less;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Selected))] private bool _more;
    [ObservableProperty] private string _low;
    [ObservableProperty] private string _high;
    [ObservableProperty] private string _alternative;
    partial void OnLessChanged(bool value) => _changed(this);
    partial void OnMoreChanged(bool value) => _changed(this);
    partial void OnLowChanged(string value) => _changed(this);
    partial void OnHighChanged(string value) => _changed(this);
    partial void OnAlternativeChanged(string value) => _changed(this);

    internal GarageOption(SetupCapability capability, SetupCapability? linked, SetupRange? range, Action<GarageOption> changed)
    {
        _capability = capability;
        _changed = changed;
        AllowsLess = !IsCompound && capability.CanDecrease && linked?.CanDecrease != false;
        AllowsMore = capability.CanIncrease && linked?.CanIncrease != false;
        _less = AllowsLess && range?.CanDecrease == true;
        _more = AllowsMore && range?.CanIncrease == true;
        _low = range?.TargetMinKpa?.ToString("0.###", CultureInfo.InvariantCulture) ?? "";
        _high = range?.TargetMaxKpa?.ToString("0.###", CultureInfo.InvariantCulture) ?? "";
        _alternative = range?.Alternative ?? "";
    }

    internal SetupRange? Read()
    {
        var decrease = AllowsLess && Less;
        var increase = AllowsMore && More;
        if (!decrease && !increase) return null;
        if (IsPressure && (!string.IsNullOrWhiteSpace(Low) || !string.IsNullOrWhiteSpace(High)))
        {
            static double Parse(string text) =>
                double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var n) && n is > 0 and < 500 ? n : double.NaN;
            double low = Parse(Low), high = Parse(High);
            if (!(low < high)) throw new FormatException("请补全热压目标，且下限应低于上限。");
            return new(Parameter, decrease, increase, low, high);
        }
        if (IsCompound)
        {
            var name = Alternative.Trim();
            if (name.Length is 0 or > 64 || name.Any(char.IsControl))
                throw new FormatException("请填写车库中可选的更耐久配方名称。");
            return new(Parameter, false, true, Alternative: name);
        }
        return new(Parameter, decrease, increase);
    }
}

public sealed partial class GarageEditor : ObservableObject
{
    public IReadOnlyList<GarageOption> Options { get; }
    public bool Symmetric { get; }
    public bool CanChangeRule { get; }
    private bool _linking;
    private readonly Guid _sessionId;
    private readonly string _vehicle;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Editable)), NotifyPropertyChangedFor(nameof(Count))]
    private bool _fixedSetup;
    [ObservableProperty] private string _error = "";
    [ObservableProperty] private bool _dirty;

    public bool Editable => !FixedSetup && _sessionId != Guid.Empty;
    public bool CanCopy => Editable && Options.First(o => o.Parameter == ColdPressureFL)
        is { Selected: true, Low.Length: > 0, High.Length: > 0 }
        && Options.Any(o => o.IsPressure && o.Parameter != ColdPressureFL && o.Selected);
    public int Count => Editable ? Options.Count(o => o.Selected) : 0;

    public GarageEditor(TelemetrySession session, SetupGarage? confirmed = null, SetupLapConditions? recorded = null)
    {
        _sessionId = session.Metadata.SessionId;
        _vehicle = session.Metadata.VehicleName;
        var available = SetupGarage.Inspect(session);
        var effective = SetupGarage.Resolve(session, confirmed);
        CanChangeRule = !SetupGarage.IsFixed(session);
        _fixedSetup = !CanChangeRule || effective?.FixedSetup == true;
        Symmetric = SetupGarage.IsSymmetric(session);
        Options = available.OrderBy(c => c.Parameter == TireCompound ? 3.5 : (double)c.Parameter).Select(c =>
        {
            var pair = Symmetric && c.Parameter <= ColdPressureRR
                ? available.FirstOrDefault(a => a.Parameter == Partner(c.Parameter)) : null;
            // Shared memory can show the selected group's map indices or
            // compound even when its garage range is completely unknown.
            var display = string.IsNullOrWhiteSpace(c.NativeValue) && recorded != null
                ? c with { NativeValue = RecordedValue(c.Parameter, recorded) } : c;
            return new GarageOption(display, pair, effective?.Ranges.FirstOrDefault(r => r.Parameter == c.Parameter), Changed);
        }).ToArray();
        if (Symmetric)
        {
            // A one-sided confirmation cannot unlock the other side.
            _linking = true;
            foreach (var o in Options.Where(o => o.IsPressure))
            {
                var other = Options.Single(item => item.Parameter == Partner(o.Parameter));
                o.Less &= other.Less;
                o.More &= other.More;
            }
            _linking = false;
        }
    }

    private static string RecordedValue(SetupParameter parameter, SetupLapConditions lap)
    {
        static string Index(byte? index) => index is > 0 and < 255 ? $"#{index}" : "";
        return parameter switch
        {
            TireCompound => string.Join(" / ", new[] { lap.FrontCompound, lap.RearCompound }
                .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct()),
            Abs => Index(lap.Controls?.Abs),
            TractionControl => Index(lap.Controls?.TractionControl),
            FrontAntiRollBar => Index(lap.Controls?.FrontAntiRollBar),
            RearAntiRollBar => Index(lap.Controls?.RearAntiRollBar),
            _ => ""
        };
    }

    private static SetupParameter Partner(SetupParameter p) => p switch
    {
        ColdPressureFL => ColdPressureFR, ColdPressureFR => ColdPressureFL,
        ColdPressureRL => ColdPressureRR, ColdPressureRR => ColdPressureRL, _ => p
    };

    partial void OnFixedSetupChanged(bool value) => Changed(null);

    private void Changed(GarageOption? option)
    {
        if (_linking) return;
        if (Symmetric && option is { IsPressure: true })
        {
            _linking = true;
            var other = Options.First(o => o.Parameter == Partner(option.Parameter));
            other.Less = option.Less && other.AllowsLess;
            other.More = option.More && other.AllowsMore;
            _linking = false;
        }
        Dirty = true;
        Error = "";
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(CanCopy));
    }

    [RelayCommand]
    private void CopyFrontLeftTarget()
    {
        if (!CanCopy) return;
        var left = Options.First(o => o.Parameter == ColdPressureFL);
        foreach (var o in Options.Where(o => o.IsPressure && o.Selected))
        {
            o.Low = left.Low;
            o.High = left.High;
        }
    }

    public SetupGarage? Read(TelemetrySession session)
    {
        try
        {
            var requested = new SetupGarage(_sessionId, _vehicle, FixedSetup,
                FixedSetup ? [] : Options.Select(o => o.Read()).OfType<SetupRange>().ToArray());
            var verified = SetupGarage.Resolve(session, requested);
            if (verified == null) throw new FormatException("请先打开已识别车型的记录。");
            if (requested.Ranges.Any(r => r.Parameter == TireCompound && r.Alternative != null)
                && !verified.Ranges.Any(r => r.Parameter == TireCompound && r.Alternative != null))
                throw new FormatException("请填写车库中可选的更耐久配方名称。");
            Error = "";
            return verified;
        }
        catch (FormatException e) { Error = e.Message; return null; }
    }
}
