namespace ApexTrace.Core;

/// <summary>Keep sample bounds intact. Lap clocks and session timestamps have different origins.</summary>
public static class LapTimingResolver
{
    public static LapRecord FromTelemetry(LapRecord lap, IReadOnlyList<TelemetrySample> samples,
        IEnumerable<TelemetrySample>? following = null, TelemetrySample? preceding = null)
    {
        if (lap.Timing is not null || samples.Count == 0) return lap;

        var start = lap.StartedAtSeconds;
        var time = lap.LapTimeSeconds;
        var first = samples.Select(s => s.Scoring).FirstOrDefault(s => s is not null);
        var last = samples.LastOrDefault(s => s.Scoring is not null)?.Scoring;
        var length = first?.TrackLengthMeters is > 0 ? first.TrackLengthMeters : (double?)null;
        var pit = samples.Any(s => s.Scoring?.InPits == true);
        var unscored = last?.CountLapFlag is 0 or 1;
        var valid = lap.IsValid && !pit && !unscored;
        if (first is not null && Math.Abs(first.LapStartSeconds - start) < .25)
            start = first.LapStartSeconds;
        else if (preceding is not null && preceding.LapNumber + 1 == lap.LapNumber
            && start - preceding.SessionElapsedSeconds is > 0 and <= .25)
            start = (start + preceding.SessionElapsedSeconds) / 2;

        // The first scoring packet after a crossing may still refer to the preceding lap.
        // Require the new scoring clock AND corroboration by the elapsed lap duration.
        if (lap.IsComplete && following is not null)
        {
            foreach (var sample in following)
            {
                if (sample.LapNumber != lap.LapNumber + 1 ||
                    sample.SessionElapsedSeconds - lap.EndedAtSeconds is < 0 or > 1.5) break;
                if (sample.Scoring is not { LastLapSeconds: > 0 } score ||
                    (first is not null && score.VehicleId != first.VehicleId)) continue;
                var official = score.LastLapSeconds.Value;
                var line = score.ScoringLapStartSeconds ?? score.LapStartSeconds;
                if (!double.IsFinite(official) || !double.IsFinite(line) || Math.Abs(line - lap.EndedAtSeconds) > .25 ||
                    score.ElapsedSeconds < line - .01 || Math.Abs(line - start - official) > .15) continue;
                if (score.LastSector1Seconds is not > 0 || score.LastSector12Seconds is not > 0 ||
                    score.LastSector1Seconds >= score.LastSector12Seconds || score.LastSector12Seconds >= official) continue;

                return lap with
                {
                    IsValid = valid, LapTimeSeconds = official,
                    Timing = new(score.VehicleId == -1 ? TimingSource.NativeDuckDb : TimingSource.SharedMemory,
                        line - official, score.LastSector1Seconds,
                        score.LastSector12Seconds - score.LastSector1Seconds, official - score.LastSector12Seconds,
                        length, pit, unscored, RecordedLapSeconds: time)
                };
            }
        }

        // The line lies between the last packet of one lap and the first of the
        // next. Use the bracket midpoint unless a measured start ET is available.
        if (lap.IsComplete && following?.FirstOrDefault() is { } next && next.LapNumber == lap.LapNumber + 1
            && next.SessionElapsedSeconds - lap.EndedAtSeconds is > 0 and <= .25)
        {
            var end = next.Scoring is { } clock && Math.Abs(clock.LapStartSeconds - lap.EndedAtSeconds) <= .25
                ? clock.LapStartSeconds : (next.SessionElapsedSeconds + lap.EndedAtSeconds) / 2;
            if (end > start) time = end - start;
        }

        // A valid 0 -> 1 -> 2 sequence supplies independent sector boundaries.
        // Missing or contradictory transitions must never silently turn into thirds.
        double? s1 = null, s12 = null;
        var sector = -1;
        TelemetrySample? previous = null;
        foreach (var s in samples)
        {
            if (s.CurrentSector is < 0 or > 2) continue;
            if (s.CurrentSector != sector)
            {
                if (s.CurrentSector != sector + 1 ||
                    (previous != null && s.SessionElapsedSeconds - previous.SessionElapsedSeconds > .25))
                {
                    s1 = s12 = null;
                    break;
                }
                sector = s.CurrentSector;
                var crossing = (s.SessionElapsedSeconds + (previous?.SessionElapsedSeconds ?? s.SessionElapsedSeconds)) / 2 - start;
                if (sector == 1) s1 = crossing;
                if (sector == 2) s12 = crossing;
            }
            previous = s;
        }
        var splits = lap.IsComplete && s1 > 0 && s12 > s1 && s12 < time;
        return lap with
        {
            IsValid = valid,
            LapTimeSeconds = time,
            Timing = splits
                ? new(TimingSource.SectorTransitions, start, s1, s12 - s1, time - s12, length, pit, unscored,
                    RecordedLapSeconds: lap.LapTimeSeconds)
                : new(TimingSource.Telemetry, start, null, null, null, length, pit, unscored,
                    RecordedLapSeconds: lap.LapTimeSeconds)
        };
    }
}
