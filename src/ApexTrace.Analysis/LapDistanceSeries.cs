using ApexTrace.Core;

namespace ApexTrace.Analysis;

/// <summary>
/// A comparison view grounded in individual scoring updates. Original timestamps,
/// pedal values and world positions are preserved. Unknown distances are flagged.
/// </summary>
public sealed partial class LapDistanceSeries
{
    public LapRecord Lap { get; }
    public double Length { get; }
    public IReadOnlyList<TelemetrySample> Samples { get; }
    public IReadOnlyList<DrivingEvent> Events { get; }
    private readonly double _start;
    private readonly double _gapLimit;
    private readonly bool[] _gaps;
    private readonly bool[] _unlocated;
    public IReadOnlyList<bool> Gaps => _gaps;

    /// <summary>Elapsed seconds over capture holes, including confirmed missing starts or ends.</summary>
    public double MissingTelemetrySeconds { get; private set; }
    /// <summary>Old-lap scoring packets and updates that did not belong to their arrival frame.</summary>
    public int DelayedScoringSamples { get; private set; }
    /// <summary>Samples outside a confirmed timing window, excluded only from this view.</summary>
    public int ExcludedBoundarySamples { get; private set; }
    /// <summary>At least one interval is unavailable, including missing or ambiguous scoring.</summary>
    public bool HasDistanceGaps => _gaps.Contains(true);

    public LapDistanceSeries(LapRecord lap, IReadOnlyList<TelemetrySample> source, double length)
    {
        Lap = lap;
        Length = length;
        _start = lap.Timing?.StartSeconds ?? lap.StartedAtSeconds;
        var samples = source.Where(s => double.IsFinite(s.SessionElapsedSeconds)).ToArray();
        var intervals = samples.Zip(samples.Skip(1), (a, b) => b.SessionElapsedSeconds - a.SessionElapsedSeconds)
            .Where(dt => dt > 0).Order().ToArray();
        var period = intervals.Length > 0 ? intervals[intervals.Length / 2] : 0;
        _gapLimit = Math.Clamp(period * 3, .25, 2);
        samples = InsideClock(samples, period);
        _gaps = new bool[samples.Length];
        _unlocated = new bool[samples.Length];
        Samples = samples;
        Events = [];
        if (samples.Length < 2 || length <= 0 || !double.IsFinite(length)) return;

        var arc = new double[samples.Length];
        var earlyStalls = new List<int>();
        for (var i = 1; i < samples.Length; i++)
        {
            var a = samples[i - 1];
            var b = samples[i];
            var dt = b.SessionElapsedSeconds - a.SessionElapsedSeconds;
            var dx = a.WorldPosition.X - b.WorldPosition.X;
            var dz = a.WorldPosition.Z - b.WorldPosition.Z;
            var step = Math.Sqrt(dx * dx + dz * dz);
            if (!double.IsFinite(step) || !a.Quality.IsWorldPositionValid || !b.Quality.IsWorldPositionValid)
                step = double.IsFinite(b.SpeedMetersPerSecond) ? Math.Max(0, dt * b.SpeedMetersPerSecond) : 0;
            bool missing = dt > _gapLimit || ShortBoundaryHole(a, b, period, dt, step);
            if (missing)
            {
                MissingTelemetrySeconds += dt;
                if (b.SessionElapsedSeconds - _start <= 2) earlyStalls.Add(i);
            }
            _gaps[i] = dt < 0 || missing || step > 100;
            arc[i] = arc[i - 1] + step;
        }

        var anchors = new List<(int Index, double Distance)> { (0, 0) };
        var lastRaw = samples[0].LapDistanceMeters;
        var reverse = false;
        for (var i = 0; i < samples.Length; i++)
        {
            var s = samples[i];
            var d = s.LapDistanceMeters;
            if (OtherLap(s))
            {
                DelayedScoringSamples++;
                continue;
            }
            if (i == 0 || i == samples.Length - 1) continue;
            if (!TelemetryPathBuilder.HasReliableTrackCoordinate(s) || d == lastRaw || d >= length) continue;
            lastRaw = d;
            var previous = anchors[^1];
            var index = AnchorIndex(samples, previous.Index, i, period);
            // Incompatible coordinates alone do not prove a timing offset.
            if (index >= 0 ? index != i : s.Scoring is { } score &&
                Math.Abs(score.ElapsedSeconds - s.SessionElapsedSeconds) > ScoreTolerance(period))
                DelayedScoringSamples++;
            if (index <= previous.Index) continue;
            if (d < previous.Distance - 3) reverse = true;
            if (d <= previous.Distance) continue;
            if (reverse)
            {
                for (var j = previous.Index + 1; j <= index; j++) _gaps[j] = true;
                reverse = false;
            }
            anchors.Add((index, d));
        }
        anchors.Add((samples.Length - 1, length));
        SeparateBoundaryRuns(anchors, samples, arc, earlyStalls);

        CheckClockCoverage(samples, period);

        for (var k = 1; k < anchors.Count; k++)
        {
            var (left, start) = anchors[k - 1];
            var (right, end) = anchors[k];
            var span = arc[right] - arc[left];
            var dt = samples[right].SessionElapsedSeconds - samples[left].SessionElapsedSeconds;
            // A scoring bracket that straddles a hole does not locate the
            // intermediate samples on either side. Only trusted endpoints remain.
            var unsupported = right - left > 1 && (dt > Math.Max(.5, _gapLimit * 2) && end - start > 3 ||
                _gaps.AsSpan(left + 1, right - left).Contains(true));
            for (var j = left; j < right; j++)
            {
                if (unsupported) _gaps[j + 1] = true;
                if (_unlocated[j] || unsupported && j > left)
                {
                    // Keep the search key at the last known station. Never
                    // manufacture a distance from the chord across a hole.
                    _unlocated[j] = true;
                    samples[j] = samples[j] with
                    {
                        LapDistanceMeters = start,
                        Quality = samples[j].Quality with { IsLapDistanceValid = false }
                    };
                    continue;
                }
                var fraction = span > .001 ? (arc[j] - arc[left]) / span :
                    dt > 0 ? (samples[j].SessionElapsedSeconds - samples[left].SessionElapsedSeconds) / dt : 0;
                samples[j] = samples[j] with { LapDistanceMeters = start + (end - start) * Math.Clamp(fraction, 0, 1) };
            }
        }
        samples[^1] = samples[^1] with
        {
            LapDistanceMeters = length,
            Quality = _unlocated[^1] ? samples[^1].Quality with { IsLapDistanceValid = false } : samples[^1].Quality
        };
        Events = DetectActions(samples);
    }

    internal bool Located(int i) => !_unlocated[i];

    private IReadOnlyList<DrivingEvent> DetectActions(TelemetrySample[] samples)
    {
        var detector = new DrivingEventDetector();
        if (!HasDistanceGaps) return detector.Detect(samples);
        // A signal change across a missing section cannot establish an onset.
        var events = new List<DrivingEvent>();
        int start = 0;
        for (int i = 1; i <= samples.Length; i++)
        {
            if (i < samples.Length && !_gaps[i]) continue;
            if (i - start >= 2) events.AddRange(detector.Detect(new ArraySegment<TelemetrySample>(samples, start, i - start)));
            start = i;
        }
        return events;
    }

    private double Elapsed(int i) => i == 0 ? 0 : i == Samples.Count - 1 ? Lap.LapTimeSeconds :
        Math.Clamp(Samples[i].SessionElapsedSeconds - _start, 0, Lap.LapTimeSeconds);

    public double TimeAt(double distance)
    {
        if (Samples.Count < 2 || !double.IsFinite(distance)) return double.NaN;
        if (distance <= 0) return 0;
        if (distance >= Length) return Lap.LapTimeSeconds;
        var i = Find(distance, byTime: false);
        var a = Samples[i - 1].LapDistanceMeters;
        var b = Samples[i].LapDistanceMeters;
        if (_unlocated[i] || _gaps[i] && distance > a && distance < b) return double.NaN;
        return Lerp(a, b, Elapsed(i - 1), Elapsed(i), distance);
    }

    public double DistanceAt(double seconds)
    {
        if (Samples.Count < 2) return 0;
        if (seconds >= Lap.LapTimeSeconds) return Length;
        var i = Find(seconds, byTime: true);
        if (_unlocated[i] || _gaps[i] && seconds < Elapsed(i)) return Samples[BeforeGap(i)].LapDistanceMeters;
        return Lerp(Elapsed(i - 1), Elapsed(i), Samples[i - 1].LapDistanceMeters, Samples[i].LapDistanceMeters, seconds);
    }

    // A held map position during a gap does not imply the driver held the
    // same inputs. Only display actual, located samples within the lap clock.
    public TelemetrySample? InputAt(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0 || seconds > Lap.LapTimeSeconds || Samples.Count < 2)
            return null;
        var i = Find(seconds, byTime: true);
        const double tolerance = 1e-7;
        if (seconds + tolerance < Elapsed(i))
        {
            if (_gaps[i] && seconds > Elapsed(i - 1) + tolerance) return null;
            i--;
        }
        if (_unlocated[i] || !Samples[i].Quality.IsConsistentSnapshot ||
            Samples[i].SessionElapsedSeconds > _start + seconds + tolerance ||
            _start + seconds > Samples[^1].SessionElapsedSeconds + tolerance) return null;
        return Samples[i];
    }

    // Both map controls interpolate in timestamp space, normalized to their own measured endpoints.
    public double MapProgress(double seconds)
    {
        if (Samples.Count < 2 || !double.IsFinite(seconds)) return double.NaN;
        var from = Samples[0].SessionElapsedSeconds;
        var to = Samples[^1].SessionElapsedSeconds;
        var right = Find(seconds, byTime: true);
        if (_unlocated[right] || _gaps[right] && seconds < Elapsed(right))
        {
            int previous = BeforeGap(right);
            if (_unlocated[previous] || right == Samples.Count - 1 && _unlocated[right]) return double.NaN;
            seconds = Elapsed(previous);
        }
        return to <= from ? 0 : Math.Clamp((_start + seconds - from) / (to - from), 0, 1);
    }

    private int BeforeGap(int index)
    {
        while (index > 1 && _unlocated[index - 1]) index--;
        return index - 1;
    }

    private int Find(double target, bool byTime)
    {
        int lo = 1, hi = Samples.Count - 1;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if ((byTime ? Elapsed(mid) : Samples[mid].LapDistanceMeters) < target) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private static double Lerp(double x0, double x1, double y0, double y1, double x) =>
        x1 <= x0 ? y0 : y0 + (y1 - y0) * Math.Clamp((x - x0) / (x1 - x0), 0, 1);
}
