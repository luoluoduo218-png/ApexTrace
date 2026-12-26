using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using ApexTrace.Core;
using ApexTrace.Rendering;
using Vec = System.Windows.Media.Media3D.Vector3D;

namespace ApexTrace.Ui.Tests;

public sealed class ReplayVehicleTests
{
    [Theory]
    [InlineData(0.60, 0)]
    [InlineData(-0.60, 180)]
    public void CornerCamera_ClearsTheHighSideOfAnOval(double slope, double yaw)
    {
        var pose = ScenePose.Resolve(default, new(1, 0, 0), new RoadContact(0, 0, slope), null, null, 0);
        var frame = ReplayCamera.Corner(pose, yaw, 0, 1);
        Assert.True(Vec.DotProduct(frame.Eye - frame.Target, pose.SurfaceUp) > 10);
    }

    [Theory]
    [InlineData(3.5, 0, 0)]
    [InlineData(1.75, 47, 18)]
    [InlineData(0.82, 137, -22)]
    public void Overview_ContainsTheEntireCircuitIncludingElevatedCorners(double aspect, double yaw, double pitch)
    {
        var path = Enumerable.Range(0, 128).Select(i => new Point3D(570 * Math.Sin(i / 20.0),
            58 * Math.Cos(i / 10.0), 1060 * Math.Cos(i / 20.0))).ToArray();
        var frame = ReplayCamera.Overview(path, aspect, 52, yaw, pitch, 1, true);
        var forward = frame.Target - frame.Eye;
        forward.Normalize();
        var right = Vec.CrossProduct(forward, frame.Up);
        foreach (var p in path)
        {
            var ray = p - frame.Eye;
            var width = Vec.DotProduct(ray, forward) * Math.Tan(26 * Math.PI / 180);
            Assert.True(Math.Abs(Vec.DotProduct(ray, right)) < width);
            Assert.True(Math.Abs(Vec.DotProduct(ray, frame.Up)) < width / aspect);
        }
    }

    [Fact]
    public void SlidingCar_DoesNotRotateTheRoadNormal()
    {
        var contact = new RoadContact(0, -0.12, 0.36, new(1, 0, 0));
        var a = ScenePose.Resolve(default, new(1, 0, 0), contact, null, null, 0);
        var b = ScenePose.Resolve(default, new(0.9, 0, 0.4), contact, null, null, 0);
        Assert.Equal(a.SurfaceUp, b.SurfaceUp);
        Assert.NotEqual(a.Direction, b.Direction);
    }

    [Theory]
    [InlineData(0.12, 0.58)]
    [InlineData(-0.19, -0.11)]
    public void VehicleContact_RestsOnPitchedAndBankedRoad(double grade, double bank)
    {
        var pose = ScenePose.Resolve(new(48, 7.28, -12), new(3, 0, 0),
            new RoadContact(7, grade, bank), null, null, 0);
        var transform = pose.Transform();
        Assert.Equal(new Point3D(48, 7, -12), pose.Position);
        Assert.Equal(1, transform.Determinant, 9);
        Assert.Equal(grade, pose.Direction.Y / pose.Direction.X, 8);

        // Scene +Z is the driver's right for travel along +X. All four
        // contact patches must lie on the same plane, including on a descent.
        foreach (double x in new[] { -0.86, 0.86 })
        foreach (double z in new[] { -1.43, 1.43 })
        {
            var contact = transform.Transform(new Point3D(x, 0, z)) - pose.Position;
            Assert.Equal(grade * contact.X + bank * contact.Z, contact.Y, 8);
        }
        Assert.Equal(Math.Sign(bank), Math.Sign(transform.Transform(new Vec(-1, 0, 0)).Y));
    }

    [Fact]
    public void RealAttitude_UsesLmuColumnsAndPreservesSideslip()
    {
        // Local -Z maps to world +X, with the right side of the car raised.
        var pose = ScenePose.Resolve(default, new(1, 0, 0.19), null, Banked(0.4), null, 0);
        Assert.Equal(new Vec(1, 0, 0), pose.Direction);
        Assert.Equal(-Math.Sin(0.4), pose.Up.Z, 9);
        Assert.Equal(Math.Sin(0.4), pose.Transform().Transform(new Vec(-1, 0, 0)).Y, 9);
    }

    [Fact]
    public void UncertainSurface_LimitsTiltAndKeepsShadowFlat()
    {
        var pose = ScenePose.Resolve(default, new(1, 0, 0), new RoadContact(0, 0, 0),
            Banked(0.52), null, 0);
        var right = new Vec(-1, 0, 0);
        Assert.InRange(pose.Transform().Transform(right).Y, 0.01, 0.036);
        Assert.Equal(0, pose.Transform(onSurface: true).Transform(right).Y, 9);
    }

    [Fact]
    public void OrientationInterpolation_CrossesYawSeamWithoutSpinning()
    {
        static Orientation3D Yaw(double radians)
        {
            var (sin, cos) = Math.SinCos(radians);
            return new(new(cos, 0, -sin), new(0, 1, 0), new(sin, 0, cos));
        }
        var pose = ScenePose.Resolve(default, new(0, 0, -1), null,
            Yaw(Math.PI - 0.01), Yaw(-Math.PI + 0.01), 0.5);
        Assert.Equal(-1, pose.Direction.Z, 9);
        Assert.Equal(1, pose.Transform().Determinant, 9);
    }

    [Fact]
    public void MissingAttitude_UsesMotionWithoutSnappingToBridgeOrOffTrack()
    {
        var source = new Point3D(-7.23, 4.1, 51);
        Orientation3D[] absent = [Orientation3D.Identity, default, new(default, new(0, double.NaN, 0), default)];
        foreach (var orientation in absent)
        {
            var pose = ScenePose.Resolve(source, new(1, -0.16, 0), new RoadContact(-3, 0, 0.26),
                orientation, null, 0);
            Assert.Equal(source, pose.Position);
            Assert.Equal(-0.16, pose.Direction.Y / pose.Direction.X, 9);
            Assert.Equal(1, pose.Transform().Determinant, 9);
        }
    }

    [Theory]
    [InlineData(1.55, 0.16, 0.05, 52)]
    [InlineData(2.05, -0.19, -0.08, 52)]
    [InlineData(2.1, 0.01, 0.61, 52)]
    [InlineData(3.2, 0, 0.60, 52)]
    [InlineData(1.55, 0.16, 0.05, 64)]
    [InlineData(2.05, -0.19, -0.08, 64)]
    [InlineData(2.1, 0.01, 0.61, 64)]
    [InlineData(3.2, 0, 0.60, 64)]
    public void Chase_KeepsRearAndRoofInsideFrame(double aspect, double grade, double bank, double fieldOfView)
    {
        var pose = ScenePose.Resolve(default, new(1, 0, 0), new RoadContact(0, grade, bank), null, null, 0);
        var frame = ReplayCamera.Chase(pose, aspect, fieldOfView, 0, 0, 1);
        var look = frame.Target - frame.Eye;
        look.Normalize();
        var right = Vec.CrossProduct(look, frame.Up);
        right.Normalize();
        var up = Vec.CrossProduct(right, look);
        foreach (var point in new[] { new Point3D(1, 0, -2.30), new(-1, 0, -2.30), new(0, 1.28, 0) })
        {
            var ray = pose.Transform().Transform(point) - frame.Eye;
            var halfWidth = Vec.DotProduct(ray, look) * Math.Tan(fieldOfView * Math.PI / 360);
            Assert.True(halfWidth > 0);
            Assert.InRange(Vec.DotProduct(ray, up) * aspect / halfWidth, -0.99, 0.99);
            Assert.InRange(Vec.DotProduct(ray, right) / halfWidth, -0.99, 0.99);
        }
    }

    [Theory]
    [InlineData(1.55)]
    [InlineData(2.3)]
    [InlineData(3.5)]
    public void Chase_LevelRoadKeepsTheHorizonAndTheCarInView(double aspect)
    {
        var pose = ScenePose.Resolve(default, new(0, 0, 1), null, null, null, 0);
        var frame = ReplayCamera.Chase(pose, aspect, 64, 0, 0, 1);
        var forward = frame.Target - frame.Eye;
        forward.Normalize();
        var halfHeight = Math.Tan(64 * Math.PI / 360) / aspect;
        var horizon = .5 + .5 * forward.Y / forward.Z / halfHeight;
        Assert.InRange(horizon, .06, .32);
        Assert.True(frame.Eye.Y > 2);
    }

    [Theory]
    [InlineData(.12, .61)]
    [InlineData(-.15, -.51)]
    [InlineData(0, 0)]
    public void CastShadow_FollowsTheBankWithoutCoveringComparisonRibbons(double grade, double bank)
    {
        var pose = ScenePose.Resolve(new(27, 13, -15), new(.8, 0, .6),
            new RoadContact(13, grade, bank), null, null, 0);
        var projection = TrackReplay3DControl.CastProjection(pose, pose.Transform(onSurface: true));
        Assert.True(projection.HasInverse);
        foreach (var point in new[] { new Point3D(.94, .68, 2.1), new(-1, 1.1, -2.3), new(0, 1.3, 0) })
        {
            var fromContact = projection.Transform(point) - pose.Position;
            Assert.InRange(Vec.DotProduct(fromContact, pose.SurfaceUp), 0.005, .025);
            Assert.InRange(fromContact.Length, 0, 5);
        }
    }

    [Fact]
    public void CoincidentCars_KeepTwoSolidGtCarsWithMatchingGeometryAndOwnShadows() => OnSta(() =>
    {
        var path = Enumerable.Range(0, 40).Select(i => new TrackPoint(i, i, 0)).ToArray();
        var control = new TrackReplay3DControl { TrackPoints = path };
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var scene = (Model3DGroup)typeof(TrackReplay3DControl).GetField("_scene", flags)!.GetValue(control)!;
        var rebuild = typeof(TrackReplay3DControl).GetMethod("RebuildScene", flags)!;
        Model3DGroup[] Draw()
        {
            rebuild.Invoke(control, null);
            return scene.Children.OfType<Model3DGroup>()
                .Where(g => g.Transform is MatrixTransform3D { IsFrozen: false }).ToArray();
        }
        var single = Draw();
        Assert.Equal(3, single.Length);
        control.ReferencePoints = path;
        var overlapping = Draw();
        Assert.Equal(6, overlapping.Length);
        // Both shadow layers and the chassis can move independently.
        for (int i = 0; i < 3; i++)
        {
            var a = overlapping[i];
            var b = overlapping[i + 3];
            Assert.NotSame(a.Transform, b.Transform);
            Assert.Equal(single[i].Bounds, a.Bounds);
            Assert.Equal(a.Bounds, b.Bounds);
            var primary = Parts(a).ToArray();
            var reference = Parts(b).ToArray();
            Assert.NotEmpty(primary);
            Assert.Equal(primary.Length, reference.Length);
            for (int j = 0; j < primary.Length; j++)
            {
                Assert.Same(primary[j].Geometry, reference[j].Geometry);
                Assert.True(reference[j].IsFrozen);
            }
        }
        Assert.InRange(overlapping[5].Bounds.SizeX, 2, 2.25);
        Assert.InRange(overlapping[5].Bounds.SizeZ, 4.6, 4.9);
        Assert.Contains(ColorsOf(overlapping[2]), c => c.B > c.G && c.G > c.R && c.B > 220);
        Assert.Contains(ColorsOf(overlapping[5]), c => c.R > c.G && c.G > c.B && c.G > 100);

        static IEnumerable<GeometryModel3D> Parts(Model3D model) => model switch
        {
            Model3DGroup group => group.Children.SelectMany(Parts),
            GeometryModel3D part => [part],
            _ => []
        };
        static Color[] ColorsOf(Model3DGroup car)
        {
            var materials = Parts(car).Select(p => Assert.IsType<MaterialGroup>(p.Material)).ToArray();
            Assert.Contains(materials, m => m.Children.OfType<SpecularMaterial>().Any());
            var colors = materials.Select(m => Assert.IsType<SolidColorBrush>(
                Assert.Single(m.Children.OfType<DiffuseMaterial>()).Brush).Color).ToArray();
            Assert.All(colors, c => Assert.Equal(255, c.A));
            return colors;
        }
    });

    [Fact]
    public void CornerCamera_HoldsWhileCarPassesAndRelocksAfterSeek() => OnSta(() =>
    {
        var control = new TrackReplay3DControl { CameraMode = Track3DCameraMode.Corner };
        var update = typeof(TrackReplay3DControl).GetMethod("UpdateCamera", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var camera = (PerspectiveCamera)typeof(TrackReplay3DControl)
            .GetField("_camera", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(control)!;
        Point3D Observe(double progress, double x)
        {
            control.CurrentProgress = progress;
            var pose = ScenePose.Resolve(new(x, 0, 0), new(1, 0, 0), null, null, null, 0);
            update.Invoke(control, [false, pose]);
            return camera.Position;
        }
        var initial = Observe(0.11, 10);
        Assert.Equal(initial, Observe(0.111, 14));
        Assert.Equal(initial, Observe(0.112, 18));
        Assert.Equal(400, Observe(0.6, 410).X - initial.X, 7);
    });

    [Fact]
    public void CameraFocus_AcceptsShortcutsWithoutStartingImeComposition() => OnSta(() =>
    {
        var view = new TrackReplay3DControl();
        Assert.True(view.Focusable);
        Assert.False(System.Windows.Input.InputMethod.GetIsInputMethodEnabled(view));
        Assert.True(System.Windows.Input.InputMethod.GetIsInputMethodEnabled(new System.Windows.Controls.TextBox()));
    });

    [Fact]
    public void MotionGap_DoesNotRotateTowardsOrInterpolateAcrossMissingFrames() => OnSta(() =>
    {
        var points = Enumerable.Range(0, 30).Select(i => new TrackPoint(i, i, i < 15 ? 0 : 200,
            TimeSeconds: i * 0.1 + (i < 15 ? 0 : 3))).ToArray();
        var control = new TrackReplay3DControl();
        var type = typeof(TrackReplay3DControl);
        var path = type.GetMethod("PrepareMotionPath", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [points]);
        var pose = Assert.IsType<ScenePose>(type.GetMethod("Locate", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(control, [path, 0.5]));
        Assert.Equal(new Point3D(14, 0, 0), pose.Position);
        Assert.Equal(new Vec(1, 0, 0), pose.Direction);
    });

    private static Orientation3D Banked(double radians)
    {
        var (sin, cos) = Math.SinCos(radians);
        return new(new(0, 0, -1), new(-sin, cos, 0), new(cos, sin, 0));
    }

    private static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
