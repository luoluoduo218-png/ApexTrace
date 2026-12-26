using ApexTrace.Core;

namespace ApexTrace.Track;

public static partial class RoadLearning
{
    /// <summary>Only compare routes in the same LMU world. The zero of the
    /// Broadcast waypoint array is arbitrary, so compare phase modulo a lap.</summary>
    private sealed class Course
    {
        private readonly IReadOnlyList<TrackPoint> _road;
        private readonly RoadSurfaceIndex _index;
        private readonly double[] _arc;
        private readonly bool[] _continuous;
        private readonly double _length;
        private readonly int _timing;

        public Course(IReadOnlyList<TrackPoint> road)
        {
            _road = road;
            _arc = new double[road.Count + 1];
            _continuous = new bool[road.Count];
            _timing = -1;
            for (int i = 0; i < road.Count; i++)
            {
                var p = road[i];
                var q = road[(i + 1) % road.Count];
                if (p.IsTimingLine) _timing = i;
                var step = double.Hypot(p.X - q.X, p.Y - q.Y);
                _continuous[i] = !q.Surface!.BreakBefore && (i < road.Count - 1 || q.Surface.AllowClosure)
                    && step is > 0.001 and <= 35 && Math.Abs(p.ElevationMeters - q.ElevationMeters) <= 12;
                // Keep the phase of the rest of the lap after an internal gap.
                // Its chord is never a tangent, a projection or an observation.
                _arc[i + 1] = _arc[i] + step;
            }
            _length = _continuous[^1] ? _arc[^1] : _arc[^2];
            // The public sampler is also a vertical gate and does not hop
            // between decks. Widen the search for offset reference paths, but
            // never use display-only bank interpolation to validate a match.
            _index = new(road.Select(p => p with { Surface = p.Surface! with
            {
                LeftWidthMeters = 11, RightWidthMeters = 11,
                DisplayBankSlope = Reliable(p.Surface!) ? p.Surface!.BankSlope : 0
            }}).ToArray());
        }

        public Hit?[]? Match(Course donor, bool bothOfficial)
        {
            if (_length < 70 || donor._length < 70 ||
                Math.Abs(_length - donor._length) > Math.Max(4, _length * (bothOfficial ? 0.01 : 0.035))) return null;
            if (_timing >= 0 && donor._timing >= 0)
            {
                var a = _road[_timing];
                var b = donor._road[donor._timing];
                if (double.Hypot(a.X - b.X, a.Y - b.Y) > (bothOfficial ? 5 : 14)) return null;
            }
            var hits = Project(donor, bothOfficial);
            // A shortcut can project entirely onto a longer layout. Check the
            // reverse direction as well, requiring the same ordered traversal.
            return hits != null && donor.Project(this, bothOfficial) != null ? hits : null;
        }

        private Hit?[]? Project(Course donor, bool bothOfficial)
        {
            int count = _road.Count;
            var hits = new Hit?[count];
            var phases = new List<double>();
            var offsets = new List<double>();
            var heights = new List<double>();
            for (int i = 0; i < count; i++)
            {
                var p = _road[i];
                int previous = (i + count - 1) % count;
                var a = _continuous[previous] ? _road[previous] : p;
                var b = _continuous[i] ? _road[(i + 1) % count] : p;
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double len = double.Hypot(dx, dy);
                if (len < 0.01 || !donor._index.TrySample(p.X, p.Y, p.ElevationMeters, out var sample)) continue;
                double cos = (dx * sample.ForwardX + dy * sample.ForwardY) / len;
                if (cos < 0.92) continue;
                double sin = (dx * sample.ForwardY - dy * sample.ForwardX) / len;
                var j = sample.Segment;
                int next = (j + 1) % donor._road.Count;
                // The public position sampler allows small endpoint overruns
                // for display. Never export those beyond a measured segment.
                if (sample.Fraction == 0 && !donor._continuous[(j + donor._road.Count - 1) % donor._road.Count]
                    && Along(donor._road[j]) < -1e-5) continue;
                if (sample.Fraction == 1 && !donor._continuous[next] && Along(donor._road[next]) > 1e-5) continue;
                double Along(TrackPoint endpoint) => (p.X - endpoint.X) * sample.ForwardX
                    + (p.Y - endpoint.Y) * sample.ForwardY;
                var along = double.Lerp(donor._arc[j], donor._arc[j + 1], sample.Fraction);
                double phase = along / donor._length - _arc[i] / _length;
                if (phases.Count > 0) phase = phases[0] + Math.IEEERemainder(phase - phases[0], 1);
                phases.Add(phase);
                offsets.Add(Math.Abs(sample.LateralMeters));
                heights.Add(Math.Abs(sample.ElevationMeters - p.ElevationMeters));

                // Do not interpolate a missing observation across a break. A
                // hit exactly on a waypoint only needs that one measurement.
                if (sample.Fraction < 0.0001) next = j;
                else if (sample.Fraction > 0.9999) j = next;
                hits[i] = new(j, next, sample.Fraction, sample.LateralMeters,
                    cos, sin, sample.Surface.Grade ?? 0);
            }
            if (phases.Count < count * 0.95) return null;
            offsets.Sort();
            heights.Sort();
            phases.Sort();
            int median = phases.Count / 2, upper = (int)((phases.Count - 1) * 0.95);
            if (offsets[median] > (bothOfficial ? 0.65 : 4.5) || offsets[upper] > (bothOfficial ? 1.5 : 8.5)
                || heights[median] > (bothOfficial ? 0.25 : 0.75) || heights[upper] > (bothOfficial ? 0.5 : 1.2)) return null;
            double phaseLimit = Math.Max(8, _length * (bothOfficial ? 0.004 : 0.016));
            if (phases.Any(x => Math.Abs(x - phases[median]) * _length > phaseLimit)) return null;
            // Start on a match so a divergent section straddling the array seam
            // still counts as one run. A hole in the recording is not a stretch
            // of observed but incompatible road, and cannot connect two runs.
            int first = Array.FindIndex(hits, h => h.HasValue);
            double unmatched = 0;
            for (int k = 0; k < count; k++)
            {
                int i = (first + k) % count;
                if (hits[i].HasValue || !_continuous[i]) unmatched = 0;
                else if ((unmatched += _arc[i + 1] - _arc[i]) > 32) return null;
            }
            return hits;
        }
    }
}
