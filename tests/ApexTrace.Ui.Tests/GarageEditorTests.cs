using ApexTrace.App;
using ApexTrace.Core;
using static ApexTrace.Analysis.SetupParameter;

namespace ApexTrace.Ui.Tests;

public sealed class GarageEditorTests
{
    private static TelemetrySession Record(string? json = null)
    {
        var meta = new SessionMetadata(1, Guid.NewGuid(), "Track", "Layout", "GT", "GT3", "Practice",
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, TelemetryDataSource.LmuSharedMemory,
            "", null, null, true, "", json);
        return new(1, meta, [], [], new(1, meta.TrackName, "", TrackGeometrySource.RuntimeReconstruction,
            null, "", [], ""), [], []);
    }

    [Fact]
    public void CopyOnlyTouchesConfirmedWheelsAndNeverGrantsPermission()
    {
        var session = Record();
        var editor = new GarageEditor(session);
        Assert.Equal(13, editor.Options.Count);
        Assert.Equal(0, editor.Count);
        var fl = editor.Options.Single(o => o.Parameter == ColdPressureFL);
        var rr = editor.Options.Single(o => o.Parameter == ColdPressureRR);
        fl.Less = true;
        fl.Low = "170,5";
        fl.High = "175.5";
        Assert.False(editor.CanCopy);
        rr.More = true;
        Assert.True(editor.CanCopy);
        editor.CopyFrontLeftTargetCommand.Execute(null);
        var ranges = editor.Read(session)!.Ranges;
        Assert.Equal(2, ranges.Count);
        Assert.All(ranges, r => { Assert.Equal(170.5, r.TargetMinKpa); Assert.Equal(175.5, r.TargetMaxKpa); });
        Assert.True(rr.More);
        Assert.False(rr.Less);
        Assert.Empty(editor.Options.Single(o => o.Parameter == ColdPressureRL).Low);
        rr.High = "165";
        Assert.Null(editor.Read(session));
        Assert.NotEmpty(editor.Error);
        rr.High = "";
        Assert.Null(editor.Read(session));
        rr.Low = "";
        Assert.NotNull(editor.Read(session));
        Assert.Empty(editor.Error);
        Assert.Null(editor.Read(Record()));
    }

    [Fact]
    public void NativeLimitAlsoRestrictsLinkedWheelAndFixedEventWins()
    {
        var session = Record("""
            {"symmetric":true,"WM_PRESSURE-W_FR":{"available":true,"isFreeSetting":true,
             "minValue":0,"maxValue":12,"value":0,"stringValue":"145 kPa"}}
            """);
        var editor = new GarageEditor(session);
        var fl = editor.Options.Single(o => o.Parameter == ColdPressureFL);
        var fr = editor.Options.Single(o => o.Parameter == ColdPressureFR);
        Assert.True(editor.Symmetric);
        Assert.False(fl.AllowsLess);
        Assert.False(fr.AllowsLess);
        fl.More = true;
        Assert.True(fr.More);
        Assert.Equal(2, editor.Count);
        Assert.All(editor.Read(session)!.Ranges, r => Assert.False(r.CanDecrease));
        editor.FixedSetup = true;
        Assert.False(editor.Editable);
        Assert.Empty(editor.Read(session)!.Ranges);
        var locked = Record("""{"fixedSetup":true}""");
        var fixedEditor = new GarageEditor(locked);
        Assert.False(fixedEditor.CanChangeRule);
        fixedEditor.FixedSetup = false;
        Assert.True(fixedEditor.Read(locked)!.FixedSetup);
    }

    [Fact]
    public void CompoundRequiresAnExplicitDryAlternativeAndRecordedIndexesGrantNothing()
    {
        var session = Record();
        var editor = new GarageEditor(session, recorded: new(
            new(1, 1, 0, 100, 100, true, true, 10000), "", 30, 22, 0, 0, "Soft", "Soft",
            new(3, 3, 3, 5, 0, 0, 2, 0), .5));
        var tyre = editor.Options.Single(o => o.Parameter == TireCompound);
        Assert.Equal("Soft", tyre.Value);
        Assert.Equal("#2", editor.Options.Single(o => o.Parameter == FrontAntiRollBar).Value);
        Assert.Equal("—", editor.Options.Single(o => o.Parameter == ColdPressureFL).Value);
        Assert.Empty(editor.Read(session)!.Ranges);
        tyre.More = true;
        Assert.Null(editor.Read(session));
        tyre.Alternative = "Wet";
        Assert.Null(editor.Read(session));
        tyre.Alternative = "Medium";
        Assert.Equal("Medium", Assert.Single(editor.Read(session)!.Ranges).Alternative);
    }
}
