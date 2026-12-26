using ApexTrace.Core;

namespace ApexTrace.Analysis;

public static partial class DrivingCoach
{
    private enum Cue { Brake, Release, TurnIn, Throttle, FullThrottle, MinimumSpeed, ExitSpeed }

    private sealed record Difference(Cue Cue, int Phase, double Value, double Target)
    {
        public double Delta => Value - Target;
    }

    private static CoachCard? Repeated(Section section)
    {
        var rows = section.Passes;
        if (rows.Length < 4) return null;

        // A quick interval must have a neighbouring run with similar pace.
        // Pick the slower measured lap of the first such pair as a conservative
        // reference. A solitary fastest interval can never set a target.
        for (int i = 1; i <= rows.Length - 3; i++)
        {
            var support = rows[i - 1];
            var reference = rows[i];
            if (reference.Time - support.Time > Math.Clamp(reference.Time * .015, .08, .12) ||
                Math.Abs(reference.Metrics.EntrySpeedKph - support.Metrics.EntrySpeedKph) > 5 ||
                Math.Abs(reference.Metrics.MinimumSpeedKph - support.Metrics.MinimumSpeedKph) > 8 ||
                Math.Abs(reference.Metrics.ExitSpeedKph - support.Metrics.ExitSpeedKph) > 8) continue;

            Pass[] references = [reference, support];
            // Do not attribute a large speed deficit inherited from the
            // previous section to a later pedal action in this corner.
            var slower = rows.Skip(i + 1).Where(p => p.Time - reference.Time >= MinimumLoss &&
                p.Time - reference.Time <= Math.Min(1.2, .18 * reference.Time) &&
                references.All(r => Math.Abs(p.Metrics.EntrySpeedKph - r.Metrics.EntrySpeedKph) <= 6)).ToArray();
            if (slower.Length < 2) return null;

            // Times are already sorted. The densest cluster keeps a single
            // mistake out of a typical loss, even in a five-lap run.
            var width = Math.Clamp(reference.Time * .02, .1, .2);
            Pass[] evidence = [];
            for (int left = 0, right = 0; left < slower.Length; left++)
            {
                while (right < slower.Length && slower[right].Time - slower[left].Time <= width) right++;
                if (right - left > evidence.Length) evidence = slower[left..right];
            }
            if (evidence.Length < 2) return null;
            var difference = FindDifference(section.Zone, references, evidence, true);
            return difference == null ? null : Card(section.Zone, references, evidence, difference, "");
        }
        return null;
    }

    private static CoachCard? Observe(Section section, LapRecord current, LapRecord reference, string issue)
    {
        var a = section.Passes.FirstOrDefault(p => p.Lap == current);
        var b = section.Passes.FirstOrDefault(p => p.Lap == reference);
        if (a == null || b == null || a.Time - b.Time < MinimumLoss ||
            a.Time - b.Time > Math.Min(1.5, b.Time * .2)) return null;
        var difference = FindDifference(section.Zone, [b], [a], false);
        return difference == null ? null : Card(section.Zone, [b], [a], difference, issue);
    }

    private static Difference? FindDifference(Zone zone, Pass[] references, Pass[] evidence, bool repeated)
    {
        var reference = references[0];
        bool phases = references.Concat(evidence).All(p => p.Phases.Length == 3);
        // Only a phase that is slower on every evidence lap than on both
        // reference laps supports a repeated action. Use the same two cuts
        // everywhere, even when an individual lap's low-speed point moved.
        var sections = phases ? Enumerable.Range(0, 3)
            .Where(i => evidence.Min(p => p.Phases[i]) - references.Max(p => p.Phases[i]) >= .015)
            .OrderByDescending(i => Median(evidence, p => p.Phases[i]) - reference.Phases[i]).ToArray() : [-1];
        foreach (int phase in sections)
        {
            Cue[] candidates = phase switch
            {
                0 => [Cue.Brake, Cue.TurnIn],
                1 => [Cue.Release, Cue.Brake, Cue.TurnIn, Cue.MinimumSpeed],
                2 => [Cue.Throttle, Cue.FullThrottle, Cue.ExitSpeed],
                _ => [Cue.Brake, Cue.Release, Cue.Throttle, Cue.FullThrottle]
            };
            foreach (var cue in candidates)
            {
                if (references.Concat(evidence).Any(p => !Value(p, cue).HasValue)) continue;
                double At(Pass p) => Value(p, cue)!.Value;
                var diff = new Difference(cue, phase, Median(evidence, At), At(reference));
                var separation = diff.Delta > 0 ? evidence.Min(At) - references.Max(At)
                    : references.Min(At) - evidence.Max(At);
                if (cue is Cue.MinimumSpeed or Cue.ExitSpeed)
                {
                    if (separation < 3 || repeated && diff.Delta > 0) continue;
                    // A speed deficit alone cannot identify a pedal error.
                    // Offer a consistency exercise only when the support laps
                    // also show a stable, observable timing marker.
                    var marker = cue == Cue.MinimumSpeed ? Cue.Release : Cue.Throttle;
                    if (repeated && !StableMarker(references, marker)) continue;
                }
                else
                {
                    if (separation < 3 || Math.Abs(diff.Delta) < 5 ||
                        Math.Abs(diff.Delta) > Math.Min(75, (zone.End - zone.Start) * .35) ||
                        !StableMarker(references, cue) ||
                        evidence.Max(At) - evidence.Min(At) > Math.Clamp(Math.Abs(diff.Delta) * .6, 14, 30))
                        continue;
                    if (repeated && !phases && !evidence.All(p =>
                        p.Metrics.MinimumSpeedKph < reference.Metrics.MinimumSpeedKph - 3 ||
                        p.Metrics.ExitSpeedKph < reference.Metrics.ExitSpeedKph - 3)) continue;
                }
                return diff;
            }
        }
        return null;
    }

    private static bool StableMarker(Pass[] rows, Cue cue)
    {
        var positions = rows.Select(p => Value(p, cue)).ToArray();
        return positions.All(p => p.HasValue) && positions.Max() - positions.Min() <= 10;
    }

    private static double? Value(Pass p, Cue cue) => cue switch
    {
        Cue.Brake => p.Metrics.BrakeStartMeters,
        Cue.Release => p.Metrics.BrakeReleaseMeters,
        Cue.Throttle => p.Metrics.ThrottleStartMeters,
        Cue.FullThrottle => p.Metrics.FullThrottleMeters,
        Cue.TurnIn => p.Metrics.TurnInMeters,
        Cue.MinimumSpeed => p.Metrics.MinimumSpeedKph,
        _ => p.Metrics.ExitSpeedKph
    };

    private static CoachCard Card(Zone zone, Pass[] references, Pass[] evidence, Difference difference, string issue)
    {
        var level = references.Length > 1 ? CoachLevel.Repeated : CoachLevel.Observation;
        var reference = references[0];
        var typical = Median(evidence, p => p.Time);
        var current = evidence.MinBy(p => Math.Abs(p.Time - typical))!;
        var focus = difference.Cue switch
        {
            Cue.MinimumSpeed => current.Metrics.MinimumDistanceMeters,
            Cue.ExitSpeed => zone.End,
            _ => Math.Min(difference.Target, Value(current, difference.Cue)!.Value)
        };
        double? straight = references.Concat(evidence).All(p => p.Straight.HasValue)
            ? Median(evidence, p => p.Straight!.Value) - reference.Straight : null;
        return new(level, zone.Name, Title(difference.Cue, level), PhaseName(difference.Phase),
            zone.Start, zone.End, Math.Clamp(focus, zone.Start, zone.End), current.Lap, reference.Lap,
            evidence.Select(s => s.Lap).OrderBy(l => l.LapNumber).ToArray(),
            typical - reference.Time, straight, Metric(difference),
            Evidence(zone, references, evidence, difference, straight, issue),
            Practice(difference, level), Validation(difference.Cue, level, straight.HasValue))
        {
            ReferenceLaps = references.Select(r => r.Lap).ToArray()
        };
    }

    private static double Median(Pass[] rows, Func<Pass, double> value)
    {
        var ordered = rows.Select(value).Order().ToArray();
        return .5 * (ordered[(ordered.Length - 1) / 2] + ordered[ordered.Length / 2]);
    }
}
