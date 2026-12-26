using ApexTrace.Core;
using static ApexTrace.Analysis.SetupParameter;

namespace ApexTrace.Analysis.Tests;

public sealed class SetupGarageTests
{
    private static TelemetrySession WithSetup(string? json)
    {
        var session = SetupDiagnosisTests.Drive();
        return session with { Metadata = session.Metadata with { SetupJson = json } };
    }

    [Fact]
    public void OnlyNativePhysicalUnitsWithFreeAndAvailableRangesAreAutomatic()
    {
        var session = WithSetup("""
           {
             "symmetric":true,
             "WM_PRESSURE-W_FL":{"available":true,"isFreeSetting":true,"minValue":0,"maxValue":75,"value":0,"stringValue":"136 千帕"},
             "WM_PRESSURE-W_FR":{"available":true,"isFreeSetting":true,"minValue":0,"maxValue":75,"value":2,"stringValue":"138 kPa"},
             "WM_RIDEHEIGHT-W_FL":{"available":true,"isFreeSetting":true,"minValue":0,"maxValue":26,"value":0,"stringValue":"5.0 cm"},
             "WM_RIDEHEIGHT-W_FR":{"available":true,"isFreeSetting":true,"minValue":0,"maxValue":26,"value":3,"stringValue":"5.3 cm"},
             "VM_FRONT_ANTISWAY":{"available":true,"isFreeSetting":true,"minValue":0,"maxValue":8,"value":4,"stringValue":"P4"},
             "VM_REAR_ANTISWAY":{"available":true,"isFreeSetting":true,"minValue":0,"maxValue":8,"value":1,"stringValue":"P1 (最软)"},
             "VM_REAR_WING":{"available":true,"isFreeSetting":true,"minValue":0,"maxValue":7,"value":6,"stringValue":"4.50 度"},
             "VM_ANTILOCKBRAKESYSTEMMAP":{"available":true,"isFreeSetting":true,"minValue":0,"maxValue":10,"value":9,"stringValue":"9 (Understeer)"}
           }
           """);
        var caps = SetupGarage.Inspect(session).ToDictionary(c => c.Parameter);
        Assert.True(SetupGarage.IsSymmetric(session));
        Assert.False(SetupGarage.IsFixed(session));
        Assert.False(caps[ColdPressureFL].CanDecrease);
        Assert.True(caps[ColdPressureFL].CanIncrease && caps[ColdPressureFL].DirectionKnown);
        Assert.Equal("138 kPa", caps[ColdPressureFR].NativeValue);
        Assert.Equal("LMU", caps[FrontAntiRollBar].Source);
        Assert.True(caps[FrontAntiRollBar].CanDecrease && caps[FrontAntiRollBar].CanIncrease);
        Assert.False(caps[FrontAntiRollBar].DirectionKnown);
        Assert.False(caps[RearAntiRollBar].CanDecrease);
        Assert.False(caps[Abs].CanDecrease || caps[Abs].CanIncrease);
        Assert.True(caps[RearWing].CanDecrease);
        Assert.False(caps[RearWing].CanIncrease);
        Assert.False(caps[FrontRideHeight].CanDecrease);
        Assert.True(caps[FrontRideHeight].CanIncrease);
        var automatic = SetupGarage.Resolve(session)!;
        Assert.True(automatic.Symmetric);
        Assert.Equal(new[] { ColdPressureFL, ColdPressureFR, FrontRideHeight, RearWing },
            automatic.Ranges.Select(r => r.Parameter));
        var confirmed = SetupGarage.Resolve(session, new(session.Metadata.SessionId, "GT", false,
            [new(ColdPressureFL, true, true, 170, 175), new(ColdPressureFR, true, true), new(FrontAntiRollBar, true, false),
                new(RearAntiRollBar, true, false), new(Abs, true, true), new(RearWing, false, true)]))!;
        Assert.Equal(new[] { new SetupRange(ColdPressureFL, false, true, 170, 175), new SetupRange(ColdPressureFR, false, true),
            new SetupRange(FrontAntiRollBar, true, false) }, confirmed.Ranges);
    }

    [Theory]
    [InlineData("false", "true", "135 kPa", 4, 6)]
    [InlineData("true", "false", "135 kPa", 4, 6)]
    [InlineData("true", "true", "N/A", 4, 6)]
    [InlineData("true", "true", "Non-adjustable", 4, 6)]
    [InlineData("true", "true", "固定", 4, 6)]
    [InlineData("true", "true", "135 kPa", 0, 1)]
    [InlineData("true", "true", "135 kPa", 8, 6)]
    [InlineData("true", "true", "P1", 0, 6)]
    public void ConfirmationsCannotOverrideNativeRestrictions(string available, string free, string display,
        int value, int maximum)
    {
        var session = WithSetup($$"""
           { "WM_PRESSURE-W_RL":{"available":{{available}},"isFreeSetting":{{free}},
             "minValue":0,"maxValue":{{maximum}},"value":{{value}},"stringValue":"{{display}}"} }
           """);
        var item = Assert.Single(SetupGarage.Inspect(session), c => c.Parameter == ColdPressureRL);
        Assert.False(item.CanDecrease || item.CanIncrease);
        Assert.Empty(SetupGarage.Resolve(session, new(session.Metadata.SessionId, "GT", false,
            [new(ColdPressureRL, true, true)]))!.Ranges);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"VM_unrelated":false}""")]
    public void UnknownMetadataNeverConfirmsDirectionsWithoutUserInput(string? raw)
    {
        var s = WithSetup(raw);
        Assert.Null(SetupGarage.Resolve(s));
        var local = new SetupGarage(s.Metadata.SessionId, "GT", false, [new(RearWing, false, true)]);
        Assert.Equal(local.Ranges, SetupGarage.Resolve(s, local)!.Ranges);
        Assert.Null(SetupGarage.Resolve(s, local with { SessionId = Guid.NewGuid() }));
        Assert.Null(SetupGarage.Resolve(s, local with { Vehicle = "Different" }));
        Assert.Empty(SetupGarage.Resolve(s, local with { FixedSetup = true })!.Ranges);
        Assert.Empty(SetupGarage.Resolve(s, local with { Ranges = [.. local.Ranges, .. local.Ranges] })!.Ranges);
    }

    [Fact]
    public void NativeFixedSetupTakesPrecedenceOverOpenControlsAndManualOverrides()
    {
        var s = WithSetup("""
            {"fixedSetup":true, "VM_FRONT_WING":{"available":true,"isFreeSetting":true,
             "minValue":0,"maxValue":8,"value":2,"stringValue":"3 deg"}}
            """);
        Assert.True(SetupGarage.IsFixed(s));
        Assert.All(SetupGarage.Inspect(s), r => Assert.False(r.CanDecrease || r.CanIncrease));
        var info = new EvidenceRecommendationEngine().Diagnose(s, new(s.Metadata.SessionId, "GT",
            false, [new(FrontWing, true, true)]));
        Assert.True(info.Garage!.FixedSetup);
        Assert.Empty(info.Garage.Ranges);
        Assert.All(info.Recommendations, x => Assert.Equal("Observation", x.Type));
    }
}
