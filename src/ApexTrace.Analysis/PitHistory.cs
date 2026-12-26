using ApexTrace.Core;

namespace ApexTrace.Analysis;

public enum RunOrigin { Start, PitLane, Garage, Unknown }

/// <summary>A continuous stretch outside the pit lane. The sample boundaries
/// are independent of the timing line and never change official lap numbering.</summary>
public sealed record TrackRun(int Number, TelemetrySample Start, TelemetrySample End, RunOrigin Origin,
    DateTimeOffset? EntryTime, double? PitSeconds, double? StoppedSeconds, double? RefuelLiters,
    IReadOnlyList<LapRecord> TimedLaps)
{
    public LapRecord? Fastest => TimedLaps.MinBy(l => l.LapTimeSeconds);
}

public static class PitHistory
{
    public static IReadOnlyList<TrackRun> Build(TelemetrySession session)
    {
        var points = session.Samples;
        if (points.Count < 2) return [];
        var spans = new List<(int Start, int End)>();
        int first = -1;
        for (int i = 0; i <= points.Count; i++)
        {
            bool onTrack = i < points.Count && points[i].Scoring is { InPits: false }
                && points[i].Quality is { IsPlayerResolved: true, IsConsistentSnapshot: true };
            bool split = onTrack && first >= 0 && (points[i].Scoring!.VehicleId != points[first].Scoring!.VehicleId ||
                points[i].SessionElapsedSeconds - points[i-1].SessionElapsedSeconds is < -.5 or > .5);
            if (first >= 0 && (!onTrack || split))
            {
                // A few stale scoring samples during a garage reset are not a run.
                if (points[i-1].SessionElapsedSeconds - points[first].SessionElapsedSeconds >= 2)
                    spans.Add((first, i-1));
                first = -1;
            }
            if (onTrack && first < 0) first = i;
        }
        var result = new List<TrackRun>();
        if (spans.Count == 0) return result;
        var laps = new List<LapRecord>[spans.Count];
        for (int i = 0; i < laps.Length; i++) laps[i] = [];
        // Map by physical sample identity. Consecutive sessions may reuse
        // a lap number or start the game clock over.
        var source = LapSampleSelector.IndexForReview(points);
        var ends = new Dictionary<TelemetrySample, LapRecord>(ReferenceEqualityComparer.Instance);
        foreach (var lap in session.Laps.Where(l => l.IsComplete && l.IsValid && l.LapTimeSeconds > 0 &&
                     l.Timing is not ({ InPits: true } or { Unscored: true } or { ConflictingResultSeconds: not null })))
        {
            var samples = LapSampleSelector.Select(source, lap);
            if (samples.Count == lap.SampleCount && samples.Count > 0) ends[samples[^1]] = lap;
        }
        for (int n = 0; n < spans.Count; n++)
        {
            var (from, to) = spans[n];
            for (int j = from; j <= to; j++)
                if (ends.TryGetValue(points[j], out var lap) && j - lap.SampleCount + 1 >= from)
                    laps[n].Add(lap);
            var origin = RunOrigin.Start;
            DateTimeOffset? entry = null;
            double? duration = null, stopped = null, fuel = null;
            if (n > 0)
            {
                int enter = spans[n-1].End + 1;
                var a = points[enter - 1];
                var b = points[enter];
                entry = b.CapturedAtUtc;
                var elapsed = b.SessionElapsedSeconds - a.SessionElapsedSeconds;
                var distance = double.Hypot(b.WorldPosition.X-a.WorldPosition.X, b.WorldPosition.Z-a.WorldPosition.Z);
                var id = a.Scoring!.VehicleId;
                bool jump = elapsed is >= 0 and <= .25 && points[from].Scoring!.VehicleId == id &&
                    (b.Scoring == null || b.Scoring is { InPits: true } && b.Scoring.VehicleId == id) &&
                    a.Quality.IsWorldPositionValid && b.Quality.IsWorldPositionValid &&
                    distance > Math.Max(20, elapsed * 120 + 5) && b.SpeedMetersPerSecond < 1;
                origin = jump ? RunOrigin.Garage : RunOrigin.Unknown;
                // Only a continuous, observed in-pit interval can establish
                // service duration or fuel added. Never count fuel resets.
                bool observed = !jump && enter < from && points[from].Scoring!.VehicleId == id;
                double dwell = 0, added = 0, tankBefore = 0, tankAfter = 0;
                int increases = 0;
                for (int i = enter; observed && i <= from; i++)
                {
                    var p = points[i-1];
                    var q = points[i];
                    double dt = q.SessionElapsedSeconds - p.SessionElapsedSeconds;
                    if (q.Scoring is not { } score || score.VehicleId != id || i < from && !score.InPits ||
                        !q.Quality.IsPlayerResolved || !q.Quality.IsConsistentSnapshot ||
                        dt is not (> 0 and <= .5) || q.SpeedMetersPerSecond is not (>= 0 and < 160) ||
                        double.Hypot(q.WorldPosition.X-p.WorldPosition.X, q.WorldPosition.Z-p.WorldPosition.Z) > dt*120+5)
                    {
                        observed = false;
                        break;
                    }
                    if (i == enter || p.SpeedMetersPerSecond >= .5)
                    {
                        tankBefore = tankAfter = q.FuelLiters;
                        increases = 0;
                        continue;
                    }
                    dwell += dt;
                    // Bound the actual fill by rising readings. The idling
                    // engine consumes fuel either side of that interval.
                    // Ignore oscillation, missing values and single resets.
                    if (!(tankBefore > 0) || !double.IsFinite(q.FuelLiters) || q.FuelLiters <= 0)
                    {
                        tankBefore = 0;
                        continue;
                    }
                    if (q.FuelLiters > p.FuelLiters)
                    {
                        if (increases++ == 0) tankBefore = p.FuelLiters;
                        tankAfter = q.FuelLiters;
                    }
                    if ((q.SpeedMetersPerSecond >= .5 || i == from) && increases >= 2 &&
                        q.FuelLiters > tankBefore && tankAfter - tankBefore >= .5)
                        added += tankAfter - tankBefore;
                }
                if (observed)
                {
                    origin = RunOrigin.PitLane;
                    duration = points[from].SessionElapsedSeconds - b.SessionElapsedSeconds;
                    stopped = dwell;
                    if (added >= .5) fuel = added;
                }
            }
            result.Add(new(n+1, points[from], points[to], origin, entry, duration, stopped, fuel, laps[n]));
        }
        return result;
    }
}
