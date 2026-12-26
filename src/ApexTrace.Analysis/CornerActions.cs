namespace ApexTrace.Analysis;

/// <summary>Match sustained inputs to one manoeuvre. All distances are from
/// measured samples, including starts confirmed by later samples.</summary>
internal static class CornerActions
{
    // Avoid changing a hold decision at an exact threshold when the
    // session clock starts at a different offset.
    private const double TimeTolerance = 1e-8;

    internal readonly record struct Brake(double? Start, double? Release, double Peak,
        double? PeakMeters, int StartIndex, int ReleaseIndex, double Area);

    internal static Brake? MainBrake(LapDistanceSeries series, int first, int after, int minimum)
    {
        Brake? best = null;
        foreach (var action in Brakes(series, first, after))
            if (action.StartIndex <= minimum && (best == null || action.Area > best.Value.Area))
                best = action;
        if (best == null)
        {
            // A measured, entirely quiet channel differs from a pedal blip
            // with no credible start or an unavailable channel.
            for (int i = first; i < after; i++)
                if (series.Samples[i].Brake >= .05) return null;
            return new(null, null, 0, null, -1, -1, 0);
        }
        return best;
    }

    internal static IEnumerable<Brake> Brakes(LapDistanceSeries series, int first, int after)
    {
        Brake? candidate = null;
        foreach (var brake in Presses(series, first, after))
        {
            if (candidate is { } previous)
            {
                if (Reapplication(series, previous, brake))
                {
                    var peak = brake.Peak > previous.Peak ? brake : previous;
                    candidate = new(previous.Start, brake.Release, peak.Peak, peak.PeakMeters,
                        previous.StartIndex, brake.ReleaseIndex, previous.Area + brake.Area);
                    continue;
                }
                yield return previous;
            }
            candidate = brake;
        }
        if (candidate.HasValue) yield return candidate.Value;
    }

    // A second squeeze in an uninterrupted turn (e.g. Laguna's first
    // hairpin) must not cut the main braking run into two separate zones.
    private static bool Reapplication(LapDistanceSeries series, Brake a, Brake b)
    {
        if (a.ReleaseIndex < 0 || b.Start == null || a.Peak < .35) return false;
        var samples = series.Samples;
        var release = samples[a.ReleaseIndex];
        if (samples[b.StartIndex].SessionElapsedSeconds - release.SessionElapsedSeconds > 1.25 + TimeTolerance ||
            !double.IsFinite(release.Steering) || Math.Abs(release.Steering) < .075) return false;
        var sign = Math.Sign(release.Steering);
        for (int i = a.ReleaseIndex + 1; i <= b.StartIndex; i++)
        {
            var sample = samples[i];
            if (series.Gaps[i] || !sample.Quality.IsConsistentSnapshot || !sample.Quality.IsPlayerResolved ||
                !(sample.Steering * sign is >= .045 and <= 1) || !double.IsFinite(sample.SpeedMetersPerSecond) ||
                sample.SpeedMetersPerSecond - release.SpeedMetersPerSecond > 1) return false;
        }
        return true;
    }

    private static bool HasPredecessor(LapDistanceSeries series, int index) => index > 0 && !series.Gaps[index] &&
        series.Samples[index - 1].Quality is { IsConsistentSnapshot: true, IsPlayerResolved: true };

    private static IEnumerable<Brake> Presses(LapDistanceSeries series, int first, int after)
    {
        var samples = series.Samples;
        var armed = HasPredecessor(series, first) && samples[first - 1].Brake is >= 0 and < .02;
        int start = -1, peak = -1, release = -1;
        double area = 0, loaded = 0;
        for (int i = first; i < after; i++)
        {
            var s = samples[i];
            if ((i > 0 && series.Gaps[i]) || !s.Quality.IsConsistentSnapshot || !s.Quality.IsPlayerResolved
                || s.Brake is not (>= 0 and <= 1))
            {
                start = release = -1;
                armed = false;
                continue;
            }
            if (s.Brake < .02)
            {
                if (start >= 0)
                {
                    // Short dips during a single application are not a second
                    // brake onset. Attribute release to the first quiet frame.
                    if (release < 0) release = i;
                    if (s.SessionElapsedSeconds - samples[release].SessionElapsedSeconds < .04 - TimeTolerance) continue;
                    if (Confirmed(release)) yield return Application(release);
                    start = release = -1;
                }
                armed = true;
            }
            else if (start >= 0)
            {
                release = -1;
                if (s.Brake > samples[peak].Brake) peak = i;
                var dt = s.SessionElapsedSeconds - samples[i - 1].SessionElapsedSeconds;
                area += .5 * (s.Brake + samples[i - 1].Brake) * dt;
                if (s.Brake >= .05 && samples[i - 1].Brake >= .05) loaded += dt;
            }
            else if (s.Brake >= .05)
            {
                start = peak = i;
                area = loaded = 0;
            }
        }
        if (start >= 0 && Confirmed(release >= 0 ? release : after - 1)) yield return Application(-1);

        bool Confirmed(int end) => end - start >= 2 && samples[peak].Brake >= .10 &&
            area >= .012 - TimeTolerance && loaded >= .10 - TimeTolerance;
        Brake Application(int end) => new(armed ? samples[start].LapDistanceMeters : null,
            end < 0 ? null : samples[end].LapDistanceMeters, samples[peak].Brake,
            samples[peak].LapDistanceMeters, start, end, area);
    }

    internal static (double? Onset, double? Full) Throttle(
        LapDistanceSeries series, int first, int after, int minimum, Brake? brake)
    {
        var samples = series.Samples;
        int from = brake is { StartIndex: >= 0 } b ? b.StartIndex : first;
        if (!HasPredecessor(series, from)) from++;
        int onset = -1;
        for (int i = Math.Max(from, 1); i < after; i++)
        {
            // Partial lifts (e.g. a 3% throttle floor) can cross 5% without
            // ever arming the raw replay's <2% switch.
            if (samples[i].Throttle < .05 || !Lifted(i, .05)) continue;
            int end = i;
            double peak = 0;
            while (end < after && samples[end].Throttle >= .05)
            {
                peak = Math.Max(peak, samples[end].Throttle);
                end++;
            }
            // Do not pair a downshift blip that dies before minimum speed
            // with the subsequent acceleration. Prefer the closest true rise.
            if (peak >= .15 && end - i >= 3 &&
                samples[end - 1].SessionElapsedSeconds - samples[Math.Max(i, minimum)].SessionElapsedSeconds >= .12 - TimeTolerance &&
                (onset < 0 || Math.Abs(samples[i].SessionElapsedSeconds - samples[minimum].SessionElapsedSeconds)
                    < Math.Abs(samples[onset].SessionElapsedSeconds - samples[minimum].SessionElapsedSeconds)))
                onset = i;
            i = end - 1;
        }

        double? full = null;
        var armed = false;
        for (int i = from; i < after; i++)
        {
            if (!armed && Lifted(i, .90)) armed = true;
            if (!armed || samples[i].Throttle < .95) continue;
            int end = i;
            while (end + 1 < after && samples[end + 1].Throttle >= .95) end++;
            if (end - i >= 2 && samples[end].SessionElapsedSeconds - samples[i].SessionElapsedSeconds >= .1 - TimeTolerance
                && samples[end].LapDistanceMeters - samples[i].LapDistanceMeters >= 3)
            {
                if (i >= (onset >= 0 ? onset : minimum))
                {
                    full = samples[i].LapDistanceMeters;
                    break;
                }
                armed = false;
            }
            i = end;
        }
        return (onset < 0 ? null : samples[onset].LapDistanceMeters, full);

        // A single bad frame at speed is not a lift. Check at least two
        // preceding frames, also when the rise is on the zone boundary.
        bool Lifted(int i, double threshold) => i >= 2 && HasPredecessor(series, i - 1) &&
            samples[i - 1].Throttle is >= 0 && samples[i - 1].Throttle < threshold &&
            samples[i - 2].Throttle is >= 0 && samples[i - 2].Throttle < threshold;
    }

    internal static double? TurnIn(LapDistanceSeries series, int first, int after, int minimum)
    {
        var samples = series.Samples;
        // Require a previously unloaded wheel and sustained steering in one
        // direction. A held turn spanning the zone boundary has no new onset.
        var armed = HasPredecessor(series, first) && Math.Abs(samples[first - 1].Steering) < .06;
        for (int i = first; i < after; i++)
        {
            var s = samples[i];
            if (Math.Abs(s.Steering) < .06) armed = true;
            if (!armed || Math.Abs(s.Steering) < .075) continue;
            if (minimum > first && i > minimum) return null;
            int sign = Math.Sign(s.Steering), end = i;
            while (end + 1 < after && sign * samples[end + 1].Steering >= .06) end++;
            if (end - i >= 2 && samples[end].SessionElapsedSeconds - s.SessionElapsedSeconds >= .12 - TimeTolerance &&
                samples[end].LapDistanceMeters - s.LapDistanceMeters >= 6) return s.LapDistanceMeters;
            i = end;
            armed = false;
        }
        return null;
    }
}
