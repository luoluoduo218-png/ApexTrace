using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ApexTrace.Lmu;

namespace ApexTrace.Lmu.Tests;

public sealed class OfficialLayoutTests
{
    private const string HeaderRoot = LmuInstallationProbe.DefaultInstallationPath + @"\Support\SharedMemoryInterface";

    private sealed class InstalledSdkTheoryAttribute : TheoryAttribute
    {
        public InstalledSdkTheoryAttribute()
        {
            if (!Directory.Exists(HeaderRoot)) Skip = "Local LMU SDK not installed.";
        }
    }

    [Fact]
    public void Pack4AndOneByteBoolContract_IsStable()
    {
        Assert.Equal(3, Marshal.SizeOf<LmuHeaderLayoutV1.PackedBoolContract>());
        Assert.Equal(16, LmuHeaderLayoutV1.SharedMemoryEventCount);
        Assert.Equal(324824, LmuHeaderLayoutV1.RootSize);
        Assert.Equal(324820, LmuHeaderLayoutV1.ReadableBytes);
        Assert.Equal(LmuHeaderLayoutV1.ReadableBytes, LmuHeaderLayoutV1.TelemInfoOffset(104));
        Assert.Equal(1632, LmuHeaderLayoutV1.ScoringOffset);
        Assert.Equal(548, LmuHeaderLayoutV1.ScoringInfoSize);
        Assert.Equal(552, LmuHeaderLayoutV1.ScoringStreamSizeOffset);
        Assert.Equal(128464, LmuHeaderLayoutV1.TelemetryOffset);
        Assert.Equal(128468, LmuHeaderLayoutV1.TelemInfoArrayOffset);
        Assert.Equal(2192, LmuHeaderLayoutV1.VehicleScoringArrayOffset);
        Assert.Equal(796, LmuHeaderLayoutV1.TelemVehicleModelOffset);
        Assert.Equal(848, LmuHeaderLayoutV1.TelemWheelArrayOffset);
        Assert.Equal(692, LmuHeaderLayoutV1.TelemPhysicalSteeringWheelRangeOffset);
        Assert.Equal(704, LmuHeaderLayoutV1.TelemBatteryChargeFractionOffset);
        Assert.Equal(744, LmuHeaderLayoutV1.TelemElectricBoostMotorStateOffset);
        Assert.Equal(104, LmuHeaderLayoutV1.VehicleScoringLapDistanceOffset);
        Assert.Equal(112, LmuHeaderLayoutV1.VehicleScoringPathLateralOffset);
        Assert.Equal(120, LmuHeaderLayoutV1.VehicleScoringTrackEdgeOffset);
        Assert.Equal(104, LmuHeaderLayoutV1.ScoringVehicleCountOffset);
        Assert.Equal(0, LmuHeaderLayoutV1.VehicleScoringIdOffset);
        Assert.Equal(196, LmuHeaderLayoutV1.VehicleScoringIsPlayerOffset);
        Assert.Equal(197, LmuHeaderLayoutV1.VehicleScoringControlOffset);
        Assert.Equal(176, LmuHeaderLayoutV1.TelemWheelSurfaceTypeOffset);
        Assert.Equal(212, LmuHeaderLayoutV1.ScoringDarkCloudOffset);
    }

    [InstalledSdkTheory, Trait("Category", "LmuSdk")]
    [InlineData("InternalsPlugin.hpp", LmuHeaderLayoutV1.InternalsHeaderSha256, LmuHeaderLayoutV1.PreviousInternalsHeaderSha256)]
    [InlineData("PluginObjects.hpp", LmuHeaderLayoutV1.PluginObjectsHeaderSha256, null)]
    [InlineData("SharedMemoryInterface.hpp", LmuHeaderLayoutV1.SharedMemoryHeaderSha256, LmuHeaderLayoutV1.PreviousSharedMemoryHeaderSha256)]
    public void LocalOfficialHeaders_MatchPinnedHashes(string name, string expected, string? previous)
    {
        var path = Path.Combine(HeaderRoot, name);
        Assert.True(File.Exists(path), $"LMU official header should exist at {path}");
        using var stream = File.OpenRead(path);
        var actual = Convert.ToHexString(SHA256.HashData(stream));
        Assert.True(actual == expected || actual == previous, $"Unknown SDK header {name} with SHA256 {actual}");
        if (name == "SharedMemoryInterface.hpp")
            Assert.True(new LmuInstallationProbe().Probe().HeaderSupported, "Unverified SDK header combination.");
    }

    [Fact]
    public void Headers_OnlyAllowVerifiedCombinations()
    {
        const string main = LmuHeaderLayoutV1.SharedMemoryHeaderSha256;
        const string oldMain = LmuHeaderLayoutV1.PreviousSharedMemoryHeaderSha256;
        const string current = LmuHeaderLayoutV1.InternalsHeaderSha256;
        const string previous = LmuHeaderLayoutV1.PreviousInternalsHeaderSha256;
        const string plugin = LmuHeaderLayoutV1.PluginObjectsHeaderSha256;
        Assert.True(LmuHeaderLayoutV1.SupportsHeaders(main, current, plugin));
        Assert.True(LmuHeaderLayoutV1.SupportsHeaders(main, previous, plugin));
        Assert.True(LmuHeaderLayoutV1.SupportsHeaders(oldMain, previous, plugin));
        Assert.False(LmuHeaderLayoutV1.SupportsHeaders(oldMain, current, plugin));
        Assert.False(LmuHeaderLayoutV1.SupportsHeaders("", current, plugin));
        Assert.False(LmuHeaderLayoutV1.SupportsHeaders(main, current[..^1] + "0", plugin));
        Assert.False(LmuHeaderLayoutV1.SupportsHeaders(main, current, ""));
    }

    [Fact]
    public void SharedMemoryContract_UsesLmuNativeMap()
    {
        Assert.Equal("LMU_Data", LmuHeaderLayoutV1.SharedMemoryName);
        Assert.Equal("LMU_Data_DataEvent", LmuHeaderLayoutV1.SharedMemoryEventName);
    }

    [Fact]
    public void PlayerScoringRecord_IsJoinedByVehicleIdInsteadOfArrayIndex()
    {
        var snapshot = new byte[LmuHeaderLayoutV1.RootSize];
        const int telemetryIndex = 5;
        const int expectedScoringIndex = 1;
        const int playerId = 731;
        BitConverter.GetBytes(playerId).CopyTo(snapshot, LmuHeaderLayoutV1.TelemInfoOffset(telemetryIndex));

        BitConverter.GetBytes(111).CopyTo(snapshot, LmuHeaderLayoutV1.VehicleScoringOffset(0));
        var playerScoring = LmuHeaderLayoutV1.VehicleScoringOffset(expectedScoringIndex);
        BitConverter.GetBytes(playerId).CopyTo(snapshot, playerScoring);
        snapshot[playerScoring + LmuHeaderLayoutV1.VehicleScoringIsPlayerOffset] = 1;
        snapshot[playerScoring + LmuHeaderLayoutV1.VehicleScoringControlOffset] = 0;

        var actual = LmuSharedMemoryReader.ResolvePlayerScoringIndex(snapshot, telemetryIndex, 2);

        Assert.Equal(expectedScoringIndex, actual);
        Assert.NotEqual(telemetryIndex, actual);
    }
}
