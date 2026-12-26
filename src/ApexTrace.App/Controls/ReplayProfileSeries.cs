using ApexTrace.Core;

namespace ApexTrace.App.Controls;

/// <summary>Shared by all replay laps on this particular road.</summary>
public sealed class ReplayRoadReference
{
    internal RoadSurfaceIndex Index { get; }
    internal int[] Sections { get; }
    public IReadOnlyList<TrackPoint> Road { get; }

    public ReplayRoadReference(IReadOnlyList<TrackPoint> road)
    {
        Road = road;
        Index = new RoadSurfaceIndex(road);
        Sections = new int[road.Count];
        for (var i = 1; i < road.Count; i++)
            Sections[i] = Sections[i - 1] + (road[i].Surface is { BreakBefore: false } ? 0 : 1);
    }
}

/// <summary>
/// Values at the player's world position. Replay progress is elapsed time, whereas
/// the road may start far from the timing line and use a different distance scale.
/// </summary>
public sealed class ReplayProfileSeries
{
    public readonly record struct Reading(double Progress, double? DistanceMeters,
        double? ElevationMeters, double? Grade, double? BankSlope, bool BreakBefore = false);

    private readonly List<Reading> _readings = [];
    public IReadOnlyList<Reading> Readings => _readings;
    public double DurationSeconds { get; }
    public double Minimum { get; } = double.PositiveInfinity;
    public double Maximum { get; } = double.NegativeInfinity;
    public double CoverageByTime { get; }
    public bool HasProfile { get; }

    public ReplayProfileSeries(ReplayRoadReference reference, IReadOnlyList<TrackPoint> path,
        double startSeconds, double durationSeconds)
    {
        if (!double.IsFinite(startSeconds) || !double.IsFinite(durationSeconds) || durationSeconds <= 0) return;
        DurationSeconds = durationSeconds;
        var period = Math.Min(0.25, durationSeconds / Math.Max(1, path.Count - 1));
        TrackPoint? previous = null;
        int? previousSection = null;
        foreach (var point in path)
        {
            var t = (point.TimeSeconds - startSeconds) / durationSeconds;
            if (!double.IsFinite(t) || t < -1e-8 || t > 1 + 1e-8) continue;
            t = Math.Clamp(t, 0, 1);
            if (_readings.Count > 0 && t <= _readings[^1].Progress) continue;

            var gap = previous is null || TelemetryPathBuilder.IsMotionGap(point.TimeSeconds - previous.TimeSeconds,
                double.Hypot(point.X - previous.X, point.Y - previous.Y), period);
            var onSurface = reference.Index.TrySample(point.X, point.Y, point.ElevationMeters, out var hit)
                && hit.Surface.HasElevation;
            if (onSurface)
            {
                var section = reference.Sections[hit.Segment];
                gap |= previousSection.HasValue && previousSection != section;
                previousSection = section;
                Minimum = Math.Min(Minimum, hit.ElevationMeters);
                Maximum = Math.Max(Maximum, hit.ElevationMeters);
                if (!gap && _readings[^1].ElevationMeters.HasValue)
                {
                    HasProfile = true;
                    CoverageByTime += t - _readings[^1].Progress;
                }
            }
            else previousSection = null;
            _readings.Add(new(t, Finite(point.DistanceMeters), onSurface ? hit.ElevationMeters : null,
                onSurface ? Finite(hit.Surface.Grade) : null, onSurface ? Finite(hit.Surface.BankSlope) : null, gap));
            previous = point;
        }
    }

    // Keep unknown sections blank, including off-track excursions and missed samples.
    public Reading At(double progress)
    {
        if (!double.IsFinite(progress) || _readings.Count == 0 ||
            progress < _readings[0].Progress || progress > _readings[^1].Progress) return default;
        var lo = 0;
        var hi = _readings.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (_readings[mid].Progress < progress) lo = mid + 1;
            else hi = mid;
        }
        var b = _readings[lo];
        if (lo == 0 || progress == b.Progress) return b;
        if (b.BreakBefore) return default;
        var a = _readings[lo - 1];
        var f = (progress - a.Progress) / (b.Progress - a.Progress);
        double? Blend(double? x, double? y) => x + (y - x) * f;
        return new(progress, Blend(a.DistanceMeters, b.DistanceMeters), Blend(a.ElevationMeters, b.ElevationMeters),
            Blend(a.Grade, b.Grade), Blend(a.BankSlope, b.BankSlope));
    }

    private static double? Finite(double? value) => value is { } n && double.IsFinite(n) ? n : null;
}
