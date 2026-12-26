using ApexTrace.Core;

namespace ApexTrace.Analysis;

public sealed record SectorDelta(string Name, double CurrentSeconds, double ReferenceSeconds)
{
    public double DeltaSeconds => CurrentSeconds - ReferenceSeconds;
    public string DeltaText => !double.IsFinite(DeltaSeconds) ? "--" : $"{DeltaSeconds:+0.000;-0.000;0.000} s";
}

public sealed record ComparisonInterval(double Start, double End, bool IsCorner, double DeltaSeconds);

public sealed record LapComparisonResult(
    bool IsAvailable,
    string Diagnostic,
    LapRecord? CurrentLap,
    LapRecord? ReferenceLap,
    IReadOnlyList<SectorDelta> Sectors,
    IReadOnlyList<TrackPoint> CurrentPoints,
    IReadOnlyList<TrackPoint> ReferencePoints)
{
    public LapDistanceSeries? CurrentSeries { get; init; }
    public LapDistanceSeries? ReferenceSeries { get; init; }
    public LapDistanceSeries? ZoneSeries { get; init; }
    public IReadOnlyList<DistanceDelta> DeltaCurve { get; init; } = [];
    public IReadOnlyList<ComparisonInterval> Intervals { get; init; } = [];
    public string IntervalSummary
    {
        get
        {
            if (!Intervals.Any(i => i.IsCorner) || Intervals.Any(i => !double.IsFinite(i.DeltaSeconds))) return "";
            var turns = Intervals.Where(i => i.IsCorner).Sum(i => i.DeltaSeconds);
            var other = Intervals.Where(i => !i.IsCorner).Sum(i => i.DeltaSeconds);
            return $"弯组合计 {turns:+0.000;-0.000;0.000} s   ·   其余路段 {other:+0.000;-0.000;0.000} s";
        }
    }

    public double DeltaSeconds => CurrentLap is not null && ReferenceLap is not null
        ? CurrentLap.LapTimeSeconds - ReferenceLap.LapTimeSeconds
        : 0;
}

public sealed record CornerAnalysisResult(
    string Name,
    double StartDistanceMeters,
    double ApexDistanceMeters,
    double EndDistanceMeters,
    double EntrySpeedKph,
    double MinimumSpeedKph,
    double ExitSpeedKph,
    double? BrakeStartMeters,
    double PeakBrake,
    double TimeSeconds,
    double? ReferenceTimeSeconds,
    IReadOnlyList<TrackPoint> TrackPoints)
{
    public double? ThrottleStartMeters { get; init; }
    public double? ReferenceBrakeStartMeters { get; init; }
    public double? ReferenceThrottleStartMeters { get; init; }
    public double? ReferenceMinimumSpeedKph { get; init; }
    public double? ReferenceExitSpeedKph { get; init; }
    public CornerLapMetrics? CurrentMetrics { get; init; }
    public CornerLapMetrics? ReferenceMetrics { get; init; }
    public IReadOnlyList<CornerPhase> Phases { get; init; } = [];
    public CornerContext? Context { get; init; }
    public CornerLineComparison? Line { get; init; }
    public double? DeltaSeconds => ReferenceTimeSeconds is { } reference ? TimeSeconds - reference : null;
    public string DistanceText => $"{StartDistanceMeters:F0}–{EndDistanceMeters:F0} m";
    public string SpeedText => $"{EntrySpeedKph:F0} → {MinimumSpeedKph:F0} → {ExitSpeedKph:F0} km/h";
    public string DeltaText => DeltaSeconds is { } delta ? $"{delta:+0.000;-0.000;0.000} s" : "--";
}

public sealed class SessionAnalysisEngine
{
    public static IReadOnlyList<LapRecord> ResolveLaps(TelemetrySession session, string? resultsDirectory = null)
    {
        var cursor = 0;
        var measured = new LapRecord[session.Laps.Count];
        for (var i = 0; i < session.Laps.Count; i++)
        {
            var lap = session.Laps[i];
            var end = cursor + lap.SampleCount;
            var aligned = lap.SampleCount > 0 && end <= session.Samples.Count && end > cursor &&
                session.Samples[cursor].LapNumber == lap.LapNumber &&
                session.Samples[cursor].SessionElapsedSeconds == lap.StartedAtSeconds &&
                session.Samples[end - 1].SessionElapsedSeconds == lap.EndedAtSeconds;
            measured[i] = lap.Timing != null ? lap : LapTimingResolver.FromTelemetry(lap,
                LapSampleSelector.Select(session.Samples, lap),
                aligned ? session.Samples.Skip(end) : null,
                aligned && cursor > 0 ? session.Samples[cursor - 1] : null);
            cursor = aligned ? end : session.Samples.Count;
        }
        // Qualifying and race can be in one file with the same lap numbers and a reset ET.
        // Match each run against its own wall clock, never carry a numbering offset across it.
        var runs = new List<int> { 0 };
        for (var i = 1; i < measured.Length; i++)
            if (measured[i].StartedAtSeconds < measured[i - 1].EndedAtSeconds - .5 ||
                measured[i].LapNumber < measured[i - 1].LapNumber) runs.Add(i);
        runs.Add(measured.Length);
        var timed = new List<LapRecord>(measured.Length);
        for (var n = 0; n < runs.Count - 1; n++)
        {
            var run = measured[runs[n]..runs[n + 1]];
            var metadata = session.Metadata;
            if (n > 0 && LapSampleSelector.Select(session.Samples, run[0]).FirstOrDefault() is { } first)
                metadata = metadata with { StartedAtUtc = first.CapturedAtUtc };
            var matching = LmuRaceResults.Apply(metadata, run, resultsDirectory);
            timed.AddRange(runs.Count > 2 ? matching.Select(l => l with { Stint = n + 1 }) : matching);
        }
        var complete = SelectTrackCompleteLaps(timed, session.Samples, ResolveTrackLength(session with { Laps = timed })).ToHashSet();
        return timed.Select(l => l.IsComplete && !complete.Contains(l)
            ? l with { IsComplete = false, IsValid = false } : l).ToArray();
    }

    public TelemetrySession Prepare(TelemetrySession session, string? resultsDirectory = null)
    {
        var laps = ResolveLaps(session, resultsDirectory);
        // Replace obsolete threshold events in old packages while preserving independent annotations.
        var events = new DrivingEventDetector().Detect(session.Samples).Concat(session.Events.Where(e =>
            e.Type is DrivingEventType.Impact or DrivingEventType.OffTrack or DrivingEventType.LapInvalidated or DrivingEventType.Apex))
            .OrderBy(e => e.SessionElapsedSeconds).ToArray();
        return session with { Laps = laps, Events = events };
    }

    public LapComparisonResult Compare(TelemetrySession? session)
    {
        var eligible = session is null ? [] :
            SelectTrackCompleteLaps(session.Laps, session.Samples, ResolveTrackLength(session)).Where(l => l.IsValid).ToArray();
        if (session is null || eligible.Length < 2)
            return new(false, $"仅有 {eligible.Length} 个完整有效圈。可手动选择两个完整圈复盘。", null, null, [], [], []);

        var run = eligible.GroupBy(l => l.Stint).LastOrDefault(g => g.Count() >= 2);
        if (run == null) return new(false, "每个驾驶段都不足两个完整有效圈。", null, null, [], [], []);
        eligible = run.ToArray();
        var confirmed = eligible.Where(l => l.Timing?.Source is TimingSource.SharedMemory or TimingSource.ResultXml or TimingSource.NativeDuckDb).ToArray();
        // Prefer the quickest verified target. With estimated times keep the latest lap as the subject.
        var target = confirmed.MinBy(l => l.LapTimeSeconds);
        var current = eligible.Last(lap => lap != target);
        var reference = target ?? eligible.Where(lap => lap != current).MinBy(lap => lap.LapTimeSeconds)!;
        return Compare(session, current, reference);
    }

    public static IReadOnlyList<LapRecord> SelectTrackCompleteLaps(
        IReadOnlyList<LapRecord> laps,
        IReadOnlyList<TelemetrySample> samples,
        double knownTrackLengthMeters = 0)
    {
        var complete = laps.Where(lap => lap.IsComplete && lap.LapTimeSeconds > 0).ToArray();
        if (complete.Length == 0) return [];

        var reliableDistanceSamples = samples
            .Where(TelemetryPathBuilder.HasReliableTrackCoordinate)
            .ToArray();
        var sampledTrackLength = reliableDistanceSamples
            .Select(sample => sample.LapDistanceMeters)
            .DefaultIfEmpty(0)
            .Max();
        var expectedTrackLength = Math.Max(knownTrackLengthMeters, sampledTrackLength);
        if (!double.IsFinite(expectedTrackLength) || expectedTrackLength < 100)
            return complete.Where(lap => MeasuredWorldArc(LapSampleSelector.Select(samples, lap)) >= 40).ToArray();
        // Lap duration and sample rate vary across stints. Coverage is a physical property.
        var covered = complete.Where(lap =>
        {
            var lapSamples = LapSampleSelector.Select(samples, lap);
            var distances = lapSamples
                .Where(TelemetryPathBuilder.HasReliableTrackCoordinate)
                .Select(sample => sample.LapDistanceMeters)
                .ToArray();
            if (distances.Length < 20) return false;
            var minimum = distances.Min();
            var maximum = distances.Max();
            var worldArc = MeasuredWorldArc(lapSamples);
            return minimum <= expectedTrackLength * 0.12
                && maximum >= expectedTrackLength * 0.88
                && maximum - minimum >= expectedTrackLength * 0.82
                && worldArc >= expectedTrackLength * 0.5;
        }).ToArray();

        return covered;
    }

    private static double MeasuredWorldArc(IReadOnlyList<TelemetrySample> samples)
    {
        var actualPath = TelemetryPathBuilder.BuildActualPath(samples);
        return actualPath.Zip(actualPath.Skip(1), PlanarDistance).Sum();
    }

    private static double PlanarDistance(TrackPoint first, TrackPoint second)
    {
        var deltaX = second.X - first.X;
        var deltaY = second.Y - first.Y;
        var distance = Math.Sqrt(deltaX * deltaX + deltaY * deltaY);
        return double.IsFinite(distance) ? distance : 0;
    }

    public LapComparisonResult Compare(TelemetrySession? session, LapRecord? current, LapRecord? reference)
    {
        var laps = session?.Laps.Where(lap => lap.IsComplete).ToArray() ?? [];
        if (session is null || laps.Length < 2)
        {
            return new(false, $"需要至少两个完整圈；当前识别到 {laps.Length} 个。", null, null, [], [], []);
        }
        if (current is null || reference is null)
        {
            return new(false, "请选择当前圈和参考圈。", current, reference, [], [], []);
        }
        if (!laps.Contains(current) || !laps.Contains(reference))
        {
            return new(false, "所选圈不属于当前记录。", null, null, [], [], []);
        }
        if (current == reference)
        {
            return new(false, "当前圈和参考圈不能是同一圈。", current, reference, [], [], []);
        }
        var length = new[] { current.Timing?.TrackLengthMeters, reference.Timing?.TrackLengthMeters }.Max()
            ?? ResolveTrackLength(session);
        if (!double.IsFinite(length) || length is <= 0 or > 100000)
            return new(false, "缺少可信的圈内距离。", current, reference, [], [], []);
        var a = Series(session, current, length);
        var b = Series(session, reference, length);
        if (a.Samples.Count < 2 || b.Samples.Count < 2)
            return new(false, "缺少可唯一定位的连续遥测。", current, reference, [], [], []);
        if (current.Stint != reference.Stint &&
            (Math.Abs((reference.Timing?.TrackLengthMeters ?? length) - (current.Timing?.TrackLengthMeters ?? length)) > 10 ||
             PlanarDistance(TrackPoint.FromSample(a.Samples[0]), TrackPoint.FromSample(b.Samples[0])) > 50))
            return new(false, "两个驾驶段的赛道长度或过线位置不一致。", current, reference, [], [], []);
        var first = a.Lap.Timing!;
        var second = b.Lap.Timing!;
        var sectors = first.Splits.Zip(second.Splits).Select((pair, i) => new SectorDelta(
            $"S{i + 1}", pair.First ?? double.NaN, pair.Second ?? double.NaN)).ToArray();
        var note = !current.IsValid || !reference.IsValid ? " · 含无效圈，仅供复盘" : "";
        var source = string.Join(" / ", new[] { SourceText(first), SourceText(second) }.Distinct());

        double Delta(double s) => a.TimeAt(s) - b.TimeAt(s);
        var curve = Enumerable.Range(0, (int)Math.Ceiling(length * 2) + 1).Select(i =>
        {
            var d = Math.Min(i * .5, length);
            return new DistanceDelta(d, Delta(d));
        }).ToArray();

        // A session has one reference for the zone definitions, independent of the UI selection.
        var runLaps = laps.Where(l => l.Stint == current.Stint || l.Stint == reference.Stint).ToArray();
        var baseline = runLaps.Where(l => l.IsValid).DefaultIfEmpty(runLaps[0]).MinBy(l => l.LapTimeSeconds)!;
        var guide = baseline == current ? a : baseline == reference ? b : Series(session, baseline, length);
        var intervals = new List<ComparisonInterval>();
        double cursor = 0;
        void Add(double end, bool corner)
        {
            if (end <= cursor) return;
            intervals.Add(new(cursor, end, corner, Delta(end) - Delta(cursor)));
            cursor = end;
        }
        foreach (var zone in CornerZones.Detect(guide))
        {
            Add(zone.Start, false);
            Add(zone.End, true);
        }
        Add(length, false);
        var gaps = curve.Any(p => !double.IsFinite(p.DeltaSeconds)) ? " · 局部缺帧" : "";
        return new(true, $"{source} · 0.5 m 插值网格{gaps}{note}", current, reference, sectors,
            MapPoints(a), MapPoints(b))
        {
            CurrentSeries = a, ReferenceSeries = b, ZoneSeries = guide, DeltaCurve = curve, Intervals = intervals
        };
    }

    private static LapDistanceSeries Series(TelemetrySession session, LapRecord lap, double length)
    {
        var samples = SamplesForLap(session, lap);
        return new(LapTimingResolver.FromTelemetry(lap, samples), samples, length);
    }

    public static LapDistanceSeries AlignLap(TelemetrySession session, LapRecord lap) =>
        Series(session, lap, lap.Timing?.TrackLengthMeters ?? ResolveTrackLength(session));

    private static IReadOnlyList<TrackPoint> MapPoints(LapDistanceSeries series) =>
        TelemetryPathBuilder.DownsampleByPlanarSpacing(TelemetryPathBuilder.BuildActualPath(series.Samples), 1);

    private static string SourceText(LapTiming timing) => timing.Source switch
    {
        TimingSource.ResultXml => "LMU 成绩单",
        TimingSource.SharedMemory => "LMU 实时计分",
        TimingSource.NativeDuckDb => "LMU 原生计分",
        TimingSource.SectorTransitions => "分段切换估算",
        _ => "遥测估算 · 缺少分段"
    };

    public IReadOnlyList<CornerAnalysisResult> AnalyzeCorners(TelemetrySession? session, LapComparisonResult comparison) =>
        session == null ? [] : CornerContextBuilder.Analyze(session, comparison, CornerZones.Measure(comparison));

    private static IReadOnlyList<TelemetrySample> SamplesForLap(TelemetrySession session, LapRecord lap) =>
        LapSampleSelector.Select(session.Samples, lap);

    public static IReadOnlyList<TrackPoint> BuildLapPoints(
        IReadOnlyList<TelemetrySample> samples,
        double knownTrackLengthMeters = 0)
    {
        var validSamples = samples
            .Where(TelemetryPathBuilder.HasReliableTrackCoordinate)
            .Where(sample => sample.Quality.IsWorldPositionValid)
            .ToArray();
        var points = TelemetryPathBuilder.DownsampleByPlanarSpacing(
                TelemetryPathBuilder.BuildActualPath(samples), 3)
            .ToList();

        // Lap records normally start just before the timing line. Interpolate the
        // physical lap-distance wrap so every run shares distance zero, even when a
        // source segment missed several metres around the crossing.
        var wrapIndex = -1;
        var largestDrop = 100d;
        for (var index = 1; index < validSamples.Length; index++)
        {
            var drop = validSamples[index - 1].LapDistanceMeters - validSamples[index].LapDistanceMeters;
            if (drop <= largestDrop) continue;
            largestDrop = drop;
            wrapIndex = index;
        }
        if (wrapIndex > 0)
        {
            var before = validSamples[wrapIndex - 1];
            var after = validSamples[wrapIndex];
            var sampledLength = validSamples.Select(sample => sample.LapDistanceMeters).DefaultIfEmpty(0).Max();
            var trackLength = Math.Max(sampledLength, knownTrackLengthMeters);
            var remaining = Math.Max(0, trackLength - before.LapDistanceMeters);
            var advanced = Math.Max(0, after.LapDistanceMeters);
            var wrapSpan = remaining + advanced;
            var fraction = wrapSpan > 0.001 ? Math.Clamp(remaining / wrapSpan, 0, 1) : 0.5;
            var beforePoint = TrackPoint.FromSample(before);
            var afterPoint = TrackPoint.FromSample(after);
            var startLine = new TrackPoint(0,
                before.WorldPosition.X + (after.WorldPosition.X - before.WorldPosition.X) * fraction,
                -(before.WorldPosition.Z + (after.WorldPosition.Z - before.WorldPosition.Z) * fraction),
                before.WorldPosition.Y + (after.WorldPosition.Y - before.WorldPosition.Y) * fraction,
                Math.Clamp(before.Throttle + (after.Throttle - before.Throttle) * fraction, 0, 1),
                Math.Clamp(before.Brake + (after.Brake - before.Brake) * fraction, 0, 1),
                before.SessionElapsedSeconds + (after.SessionElapsedSeconds - before.SessionElapsedSeconds) * fraction,
                InterpolateNullable(before.PathLateralMeters, after.PathLateralMeters, fraction),
                InterpolateNullable(before.TrackEdgeMeters, after.TrackEdgeMeters, fraction),
                beforePoint.HasLeftCurb || afterPoint.HasLeftCurb,
                beforePoint.HasRightCurb || afterPoint.HasRightCurb,
                InterpolateNullable(beforePoint.LeftTrackEdgeMeters, afterPoint.LeftTrackEdgeMeters, fraction),
                InterpolateNullable(beforePoint.RightTrackEdgeMeters, afterPoint.RightTrackEdgeMeters, fraction));
            if (points.Count == 0 || points[0].DistanceMeters > 0.05) points.Insert(0, startLine);
            else points[0] = startLine;
        }

        // Distance is the alignment axis for comparison. Small sensor reversals can
        // otherwise make the averaged timestamps move backwards and break animation.
        var previousTime = double.NegativeInfinity;
        for (var index = 0; index < points.Count; index++)
        {
            var time = points[index].TimeSeconds;
            if (!double.IsFinite(time) || time < 0) continue;
            if (time <= previousTime) points[index] = points[index] with { TimeSeconds = previousTime + 0.0001 };
            previousTime = points[index].TimeSeconds;
        }
        return points;
    }

    private static double? InterpolateNullable(double? before, double? after, double fraction)
    {
        if (before is { } first && double.IsFinite(first) && after is { } second && double.IsFinite(second))
            return first + (second - first) * Math.Clamp(fraction, 0, 1);
        return before is { } validBefore && double.IsFinite(validBefore) ? validBefore
            : after is { } validAfter && double.IsFinite(validAfter) ? validAfter : null;
    }

    private static double ResolveTrackLength(TelemetrySession session)
    {
        var official = session.Laps.Select(l => l.Timing?.TrackLengthMeters).FirstOrDefault(d => d is > 100);
        if (official.HasValue) return official.Value;
        var reconstructedLength = session.Track.CenterLine.Count > 1
            ? session.Track.CenterLine.Max(point => point.DistanceMeters)
            : 0;
        var sampledLength = session.Samples.Where(TelemetryPathBuilder.HasReliableTrackCoordinate)
            .Select(sample => sample.LapDistanceMeters).DefaultIfEmpty(0).Max();
        return sampledLength > 100 ? sampledLength : reconstructedLength;
    }
}
