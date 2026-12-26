using System.Numerics;
using System.Windows.Media.Media3D;
using ApexTrace.Core;

namespace ApexTrace.Rendering;

/// <summary>The same sample interval and gap decisions as the car's position.</summary>
internal readonly record struct ReplaySamplePair(int Before, int After, double Fraction);

/// <summary>
/// Integrate actual angular velocity in sample time, once per path. Random
/// seeks, paused frames and slow motion must all show the same spoke phase.
/// </summary>
internal sealed class ReplayGtMotion
{
    private readonly IReadOnlyList<TrackPoint> _points;
    private readonly Vector4[]? _phases;
    private TrackPoint? _livePoint;
    private Vector4 _livePhase;

    internal ReplayGtMotion(IReadOnlyList<TrackPoint> points)
    {
        _points = points;
        for (int i = 1; i < points.Count; i++)
        {
            var a = points[i - 1];
            var b = points[i];
            if (_phases is null && (a.Wheels is null || b.Wheels is null)) continue;
            _phases ??= new Vector4[points.Count];
            _phases[i] = Advance(_phases[i - 1], a, b, 1);
        }
    }

    internal ReplayGtFrame At(ReplaySamplePair samples)
    {
        var (i, j, t) = samples;
        var a = _points[i];
        var b = _points[j];
        var phase = _phases?[i] ?? default;
        if (i == j || t <= 0) return Frame(a, a, 0, phase);
        if (t >= 1) return Frame(b, b, 0, _phases?[j] ?? default);
        return Frame(a, b, (float)t, Advance(phase, a, b, (float)t));
    }

    internal ReplayGtFrame Live(TrackPoint point)
    {
        if (_livePoint is { } previous && !ReferenceEquals(point, previous))
            _livePhase = Advance(_livePhase, previous, point, 1);
        _livePoint = point;
        return Frame(point, point, 0, _livePhase);
    }

    private static Vector4 Advance(Vector4 phase, TrackPoint a, TrackPoint b, float t)
    {
        var elapsed = b.TimeSeconds - a.TimeSeconds;
        if (a.Wheels is not { } first || b.Wheels is not { } last
            || a.TimeSeconds < 0 || !double.IsFinite(elapsed) || elapsed <= 0) return phase;
        // Use the same discontinuity limits for live and recorded samples.
        // A sparse path must not turn a long pause into many wheel revolutions.
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        if (TelemetryPathBuilder.IsMotionGap(elapsed, Math.Sqrt(dx * dx + dy * dy), 0)) return phase;

        // LMU's nose is -Z. Reflecting Z makes forward rolling a positive
        // rotation about model +X. Integrate the linear rate up to t, not
        // the shortest arc between endpoints (a slow sample can span turns).
        var rate = Vector4.Lerp(first.RotationRadiansPerSecond, last.RotationRadiansPerSecond, t * .5f);
        var step = Vector4.ConditionalSelect(Vector4.IsFinite(rate), rate, Vector4.Zero) * ((float)elapsed * t);
        phase -= step;
        return phase - Vector4.Truncate(phase / MathF.Tau) * MathF.Tau;
    }

    private static ReplayGtFrame Frame(TrackPoint a, TrackPoint b, float t, Vector4 phase)
    {
        var toe = Vector4.Lerp(a.Wheels?.ToeRadians ?? default, b.Wheels?.ToeRadians ?? default, t);
        var lift = double.Lerp(Lift(a), Lift(b), t);
        var brake = double.Lerp(a.Brake, b.Brake, t);
        return new(phase, toe, lift, brake is > .02 and <= 1);

        // The mean cancels first-order pitch and roll, already supplied by
        // mOri. The model's side sill sits 55 mm above the tyre contact plane.
        static double Lift(TrackPoint p) => p.Wheels is { MeanRideHeightMeters: > 0 and var ride }
            ? Math.Clamp(ride - .055, -.024, .024) : 0;
    }
}

internal readonly record struct ReplayGtFrame(Vector4 SpinRadians, Vector4 ToeRadians,
    double LiftMeters, bool Braking)
{
    internal const double Axle = 1.43, HalfTrack = .846, Radius = .345;

    internal double BodyLift(Matrix3D plane)
    {
        // The reconstructed plane can disagree slightly with mOri, e.g. at
        // a crest. Keep the splitter, sills and diffuser above that plane
        // without tilting the car away from its measured attitude.
        var across = Math.Abs(plane.M21);
        var along = plane.M23;
        var lip = .995 * across - 2.18 * along + .235 * Math.Abs(along) - .0575 * plane.M22;
        var sill = 1.03 * across + 1.04 * Math.Abs(along) - .055 * plane.M22;
        var diffuser = .92 * across + 2.392 * Math.Max(along, 0) - .066 * plane.M22;
        return Math.Max(LiftMeters, Math.Max(lip, Math.Max(sill, diffuser)) / plane.M22);
    }

    internal Matrix3D Wheel(int index)
    {
        // Spin first, then steer about the hub. Positive LMU steer is right
        // while model +X points left. Each wheel has its own measured toe.
        var (s, c) = Math.SinCos(SpinRadians[index]);
        var (u, v) = Math.SinCos(-ToeRadians[index]);
        return new Matrix3D(
            v,     0, -u,    0,
            s * u, c, s * v, 0,
            c * u, -s, c * v, 0,
            (index & 1) == 0 ? HalfTrack : -HalfTrack, Radius, index < 2 ? Axle : -Axle, 1);
    }
}
