using ApexTrace.Core;

namespace ApexTrace.Analysis;

public sealed partial class PersonalTarget
{
    private sealed class Trace(LapRecord lap, TrackPoint[] points, bool[] gaps, double[] speeds,
        int[] breaks, int[] manoeuvres, bool continuous)
    {
        public LapRecord Lap { get; } = lap;
        public TrackPoint[] Points { get; } = points;
        public bool[] Gaps { get; } = gaps;
        public double Length => Points[^1].DistanceMeters;
        public bool ReliableMotion { get; } = continuous;

        public static Trace? Read(TelemetrySession session, LapRecord lap)
        {
            var line = SessionAnalysisEngine.AlignLap(session, lap);
            var samples = line.Samples;
            double length = line.Length, clock = line.Lap.Timing?.StartSeconds ?? lap.StartedAtSeconds;
            if (length is not (>= 100 and <= 100000) || !double.IsFinite(clock) ||
                !line.Lap.IsValid || samples.Count < 20 || !line.Located(0) || !line.Located(samples.Count - 1) ||
                Math.Abs(samples.Count - lap.SampleCount) > lap.SampleCount * .10 ||
                Math.Abs(samples[0].SessionElapsedSeconds - clock) > .35 ||
                Math.Abs(samples[^1].SessionElapsedSeconds - clock - lap.LapTimeSeconds) > .35 ||
                samples[^1].Scoring?.CountLapFlag is 0 or 1) return null;

            var p = new List<TrackPoint>(samples.Count);
            var v = new List<double>(samples.Count);
            var gaps = new List<bool>(samples.Count);
            var breaks = new List<int>(samples.Count);
            var turns = new List<int>(samples.Count + 1) { 0 };
            bool missing = false, continuous = true;
            double arc = 0, unsupported = 0;
            int count = 0;
            for (int i = 0; i < samples.Count; i++)
            {
                var s = samples[i];
                if (s.Scoring?.InPits == true || !s.Quality.IsLapValid) return null;
                double d = s.LapDistanceMeters;
                double t = i == 0 ? 0 : i == samples.Count - 1 ? lap.LapTimeSeconds : s.SessionElapsedSeconds - clock;
                var w = s.WorldPosition;
                bool invalid = !line.Located(i) || !s.Quality.IsConsistentSnapshot || !s.Quality.IsPlayerResolved ||
                    !s.Quality.IsWorldPositionValid || !double.IsFinite(w.X) || !double.IsFinite(w.Y) ||
                    !double.IsFinite(w.Z) || !double.IsFinite(d) || !double.IsFinite(s.Brake) || !double.IsFinite(s.Throttle);
                if (invalid || (i > 0 && (p.Count == 0 || d <= p[^1].DistanceMeters || t <= p[^1].TimeSeconds)) ||
                    i < samples.Count - 1 && (t >= lap.LapTimeSeconds || d >= length))
                {
                    missing = true;
                    continue;
                }

                var cur = TrackPoint.FromSample(s) with { TimeSeconds = t };
                double speed = s.SpeedMetersPerSecond;
                continuous &= s.Quality.HasElevation && speed is >= 1 and <= 150;
                // A stale scoring packet just across the line is resolved by
                // the lap clock. Elsewhere a flagged coordinate stays unknown.
                bool gap = line.Gaps[i] || missing ||
                    !s.Quality.IsLapDistanceValid && t > .25 && t < lap.LapTimeSeconds - .25;
                if (p.Count > 0)
                {
                    var prev = p[^1];
                    var dt = t - prev.TimeSeconds;
                    var step = Distance(cur, prev);
                    if (step > 2 + 150 * dt || Math.Abs(cur.ElevationMeters - prev.ElevationMeters) > .75 + .6 * step)
                        return null;
                    arc += step;
                    // A low-rate recording can still be replayed as measured.
                    // Only high-rate positions may support a new trajectory.
                    if (!gap && dt > .25) continuous = false;
                    gap |= d - prev.DistanceMeters > 3 + 2 * step;
                    if (gap) unsupported += d - prev.DistanceMeters;
                    // Do not pass a signal discontinuity off as rapid motion.
                    // Timing line samples may differ from the official clock by one frame.
                    if (!gap && i > 1 && i < samples.Count - 1 &&
                        Math.Abs(step - dt * .5 * (v[^1] + speed)) > Math.Max(.35, .25 * step))
                        continuous = false;
                }
                bool straight = s.Quality.IsLapDistanceValid && speed >= 15 && Math.Abs(s.Steering) <= .045 &&
                    s.Brake is >= 0 and < .02 && s.Throttle is >= 0 and <= 1 && !s.AbsActive && !s.TcActive;
                p.Add(cur);
                v.Add(speed);
                gaps.Add(gap && i > 0);
                breaks.Add(gap ? ++count : count);
                turns.Add(turns[^1] + (straight ? 0 : 1));
                missing = false;
            }
            if (p.Count < 20 || p[0].DistanceMeters != 0 || p[^1].DistanceMeters != length ||
                arc < .75 * length || arc > 1.25 * length || unsupported > .05 * length) return null;
            return new(lap, p.ToArray(), gaps.ToArray(), v.ToArray(), breaks.ToArray(), turns.ToArray(), continuous);
        }

        // A missing interval matters even when both endpoints have known times.
        public bool Supports(double start, double end, bool straight = false)
        {
            int lo = LowerBound(Points, start), hi = LowerBound(Points, end);
            if (lo >= Points.Length || hi >= Points.Length) return false;
            if (Points[lo].DistanceMeters > start) lo--;
            return lo >= 0 && breaks[lo] == breaks[hi] &&
                (!straight || manoeuvres[lo] == manoeuvres[hi + 1]);
        }

        public double Time(double meters)
        {
            int i = LowerBound(Points, meters);
            var q = Points[i];
            if (q.DistanceMeters == meters) return q.TimeSeconds;
            var p = Points[i - 1];
            return double.Lerp(p.TimeSeconds, q.TimeSeconds, (meters - p.DistanceMeters) / (q.DistanceMeters - p.DistanceMeters));
        }

        public TrackPoint At(double meters, out double speed)
        {
            int i = LowerBound(Points, meters);
            var q = Points[i];
            speed = speeds[i];
            if (q.DistanceMeters == meters) return q;
            var p = Points[i - 1];
            double f = (meters - p.DistanceMeters) / (q.DistanceMeters - p.DistanceMeters);
            speed = double.Lerp(speeds[i - 1], speed, f);
            return Mix(p, q, f, meters, double.Lerp(p.TimeSeconds, q.TimeSeconds, f));
        }
    }

    private static double Distance(TrackPoint a, TrackPoint b) => double.Hypot(a.X - b.X, a.Y - b.Y);

    private static TrackPoint Mix(TrackPoint a, TrackPoint b, double f, double meters, double seconds) =>
        new(meters, double.Lerp(a.X, b.X, f), double.Lerp(a.Y, b.Y, f),
            double.Lerp(a.ElevationMeters, b.ElevationMeters, f),
            double.Lerp(a.Throttle, b.Throttle, f), double.Lerp(a.Brake, b.Brake, f), seconds);
}
