using System.Windows.Media.Media3D;
using ApexTrace.Rendering;
using Vec = System.Windows.Media.Media3D.Vector3D;

namespace ApexTrace.Ui.Tests;

public sealed class ReplayGtDepthTests
{
    [Theory]
    [InlineData(0, 0, 0, 4, -14)]
    [InlineData(.13, -.50, 13, 7, -19)]
    [InlineData(-.15, .61, -33, 17, 12)]
    [InlineData(0, .16, 0, 1100, 320)]
    public void CoincidentPaint_AlternatesDepthPriorityWithoutDisplacingTheProjection(
        double grade, double bank, double x, double y, double z)
    {
        var anchor = new Point3D(3102.1, 5, -4012.9);
        var car = ScenePose.Resolve(anchor, new Vec(.6, 0, .8), new RoadContact(5, grade, bank), null, null, 0);
        var world = car.Transform();
        var camera = new PerspectiveCamera { Position = anchor + new Vec(x, y, z), NearPlaneDistance = .65 };
        var bias = new ReplayGtDepth();
        bias.Update(camera, world, anchor, anchor);
        foreach (var vertex in new[] { new Point3D(-1, .62, 2.30), new(.88, .71, -2.29), new(0, 1.27, -.46) })
        {
            var original = world.Transform(vertex) - camera.Position;
            var near = world.Transform(bias.Near.Transform(vertex)) - camera.Position;
            var far = world.Transform(bias.Far.Transform(vertex)) - camera.Position;
            Assert.InRange(original.Length - near.Length, .0001, .012);
            Assert.InRange(far.Length - original.Length, .0001, .012);
            // Equal rays imply identical perspective pixel coordinates at every FOV.
            Assert.InRange(Vec.AngleBetween(near, original), 0, 1e-8);
            Assert.InRange(Vec.AngleBetween(far, original), 0, 1e-8);
        }
        Assert.Equal(anchor, world.Transform(new Point3D()));
        Assert.Equal(1, world.Determinant, 9);
    }

    [Fact]
    public void Overtake_HasNoContactResponseAndResetsBothChannelsOnSeparation()
    {
        var camera = new PerspectiveCamera { Position = new(0, 4, -14), NearPlaneDistance = .65 };
        var bias = new ReplayGtDepth();
        var current = new Point3D();
        foreach (double distance in new[] { -8, -3, -.2, 0, .2, 3, 8 })
        {
            var reference = new Point3D(0, 0, distance);
            var body = ScenePose.Resolve(reference, new Vec(0, 0, 1), null, null, null, 0).Transform();
            bias.Update(camera, body, current, reference);
            Assert.Equal(reference, body.Transform(new Point3D()));
            Assert.Equal(Math.Abs(distance) > 6, bias.Far.Matrix.IsIdentity);
            Assert.Equal(Math.Abs(distance) > 6, bias.Near.Matrix.IsIdentity);
        }
        bias.Update(camera, Matrix3D.Identity, current, current);
        bias.Update(camera, Matrix3D.Identity, current, null);
        Assert.True(bias.Far.Matrix.IsIdentity);
        Assert.True(bias.Near.Matrix.IsIdentity);
    }
}
