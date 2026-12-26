using ApexTrace.Analysis;
using ApexTrace.Core;

namespace ApexTrace.App;

public readonly record struct TraceValue(double Meters, double Seconds, double Delta, double SpeedKph,
    double Brake, double Throttle, double ReferenceSpeedKph, double ReferenceBrake, double ReferenceThrottle)
{
    public bool Available => double.IsFinite(Seconds);
}

/// <summary>The cursor uses common scoring distance. The play clock follows
/// only the actual driver's recording, including its missing intervals.</summary>
public sealed class PracticeTrace
{
    private readonly LapDistanceSeries _driver;
    private readonly LapDistanceSeries? _reference;
    private readonly PersonalTarget? _target;
    private readonly Dictionary<LapRecord, LapDistanceSeries> _sources = [];
    private readonly double _deltaStart;

    public double Start { get; }
    public double End { get; }
    public double Focus { get; }
    public double StartTime { get; }
    public double EndTime { get; }
    public bool HasPair { get; }
    public bool IsTarget => _target != null;
    public IReadOnlyList<TraceValue> Samples { get; }
    public IReadOnlyList<TrackPoint> CurrentPoints { get; }
    public IReadOnlyList<TrackPoint> ReferencePoints { get; }
    public IReadOnlyList<TrackPoint> FocusPoints { get; }
    public IReadOnlyList<PersonalTargetSegment> Segments => _target?.Segments ?? [];
    public IEnumerable<(double Start, double End)> TargetGaps => _target?.GapRanges() ?? [];

    private PracticeTrace(TelemetrySession session, LapDistanceSeries driver, LapDistanceSeries? reference, PersonalTarget? target,
        double start, double end, double focus, bool hasPair = true)
    {
        _driver = driver;
        _reference = reference;
        _target = target;
        Start = start;
        End = end;
        Focus = focus;
        StartTime = driver.TimeAt(start);
        EndTime = driver.TimeAt(end);
        HasPair = hasPair;
        if (hasPair && target != null)
            foreach (var part in target.Segments.Where(s => !s.IsTransition))
                if (!_sources.ContainsKey(part.Lap))
                    _sources[part.Lap] = SessionAnalysisEngine.AlignLap(session, part.Lap);
        _deltaStart = StartTime - ReferenceTime(start);
        CurrentPoints = Path(driver);
        ReferencePoints = !HasPair ? [] : target?.Points ?? Path(reference!);
        FocusPoints = target == null ? CurrentPoints.Where(p => p.DistanceMeters >= start && p.DistanceMeters <= end).ToArray() : [];
        var count = Math.Clamp((int)Math.Ceiling((end - start) * 2), 128, 16000);
        Samples = Enumerable.Range(0, count + 1).Select(i => Read(double.Lerp(start, end, (double)i / count))).ToArray();
    }

    public static PracticeTrace? Create(TelemetrySession session, LapRecord lap, CoachCard? card, PersonalTarget? target)
    {
        if (!session.Laps.Contains(lap)) return null;
        var driver = SessionAnalysisEngine.AlignLap(session, lap);
        if (driver.Samples.Count < 2 || !double.IsFinite(driver.Length) || driver.Length <= 0) return null;
        if (target is { Available: true })
        {
            var length = Math.Min(driver.Length, target.LengthMeters);
            if (lap.Stint != target.AnchorLap?.Stint || !target.Laps.All(session.Laps.Contains) ||
                Math.Abs(driver.Length - target.LengthMeters) > 10 ||
                !double.IsFinite(length) || length <= 0) return null;
            // Timing resolution may have enriched driver.Lap since the archive
            // was opened. Compare the original records for the same-lap case.
            return new(session, driver, null, target, 0, length, 0, target.IsComposite || target.AnchorLap != lap);
        }
        if (card == null || card.ReferenceLap == lap || card.ReferenceLap.Stint != lap.Stint ||
            !double.IsFinite(card.StartMeters) || !double.IsFinite(card.EndMeters) || !double.IsFinite(card.FocusMeters) ||
            !session.Laps.Contains(card.ReferenceLap) || card.EndMeters <= card.StartMeters ||
            !card.EvidenceLaps.Contains(lap) || card.StartMeters < 0 || card.EndMeters > driver.Length) return null;
        var other = SessionAnalysisEngine.AlignLap(session, card.ReferenceLap);
        if (other.Samples.Count < 2 || card.EndMeters > other.Length ||
            !double.IsFinite(driver.TimeAt(card.StartMeters)) || !double.IsFinite(driver.TimeAt(card.EndMeters)) ||
            !double.IsFinite(other.TimeAt(card.StartMeters)) || !double.IsFinite(other.TimeAt(card.EndMeters))) return null;
        return new(session, driver, other, null, card.StartMeters, card.EndMeters,
            Math.Clamp(card.FocusMeters, card.StartMeters, card.EndMeters));
    }

    private static IReadOnlyList<TrackPoint> Path(LapDistanceSeries series) =>
        TelemetryPathBuilder.DownsampleByPlanarSpacing(TelemetryPathBuilder.BuildActualPath(series.Samples), .75);

    public double DistanceAt(double elapsed) => Math.Clamp(_driver.DistanceAt(elapsed), Start, End);
    public double Progress(double d) => _driver.MapProgress(_driver.TimeAt(d));
    public double ReferenceProgress(double d) => _target?.MapProgress(d) ?? _reference?.MapProgress(ReferenceTime(d)) ?? double.NaN;
    private double ReferenceTime(double d) => _target?.TimeAt(d) ?? _reference?.TimeAt(d) ?? double.NaN;

    public TraceValue Read(double d)
    {
        bool valid = d >= Start && d <= End;
        double t = valid ? _driver.TimeAt(d) : double.NaN;
        double other = valid && HasPair ? ReferenceTime(d) : double.NaN;
        var reference = _reference;
        // The blended trajectory has no measured pedals or speed on a join.
        // Pick only the source that actually drove this point.
        if (_target != null && double.IsFinite(other))
        {
            var part = Segments.FirstOrDefault(s => d < s.EndMeters) ?? Segments.LastOrDefault();
            if (part is { IsTransition: false }) reference = _sources[part.Lap];
        }
        var current = Inputs(_driver, d, t);
        var measured = Inputs(reference, d, other);
        return new(d, t, t - other - _deltaStart, current.Speed, current.Brake, current.Throttle,
            measured.Speed, measured.Brake, measured.Throttle);
    }

    private static (double Speed, double Brake, double Throttle) Inputs(LapDistanceSeries? line, double d, double t)
    {
        if (line == null || !double.IsFinite(t)) return (double.NaN, double.NaN, double.NaN);
        var source = line.Samples;
        int left = 0, right = source.Count - 1;
        while (left + 1 < right)
        {
            int mid = (left + right) / 2;
            if (source[mid].LapDistanceMeters < d) left = mid;
            else right = mid;
        }
        var a = source[left];
        var b = source[right];
        double span = b.LapDistanceMeters - a.LapDistanceMeters;
        double u = span <= 0 ? 0 : Math.Clamp((d - a.LapDistanceMeters) / span, 0, 1);
        static bool Reliable(TelemetrySample s) => s.Quality is { IsConsistentSnapshot: true, IsPlayerResolved: true };
        double Interpolate(double x, double y, double max)
        {
            if (u < 1 && (!Reliable(a) || !(x >= 0 && x <= max)) ||
                u > 0 && (!Reliable(b) || !(y >= 0 && y <= max))) return double.NaN;
            return u == 0 ? x : u == 1 ? y : double.Lerp(x, y, u);
        }
        return (3.6 * Interpolate(a.SpeedMetersPerSecond, b.SpeedMetersPerSecond, 200),
            Interpolate(a.Brake, b.Brake, 1), Interpolate(a.Throttle, b.Throttle, 1));
    }
}
