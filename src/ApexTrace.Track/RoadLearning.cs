using System.Buffers.Binary;
using System.Security.Cryptography;
using ApexTrace.Core;
using Observation = ApexTrace.Track.RoadSurfaceReconstructor.Observation;

namespace ApexTrace.Track;

public sealed record RoadLearningInput(Guid SessionId, string Vehicle, IReadOnlyList<TrackPoint> Road,
    RoadLearningLap[]? Laps = null, string Layout = "", bool IsOfficial = false, bool IsPartial = false);

public sealed record RoadLearningLap(string Key, RoadLearningSample[] Samples);
public readonly record struct RoadLearningSample(int Index, float Lateral, float Elevation);
public sealed record RoadLearningResult(IReadOnlyList<TrackPoint> Points, int ContributorCount, int ImprovedStations);

/// <summary>
/// Each cached session remains an independent observation. Combining sessions
/// only creates a new view, never another source of evidence for future fits.
/// </summary>
public static partial class RoadLearning
{
    private const int MaxSamples = 24576;
    private const int MaxLapsPerRecording = 6;
    private const int MaxRecordings = 8;

    public static RoadLearningInput Capture(TelemetrySession session)
    {
        var laps = new List<(int Lap, RoadLearningLap Data)>();
        var road = RoadSurfaceReconstructor.BuildWithEvidence(session.Track, session.Samples, session.Laps, laps);
        return new(session.Metadata.SessionId, session.Metadata.VehicleName, road, laps.Select(x => x.Data).ToArray(), LayoutKey(session),
            session.Track.Source is TrackGeometrySource.OfficialAiw or TrackGeometrySource.OfficialGeometry,
            session.Track.Source is TrackGeometrySource.RuntimeReconstructionPartial or TrackGeometrySource.ProtectedContent
                || !session.Laps.Any(RoadSurfaceReconstructor.Eligible));
    }

    private static string LayoutKey(TelemetrySession session)
    {
        var name = session.Track.Name?.Trim() ?? "";
        var layout = session.Metadata.TrackLayout?.Trim() ?? "";
        // Some native packages have a distinct layout identifier. Others just
        // repeat the garage label, which the verified geometry may have corrected.
        if (name.Length == 0 || name.Equals("Unknown track", StringComparison.OrdinalIgnoreCase)) return "";
        return layout.Length == 0 || layout.Equals(name, StringComparison.OrdinalIgnoreCase)
            || layout.Equals(session.Metadata.TrackName?.Trim(), StringComparison.OrdinalIgnoreCase)
            ? name : $"{name} [{layout}]";
    }

    public static RoadLearningInput Capture(TelemetrySession session, IReadOnlyList<TrackPoint> road)
    {
        var collected = Capture(session);
        var sameStations = collected.Road.Count == road.Count
            && collected.Road.Zip(road).All(pair => pair.First.X == pair.Second.X && pair.First.Y == pair.Second.Y);
        return collected with { Road = road, Laps = sameStations ? collected.Laps : [] };
    }

    internal static void Collect(List<(int Lap, RoadLearningLap Data)> destination, IReadOnlyList<TelemetrySample> path,
        int lap, List<Observation>[] observations)
    {
        // Retain a bounded set of independent laps with one *grounded* crossing
        // per station. Ride-height correction has already been applied here.
        int capacity = Math.Min(MaxLapsPerRecording, MaxSamples / observations.Length);
        if (capacity == 0 || path.Count < 2) return;
        var points = new List<RoadLearningSample>();
        for (int i = 0; i < observations.Length; i++)
        {
            var list = observations[i];
            if (list.Count == 0 || list[^1] is not { Grounded: true } item || item.Lap != lap) continue;
            points.Add(new(i, (float)item.Offset, (float)item.Height));
        }
        if (points.Count < 8) return;
        // Package copies may have different session identifiers. Key laps by
        // sampled world positions, independent of clock, road fit and package.
        int count = Math.Min(128, path.Count);
        Span<byte> signature = stackalloc byte[128 * 12];
        for (int i = 0; i < count; i++)
        {
            var p = path[(int)((long)i * (path.Count - 1) / (count - 1))].WorldPosition;
            BinaryPrimitives.WriteSingleLittleEndian(signature[(12 * i)..], (float)p.X);
            BinaryPrimitives.WriteSingleLittleEndian(signature[(12 * i + 4)..], (float)p.Y);
            BinaryPrimitives.WriteSingleLittleEndian(signature[(12 * i + 8)..], (float)p.Z);
        }
        var key = Convert.ToHexString(SHA256.HashData(signature[..(count * 12)]));
        if (destination.Any(l => l.Data.Key == key)) return;
        if (destination.Count >= capacity) destination.RemoveAt(0);
        destination.Add((lap, new(key, points.ToArray())));
    }

    public static RoadLearningResult Combine(RoadLearningInput current, IReadOnlyList<RoadLearningInput> others)
    {
        var road = current.Road;
        var original = new RoadLearningResult(road, 0, 0);
        if (others.Count == 0 || !Usable(current)) return original;
        var frame = new Course(road);
        var seen = new HashSet<Guid> { current.SessionId };
        var usedLaps = new HashSet<string>(StringComparer.Ordinal);
        var self = GatherLaps(current, usedLaps);
        var donors = new List<Donor>();
        foreach (var other in others)
        {
            if (donors.Count == MaxRecordings) break;
            if (seen.Contains(other.SessionId) || !Usable(other)
                || !string.Equals(current.Layout.Trim(), other.Layout.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            var registration = frame.Match(new Course(other.Road), current.IsOfficial && other.IsOfficial);
            if (registration == null) continue;
            var loops = GatherLaps(other, usedLaps);
            if (other.Laps is { Length: > 0 } && loops.Count == 0) continue;
            seen.Add(other.SessionId);
            var datum = Calibration(current, self, other, loops, registration);
            donors.Add(new(other.Road, registration, loops, datum));
        }
        if (donors.Count == 0) return original;

        var result = road.ToArray();
        var contributors = new HashSet<int>();
        int improved = 0;
        var banks = new List<(double Value, int Donor)>();
        var left = new List<(double Value, int Donor)>();
        var right = new List<(double Value, int Donor)>();
        for (int i = 0; i < road.Count; i++)
        {
            var p = road[i];
            var s = p.Surface!;
            if (s.LeftMeasured && s.RightMeasured && s.BankSlope.HasValue) continue;
            left.Clear();
            right.Clear();
            banks.Clear();
            for (int k = 0; k < donors.Count; k++)
            {
                var d = donors[k];
                if (d.Hits[i] is not { } h) continue;
                var a = d.Road[h.A].Surface!;
                var b = d.Road[h.B].Surface!;
                if (!s.LeftMeasured && a.LeftMeasured && b.LeftMeasured
                    && d.Road[h.A].LeftTrackEdgeMeters is >= 0.25 and <= 30 and { } al
                    && d.Road[h.B].LeftTrackEdgeMeters is >= 0.25 and <= 30 and { } bl)
                {
                    double width = (h.Mix(al, bl) + h.Offset) / h.Cos;
                    if (width is >= 0.4 and <= 30) left.Add((width, k));
                }
                if (!s.RightMeasured && a.RightMeasured && b.RightMeasured
                    && d.Road[h.A].RightTrackEdgeMeters is >= 0.25 and <= 30 and { } ar
                    && d.Road[h.B].RightTrackEdgeMeters is >= 0.25 and <= 30 and { } br)
                {
                    double width = (h.Mix(ar, br) - h.Offset) / h.Cos;
                    if (width is >= 0.4 and <= 30) right.Add((width, k));
                }
                if (!s.BankSlope.HasValue && Reliable(a) && Reliable(b))
                {
                    var bank = h.RotateBank(a, b);
                    if (Math.Abs(bank) <= 0.8 && AgreesWithLocalHeights(i, self, bank)) banks.Add((bank, k));
                }
            }
            var lw = Consensus(left, 1.2, contributors);
            var rw = Consensus(right, 1.2, contributors);
            var slope = Consensus(banks, 0.05, contributors);
            // Different vehicle models can provide a calibrated bank from
            // their own multi-lap fit. Mixing raw heights needs a shared datum.
            if (!s.BankSlope.HasValue && banks.Count == 0 && AllowsRawFit(s))
                slope = FitAcrossLaps(i, self, donors, contributors);
            if (lw == null && rw == null && slope == null) continue;
            improved++;
            result[i] = p with { Surface = s with
            {
                LeftWidthMeters = lw ?? s.LeftWidthMeters, RightWidthMeters = rw ?? s.RightWidthMeters,
                LearnedLeft = lw.HasValue, LearnedRight = rw.HasValue, LearnedBank = slope.HasValue,
                BankSlope = slope ?? s.BankSlope, DisplayBankSlope = slope ?? s.DisplayBankSlope,
                HoldoutErrorMeters = slope.HasValue ? null : s.HoldoutErrorMeters,
                ResidualMeters = slope.HasValue ? null : s.ResidualMeters
            }};
        }
        if (improved == 0) return original;
        BlendDisplay(road, result);
        return new(result, contributors.Count, improved);
    }

    private static bool Usable(RoadLearningInput input) =>
        !input.IsPartial && !string.IsNullOrWhiteSpace(input.Layout) && input.Road.Count is >= 16 and <= MaxSamples
        && input.Road.All(p => p.Surface is { HasElevation: true, ExternalGeometry: false,
            LearnedLeft: false, LearnedRight: false, LearnedBank: false }
            && double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.ElevationMeters));

    private static bool Reliable(RoadCrossSection s) => s is
        { BankSlope: >= -0.8 and <= 0.8, LapCount: >= 3, LateralSpanMeters: >= 0.7,
          ResidualMeters: >= 0 and <= 0.02, HoldoutErrorMeters: null or (>= 0 and <= 0.035) };

    // An unreported slope with a fitted residual was already rejected by the
    // spatial outlier filter. Do not restore it by pooling the same samples.
    private static bool AllowsRawFit(RoadCrossSection s) =>
        s.BankSlope.HasValue ? Reliable(s) : s.ResidualMeters == null && s.HoldoutErrorMeters is null or <= 0.035;

    // A fixed body height cancels between two crossings from the same car.
    // Use this check even with two local laps, too few for a local plane fit.
    private static bool AgreesWithLocalHeights(int i, List<RoadLearningSample?[]> laps, double slope)
    {
        int pairs = 0, agree = 0;
        for (int a = 1; a < laps.Count; a++)
        for (int b = 0; b < a; b++)
        {
            if (laps[a][i] is not { } x || laps[b][i] is not { } y) continue;
            var run = x.Lateral - y.Lateral;
            if (Math.Abs(run) < 0.35) continue;
            pairs++;
            if (Math.Abs(y.Elevation - x.Elevation + slope * run) <= 0.035) agree++;
        }
        return agree * 3 >= pairs * 2;
    }

    private static double? Consensus(List<(double Value, int Donor)> values, double tolerance,
        HashSet<int> contributors)
    {
        if (values.Count == 0) return null;
        values.Sort((x, y) => x.Value.CompareTo(y.Value));
        int n = values.Count;
        double median = 0.5 * (values[(n - 1) / 2].Value + values[n / 2].Value);
        int support = values.Count(x => Math.Abs(x.Value - median) <= tolerance * 0.5);
        if (support <= n / 2) return null;
        foreach (var (value, donor) in values)
            if (Math.Abs(value - median) <= tolerance * 0.5) contributors.Add(donor);
        return median;
    }

    private sealed record Donor(IReadOnlyList<TrackPoint> Road, Hit?[] Hits,
        List<RoadLearningSample?[]> Laps, double? Datum);

    private readonly record struct Hit(int A, int B, double Fraction, double Offset,
        double Cos, double Sin, double Grade)
    {
        public double Mix(double a, double b) => double.Lerp(a, b, Fraction);
        public double RotateBank(RoadCrossSection a, RoadCrossSection b) =>
            Mix(a.BankSlope!.Value, b.BankSlope!.Value) * Cos + Grade * Sin;

        public RoadLearningSample? Crossing(RoadLearningSample?[] lap)
        {
            if (lap[A] is not { } a || lap[B] is not { } b) return null;
            var lateral = (Mix(a.Lateral, b.Lateral) - Offset) / Cos;
            return new(A, (float)lateral, (float)(Mix(a.Elevation, b.Elevation) + lateral * Grade * Sin));
        }
    }

    private static List<RoadLearningSample?[]> GatherLaps(RoadLearningInput input, HashSet<string> used)
    {
        var result = new List<RoadLearningSample?[]>();
        if (input.Laps == null) return result;
        foreach (var lap in input.Laps.Take(MaxLapsPerRecording))
        {
            if (string.IsNullOrEmpty(lap.Key) || !used.Add(lap.Key)) continue;
            var data = new RoadLearningSample?[input.Road.Count];
            foreach (var p in lap.Samples)
                if ((uint)p.Index < data.Length && Math.Abs(p.Lateral) <= 18 && float.IsFinite(p.Elevation))
                    data[p.Index] = p;
            result.Add(data);
        }
        return result;
    }

    private static double? Calibration(RoadLearningInput current, List<RoadLearningSample?[]> self,
        RoadLearningInput other, List<RoadLearningSample?[]> laps, Hit?[] registration)
    {
        if (self.Count == 0 || laps.Count == 0) return null;
        // The difference in corrected heights at the SAME lateral position
        // isolates the vehicle reference offset. Subtracting whole-lap means
        // here would erase the very bank signal we need on a constant-radius turn.
        var differences = new List<double>();
        for (int i = 0; i < registration.Length; i += Math.Max(1, registration.Length / 256))
        {
            if (registration[i] is not { } h) continue;
            var (a, b, c) = (current.Road[i].Surface!, other.Road[h.A].Surface!, other.Road[h.B].Surface!);
            var bank = Reliable(a) ? a.BankSlope : Reliable(b) && Reliable(c) ? h.RotateBank(b, c) : null;
            double? delta = null;
            double closest = double.PositiveInfinity;
            foreach (var local in self)
            foreach (var remote in laps)
            {
                if (local[i] is not { } x || h.Crossing(remote) is not { } y) continue;
                double dx = y.Lateral - x.Lateral;
                if (Math.Abs(dx) >= closest || Math.Abs(dx) > (bank == null ? 0.035 : 0.8)) continue;
                closest = Math.Abs(dx);
                delta = y.Elevation - x.Elevation - dx * (bank ?? 0);
            }
            if (delta.HasValue) differences.Add(delta.Value);
        }
        if (differences.Count >= 12)
        {
            differences.Sort();
            double offset = differences[differences.Count / 2];
            if (Math.Abs(offset) > 1 || differences.Count(d => Math.Abs(d - offset) < 0.035) < differences.Count * 0.8)
                return null;
            return offset;
        }
        return !string.IsNullOrWhiteSpace(current.Vehicle) && !current.Vehicle.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase)
            && string.Equals(current.Vehicle.Trim(), other.Vehicle.Trim(), StringComparison.OrdinalIgnoreCase) ? 0 : null;
    }

    private static double? FitAcrossLaps(int i, List<RoadLearningSample?[]> self,
        List<Donor> donors, HashSet<int> contributors)
    {
        if (self.Count == 0) return null;
        var crossings = new List<Observation>();
        foreach (var lap in self)
            if (lap[i] is { } x)
                crossings.Add(new(-1, x.Lateral, x.Elevation, null, null, false, true));
        if (crossings.Count == 0) return null;
        for (int k = 0; k < donors.Count && crossings.Count < 32; k++)
        {
            var d = donors[k];
            if (d.Datum is not { } datum || d.Hits[i] is not { } h) continue;
            if (!AllowsRawFit(d.Road[h.A].Surface!) || !AllowsRawFit(d.Road[h.B].Surface!)) continue;
            foreach (var lap in d.Laps)
                if (h.Crossing(lap) is { } x && crossings.Count < 32)
                    crossings.Add(new(k, x.Lateral, x.Elevation - datum, null, null, false, true));
        }
        if (crossings.Count < 3 || !crossings.Any(o => o.Lap >= 0)) return null;
        crossings.Sort((x, y) => x.Offset.CompareTo(y.Offset));
        if (crossings.Count >= 4)
        {
            // Withhold one interior crossing so the training set still spans
            // the observed width. Reject fits that cannot predict its height.
            var held = crossings.Count / 2;
            var test = crossings[held];
            if (RoadSurfaceReconstructor.Fit(crossings.Where((_, j) => j != held).ToArray()) is not { } training
                || Math.Abs(test.Height - training.Intercept - test.Offset * training.Slope) > 0.035) return null;
        }
        if (RoadSurfaceReconstructor.Fit(crossings.ToArray()) is not { Residual: <= 0.02 } plane
            || !AgreesWithLocalHeights(i, self, plane.Slope)) return null;
        var inliers = crossings.Where(p => Math.Abs(p.Height - plane.Intercept - p.Offset * plane.Slope) <= 0.035)
            .ToArray();
        if (inliers.Length < 3 || inliers[^1].Offset - inliers[0].Offset < 0.7
            || !inliers.Any(p => p.Lap < 0) || !inliers.Any(p => p.Lap >= 0)) return null;
        foreach (var x in inliers)
            if (x.Lap >= 0) contributors.Add(x.Lap);
        return plane.Slope;
    }
}
