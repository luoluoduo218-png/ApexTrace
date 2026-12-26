using System.IO.MemoryMappedFiles;
using ApexTrace.Lmu;
using Layout = ApexTrace.Lmu.LmuHeaderLayoutV1;

namespace ApexTrace.Lmu.Tests;

/// <summary>Private, anonymous LMU-shaped fixture. The production accessor
/// remains read-only; only this independent publisher has write access.</summary>
internal sealed class PrivateTelemetryMap : IDisposable
{
    public MemoryMappedFile Map { get; } = MemoryMappedFile.CreateNew(null, Layout.ReadableBytes);
    private readonly MemoryMappedViewAccessor _publisher;
    private static readonly int Player = Layout.TelemInfoOffset(0);

    public PrivateTelemetryMap()
    {
        _publisher = Map.CreateViewAccessor();
        _publisher.Write(Layout.TelemetryOffset, (byte)1);
        _publisher.Write(Layout.ScoringOffset + Layout.ScoringVehicleCountOffset, Layout.VehicleCapacity);
        _publisher.Write(Layout.ScoringOffset + Layout.ScoringTrackLengthOffset, 4200d);
        _publisher.Write(Layout.VehicleScoringArrayOffset, 42);
        _publisher.Write(Layout.VehicleScoringArrayOffset + Layout.VehicleScoringIsPlayerOffset, (byte)1);
        _publisher.Write(Player, 42);
        Publish(0);
    }

    public void Publish(int number)
    {
        _publisher.Write(Layout.TelemetryOffset + 2, (byte)0);
        var time = number / 100d;
        _publisher.Write(Player + 20, number);
        _publisher.Write(Player + Layout.TelemLapStartOffset, time);
        _publisher.Write(Layout.ScoringOffset + Layout.ScoringElapsedOffset, time);
        _publisher.Write(Player + Layout.TelemElapsedOffset, time);
        _publisher.Write(Layout.TelemetryOffset + 2, (byte)1);
    }

    public void Dispose()
    {
        _publisher.Dispose();
        Map.Dispose();
    }
}
