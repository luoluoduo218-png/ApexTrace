using ApexTrace.Core;

namespace ApexTrace.Analysis;

public sealed partial class LapDistanceSeries
{
    private bool VerifiedClock => double.IsFinite(_start) && double.IsFinite(Lap.LapTimeSeconds) &&
        Lap.LapTimeSeconds > 0 && Lap.Timing is
    {
        Source: TimingSource.ResultXml or TimingSource.SharedMemory or TimingSource.NativeDuckDb,
        ConflictingResultSeconds: null, InPits: false, Unscored: false
    };

    // Lap counters can flip a few frames before or after the independent
    // timing clock. Do not crop estimated laps, half-frame rounding, or resets.
    private TelemetrySample[] InsideClock(TelemetrySample[] samples, double period)
    {
        if (!VerifiedClock || samples.Length < 3 || period is <= 0 or > .1) return samples;
        double end = _start + Lap.LapTimeSeconds;
        double tolerance = Math.Clamp(period * .5, .002, .05);
        int lo = 0, hi = samples.Length - 1;
        if (samples[0].SessionElapsedSeconds >= _start - .25)
        {
            while (lo < hi && samples[lo].SessionElapsedSeconds < _start - tolerance) lo++;
            if (Math.Abs(samples[lo].SessionElapsedSeconds - _start) > 2 * period) lo = 0;
        }
        if (samples[^1].SessionElapsedSeconds <= end + .25)
        {
            while (hi > lo && samples[hi].SessionElapsedSeconds > end + tolerance) hi--;
            if (Math.Abs(samples[hi].SessionElapsedSeconds - end) > 2 * period) hi = samples.Length - 1;
        }
        if (hi <= lo) return samples;
        ExcludedBoundarySamples = lo + samples.Length - 1 - hi;
        return ExcludedBoundarySamples == 0 ? samples : samples[lo..(hi + 1)];
    }

    private void CheckClockCoverage(TelemetrySample[] samples, double period)
    {
        if (!Lap.IsComplete) return;
        bool partial = samples.Length + ExcludedBoundarySamples < Lap.SampleCount;
        if (!VerifiedClock && !partial) return;
        // The lap selector can retain just one continuous run after a reset.
        // Mark the unsupported distance without counting excluded runs as lost frames.
        double opening = samples[0].SessionElapsedSeconds - (VerifiedClock ? _start : Lap.StartedAtSeconds);
        double closing = (VerifiedClock ? _start + Lap.LapTimeSeconds : Lap.EndedAtSeconds) - samples[^1].SessionElapsedSeconds;
        double limit = period is > 0 and <= .05 ? Math.Max(.08, period * 4) : _gapLimit;
        if (opening > limit)
        {
            if (!partial) MissingTelemetrySeconds += opening;
            _gaps[1] = _unlocated[0] = true;
        }
        if (closing > limit)
        {
            if (!partial) MissingTelemetrySeconds += closing;
            _gaps[^1] = _unlocated[^1] = true;
        }
    }

    private bool ShortBoundaryHole(TelemetrySample a, TelemetrySample b, double period, double dt, double step)
    {
        // Short stalls in old recordings are visible on both the capture
        // clock and simulation clock, even below the generic 250 ms floor.
        if (period is <= 0 or > .05 || dt + 1e-6 < Math.Max(.08, period * 4) || step < 3 ||
            a.SessionElapsedSeconds - _start > 1 && _start + Lap.LapTimeSeconds - b.SessionElapsedSeconds > 1)
            return false;
        return Math.Abs((b.CapturedAtUtc - a.CapturedAtUtc).TotalSeconds - dt) <= Math.Max(.025, .2 * dt);
    }

    private bool OtherLap(TelemetrySample s)
    {
        double elapsed = s.SessionElapsedSeconds - _start;
        bool start = elapsed < Math.Min(2, Lap.LapTimeSeconds * .2);
        if (start && (s.LapDistanceMeters > Length * .8 ||
            s.Quality.IsPlayerResolved && s.LapDistanceMeters is >= -20 and < 0)) return true;
        if (s.Scoring is not { VehicleId: >= 0 } score) return false;
        if (start && score.ElapsedSeconds < _start - .01) return true;
        if (!VerifiedClock || !start && elapsed < Lap.LapTimeSeconds - 2) return false;
        return score.ScoringLapStartSeconds is > 0 and var origin && Math.Abs(origin - _start) > .25;
    }

    private static double ScoreTolerance(double period) => Math.Clamp(period * .75, .012, .075);

    // Find a real frame at the scoring timestamp, independently of arrival.
    // Native DuckDB (-1) supplies lap events without position timestamps.
    private static int AnchorIndex(TelemetrySample[] samples, int previous, int index, double period)
    {
        if (samples[index].Scoring is not { VehicleId: >= 0 } score) return index;
        double time = score.ElapsedSeconds;
        if (!double.IsFinite(time) || time <= samples[previous].SessionElapsedSeconds ||
            time > samples[index].SessionElapsedSeconds + .1) return -1;
        int lo = previous + 1, hi = index;
        // The two channels publish independently. A packet may also be
        // visible just before the corresponding high-rate frame.
        while (hi < samples.Length - 2 && samples[hi].SessionElapsedSeconds < time) hi++;
        int latest = hi;
        if (lo > latest) return -1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (samples[mid].SessionElapsedSeconds < time) lo = mid + 1;
            else hi = mid;
        }

        int best = -1;
        double minimum = double.PositiveInfinity;
        double tolerance = ScoreTolerance(period);
        for (int i = Math.Max(previous + 1, lo - 1); i <= Math.Min(latest, lo + 1); i++)
        {
            var s = samples[i];
            var dt = Math.Abs(s.SessionElapsedSeconds - time);
            if (dt > tolerance || !s.Quality.IsConsistentSnapshot || !s.Quality.IsPlayerResolved ||
                s.Scoring is { } vehicle && vehicle.VehicleId != score.VehicleId) continue;
            double error = dt * dt * 100;
            if (score.Position is { } position)
            {
                if (!s.Quality.IsWorldPositionValid) continue;
                double delta = double.Hypot(position.X - s.WorldPosition.X, position.Z - s.WorldPosition.Z);
                if (!double.IsFinite(delta) || !(delta <= .75 + dt * s.SpeedMetersPerSecond) ||
                    s.Quality.HasElevation && !(Math.Abs(position.Y - s.WorldPosition.Y) <= .75)) continue;
                error += delta * delta;
            }
            if (error < minimum) { minimum = error; best = i; }
        }
        return best;
    }

    // On legacy recordings the first packet after a stall can carry a location
    // observed during that stall. Pin each end independently from continuous
    // positions on its own side. Never use a chord across the missing frames.
    private void SeparateBoundaryRuns(List<(int Index, double Distance)> anchors, TelemetrySample[] s,
        double[] arc, List<int> earlyStalls)
    {
        foreach (int right in earlyStalls)
        {
            int left = right - 1;
            int k = anchors.FindIndex(a => a.Index >= right);
            if (k <= 0) continue;
            var before = anchors[k - 1];
            var after = anchors[k];
            // An independently sampled, unclocked high-rate distance stream
            // is not evidence of a held scoring packet.
            bool held = right >= 2 && s[right - 2].LapDistanceMeters == s[right - 1].LapDistanceMeters ||
                right + 1 < s.Length && s[right].LapDistanceMeters == s[right + 1].LapDistanceMeters ||
                right + 2 < s.Length && s[right + 1].LapDistanceMeters == s[right + 2].LapDistanceMeters;
            if (after.Index != right || held && s[right].Scoring == null && k < anchors.Count - 1)
            {
                bool arrived = after.Index == right;
                double? projected = ProjectBack(right, arrived ? k + 1 : k);
                if (projected > before.Distance)
                {
                    if (!arrived && projected < after.Distance) anchors.Insert(k, (right, projected.Value));
                    if (arrived && projected > after.Distance + .35)
                    {
                        anchors[k] = (right, projected.Value);
                        DelayedScoringSamples++;
                    }
                }
                else if (arrived)
                {
                    // A second stall or an invalid fix leaves the legacy
                    // packet unverified. Wait for the next reliable anchor.
                    anchors.RemoveAt(k);
                }
            }
            if (before.Index >= left || !Continuous(before.Index, left)) continue;
            double from = before.Distance + arc[left] - arc[before.Index];
            var dt = s[0].SessionElapsedSeconds - _start;
            if (before.Index == 0 && VerifiedClock && dt is > 0 and <= .05)
                from += dt * s[0].SpeedMetersPerSecond;
            if (from > before.Distance && from < anchors[k].Distance) anchors.Insert(k, (left, from));
        }

        double? ProjectBack(int right, int next)
        {
            // Two subsequent fresh scoring updates establish the local
            // conversion between world arc and scoring metres.
            if (next + 1 >= anchors.Count - 1) return null;
            var a = anchors[next];
            var b = anchors[next + 1];
            double span = arc[b.Index] - arc[a.Index];
            if (span < 1 || !Continuous(right, b.Index)) return null;
            double scale = (b.Distance - a.Distance) / span;
            if (scale is < .85 or > 1.15) return null;
            return a.Distance - (arc[a.Index] - arc[right]) * scale;
        }

        bool Continuous(int first, int last)
        {
            if (s[last].SessionElapsedSeconds - s[first].SessionElapsedSeconds > .55) return false;
            for (int i = first; i <= last; i++)
            {
                if (!s[i].Quality.IsConsistentSnapshot || !s[i].Quality.IsPlayerResolved ||
                    !s[i].Quality.IsWorldPositionValid || !double.IsFinite(s[i].WorldPosition.X) ||
                    !double.IsFinite(s[i].WorldPosition.Z) || s[i].SpeedMetersPerSecond is not (>= 4 and <= 150)) return false;
                if (i == first) continue;
                double dt = s[i].SessionElapsedSeconds - s[i - 1].SessionElapsedSeconds;
                double expected = .5 * (s[i].SpeedMetersPerSecond + s[i - 1].SpeedMetersPerSecond) * dt;
                double step = arc[i] - arc[i - 1];
                if (_gaps[i] || !(dt > 0 && step > 0) || Math.Abs(step - expected) > .15 + .1 * expected) return false;
            }
            return true;
        }
    }
}
