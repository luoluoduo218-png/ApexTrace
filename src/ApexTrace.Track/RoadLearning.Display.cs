using ApexTrace.Core;

namespace ApexTrace.Track;

public static partial class RoadLearning
{
    // Fade just the change to the previous display over a short, continuous
    // distance. A missing sample must not make the edge jump back to level for
    // a single frame. Only the unsmoothed, supported slopes enter BankSlope.
    private static void BlendDisplay(IReadOnlyList<TrackPoint> original, TrackPoint[] result)
    {
        const double radius = 12;
        var source = result.ToArray();
        int n = source.Length;
        for (int i = 0; i < n; i++)
        {
            var local = original[i].Surface!;
            if (local.BankSlope.HasValue && local.LeftMeasured && local.RightMeasured) continue;
            double bank = 0, left = 0, right = 0, weights = 0;
            void Accumulate(int j, double weight)
            {
                var learned = source[j].Surface!;
                var prior = original[j].Surface!;
                weights += weight;
                if (learned.LearnedBank)
                    bank += weight * (learned.BankSlope!.Value - (prior.DisplayBankSlope ?? 0));
                if (learned.LearnedLeft)
                    left += weight * (learned.LeftWidthMeters - prior.LeftWidthMeters);
                if (learned.LearnedRight)
                    right += weight * (learned.RightWidthMeters - prior.RightWidthMeters);
            }

            Accumulate(i, 1);
            for (int direction = -1; direction <= 1; direction += 2)
            {
                double distance = 0;
                for (int j = i, k = 0; k < Math.Min(16, n / 2); k++)
                {
                    int next = j + direction;
                    if (next < 0 || next >= n)
                    {
                        if (!source[0].Surface!.AllowClosure) break;
                        next = (next + n) % n;
                    }
                    if (source[direction > 0 ? next : j].Surface!.BreakBefore) break;
                    distance += double.Hypot(source[j].X - source[next].X, source[j].Y - source[next].Y);
                    if (distance >= radius) break;
                    Accumulate(next, 1 - distance / radius);
                    j = next;
                }
            }

            var s = source[i].Surface!;
            if (bank == 0 && left == 0 && right == 0 && !s.LearnedBank && !s.LearnedLeft && !s.LearnedRight) continue;
            result[i] = source[i] with { Surface = s with
            {
                DisplayBankSlope = local.BankSlope != null ? local.DisplayBankSlope
                    : Math.Clamp((local.DisplayBankSlope ?? 0) + bank / weights, -0.8, 0.8),
                LeftWidthMeters = local.LeftMeasured ? local.LeftWidthMeters
                    : Math.Clamp(local.LeftWidthMeters + left / weights, 0.4, 30),
                RightWidthMeters = local.RightMeasured ? local.RightWidthMeters
                    : Math.Clamp(local.RightWidthMeters + right / weights, 0.4, 30)
            }};
        }
    }
}
