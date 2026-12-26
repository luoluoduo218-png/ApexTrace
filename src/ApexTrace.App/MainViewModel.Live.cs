using ApexTrace.Core;
using ApexTrace.Lmu;
using ApexTrace.Recording;
using ApexTrace.Track;
using Serilog;

namespace ApexTrace.App;

public partial class MainViewModel
{
    private TelemetryCadence _cadence;

    public string CaptureHealthText
    {
        get
        {
            if (_cadence.RateHz <= 0) return Local("等待连续遥测", "Awaiting telemetry", "Warte auf Telemetrie");
            var rate = $"{_cadence.RateHz:F1} Hz";
            var count = _cadence.Interruptions;
            var peak = _cadence.LongestIntervalSeconds * 1000;
            return Local($"{rate}   ·   超过 250 ms 的间隔 {count} 次   ·   最长 {peak:F0} ms",
                $"{rate}   ·   Intervals over 250 ms · {count}   ·   Longest {peak:F0} ms",
                $"{rate}   ·   {count} Intervalle über 250 ms   ·   Max. {peak:F0} ms");
        }
    }

    private void UpdateRate(TelemetryCadence cadence)
    {
        _cadence = cadence;
        OnPropertyChanged(nameof(SamplingRateText));
        OnPropertyChanged(nameof(CaptureHealthText));
    }

    private async Task RequestLiveLayoutAsync(LmuSessionContext? context, CancellationToken token)
    {
        if (context == null) return;
        try
        {
            var layout = await _broadcastTrackMapClient.TryReadCurrentLayoutAsync(
                context.TrackName, context.TrackLengthMeters, token);
            if (token.IsCancellationRequested || !IsRecording) return;
            if (StatusMessage.EndsWith("同时读取赛道布局。", StringComparison.Ordinal))
                StatusMessage = $"正在通过只读 LMU_Data 采集 {context.TrackName} / {context.VehicleName} · " +
                    (layout == null ? "使用遥测重建赛道" : "已载入 LMU 当前布局");
            if (layout == null) return;
            _liveOfficialTrack = layout;
            OnPropertyChanged(nameof(RealtimeRoadPoints));
            OnPropertyChanged(nameof(RealtimeRoadStatusText));
            OnPropertyChanged(nameof(PitLanePaths));
        }
        catch (Exception e) { Log.Warning(e, "Live layout unavailable, retaining telemetry road"); }
    }

    private async Task RefreshCompletedLiveLapsAsync(LmuSessionContext? context, CancellationToken token)
    {
        if (CurrentSession is not { } session) return;
        var setup = SetupSnapshot;
        var official = _liveOfficialTrack;
        try
        {
            // Snapshot and index once per crossing, never in the dispatcher
            // callback that publishes the next car position.
            var result = await Task.Run(() =>
            {
                var samples = LapSampleSelector.IndexForReview(_liveSamples.ToArray());
                var laps = TelemetryLapBuilder.Build(samples);
                var last = laps.LastOrDefault(l => l.IsComplete);
                TrackDefinition? basis = null;
                double?[]? sectors = null;
                if (last != null)
                {
                    var points = LapSampleSelector.Select(samples, last);
                    sectors = LapTimingResolver.FromTelemetry(last, points).Timing?.Splits;
                    var observed = GpsTrackReconstructor.FromSamples(session.Metadata.TrackName, samples, true);
                    if (observed.CenterLine.Count > 20)
                        basis = official == null ? observed : LmuBroadcastTrackMapClient.FuseObservedRoadDetails(official, observed);
                }
                token.ThrowIfCancellationRequested();
                var overview = BuildOverview(laps, samples, basis ?? session.Track, setup, context?.TrackLengthMeters ?? 0);
                return (samples, laps, basis, sectors, overview, fuel: CalculateFuelPerLap(samples, laps));
            }, token);
            if (token.IsCancellationRequested || !IsRecording || !ReferenceEquals(session, CurrentSession)) return;
            _liveLaps = result.laps;
            _fuelPerLap = result.fuel;
            if (result.sectors != null) result.sectors.CopyTo(_liveSectorTimes, 0);
            if (official != null && result.basis != null) _liveOfficialTrack = result.basis;
            PublishOverview(result.overview);
            foreach (var name in new[] { nameof(TrackPoints), nameof(HomeTrackPoints), nameof(RealtimeRoadPoints),
                nameof(RealtimeRoadStatusText), nameof(PitLanePaths), nameof(RealtimeTrackPoints),
                nameof(RealtimeCurrentTracePoints), nameof(DashboardLaps), nameof(Sector1TimeText),
                nameof(Sector2TimeText), nameof(Sector3TimeText), nameof(BestDeltaText), nameof(FuelRemainingLapsText) })
                OnPropertyChanged(name);
            if (result.basis != null) await PrepareLiveRoadAsync(result.basis, result.samples, result.laps);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { Log.Warning(ex, "Live lap preview failed. Recording continues"); }
    }
}
