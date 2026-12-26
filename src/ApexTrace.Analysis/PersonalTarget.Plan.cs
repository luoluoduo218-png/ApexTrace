using ApexTrace.Core;

namespace ApexTrace.Analysis;

public sealed partial class PersonalTarget
{
    private const int StepMeters = 20;
    private const int BlendMeters = 60;
    private const int MinimumRun = 80;
    private const int Advance = (BlendMeters + MinimumRun) / StepMeters;
    // A small preference for real, long runs in the search objective. The
    // exported clock contains only measured and kinematically estimated time.
    private const double SwitchPenalty = .035;

    private readonly record struct Edge(int Next, double Cost);
    private sealed record Change(Change? Previous, int Owner, double Start);
    private readonly record struct State(double Cost, Change? Changes);

    private static PersonalTarget? Combine(Trace[] lines, IReadOnlyList<TrackPoint> road, out string reason)
    {
        reason = "缺少可信的左右路面边界";
        if (road.Count < 3 || !road.Any(Corridor.Verified)) return null;
        reason = "速度或高程不足以验证过渡";
        var sources = lines.Where(t => t.ReliableMotion).ToArray();
        if (sources.Length < 2) return null;
        double length = lines[0].Length;
        var starts = Enumerable.Range(0, sources.Length).Where(i => Closes(sources[i])).ToArray();
        if (starts.Length == 0)
        {
            reason = sources.Any(t => !t.Supports(0, 10) || !t.Supports(t.Length - 10, t.Length))
                ? "过线附近有缺口，无法保证首尾连续" : "过线处位置、车速或行驶方向无法连续衔接";
            return null;
        }

        int count = sources.Length, steps = (int)Math.Ceiling(length / StepMeters);
        var surface = new Corridor(road);
        var switches = new List<Edge>?[steps, count];
        bool any = false;
        for (int k = MinimumRun / StepMeters; (k + Advance) * StepMeters <= length; k++)
        {
            double start = k * StepMeters;
            for (int i = 0; i < count; i++)
            for (int j = 0; j < count; j++)
            {
                if (i == j) continue;
                var next = sources[j];
                if (!next.Supports(start, start + BlendMeters + MinimumRun)) continue;
                var path = Transition(sources[i], next, start, surface);
                if (path == null) continue;
                var hold = next.Time(start + BlendMeters + MinimumRun) - next.Time(start + BlendMeters);
                (switches[k, i] ??= []).Add(new(j, path[^1].TimeSeconds + hold + SwitchPenalty));
                any = true;
            }
        }

        reason = "直道上没有同时符合边界、位置、航向和车速要求的过渡区";
        if (!any) return null;
        // Shortest path on a forward distance grid. Switching consumes the
        // complete blend and a mandatory measured run. Each solution must
        // enter and leave the timing line on the SAME recorded lap.
        reason = "连续组合未能在计入过渡和测量余量后明显改善整圈";
        var best = new State(lines[0].Lap.LapTimeSeconds - .05, null);
        int from = -1;
        foreach (int origin in starts)
        {
            var dp = new State?[steps + 1, count];
            dp[0, origin] = new(0, null);
            for (int k = 0; k < steps; k++)
            {
                double d = k * StepMeters, end = Math.Min(length, d + StepMeters);
                for (int i = 0; i < count; i++)
                {
                    if (dp[k, i] is not { } current) continue;
                    var source = sources[i];
                    if (source.Supports(d, end))
                    {
                        double cost = current.Cost + source.Time(end) - source.Time(d);
                        if (dp[k + 1, i] is not { } prior || cost < prior.Cost)
                            dp[k + 1, i] = new(cost, current.Changes);
                    }
                    if (switches[k, i] is not { } edges) continue;
                    foreach (var edge in edges)
                    {
                        double cost = current.Cost + edge.Cost;
                        if (dp[k + Advance, edge.Next] is not { } other || cost < other.Cost)
                            dp[k + Advance, edge.Next] = new(cost, new(current.Changes, edge.Next, d));
                    }
                }
            }
            if (dp[steps, origin] is { Changes: not null } finish && finish.Cost < best.Cost)
            {
                best = finish;
                from = origin;
            }
        }
        if (from < 0) return null;

        var changes = new Stack<Change>();
        for (var c = best.Changes; c != null; c = c.Previous) changes.Push(c);
        var points = new List<TrackPoint>();
        var segments = new List<PersonalTargetSegment>();
        var line = sources[from];
        double cursor = 0, clock = 0;

        void CopyTo(double end)
        {
            double shift = clock - line.Time(cursor);
            if (points.Count == 0) points.Add(line.Points[0]);
            for (int i = LowerBound(line.Points, cursor); i < line.Points.Length; i++)
            {
                var p = line.Points[i];
                if (p.DistanceMeters >= end) break;
                if (p.DistanceMeters > cursor) points.Add(p with { TimeSeconds = p.TimeSeconds + shift });
            }
            var last = line.At(end, out _);
            double finish = last.TimeSeconds + shift;
            points.Add(last with { TimeSeconds = finish });
            segments.Add(new(cursor, end, clock, finish, line.Lap));
            clock = finish;
        }

        foreach (var c in changes)
        {
            CopyTo(c.Start);
            var next = sources[c.Owner];
            var transition = Transition(line, next, c.Start, surface)!;
            for (int i = 1; i < transition.Length; i++)
                points.Add(transition[i] with { TimeSeconds = clock + transition[i].TimeSeconds });
            cursor = c.Start + BlendMeters;
            segments.Add(new(c.Start, cursor, clock, points[^1].TimeSeconds, line.Lap, next.Lap));
            clock = points[^1].TimeSeconds;
            line = next;
        }
        CopyTo(length);
        return new()
        {
            Kind = PersonalTargetKind.Composite, AnchorLap = lines[0].Lap, Laps = lines.Select(t => t.Lap).ToArray(),
            Points = points.ToArray(), Segments = segments.ToArray(), LapSeconds = clock,
            Diagnostic = $"按 {segments.Select(s => s.Lap).Distinct().Count()} 圈实跑片段组合，含 {changes.Count} 段直道平滑过渡。圈时为估算，仍需实跑验证。"
        };
    }
}
