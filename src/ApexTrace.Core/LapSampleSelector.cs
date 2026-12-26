namespace ApexTrace.Core;

/// <summary>
/// Resolves the physical sample range that produced a lap record. LMU native data can
/// contain several recording segments whose elapsed time and lap numbers restart, so
/// filtering by lap number and elapsed time alone can merge unrelated laps.
/// </summary>
public static class LapSampleSelector
{
    // Interactive review selects the same laps many times. Snapshot the sequence once
    // so that an index cannot outlive its data or become stale while recording.
    private sealed class IndexedSamples(TelemetrySample[] source)
        : System.Collections.ObjectModel.ReadOnlyCollection<TelemetrySample>(source)
    {
        public IReadOnlyList<SampleRange> Ranges { get; } = FindContinuousRanges(source);
    }

    public static IReadOnlyList<TelemetrySample> IndexForReview(IReadOnlyList<TelemetrySample> samples) =>
        samples is IndexedSamples ? samples : new IndexedSamples(samples.ToArray());

    public static IReadOnlyList<TelemetrySample> Select(
        IReadOnlyList<TelemetrySample> samples,
        LapRecord? lap)
    {
        if (lap is null || samples.Count == 0) return [];

        var bestStart = -1;
        var bestLength = 0;
        var bestScore = double.PositiveInfinity;
        var isAmbiguous = false;
        foreach (var range in FindContinuousRanges(samples))
        {
            var first = samples[range.Start];
            var last = samples[range.Start + range.Length - 1];
            if (first.LapNumber == lap.LapNumber)
            {
                var duration = Math.Max(0, last.SessionElapsedSeconds - first.SessionElapsedSeconds);
                var sampleRatioDelta = Math.Abs(range.Length - lap.SampleCount) / (double)Math.Max(1, lap.SampleCount);
                var score = Math.Abs(first.SessionElapsedSeconds - lap.StartedAtSeconds)
                    + Math.Abs(last.SessionElapsedSeconds - lap.EndedAtSeconds)
                    + Math.Abs(duration - lap.LapTimeSeconds) * 0.5
                    + sampleRatioDelta * 5;
                if (score < bestScore - 0.000001)
                {
                    bestScore = score;
                    bestStart = range.Start;
                    bestLength = range.Length;
                    isAmbiguous = false;
                }
                else if (Math.Abs(score - bestScore) <= 0.000001) isAmbiguous = true;
            }
        }

        return isAmbiguous ? [] : CopyRange(samples, bestStart, bestLength);
    }

    /// <summary>
    /// Selects the longest physically driven, continuous segment when no completed lap
    /// is available. The choice is based on measured world-space arc length rather than
    /// scoring distance, which can jump while the player is unresolved or in the garage.
    /// </summary>
    public static IReadOnlyList<TelemetrySample> SelectLongestContinuousPath(
        IReadOnlyList<TelemetrySample> samples)
    {
        if (samples.Count == 0) return [];

        var bestStart = -1;
        var bestLength = 0;
        var bestArcLength = double.NegativeInfinity;
        var bestUsablePositionCount = 0;
        foreach (var range in FindContinuousRanges(samples))
        {
            var arcLength = 0d;
            var usablePositionCount = 0;
            TelemetrySample? previous = null;
            for (var index = range.Start; index < range.Start + range.Length; index++)
            {
                var sample = samples[index];
                if (!HasUsableWorldPosition(sample)) continue;
                usablePositionCount++;
                if (previous is not null) arcLength += PlanarDistance(previous, sample);
                previous = sample;
            }

            if (usablePositionCount < 2) continue;
            if (arcLength > bestArcLength + 0.001
                || Math.Abs(arcLength - bestArcLength) <= 0.001
                && usablePositionCount > bestUsablePositionCount)
            {
                bestStart = range.Start;
                bestLength = range.Length;
                bestArcLength = arcLength;
                bestUsablePositionCount = usablePositionCount;
            }
        }

        return CopyRange(samples, bestStart, bestLength);
    }

    public static IReadOnlyList<TelemetrySample> SelectMany(
        IReadOnlyList<TelemetrySample> samples,
        IEnumerable<LapRecord> laps) => laps.SelectMany(lap => Select(samples, lap)).ToArray();

    private static IReadOnlyList<SampleRange> FindContinuousRanges(IReadOnlyList<TelemetrySample> samples)
    {
        if (samples is IndexedSamples indexed) return indexed.Ranges;
        if (samples.Count == 0) return [];
        var ranges = new List<SampleRange>();
        var rangeStart = 0;
        for (var index = 1; index <= samples.Count; index++)
        {
            var reachedEnd = index == samples.Count;
            var startsNewRange = !reachedEnd
                && IsRangeBoundary(samples[rangeStart], samples[index - 1], samples[index]);
            if (!reachedEnd && !startsNewRange) continue;
            ranges.Add(new SampleRange(rangeStart, index - rangeStart));
            rangeStart = index;
        }
        return ranges;
    }

    private static IReadOnlyList<TelemetrySample> CopyRange(
        IReadOnlyList<TelemetrySample> samples,
        int start,
        int length)
    {
        if (start < 0 || length <= 0) return [];
        var result = new TelemetrySample[length];
        for (var index = 0; index < length; index++) result[index] = samples[start + index];
        return result;
    }

    private static bool IsRangeBoundary(TelemetrySample first, TelemetrySample previous, TelemetrySample current) =>
        current.SessionElapsedSeconds < previous.SessionElapsedSeconds - 0.5
        || current.SessionElapsedSeconds - previous.SessionElapsedSeconds > 2
        || current.LapNumber != first.LapNumber
        // Lap selectors also serve sparse imported data, so keep this threshold
        // conservative; true replay/garage teleports are typically hundreds of metres.
        || PlanarDistance(previous, current) > 100
        || TelemetryPathBuilder.HasReliableTrackCoordinate(previous)
            && TelemetryPathBuilder.HasReliableTrackCoordinate(current)
            && current.LapDistanceMeters < previous.LapDistanceMeters - 250
            // LMU updates the lap number before the next scoring packet. A short
            // stale tail immediately after a confirmed crossing belongs to this lap.
            && !(current.SessionElapsedSeconds - first.SessionElapsedSeconds is >= 0 and < 1
                && current.LapDistanceMeters < 100 && previous.LapDistanceMeters > 500);

    private static double PlanarDistance(TelemetrySample first, TelemetrySample second)
    {
        if (!HasUsableWorldPosition(first) || !HasUsableWorldPosition(second)) return 0;
        var deltaX = first.WorldPosition.X - second.WorldPosition.X;
        var deltaZ = first.WorldPosition.Z - second.WorldPosition.Z;
        var distance = Math.Sqrt(deltaX * deltaX + deltaZ * deltaZ);
        return double.IsFinite(distance) ? distance : 0;
    }

    private static bool HasUsableWorldPosition(TelemetrySample sample) =>
        sample.Quality.IsWorldPositionValid
        && double.IsFinite(sample.WorldPosition.X)
        && double.IsFinite(sample.WorldPosition.Z);

    private readonly record struct SampleRange(int Start, int Length);
}
