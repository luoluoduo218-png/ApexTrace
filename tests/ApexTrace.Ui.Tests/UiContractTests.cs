using ApexTrace.App;
using ApexTrace.Core;
using ApexTrace.Rendering;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Media.Media3D;

namespace ApexTrace.Ui.Tests;

public sealed class UiContractTests
{
    [Fact]
    public void ComparisonAndSetupExposeTheCornerReviewWorkflow()
    {
        var pages = Enum.GetValues<PageKind>();
        Assert.Equal([PageKind.Home, PageKind.Realtime, PageKind.MultiLap, PageKind.Replay, PageKind.Compare, PageKind.Coach, PageKind.Setup, PageKind.Library, PageKind.Settings], pages);
        var vm = typeof(MainViewModel);
        Assert.NotNull(vm.GetProperty(nameof(MainViewModel.CompareReplayCommand)));
        Assert.NotNull(vm.GetProperty(nameof(MainViewModel.CompareFindingCommand)));
        Assert.NotNull(vm.GetProperty(nameof(MainViewModel.ActionReadings)));
    }

    [Fact]
    public void SampleAtProgress_AdvancesClockAcrossLargeIrregularGap()
    {
        var samples = new[]
        {
            Sample(0, 0),
            Sample(0.1, 10),
            Sample(10, 1000)
        };
        var method = typeof(MainViewModel).GetMethod("SampleAtProgress", BindingFlags.NonPublic | BindingFlags.Static);

        var result = Assert.IsType<TelemetrySample>(method!.Invoke(null, [samples, 0.5]));

        Assert.Equal(5, result.SessionElapsedSeconds, 6);
        Assert.Equal(10, result.WorldPosition.X);
    }

    [Fact]
    public void ReplayClock_IsMonotonicAcrossIrregularRenderIntervals()
    {
        var calculate = typeof(MainViewModel).GetMethod(
            "CalculateAbsoluteReplayProgress",
            BindingFlags.NonPublic | BindingFlags.Static);
        var intervals = new[] { 0d, 0.004, 0.019, 0.061, 0.42, 1.7, 4.3, 12.8, 58.4 };
        var progress = intervals.Select(elapsed =>
            Assert.IsType<double>(calculate!.Invoke(null, [0.17, elapsed, 1.0, 90.0]))).ToArray();

        Assert.All(progress, value => Assert.InRange(value, 0.17, 1));
        Assert.All(progress.Zip(progress.Skip(1)), pair => Assert.True(pair.Second >= pair.First));
    }

    [Fact]
    public void ReplayProgress_RejectsStaleUiWritesDuringPlayback()
    {
        var acceptWrite = typeof(MainViewModel).GetMethod(
            "CanAcceptReplayProgressWrite",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.False(Assert.IsType<bool>(acceptWrite!.Invoke(null, [true, false, false])));
        Assert.True(Assert.IsType<bool>(acceptWrite.Invoke(null, [true, true, false])));
        Assert.True(Assert.IsType<bool>(acceptWrite.Invoke(null, [true, false, true])));
        Assert.True(Assert.IsType<bool>(acceptWrite.Invoke(null, [false, false, false])));
    }

    [Fact]
    public void ReplayProgress_RejectsUnexpectedBackwardsTickButAllowsLapWrap()
    {
        var canPublish = typeof(MainViewModel).GetMethod(
            "CanPublishReplayProgress",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.False(Assert.IsType<bool>(canPublish!.Invoke(null, [0.42, 0.39, 0.42, 0.39])));
        Assert.True(Assert.IsType<bool>(canPublish.Invoke(null, [0.42, 0.43, 0.42, 0.43])));
        Assert.True(Assert.IsType<bool>(canPublish.Invoke(null, [0.98, 0.02, 0.98, 1.02])));
        Assert.False(Assert.IsType<bool>(canPublish.Invoke(null, [0.42, 0.39, 1.42, 1.39])));
    }

    [Fact]
    public void ReplayClock_ProcessesEachCompositionFrameOnlyOnce()
    {
        var canProcess = typeof(MainViewModel).GetMethod(
            "CanProcessReplayFrame",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.True(Assert.IsType<bool>(canProcess!.Invoke(null, [null, TimeSpan.FromMilliseconds(16)])));
        Assert.False(Assert.IsType<bool>(canProcess.Invoke(null, [TimeSpan.FromMilliseconds(16), TimeSpan.FromMilliseconds(16)])));
        Assert.False(Assert.IsType<bool>(canProcess.Invoke(null, [TimeSpan.FromMilliseconds(17), TimeSpan.FromMilliseconds(16)])));
        Assert.True(Assert.IsType<bool>(canProcess.Invoke(null, [TimeSpan.FromMilliseconds(16), TimeSpan.FromMilliseconds(33)])));
    }

    [Fact]
    public void TrackCanvas_InterpolatesVehiclePositionInTimeDomain()
    {
        var points = new[]
        {
            new TrackPoint(0, 0, 0, TimeSeconds: 0),
            new TrackPoint(10, 10, 0, TimeSeconds: 1),
            new TrackPoint(20, 20, 0, TimeSeconds: 10)
        };
        var locate = typeof(TrackCanvasControl).GetMethod(
            "PointAtProgress", BindingFlags.NonPublic | BindingFlags.Static);

        var point = Assert.IsType<TrackPoint>(locate!.Invoke(null, [points, 0.5]));

        Assert.Equal(14.444444, point.X, 6);
        Assert.Equal(5, point.TimeSeconds, 6);
    }

    [Fact]
    public void TrackMap_ForwardsRoadPointsToTheFlatRenderer()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var road = new[] { new TrackPoint(0, 0, 0), new TrackPoint(10, 10, 0) };
                var map = new TrackMapControl { RoadPoints = road, FocusPoints = road };
                var field = typeof(TrackMapControl).GetField("_flatView", BindingFlags.NonPublic | BindingFlags.Instance);
                var flatView = Assert.IsType<TrackCanvasControl>(field!.GetValue(map));
                flatView.GetBindingExpression(TrackCanvasControl.RoadPointsProperty)?.UpdateTarget();

                Assert.Same(road, flatView.RoadPoints);
                flatView.GetBindingExpression(TrackCanvasControl.FocusPointsProperty)?.UpdateTarget();
                Assert.Same(road, flatView.FocusPoints);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void TrackCanvas_DoesNotSubstituteAnotherLapWhenSelectedTraceIsMissing()
    {
        var traces = new[]
        {
            new LapTrace(1, 1, true, true, true,
                [new TrackPoint(0, 0, 0), new TrackPoint(10, 10, 0)])
        };
        var resolve = typeof(TrackCanvasControl).GetMethod(
            "ResolveSelectedTrace", BindingFlags.NonPublic | BindingFlags.Static);

        var missing = resolve!.Invoke(null, [traces, 99]);
        var defaulted = Assert.IsType<LapTrace>(resolve.Invoke(null, [traces, -1]));

        Assert.Null(missing);
        Assert.Equal(1, defaulted.TraceId);
    }

    [Fact]
    public void DrivingIndicators_ReportDirectionAndMissingEvidence()
    {
        Assert.StartsWith("早 ", CornerMetric.Pedal("制动起点", 490, 500, "无制动").Difference);
        Assert.StartsWith("晚 ", CornerMetric.Pedal("补油起点", 528, 520, "未知").Difference);
        var coast = CornerMetric.Pedal("制动起点", null, 500, "无制动");
        Assert.Equal("无制动", coast.Current);
        Assert.Equal("—", coast.Difference);
        Assert.Equal("01:22.703", new SecondsToLapTimeConverter().Convert(82.7029, typeof(string), null!,
            System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void ComparisonProgress_MapsTheSameElapsedTimeOntoReferenceLap()
    {
        var synchronize = typeof(MainViewModel).GetMethod(
            "SynchronizedLapProgress", BindingFlags.NonPublic | BindingFlags.Static);

        var mapped = Assert.IsType<double>(synchronize!.Invoke(null, [0.5, 90d, 100d]));
        var clamped = Assert.IsType<double>(synchronize.Invoke(null, [0.9, 100d, 50d]));

        Assert.Equal(0.45, mapped, 6);
        Assert.Equal(1, clamped, 6);
    }

    [Fact]
    public void TrackRenderer_UsesPhysicalLeftNormalInMappedLmuPlane()
    {
        var method = typeof(TrackReplay3DControl).GetMethod(
            "TryPlanarNormal", BindingFlags.NonPublic | BindingFlags.Static);
        object?[] arguments = [new Point3D(0, 0, 0), new Point3D(10, 0, 0), null];

        var success = Assert.IsType<bool>(method!.Invoke(null, arguments));
        var normal = Assert.IsType<System.Windows.Media.Media3D.Vector3D>(arguments[2]);

        Assert.True(success);
        Assert.Equal(0, normal.X, 6);
        Assert.Equal(-1, normal.Z, 6);
    }

    [Fact]
    public void TrackRenderer_DoesNotSplitSpatialRoadForNonMonotonicAggregateTime()
    {
        var points = new[]
        {
            new TrackPoint(0, 0, 0, TimeSeconds: 0),
            new TrackPoint(2, 2, 0, TimeSeconds: 1),
            new TrackPoint(4, 4, 0, TimeSeconds: -50),
            new TrackPoint(6, 6, 0, TimeSeconds: 3)
        };
        var resolve = typeof(TrackReplay3DControl).GetMethod(
            "ResolveSegmentThresholds", BindingFlags.NonPublic | BindingFlags.Static);
        var continuous = typeof(TrackReplay3DControl).GetMethod(
            "IsContinuousSegment", BindingFlags.NonPublic | BindingFlags.Static);
        var thresholds = resolve!.Invoke(null, [points]);

        var result = Assert.IsType<bool>(continuous!.Invoke(null, [points[1], points[2], thresholds]));

        Assert.True(result);
    }

    [Fact]
    public void TrackRenderer_ClosesNearCompleteLapWithSmallUnobservedTimingLineGap()
    {
        const int count = 90;
        const double radius = 32;
        var points = Enumerable.Range(0, count).Select(index =>
        {
            var angle = index / (double)(count - 1) * (Math.PI * 2 - 0.7);
            return new TrackPoint(
                12 + index * (5764d / (count - 1)),
                radius * Math.Cos(angle),
                radius * Math.Sin(angle));
        }).ToArray();
        var method = typeof(TrackReplay3DControl).GetMethod(
            "IsClosedLoop", BindingFlags.NonPublic | BindingFlags.Static);

        var closed = Assert.IsType<bool>(method!.Invoke(null, [points]));

        Assert.True(closed);
    }

    private static TelemetrySample Sample(double elapsedSeconds, double x) => new(
        1, (long)(elapsedSeconds * 100), DateTimeOffset.UnixEpoch.AddSeconds(elapsedSeconds), elapsedSeconds,
        1, x, new(x, 0, 0), Orientation3D.Identity, default, default, x, 1, 0, 0, 0, 0, 0, 0, 0,
        false, false, new(0, 0, 0, 0, 0, 0, 0, 0),
        [WheelSample.Empty, WheelSample.Empty, WheelSample.Empty, WheelSample.Empty],
        new(20, 30, 0, 0, default, 0), new(true, true, true, true, 1, 0, 0));
}
