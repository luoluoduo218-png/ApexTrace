using Vector4 = System.Numerics.Vector4;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using ApexTrace.Core;
using ApexTrace.Rendering;
using Vec = System.Windows.Media.Media3D.Vector3D;

namespace ApexTrace.Ui.Tests;

public sealed class ReplayGtMotionTests
{
    [Fact]
    public void Path_PreservesActualCornerChannelsWithoutChangingSessionFormat()
    {
        var sample = Sample();
        var point = Assert.Single(TelemetryPathBuilder.BuildActualPath([sample]));
        var motion = Assert.IsType<TrackPoint.WheelMotion>(point.Wheels);
        Assert.Equal(new Vector4(-120, -110, -90, -80), motion.RotationRadiansPerSecond);
        Assert.Equal(new Vector4(.18f, .21f, .002f, -.002f), motion.ToeRadians);
        Assert.Equal(.053, motion.MeanRideHeightMeters, 6);
        sample.Wheels[0] = WheelSample.Empty;
        Assert.Equal(-120, motion.RotationRadiansPerSecond.X);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(point));
        Assert.False(json.RootElement.TryGetProperty(nameof(TrackPoint.Wheels), out _));
        Assert.False(json.RootElement.TryGetProperty(nameof(TrackPoint.Attitude), out _));
    }

    [Fact]
    public void UnknownUnitsAndInvalidChannels_DoNotInventSteeringOrCorruptOtherWheels()
    {
        var sample = Sample();
        Assert.Null(TrackPoint.FromSample(sample with { Orientation = Orientation3D.Identity }).Wheels);
        Assert.Null(TrackPoint.FromSample(sample with { Wheels = [] }).Wheels);
        Assert.Null(TrackPoint.FromSample(sample with
            { Quality = sample.Quality with { IsConsistentSnapshot = false } }).Wheels);
        sample.Wheels[0] = sample.Wheels[0] with { RotationRadiansPerSecond = double.NaN, ToeRadians = double.NaN };
        sample.Wheels[1] = sample.Wheels[1] with { Detached = true };
        sample.Wheels[2] = sample.Wheels[2] with { RotationRadiansPerSecond = 1e6 };
        var point = TrackPoint.FromSample(sample);
        var motion = new ReplayGtMotion([point, point with { TimeSeconds = point.TimeSeconds + .02 }]);
        var frame = motion.At(new(0, 1, .5));
        Assert.Equal(0, frame.ToeRadians.X);
        Assert.Equal(0, frame.ToeRadians.Y);
        Assert.Equal(0, frame.LiftMeters);
        Assert.Equal(0, frame.SpinRadians.X);
        Assert.Equal(0, frame.SpinRadians.Y);
        Assert.Equal(0, frame.SpinRadians.Z);
        Assert.Equal(.8, frame.SpinRadians.W, 5);
    }

    [Fact]
    public void Seek_IntegratesSignedRatesThroughSeveralTurnsAndRespectsAStoppedWheel()
    {
        var a = Point(0, new(-180, 0, 20, -30), .18f);
        var b = Point(.1, new(-220, 0, 20, -40), .24f) with { Brake = 1 };
        var c = Point(.2, new(-220, 0, 20, -40), .24f);
        var motion = new ReplayGtMotion([a, b, c]);
        var half = motion.At(new(0, 1, .5));
        Assert.Equal(9.5 % Math.Tau, half.SpinRadians.X, 5);
        Assert.Equal(0, half.SpinRadians.Y);
        Assert.Equal(-1, half.SpinRadians.Z, 5);
        Assert.Equal(1.625, half.SpinRadians.W, 5);
        Assert.Equal(.21, half.ToeRadians.X, 6);
        Assert.True(half.Braking);
        Assert.False(motion.At(new(0, 1, 0)).Braking);
        Assert.Equal(motion.At(new(1, 2, 0)), motion.At(new(0, 1, 1)));
        Assert.Equal(42 % Math.Tau, motion.At(new(1, 2, 1)).SpinRadians.X, 5);
        Assert.Equal(half, motion.At(new(0, 1, .5)));
    }

    [Fact]
    public void PoseGap_HoldsAllChannelsAndDoesNotAccumulateImaginaryTravel() => OnSta(() =>
    {
        var points = Enumerable.Range(0, 30).Select(i =>
            Point(i * .01 + (i < 15 ? 0 : 3), new(-10), i < 15 ? .08f : -.2f)
                with { X = i, Brake = i < 15 ? 0 : .6 }).ToArray();
        var motion = new ReplayGtMotion(points);
        var view = new TrackReplay3DControl();
        var type = typeof(TrackReplay3DControl);
        var path = type.GetMethod("PrepareMotionPath", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [points]);
        var pose = Assert.IsType<ScenePose>(type.GetMethod("Locate", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(view, [path, .5]));
        var frame = motion.At(pose.Samples);
        Assert.Equal(14, pose.Position.X);
        Assert.False(frame.Braking);
        Assert.Equal(.08, frame.ToeRadians.X, 6);
        Assert.Equal(1.4, frame.SpinRadians.X, 6);
        var resumed = motion.At(new(15, 16, 0));
        Assert.True(resumed.Braking);
        Assert.Equal(frame.SpinRadians, resumed.SpinRadians);
    });

    [Fact]
    public void Live_HoldsDuringPauseClockResetOrTeleport()
    {
        var motion = new ReplayGtMotion([]);
        var point = Point(0, new(-90), .08f);
        Assert.Equal(Vector4.Zero, motion.Live(point).SpinRadians);
        point = point with { TimeSeconds = .02, X = 1 };
        var frame = motion.Live(point);
        Assert.Equal(1.8, frame.SpinRadians.X, 5);
        Assert.Equal(frame, motion.Live(point));
        Assert.Equal(frame, motion.Live(point with { TimeSeconds = .04, X = 100 }));
        Assert.Equal(frame, motion.Live(point with { TimeSeconds = 3, X = 100 }));
        Assert.Equal(frame, motion.Live(point with { TimeSeconds = 0, X = 100 }));
    }

    [Fact]
    public void PositiveToeTurnsRightAndForwardRollingMovesTopOfTyreTowardNose()
    {
        var frame = new ReplayGtFrame(default, new(.18f, .21f, 0, 0), 0, false);
        var left = frame.Wheel(0);
        var right = frame.Wheel(1);
        Assert.True(left.OffsetX > 0 && right.OffsetX < 0);
        Assert.True(left.OffsetZ > 0 && frame.Wheel(2).OffsetZ < 0);
        Assert.Equal(-Math.Sin(.18), left.Transform(new Vec(0, 0, 1)).X, 6);
        Assert.True(right.Transform(new Vec(0, 0, 1)).X < left.Transform(new Vec(0, 0, 1)).X);
        var spin = frame with { SpinRadians = new(MathF.PI / 2) };
        Assert.Equal(1, spin.Wheel(2).Transform(new Vec(0, 1, 0)).Z, 6);
    }

    [Theory]
    [InlineData(.15, .62, -.031, .013)]
    [InlineData(-.12, -.38, .031, -.012)]
    [InlineData(0, 0, -.01, -.028)]
    public void ChassisPitchesAndRollsIndependentlyOfWheelContact(
        double grade, double bank, double pitch, double roll)
    {
        var road = ScenePose.Resolve(new(241, 17, -847), new(1, 0, 0),
            new RoadContact(17, grade, bank), null, null, 0);
        var surface = road.Transform(onSurface: true);
        var local = Matrix3D.Identity;
        local.Rotate(new Quaternion(new(1, 0, 0), pitch * 180 / Math.PI));
        local.Rotate(new Quaternion(new(0, 0, 1), roll * 180 / Math.PI));
        var body = local * surface;
        var plane = ScenePose.WheelPlane(body, surface);
        var frame = new ReplayGtFrame(new(1, 0, 3, -2), new(.2f, .24f, 0, 0), -.024, true);
        for (int i = 0; i < 4; i++)
        {
            var wheel = frame.Wheel(i) * plane * body;
            var hub = wheel.Transform(new Point3D());
            Assert.Equal(ReplayGtFrame.Radius, Vec.DotProduct(hub - road.Position, road.SurfaceUp), 9);
            Assert.Equal(0, Vec.DotProduct(wheel.Transform(new Vec(1, 0, 0)), road.SurfaceUp), 9);
            Assert.Equal(1, wheel.Determinant, 9);
        }
        foreach (var x in new[] { -.995, .995 })
        {
            var lip = body.Transform(new Point3D(x, .0575 + frame.BodyLift(plane), 2.415));
            Assert.True(Vec.DotProduct(lip - road.Position, road.SurfaceUp) >= -1e-8);
        }
    }

    [Fact]
    public void CoincidentCars_RightBrakeLampSharesReferencePaintDepthPriority() => OnSta(() =>
    {
        var blue = new TrackReplay3DControl.GtCarRig(Colors.Blue);
        var orange = new TrackReplay3DControl.GtCarRig(Colors.Orange);
        var dim = (GeometryModel3D)blue.RightPaint.Children[1];
        Assert.Same(dim, orange.RightPaint.Children[1]);
        orange.Update(new(default, default, 0, true), Matrix3D.Identity, Matrix3D.Identity);
        var lit = (GeometryModel3D)orange.RightPaint.Children[1];
        Assert.Same(dim, blue.RightPaint.Children[1]);
        Assert.NotSame(dim, lit);
        Assert.Same(dim.Geometry, lit.Geometry);
        Assert.True(lit.Bounds.X + lit.Bounds.SizeX < 0);
        var depth = new ReplayGtDepth();
        var eye = new Point3D(0, 2, -8);
        depth.Update(new PerspectiveCamera { Position = eye, NearPlaneDistance = .65 },
            Matrix3D.Identity, new Point3D(), new Point3D());
        var rightLamp = new Point3D(-.52, .67, -2.335);
        Assert.True((depth.Near.Transform(rightLamp) - eye).Length < (rightLamp - eye).Length);
        Assert.True((depth.Far.Transform(rightLamp) - eye).Length > (rightLamp - eye).Length);
    });

    [Fact]
    public void TwoRigs_StopLampsAndHeaveAreIndependentWhileTheFrozenMeshIsShared() => OnSta(() =>
    {
        var blue = new TrackReplay3DControl.GtCarRig(Colors.Blue);
        var orange = new TrackReplay3DControl.GtCarRig(Colors.Orange);
        static Model3DGroup Shell(TrackReplay3DControl.GtCarRig rig) => (Model3DGroup)rig.Body.Children[0];
        static GeometryModel3D Tail(TrackReplay3DControl.GtCarRig rig) =>
            (GeometryModel3D)Shell(rig).Children[1];
        var off = Tail(blue);
        Assert.Same(off, Tail(orange));
        var frame = new ReplayGtFrame(new(.7f), new(.15f, .19f, 0, 0), -.012, true);
        blue.Update(frame, Matrix3D.Identity, Matrix3D.Identity);
        Assert.Same(off, Tail(orange));
        Assert.NotSame(off, Tail(blue));
        Assert.Same(off.Geometry, Tail(blue).Geometry);
        Assert.True(Tail(blue).IsFrozen);
        Assert.Equal(-.012, Shell(blue).Transform.Value.OffsetY);
        Assert.Same(Shell(blue).Transform, blue.RightPaint.Transform);
        Assert.Equal(0, Shell(orange).Transform.Value.OffsetY);
        Assert.Equal(ReplayGtFrame.Radius, blue.Body.Children[1].Transform.Value.OffsetY);
        Assert.NotEqual(blue.Body.Children[1].Transform.Value, orange.Body.Children[1].Transform.Value);
        blue.Update(default, Matrix3D.Identity, Matrix3D.Identity);
        Assert.Same(off, Tail(blue));
    });

    private static TrackPoint Point(double t, Vector4 rates, float toe) =>
        new(0, 0, 0, TimeSeconds: t) { Wheels = new(rates, new(toe, toe, 0, 0), .055f) };

    private static TelemetrySample Sample()
    {
        static WheelSample Wheel(double rate, double toe, double height) =>
            WheelSample.Empty with { RotationRadiansPerSecond = rate, ToeRadians = toe, RideHeightMeters = height };
        return new TelemetrySample(1, 11, DateTimeOffset.UnixEpoch, 50, 2, 300, new(3, 0, 25),
            new(new(0, 0, -1), new(0, 1, 0), new(1, 0, 0)), new(0, 0, -40), default,
            40, 3, 7000, .2, 0, .6, 0, 50, .45, false, false, new(0, 0, 0, 0, 0, 0, 0, 0),
            [Wheel(-120, .18, .045), Wheel(-110, .21, .05), Wheel(-90, .002, .057), Wheel(-80, -.002, .06)],
            new(20, 28, 0, 0, default, 0), new(true, true, true, true, 1, 1, 1));
    }

    private static void OnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }
}
