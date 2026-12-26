using ApexTrace.Core;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ApexTrace.Analysis;

public enum SetupParameter
{
    ColdPressureFL, ColdPressureFR, ColdPressureRL, ColdPressureRR,
    FrontAntiRollBar, RearAntiRollBar, FrontRideHeight, RearRideHeight,
    FrontWing, RearWing, TireCompound, Abs, TractionControl
}

/// <summary>Permitted physical directions from the current setting, never
/// inferred from an integer map index. Pressure targets are hot running kPa.
/// For a compound, Increase means a confirmed, legal longer-wearing alternative.</summary>
public sealed record SetupRange(SetupParameter Parameter, bool CanDecrease, bool CanIncrease,
    double? TargetMinKpa = null, double? TargetMaxKpa = null, string? Alternative = null);

/// <summary>CanDecrease / CanIncrease bound what can be confirmed manually.
/// DirectionKnown indicates an automatic, independently verified direction.</summary>
public sealed record SetupCapability(SetupParameter Parameter, bool CanDecrease, bool CanIncrease,
    bool DirectionKnown, string Source, string NativeValue);

/// <summary>The garage confirmation is scoped to one vehicle and one recording.</summary>
public sealed record SetupGarage(Guid SessionId, string Vehicle, bool FixedSetup, IReadOnlyList<SetupRange> Ranges)
{
    public bool Symmetric { get; init; }

    public static IReadOnlyList<SetupCapability> Inspect(TelemetrySession session) =>
        Read(session.Metadata.SetupJson, out _, out _);

    public static bool IsFixed(TelemetrySession session)
    {
        Read(session.Metadata.SetupJson, out var locked, out _);
        return locked;
    }

    public static bool IsSymmetric(TelemetrySession session)
    {
        Read(session.Metadata.SetupJson, out _, out var symmetric);
        return symmetric;
    }

    public static SetupGarage? Resolve(TelemetrySession session, SetupGarage? garage = null)
    {
        var metadata = session.Metadata;
        if (metadata.SessionId == Guid.Empty || string.IsNullOrWhiteSpace(metadata.VehicleName)
            || metadata.VehicleName.Trim().ToUpperInvariant() is "UNKNOWN VEHICLE" or "UNKNOWN" or "N/A" or "-" or "未知")
            return null;
        if (garage != null && (garage.SessionId != metadata.SessionId || garage.Ranges == null
            || !metadata.VehicleName.Trim().Equals(garage.Vehicle?.Trim(), StringComparison.OrdinalIgnoreCase))) return null;
        var available = Read(metadata.SetupJson, out var locked, out var symmetric);
        if (locked || garage?.FixedSetup == true)
            return new(metadata.SessionId, metadata.VehicleName, true, []) { Symmetric = symmetric };
        var ranges = new List<SetupRange>();
        foreach (var item in available)
        {
            var declared = garage?.Ranges.Where(r => r != null && r.Parameter == item.Parameter).ToArray();
            if (declared != null && declared.Length != 1 || declared == null && !item.DirectionKnown) continue;
            var user = declared?[0];
            bool decrease = item.CanDecrease && (user?.CanDecrease ?? true);
            bool increase = item.CanIncrease && (user?.CanIncrease ?? true);
            if (!decrease && !increase) continue;
            bool target = item.Parameter <= SetupParameter.ColdPressureRR
                && user?.TargetMinKpa is > 0 and < 500 && user.TargetMaxKpa is > 0 and < 500
                && user.TargetMinKpa < user.TargetMaxKpa;
            var alternative = item.Parameter == SetupParameter.TireCompound ? user?.Alternative?.Trim() : null;
            if (alternative != null && (alternative.Length is 0 or > 64 || alternative.Any(char.IsControl)
                || Unavailable(alternative) || CompoundName(alternative) is "" or "WET" or "INTER")) alternative = null;
            ranges.Add(new(item.Parameter, decrease, increase,
                target ? user!.TargetMinKpa : null, target ? user!.TargetMaxKpa : null, alternative));
        }
        if (symmetric)
        {
            var original = ranges.ToArray();
            ranges.RemoveAll(r => r.Parameter <= SetupParameter.ColdPressureRR);
            foreach (var r in original.Where(r => r.Parameter <= SetupParameter.ColdPressureRR))
            {
                var mate = original.FirstOrDefault(x => x.Parameter == (SetupParameter)((int)r.Parameter ^ 1));
                bool down = r.CanDecrease && mate?.CanDecrease == true;
                bool up = r.CanIncrease && mate?.CanIncrease == true;
                if (down || up) ranges.Add(r with { CanDecrease = down, CanIncrease = up });
            }
            ranges.Sort((a, b) => a.Parameter.CompareTo(b.Parameter));
        }
        return garage == null && ranges.Count == 0 ? null :
            new SetupGarage(metadata.SessionId, metadata.VehicleName, false, ranges.ToArray()) { Symmetric = symmetric };
    }

    internal SetupRange? Allowed(SetupParameter parameter, bool increase) => FixedSetup ? null :
        Ranges.FirstOrDefault(r => r.Parameter == parameter && (increase ? r.CanIncrease : r.CanDecrease));

    internal static bool MoreDurable(string current, string alternative)
    {
        var a = CompoundName(current);
        var b = CompoundName(alternative);
        if (a == b || a is "" or "WET" or "INTER" || b is "" or "WET" or "INTER") return false;
        // Only use the familiar dry-compound ordering to veto a contradictory
        // confirmation. Custom names still require the driver's explicit choice.
        string[] order = ["SUPER SOFT", "SOFT", "MEDIUM", "HARD"];
        int from = Array.IndexOf(order, a), to = Array.IndexOf(order, b);
        return from < 0 || to < 0 || to > from;
    }

    internal static string CompoundName(string name)
    {
        var label = new string(name.ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
        label = label.Replace("COMPOUND", "").Replace("TYRES", "").Replace("TIRES", "")
            .Replace("TYRE", "").Replace("TIRE", "").Replace("SLICK", "").Replace("DRY", "")
            .Replace("配方", "").Replace("轮胎", "").Replace("胎", "");
        // Front/rear names can include a manufacturer's prefix, translated
        // names or an abbreviation in parentheses, e.g. "Medium (M)".
        if (label.Contains("INTERMEDIATE") || label.Contains("半雨")) return "INTER";
        if (label.Contains("WET") || label.Contains("RAIN") || label.Contains('雨')) return "WET";
        if (label.Contains("MEDIUM") || label.Contains("中性") || label.Contains("MITTEL")) return "MEDIUM";
        if (label.Contains("HARD") || label.Contains("HART") || label.Contains('硬')) return "HARD";
        if (label.Contains("SUPERSOFT") || label.Contains("超软")) return "SUPER SOFT";
        if (label.Contains("SOFT") || label.Contains("WEICH") || label.Contains('软')) return "SOFT";
        return label switch
        {
            "" or "NA" or "UNKNOWN" or "NOTAVAILABLE" or "NOTAPPLICABLE" or "UNAVAILABLE"
                or "NONE" or "NULL" or "无" or "未知" or "不可用" => "",
            "M" or "MED" or "中" or "中等" => "MEDIUM",
            "H" => "HARD", "S" => "SOFT", "SS" => "SUPER SOFT",
            "W" or "湿" or "REGEN" => "WET",
            "I" or "INTER" => "INTER",
            _ => label
        };
    }

    private static SetupCapability[] Read(string? raw, out bool locked, out bool symmetric)
    {
        JsonElement root = default;
        if (!string.IsNullOrWhiteSpace(raw))
        {
            try { root = JsonSerializer.Deserialize<JsonElement>(raw); }
            catch (JsonException) { /* No usable automatic permissions. */ }
        }
        var fixedSetup = Flag(root, "fixedSetup") == true || Flag(root, "isFixedSetup") == true
            || Flag(root, "setupLocked") == true || Flag(root, "isSetupFixed") == true
            || Flag(root, "locked") == true || Flag(root, "isLocked") == true;
        locked = fixedSetup;
        symmetric = Flag(root, "symmetric") == true;
        var fields = root.ValueKind == JsonValueKind.Object
            ? root.EnumerateObject().ToLookup(p => p.Name, p => p.Value, StringComparer.OrdinalIgnoreCase)
            : null;
        bool wheels = Keys(SetupParameter.TireCompound, true).Any(k => fields?.Contains(k) == true);
        return Enum.GetValues<SetupParameter>().Select(parameter =>
        {
            var keys = Keys(parameter, wheels);
            var found = keys.SelectMany(key => fields?[key] ?? []).ToArray();
            if (!fixedSetup && found.Length == 0)
                return new SetupCapability(parameter, true, true, false, "车库确认", "");
            var values = found.Select(p => Text(p, "stringValue")).Where(v => v.Length > 0).Distinct();
            string text = string.Join(" / ", values);
            SetupCapability Blocked() => new(parameter, false, false, false, "LMU", text);
            if (fixedSetup || keys.Any(k => fields?[k].Count() != 1)) return Blocked();
            if (parameter == SetupParameter.TireCompound && wheels &&
                Keys(parameter, false).SelectMany(key => fields?[key] ?? []).Any(Restricted)) return Blocked();
            bool down = true, up = true, known = true;
            foreach (var entry in found)
            {
                string display = Text(entry, "stringValue");
                if (Restricted(entry)
                    || !Index(entry, "minValue", out int min) || !Index(entry, "maxValue", out int max)
                    || !Index(entry, "value", out int current) || current < min || current > max || max - min <= 1)
                    return Blocked();
                // LMU uses an exclusive upper stop for several menu indices.
                // A current index equal to max is also treated as an endpoint.
                bool decrease = current > min, increase = current < max - 1;
                bool physical = PhysicalDirection(parameter, display);
                if (parameter is SetupParameter.FrontAntiRollBar or SetupParameter.RearAntiRollBar)
                {
                    if (display.Contains("最软") || display.Contains("softest", StringComparison.OrdinalIgnoreCase))
                        decrease = false;
                    if (display.Contains("最硬") || display.Contains("stiffest", StringComparison.OrdinalIgnoreCase))
                        increase = false;
                }
                if (!physical && (current <= min || current >= max - 1)) return Blocked();
                down &= decrease;
                up &= increase;
                known &= physical && Flag(entry, "available") == true && Flag(entry, "isFreeSetting") == true;
            }
            return new(parameter, down, up, known, "LMU", text);
        }).ToArray();
    }

    private static string[] Keys(SetupParameter parameter, bool perWheelCompounds) => parameter switch
    {
        SetupParameter.ColdPressureFL => ["WM_PRESSURE-W_FL"],
        SetupParameter.ColdPressureFR => ["WM_PRESSURE-W_FR"],
        SetupParameter.ColdPressureRL => ["WM_PRESSURE-W_RL"],
        SetupParameter.ColdPressureRR => ["WM_PRESSURE-W_RR"],
        SetupParameter.FrontRideHeight => ["WM_RIDEHEIGHT-W_FL", "WM_RIDEHEIGHT-W_FR"],
        SetupParameter.RearRideHeight => ["WM_RIDEHEIGHT-W_RL", "WM_RIDEHEIGHT-W_RR"],
        SetupParameter.FrontAntiRollBar => ["VM_FRONT_ANTISWAY"],
        SetupParameter.RearAntiRollBar => ["VM_REAR_ANTISWAY"],
        SetupParameter.FrontWing => ["VM_FRONT_WING"],
        SetupParameter.RearWing => ["VM_REAR_WING"],
        SetupParameter.Abs => ["VM_ANTILOCKBRAKESYSTEMMAP"],
        SetupParameter.TractionControl => ["VM_TRACTIONCONTROLMAP"],
        SetupParameter.TireCompound when perWheelCompounds =>
            ["WM_COMPOUND-W_FL", "WM_COMPOUND-W_FR", "WM_COMPOUND-W_RL", "WM_COMPOUND-W_RR"],
        SetupParameter.TireCompound => ["VM_FRONT_TIRE_COMPOUND", "VM_REAR_TIRE_COMPOUND"],
        _ => []
    };

    private static bool PhysicalDirection(SetupParameter parameter, string display)
    {
        // A map or P-number is not a physical unit. ABS, TC and compound
        // ordering can vary between cars, so never assume index polarity.
        string? units = parameter switch
        {
            <= SetupParameter.ColdPressureRR => "kPa|psi|bar|千帕",
            SetupParameter.FrontRideHeight or SetupParameter.RearRideHeight => "mm|cm|in|毫米|厘米",
            SetupParameter.FrontWing or SetupParameter.RearWing => "°|deg|度",
            SetupParameter.FrontAntiRollBar or SetupParameter.RearAntiRollBar => "N/mm|Nm/deg|N·m/°",
            _ => null
        };
        return units != null && Regex.IsMatch(display, @"^[+-]?\d+(?:[.,]\d+)?\s*(?:" + units + ")$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static bool Unavailable(string display) => display.Trim().ToLowerInvariant() is
        "n/a" or "none" or "na" or "fixed" or "locked" or "non-adjustable" or "not adjustable" or "unavailable"
        or "n.a." or "not applicable" or "无" or "固定" or "不可调" or "不可用" or "未知" or "-" or "--";

    private static bool Restricted(JsonElement entry) =>
        Flag(entry, "available") == false || Flag(entry, "isFreeSetting") == false
        || Flag(entry, "locked") == true || Flag(entry, "isLocked") == true
        || Unavailable(Text(entry, "stringValue"));

    private static bool? Flag(JsonElement item, string key) =>
        bool.TryParse(Text(item, key), out var value) ? value : null;

    private static bool Index(JsonElement item, string key, out int index)
    {
        index = 0;
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(key, out var number)
            || number.ValueKind != JsonValueKind.Number || !number.TryGetDouble(out var d)
            || d is not (>= 0 and < 100000) || d != Math.Truncate(d)) return false;
        index = (int)d;
        return true;
    }

    private static string Text(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var field)
        ? field.ToString().Trim() : "";
}
