using System.Runtime.InteropServices;

namespace ApexTrace.Lmu;

/// <summary>
/// Versioned byte layout generated from the local official LMU headers.
/// The internal SDK types have pack=4. Shared memory wrappers use native x64
/// alignment, including eight-byte size_t and tail padding. See verify-lmu-layout.py.
/// </summary>
public static class LmuHeaderLayoutV1
{
    public const string SharedMemoryName = "LMU_Data";
    public const string SharedMemoryEventName = "LMU_Data_DataEvent";

    public const string InternalsHeaderSha256 = "18E27FB025DA54EA358E84B4DC7627018CC635A7F50322174D9859AA015EDF52";
    public const string PreviousInternalsHeaderSha256 = "9B6EE8CF610FA5049B18DF580A9A9BC9EBB91346FC466584D576A6442ABCF68F";
    public const string PluginObjectsHeaderSha256 = "F65F1D2226AF1ACB277F8337FB10D8955DB384118FC36EEF95EA446BE058E247";
    public const string SharedMemoryHeaderSha256 = "A82833D5E9E277A7C3AF8802518E35EA62F4EC7C7C7C9083650282E4EDF1F8BF";
    public const string PreviousSharedMemoryHeaderSha256 = "194FF1AB39030BC811540931C8B9817258727252C9A4B35FA4734BBAA16D4DDC";

    // events is a queue of enum values, not an array of per-event counters.
    public const int SharedMemoryEventCount = 16;
    public const int VehicleCapacity = 104;

    public const int TelemVect3Size = 24;
    public const int TelemWheelSize = 260;
    public const int TelemInfoSize = 1888;
    public const int TelemElapsedOffset = 12;
    public const int TelemLapStartOffset = 24;
    public const int TelemYawRateOffset = 304 + sizeof(double); // mLocalRot.y
    public const int TelemVehicleModelOffset = 796;
    public const int TelemWheelArrayOffset = 848;
    public const int TelemCurrentSectorOffset = 600;
    public const int TelemFrontTireCompoundNameOffset = 620;
    public const int TelemRearTireCompoundNameOffset = 638;
    public const int TelemTireCompoundNameLength = 18;
    public const int TelemPhysicalSteeringWheelRangeOffset = 692;
    public const int TelemBatteryChargeFractionOffset = 704;
    public const int TelemElectricBoostMotorStateOffset = 744;
    public const int VehicleScoringLapDistanceOffset = 104;
    public const int VehicleScoringPathLateralOffset = 112;
    public const int VehicleScoringTrackEdgeOffset = 120;
    public const int VehicleScoringLastSector1Offset = 152;
    public const int VehicleScoringLastSector12Offset = 160;
    public const int VehicleScoringLastLapOffset = 168;
    public const int VehicleScoringInPitsOffset = 198;
    public const int VehicleScoringLapStartOffset = 256;
    public const int VehicleScoringPositionOffset = 264;
    public const int VehicleScoringCountLapOffset = 506;
    public const int ScoringElapsedOffset = 68;
    public const int ScoringTrackLengthOffset = 88;
    public const int ScoringVehicleCountOffset = 104;
    public const int VehicleScoringIdOffset = 0;
    public const int VehicleScoringIsPlayerOffset = 196;
    public const int VehicleScoringControlOffset = 197;
    public const int TelemWheelSurfaceTypeOffset = 176;
    public const int ScoringDarkCloudOffset = 212;
    public const int VehicleScoringInfoSize = 584;
    public const int ScoringInfoSize = 548;
    public const int ScoringStreamSizeOffset = 552;
    public const int ApplicationStateSize = 260;
    public const int GenericSize = 332;
    public const int PathDataSize = 1300;
    public const int ScoringDataSize = 126832;
    public const int TelemetryDataSize = 196356;
    public const int RootSize = 324824;

    public const int ScoringOffset = GenericSize + PathDataSize;
    public const int VehicleScoringArrayOffset = ScoringOffset + ScoringStreamSizeOffset + sizeof(ulong);
    public const int TelemetryOffset = ScoringOffset + ScoringDataSize;
    public const int TelemInfoArrayOffset = TelemetryOffset + 4;
    public const int ReadableBytes = TelemetryOffset + TelemetryDataSize;

    internal static bool SupportsHeaders(string shared, string internals, string plugin)
    {
        if (!string.Equals(plugin, PluginObjectsHeaderSha256, StringComparison.OrdinalIgnoreCase)) return false;
        var currentShared = string.Equals(shared, SharedMemoryHeaderSha256, StringComparison.OrdinalIgnoreCase);
        var previousShared = string.Equals(shared, PreviousSharedMemoryHeaderSha256, StringComparison.OrdinalIgnoreCase);
        var currentInternals = string.Equals(internals, InternalsHeaderSha256, StringComparison.OrdinalIgnoreCase);
        var previousInternals = string.Equals(internals, PreviousInternalsHeaderSha256, StringComparison.OrdinalIgnoreCase);
        return (currentShared && (currentInternals || previousInternals)) || (previousShared && previousInternals);
    }

    public static int TelemInfoOffset(int vehicleIndex) => TelemInfoArrayOffset + vehicleIndex * TelemInfoSize;
    public static int VehicleScoringOffset(int vehicleIndex) => VehicleScoringArrayOffset + vehicleIndex * VehicleScoringInfoSize;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct PackedBoolContract
    {
        public byte ActiveVehicles;
        public byte PlayerVehicleIndex;
        [MarshalAs(UnmanagedType.I1)] public bool PlayerHasVehicle;
    }
}
