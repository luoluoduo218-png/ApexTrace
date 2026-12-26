using System.Windows;
using System.Windows.Media.Media3D;
using ApexTrace.Rendering;

namespace ApexTrace.Ui.Tests;

public sealed class ReplayOrbitTests
{
    private static readonly Size Size = new(960, 500);
    private static double Aspect => Size.Width / Size.Height;
    private const double Fov = 52;
    private static readonly ReplayCamera Initial = new(new(0, 100, 200), default, new(0, 1, 0));

    [Theory]
    [InlineData(65, 3, 22)]
    [InlineData(-35, 1, -15)]
    [InlineData(0, 0, 0)]
    public void ZoomAndSeveralCompleteTurnsKeepTheCarOnTheSamePixel(double x, double y, double z)
    {
        var subject = new Point3D(x, y, z);
        var pixel = Initial.Project(subject, Size, Fov);
        var orbit = ReplayOrbit.Capture(Initial, subject, Aspect, Fov);
        Assert.True(pixel.Visible);
        for (int i = 0; i < 96; i++)
        {
            orbit = orbit.Rotate(47, i % 2 == 0 ? 22 : -22).Zoom(i % 2 == 0 ? 2.5 : .4, 24000);
            var frame = orbit.Frame(subject, Aspect, Fov);
            var next = frame.Project(subject, Size, Fov);
            Assert.True(next.Visible);
            Assert.InRange((next.Pixel - pixel.Pixel).Length, 0, .00001);
        }
    }

    [Fact]
    public void NearSideOfTheSceneFollowsThePointerOnBothAxes()
    {
        var near = new Point3D(0, 0, 24);
        var orbit = ReplayOrbit.Capture(Initial, default, Aspect, Fov);
        var before = Initial.Project(near, Size, Fov).Pixel;
        Point Move(double dx, double dy) =>
            orbit.Rotate(dx, dy).Frame(default, Aspect, Fov).Project(near, Size, Fov).Pixel;
        Assert.True(Move(100, 0).X > before.X);
        Assert.True(Move(-100, 0).X < before.X);
        Assert.True(Move(0, 80).Y > before.Y);
        Assert.True(Move(0, -80).Y < before.Y);
        Assert.Equal(3, orbit.Rotate(0, -500).Elevation);
        Assert.Equal(89.8, orbit.Rotate(0, 600).Elevation);
        Assert.True(orbit.Rotate(0, 600).Rotate(0, -1).Elevation < 89.8);
    }

    [Fact]
    public void ChassisRollAndMotionDoNotMoveTheScreenAnchor()
    {
        var pose = ScenePose.Resolve(new(2, 45, 12), new(1, 0, .1), new RoadContact(45, .04, .21), null, null, 0);
        var chase = ReplayCamera.Chase(pose, Aspect, 64, 0, 0, 1);
        var orbit = ReplayOrbit.Capture(chase, pose.Position, Aspect, 64);
        var pixel = chase.Project(pose.Position, Size, 64).Pixel;
        var newPoint = new Point3D(330, 24, 210);
        var next = orbit.Rotate(-200, 86).Frame(newPoint, Aspect, 64, pose.SurfaceUp);
        Assert.InRange((next.Project(newPoint, Size, 64).Pixel - pixel).Length, 0, .00001);
        Assert.InRange((orbit.Frame(pose.Position, Aspect, 64).Eye - chase.Eye).Length, 0, .00001);
        Assert.True(Vector3D.DotProduct(next.Eye - newPoint, pose.SurfaceUp) > 0);
    }

    [Fact]
    public void PanReprojectsTheGrabbedGroundPointExactlyAtTheNewCursor()
    {
        var point = new Point3D(10, 0, -22);
        var start = Initial.Project(point, Size, Fov).Pixel;
        var end = start + new Vector(96, 64);
        var delta = ReplayOrbit.Pan(Initial, Size, Fov, start, end);
        var moved = new ReplayCamera(Initial.Eye + delta, Initial.Target + delta, Initial.Up);
        Assert.InRange((moved.Project(point, Size, Fov).Pixel - end).Length, 0, .00001);
        Assert.Equal(0, delta.Y, 8);
    }

    [Theory]
    [InlineData(-300, 0, 0)]
    [InlineData(300, 0, 0)]
    [InlineData(0, 200, 400)]
    public void OffscreenAndBehindCameraPositionsGiveAnEdgeDirection(double x, double y, double z)
    {
        var mark = Initial.Project(new(x, y, z), Size, Fov);
        Assert.False(mark.Visible);
        Assert.InRange(mark.Pixel.X, 11.99, 948.01);
        Assert.InRange(mark.Pixel.Y, 11.99, 488.01);
        Assert.True(double.IsFinite(mark.Angle));
        if (x == 0) Assert.Equal(488, mark.Pixel.Y, 5);
        else Assert.Equal(x > 0 ? 948 : 12, mark.Pixel.X, 5);
    }

    [Theory]
    [InlineData(1.6, 0, 0)]
    [InlineData(2.1, -30, -2)]
    [InlineData(3.6, 41, 3)]
    [InlineData(1.1, 5, 2)]
    public void ChaseFitsBothSolidCarsAheadOrBehind(double aspect, double distance, double side)
    {
        var size = new Size(1100, 1100 / aspect);
        var a = ScenePose.Resolve(default, new(0, 0, 1), null, null, null, 0);
        var b = a with { Position = new(side, 0, distance) };
        var chase = ReplayCamera.Chase(a, aspect, 64, 0, 0, 1);
        var pair = chase.FramePair(a, b, aspect, 64);
        if (distance == 0) Assert.Equal(chase, pair);
        foreach (var car in new[] { a, b })
        foreach (var x in new[] { -1, 1 })
        foreach (var y in new[] { 0.0, 1.25 })
        foreach (var z in new[] { -2.2, 2.2 })
            Assert.True(pair.Project(car.Position + new Vector3D(x, y, z), size, 64).Visible);
    }
}
