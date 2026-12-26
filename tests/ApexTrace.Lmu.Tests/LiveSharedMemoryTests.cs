using ApexTrace.Lmu;

namespace ApexTrace.Lmu.Tests;

[Trait("Category", "LmuLive")]
public sealed class LiveSharedMemoryTests
{
    private sealed class RunningLmuFactAttribute : FactAttribute
    {
        public RunningLmuFactAttribute()
        {
            var status = new LmuInstallationProbe().Probe();
            if (!status.SharedMemoryAvailable) Skip = status.Diagnostic;
        }
    }

    [RunningLmuFact]
    public async Task RunningLmu_ExposesPlausiblePlayerAndSessionDataReadOnly()
    {
        var status = new LmuInstallationProbe().Probe();
        await using var reader = new LmuSharedMemoryReader(status);
        Assert.True(reader.TryReadConsistentSnapshot(out var sample, out var telemetryCounter));
        Assert.NotNull(sample);
        Assert.True(telemetryCounter > 0);
        Assert.True(sample.Quality.IsPlayerResolved, sample.Quality.Diagnostic);

        var context = Assert.IsType<LmuSessionContext>(reader.CurrentContext);
        Assert.False(string.IsNullOrWhiteSpace(context.TrackName));
        Assert.False(string.IsNullOrWhiteSpace(context.VehicleName));
        Assert.False(string.IsNullOrWhiteSpace(context.EntryName));
        Assert.InRange(context.TrackLengthMeters, 1_000, 30_000);
        Assert.InRange(context.VehicleCount, 1, 104);
        Assert.NotNull(sample.Scoring);
        Assert.Equal(context.TrackLengthMeters, sample.Scoring.TrackLengthMeters);
        Assert.Equal(context.LapStartElapsedSeconds, sample.Scoring.LapStartSeconds);
        Assert.InRange(sample.CurrentSector, 0, 2);
        Assert.True(sample.YawRateRaw.HasValue);
        Assert.InRange(sample.Environment.AmbientTemperatureCelsius, -50, 80);
        Assert.InRange(sample.Environment.TrackTemperatureCelsius, -50, 120);
    }

    [RunningLmuFact]
    public async Task RunningSimulation_StreamsMoreThanOneTelemetryFrame()
    {
        var status = new LmuInstallationProbe().Probe();
        await using var reader = new LmuSharedMemoryReader(status);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var samples = new List<double>();
        try
        {
            await foreach (var sample in reader.ReadAllAsync(timeout.Token))
            {
                samples.Add(sample.SessionElapsedSeconds);
                if (samples.Count >= 50) break;
            }
        }
        catch (OperationCanceledException) { }

        Assert.True(samples.Count >= 50, $"Expected active driving with at least 50 distinct frames. Received {samples.Count} frames.");
        Assert.True(samples.Zip(samples.Skip(1), (first, second) => second > first).All(advanced => advanced));
        Assert.InRange(samples[^1] - samples[0], 0.35, 1.25);
    }
}
