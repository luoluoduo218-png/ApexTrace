using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using ApexTrace.Core;
using MediaVector3D = System.Windows.Media.Media3D.Vector3D;

namespace ApexTrace.Rendering;

public sealed partial class TrackReplay3DControl
{
    private ScenePose? _cornerAnchor;
    private Point3D[] _overviewPath = [];
    private double _overviewAspect;
    private ReplayCamera? _overviewFit;
    private int _cornerResetToken;
    private Point3D _lastCameraSubject;

    private void AddVehicle(PreparedPath path, ProgressKind progressKind, Color color)
    {
        if (path.Points.Count < 2) return;
        var body = new MatrixTransform3D();
        var rig = new GtCarRig(color);
        var chassis = new Model3DGroup { Transform = body };
        ReplayGtDepth? depth = null;
        if (progressKind == ProgressKind.Reference && IsComparison &&
            _vehicles.Any(v => v.ProgressKind == ProgressKind.Current))
        {
            depth = new ReplayGtDepth();
            rig.Body.Transform = depth.Far;
            chassis.Children.Add(rig.Body);
            chassis.Children.Add(new Model3DGroup { Transform = depth.Near, Children = { rig.RightPaint } });
        }
        else
        {
            chassis.Children.Add(rig.Body);
            chassis.Children.Add(rig.RightPaint);
        }
        var shadow = new MatrixTransform3D();
        var cast = new MatrixTransform3D();
        _scene.Children.Add(new Model3DGroup { Transform = cast, Children = { GtCarModel.CastShadow } });
        _scene.Children.Add(new Model3DGroup { Transform = shadow, Children = { GtCarModel.Shadow } });
        _scene.Children.Add(chassis);
        _vehicles.Add(new VehicleBinding(path, progressKind, body, shadow, cast, depth,
            rig, new ReplayGtMotion(path.Points)));
    }

    private void UpdateVehicleDepthBias(Point3D? current, Point3D? reference)
    {
        foreach (var vehicle in _vehicles)
            vehicle.Depth?.Update(_camera, vehicle.Body.Matrix, current, reference);
    }

    private void UpdateVehiclesAndCamera(bool forceCamera = false)
    {
        if (!IsVisible) return;
        var exactCurrentPose = LocateCurrentPoint();
        ScenePose? currentPose = exactCurrentPose is { } targetPose
            ? SmoothCurrentPose(targetPose, forceCamera)
            : null;
        Point3D? currentPosition = currentPose?.Position, referencePosition = null;
        _referencePose = null;
        foreach (var vehicle in _vehicles)
        {
            // Keep the camera on its last known pivot when a lap cannot be
            // located. Never place a missing car on the other lap's clock.
            if (IsComparison && !double.IsFinite(vehicle.ProgressKind == ProgressKind.Reference
                    ? ReferenceProgress : CurrentProgress))
            {
                var hidden = Matrix3D.Identity;
                hidden.Scale(new MediaVector3D(0, 0, 0));
                vehicle.Body.Matrix = vehicle.Shadow.Matrix = vehicle.Cast.Matrix = hidden;
                continue;
            }
            var pose = vehicle.ProgressKind == ProgressKind.Current && currentPose is { } exactPose
                ? exactPose
                : Locate(vehicle.Path, ProgressFor(vehicle.ProgressKind));
            vehicle.Body.Matrix = pose.Transform();
            vehicle.Shadow.Matrix = pose.Transform(onSurface: true);
            vehicle.Cast.Matrix = CastProjection(pose, vehicle.Shadow.Matrix);
            if (vehicle.ProgressKind == ProgressKind.Current && exactCurrentPose.HasValue)
            {
                // A missing live point holds the complete last pose, including the wheels.
                if (CurrentPoint is { } livePoint && double.IsFinite(livePoint.X)
                    && double.IsFinite(livePoint.Y) && double.IsFinite(livePoint.ElevationMeters))
                    vehicle.Rig.Update(vehicle.Motion.Live(livePoint), vehicle.Body.Matrix, vehicle.Shadow.Matrix);
            }
            else
                vehicle.Rig.Update(vehicle.Motion.At(pose.Samples), vehicle.Body.Matrix, vehicle.Shadow.Matrix);
            if (vehicle.ProgressKind == ProgressKind.Current)
            {
                currentPosition = pose.Position;
                currentPose = pose;
            }
            if (vehicle.ProgressKind == ProgressKind.Reference)
            {
                referencePosition = pose.Position;
                _referencePose = pose;
            }
        }
        _driverPose = currentPose;
        UpdateCamera(forceCamera, currentPose);
        UpdateVehicleDepthBias(currentPosition, referencePosition);
        UpdateAtmosphere();
        UpdateNavigation(currentPosition, referencePosition);
    }

    private static Border CreateMarker(Color color, bool outer)
    {
        var size = outer ? 21 : 13;
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2d),
            BorderThickness = new Thickness(outer ? 3 : 1.5),
            BorderBrush = new SolidColorBrush(outer ? color : Color.FromRgb(4, 21, 34)),
            Background = new SolidColorBrush(outer ? Color.FromArgb(150, 8, 17, 32) : color),
            Visibility = Visibility.Collapsed, RenderTransform = new TranslateTransform()
        };
    }

    private ScenePose SmoothCurrentPose(ScenePose target, bool force)
    {
        var now = Stopwatch.GetTimestamp();
        if (force || _smoothedCurrentPose is not { } current || _lastCurrentPoseTimestamp == 0)
        {
            _smoothedCurrentPose = target;
            _lastCurrentPoseTimestamp = now;
            return target;
        }

        var elapsed = Math.Clamp((now - _lastCurrentPoseTimestamp) / (double)Stopwatch.Frequency, 0, 0.05);
        var alpha = 1 - Math.Exp(-elapsed / 0.035);
        var smoothed = (target.Position - current.Position).LengthSquared > 400
            ? target : ScenePose.Interpolate(current, target, alpha);
        _smoothedCurrentPose = smoothed;
        _lastCurrentPoseTimestamp = now;

        if ((target.Position - smoothed.Position).LengthSquared > 0.001)
        {
            _poseDirty = true;
            EnsureRenderingSubscription();
        }
        return smoothed;
    }

    private ScenePose? LocateCurrentPoint()
    {
        if (CurrentPoint is not { } point
            || !double.IsFinite(point.X)
            || !double.IsFinite(point.Y)
            || !double.IsFinite(point.ElevationMeters))
            return _hasCurrentPointOverride ? _smoothedCurrentPose : null;

        var position = ToScene(point);
        var pathPoints = _cameraPath.Points;
        var direction = _hasCurrentPointDirection ? _currentPointDirection : new MediaVector3D(0, 0, 1);
        if (!_hasCurrentPointDirection && pathPoints.Count >= 2)
        {
            var nearest = NearestDistanceIndex(pathPoints, point.DistanceMeters);
            direction = DirectionSample(_cameraPath, nearest, 1) - DirectionSample(_cameraPath, nearest, -1);
        }
        return ResolvePose(position, direction, point.Attitude, null, 0);
    }

    private static int NearestDistanceIndex(IReadOnlyList<TrackPoint> points, double distance)
    {
        if (!double.IsFinite(distance) || points.Count < 2) return 0;
        var low = 0;
        var high = points.Count - 1;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (points[middle].DistanceMeters < distance) low = middle + 1;
            else high = middle;
        }
        if (low == 0) return 0;
        return Math.Abs(points[low].DistanceMeters - distance) < Math.Abs(points[low - 1].DistanceMeters - distance)
            ? low
            : low - 1;
    }

    private double ProgressFor(ProgressKind kind)
    {
        var current = NormalizeProgress(CurrentProgress);
        return kind switch
        {
            ProgressKind.Reference when double.IsFinite(ReferenceProgress) => NormalizeProgress(ReferenceProgress),
            ProgressKind.Fastest when double.IsFinite(FastestLapProgress) => NormalizeProgress(FastestLapProgress),
            _ => current
        };
    }

    private void UpdateCamera(bool force, ScenePose? currentPose = null)
    {
        _camera.FieldOfView = CameraMode == Track3DCameraMode.Chase ? 64 : 52;
        _camera.NearPlaneDistance = 0.65;
        if (_manual != null)
        {
            UpdateManualCamera();
            return;
        }
        if (CameraMode != Track3DCameraMode.Corner || force) _cornerAnchor = null;
        if (_cameraPath.Points.Count < 2 && currentPose is null && CameraMode != Track3DCameraMode.Overview)
        {
            _camera.Position = new Point3D(0, 22, -38);
            _camera.LookDirection = new MediaVector3D(0, -12, 38);
            _camera.UpDirection = ScenePose.Vertical;
            ResetCameraSmoothing();
            return;
        }
        if (CameraMode == Track3DCameraMode.Overview)
        {
            if (_focusBounds.IsEmpty && _overviewPath.Length > 1 && !_isGrowingDynamicScene)
            {
                var ratio = ActualWidth / Math.Max(1, ActualHeight);
                if (_overviewFit == null || _overviewAspect != ratio)
                {
                    _overviewAspect = ratio;
                    _overviewFit = ReplayCamera.Overview(_overviewPath, ratio, _camera.FieldOfView, 0, 0, 1, !IsComparison);
                }
                var frame = _overviewFit.Value;
                _camera.Position = frame.Eye;
                _camera.LookDirection = frame.Target - frame.Eye;
                _camera.UpDirection = frame.Up;
                _camera.NearPlaneDistance = Math.Max(0.65, _camera.LookDirection.Length * 0.02);
                _camera.FarPlaneDistance = Math.Max(12_000, _camera.LookDirection.Length * 2);
                ResetCameraSmoothing();
                return;
            }
            var overviewHeight = Math.Max(120, _sceneSpan * 1.62);
            var tilt = 12 * Math.PI / 180;
            // In the flat map X points right and the mapped Z points down.
            // Start the orbit on the same side so projection changes preserve orientation.
            var overviewYaw = Math.PI;
            var overviewTarget = new Point3D(_overviewCenterX, 0, _overviewCenterZ);
            if (!_focusBounds.IsEmpty)
            {
                var bounds = _focusBounds;
                overviewTarget = new Point3D(bounds.X + bounds.SizeX / 2 - _originX,
                    bounds.Y + bounds.SizeY / 2 - _originElevation, bounds.Z + bounds.SizeZ / 2 - _originY);
                var c = Math.Abs(Math.Cos(overviewYaw));
                var s = Math.Abs(Math.Sin(overviewYaw));
                var width = c * bounds.SizeX + s * bounds.SizeZ + 24;
                var depth = s * bounds.SizeX + c * bounds.SizeZ + 24;
                var aspect = ActualWidth / Math.Max(1, ActualHeight);
                var halfFov = _camera.FieldOfView * Math.PI / 360;
                overviewHeight = (Math.Max(width, depth * aspect) * 0.58 / Math.Tan(halfFov)
                    + bounds.SizeY + depth * Math.Sin(tilt) / 2);
            }
            var horizontalDistance = overviewHeight * Math.Tan(tilt);
            var overviewPosition = new Point3D(
                overviewTarget.X + Math.Sin(overviewYaw) * horizontalDistance,
                overviewTarget.Y + overviewHeight,
                overviewTarget.Z - Math.Cos(overviewYaw) * horizontalDistance);
            var lookDirection = overviewTarget - overviewPosition;
            var right = new MediaVector3D(Math.Cos(overviewYaw), 0, Math.Sin(overviewYaw));
            _camera.Position = overviewPosition;
            _camera.LookDirection = lookDirection;
            _camera.UpDirection = MediaVector3D.CrossProduct(lookDirection, right);
            ResetCameraSmoothing();
            return;
        }

        var progress = NormalizeProgress(CurrentProgress);
        if (IsComparison && !double.IsFinite(CurrentProgress) && currentPose == null)
        {
            if (_referencePose == null) return;
            currentPose = _referencePose;
        }
        var pose = currentPose ?? Locate(_cameraPath, progress);
        var progressDelta = Math.Abs(progress - _lastCameraProgress);
        if (_cameraPath.IsClosed && double.IsFinite(progressDelta))
            progressDelta = Math.Min(progressDelta, 1 - progressDelta);

        if (CameraMode == Track3DCameraMode.Corner)
        {
            if (_cornerAnchor is null || progressDelta > 0.012 || _cornerResetToken != CameraResetToken)
                _cornerAnchor = pose;
            _cornerResetToken = CameraResetToken;
            _lastCameraProgress = progress;
            var view = ReplayCamera.Corner(_cornerAnchor.Value, 0, 0, 1);
            _camera.Position = view.Eye;
            _camera.LookDirection = view.Target - view.Eye;
            _camera.UpDirection = view.Up;
            return;
        }

        var aspectRatio = ActualWidth / Math.Max(1, ActualHeight);
        var chase = ReplayCamera.Chase(pose, aspectRatio, _camera.FieldOfView, 0, 0, 1);
        if (IsComparison && _referencePose is { } other)
            chase = chase.FramePair(pose, other, aspectRatio, _camera.FieldOfView);
        var now = Stopwatch.GetTimestamp();
        var elapsed = _lastCameraTimestamp == 0 ? 0 : (now - _lastCameraTimestamp) / (double)Stopwatch.Frequency;
        var displacement = pose.Position - _lastCameraSubject;
        var cut = force || !_cameraSmoothingReady || !double.IsFinite(progressDelta)
            || progressDelta > 0.012 || displacement.LengthSquared > 225 || elapsed <= 0 || elapsed > 0.25;
        var alpha = cut ? 1 : 1 - Math.Exp(-elapsed / 0.08);
        // Filter the camera offset in the moving frame. Filtering absolute positions
        // would put the camera another seven metres behind a car at 310 km/h.
        _smoothedCameraPosition = Lerp(_smoothedCameraPosition + displacement, chase.Eye, alpha);
        _smoothedCameraTarget = Lerp(_smoothedCameraTarget + displacement, chase.Target, alpha);
        _camera.UpDirection = Lerp(_camera.UpDirection, chase.Up, alpha);
        _lastCameraSubject = pose.Position;
        _cameraSmoothingReady = true;
        _lastCameraTimestamp = now;
        _lastCameraProgress = progress;
        _camera.Position = _smoothedCameraPosition;
        _camera.LookDirection = _smoothedCameraTarget - _smoothedCameraPosition;
        if ((_smoothedCameraPosition - chase.Eye).LengthSquared > 0.0001) _poseDirty = true;
    }

    private ScenePose Locate(PreparedPath path, double progress)
    {
        var points = path.Points;
        if (points.Count < 2) return ScenePose.Resolve(default, default, null, null, null, 0);
        var normalized = NormalizeProgress(progress);
        var firstTime = points[0].TimeSeconds;
        var lastTime = points[^1].TimeSeconds;
        var useTime = double.IsFinite(firstTime) && double.IsFinite(lastTime) && firstTime >= 0 && lastTime > firstTime
            && double.IsFinite(path.DomainStartTimeSeconds) && double.IsFinite(path.DomainEndTimeSeconds)
            && path.DomainEndTimeSeconds > path.DomainStartTimeSeconds;
        var firstDistance = points[0].DistanceMeters;
        var lastDistance = points[^1].DistanceMeters;
        var useDistance = !useTime && double.IsFinite(firstDistance) && double.IsFinite(lastDistance) && lastDistance > firstDistance
            && double.IsFinite(path.DomainStartDistanceMeters) && double.IsFinite(path.DomainEndDistanceMeters)
            && path.DomainEndDistanceMeters > path.DomainStartDistanceMeters;
        var domainStart = useTime ? path.DomainStartTimeSeconds
            : useDistance ? path.DomainStartDistanceMeters : 0;
        var domainEnd = useTime ? path.DomainEndTimeSeconds
            : useDistance ? path.DomainEndDistanceMeters : points.Count - 1;
        var mainSpan = domainEnd - domainStart;
        var closingSpan = path.IsClosed && !useTime
            ? useDistance ? PlanarDistance(points[^1], points[0]) : 1
            : 0;
        var offset = normalized * (mainSpan + closingSpan);
        if (path.IsClosed && closingSpan > 0 && offset > mainSpan)
        {
            var closingFraction = Math.Clamp((offset - mainSpan) / closingSpan, 0, 1);
            return InterpolatePose(path, points.Count - 1, 0, closingFraction);
        }

        var target = domainStart + Math.Min(offset, mainSpan);
        var firstValue = useTime ? firstTime : useDistance ? firstDistance : 0;
        var lastValue = useTime ? lastTime : useDistance ? lastDistance : points.Count - 1;
        if (target <= firstValue) return InterpolatePose(path, 0, 1, 0);
        if (target >= lastValue) return InterpolatePose(path, points.Count - 2, points.Count - 1, 1);
        var low = 1;
        var high = points.Count - 1;
        while (low < high)
        {
            var middle = (low + high) / 2;
            var value = useTime ? points[middle].TimeSeconds
                : useDistance ? points[middle].DistanceMeters : middle;
            if (value < target) low = middle + 1;
            else high = middle;
        }
        var afterIndex = Math.Clamp(low, 1, points.Count - 1);
        var beforeIndex = afterIndex - 1;
        var beforeValue = useTime ? points[beforeIndex].TimeSeconds
            : useDistance ? points[beforeIndex].DistanceMeters : beforeIndex;
        var afterValue = useTime ? points[afterIndex].TimeSeconds
            : useDistance ? points[afterIndex].DistanceMeters : afterIndex;
        if (useTime && target < afterValue && TrackMapControl.IsMotionGap(points, points[beforeIndex], points[afterIndex]))
            return InterpolatePose(path, beforeIndex, afterIndex, 0);
        var fraction = afterValue > beforeValue ? Math.Clamp((target - beforeValue) / (afterValue - beforeValue), 0, 1) : 0;
        return InterpolatePose(path, beforeIndex, afterIndex, fraction);
    }

    private ScenePose InterpolatePose(PreparedPath path, int beforeIndex, int afterIndex, double fraction)
    {
        var points = path.Points;
        if (beforeIndex < afterIndex && TrackMapControl.IsMotionGap(points, points[beforeIndex], points[afterIndex]))
        {
            // Don't use a teleport on either side of a gap as a heading estimate.
            if (fraction < 1) afterIndex = beforeIndex;
            else beforeIndex = afterIndex;
        }
        var position = Lerp(ToScene(points[beforeIndex]), ToScene(points[afterIndex]), fraction);
        var direction = DirectionSample(path, afterIndex, 1) - DirectionSample(path, beforeIndex, -1);
        return ResolvePose(position, direction, points[beforeIndex].Attitude, points[afterIndex].Attitude, fraction)
            with { Samples = new(beforeIndex, afterIndex, fraction) };
    }

    private Point3D DirectionSample(PreparedPath path, int start, int step)
    {
        // Limit the heading window in metres, independently of the recording rate.
        var points = path.Points;
        var index = start;
        for (var count = 0; count < Math.Min(points.Count - 1, 16); count++)
        {
            var next = OffsetIndex(index, step, points.Count, path.IsClosed);
            if (next == index || TrackMapControl.IsMotionGap(points,
                points[step > 0 ? index : next], points[step > 0 ? next : index])) break;
            index = next;
            if (PlanarDistance(points[index], points[start]) >= 1.6) break;
        }
        return ToScene(points[index]);
    }

    private ScenePose ResolvePose(Point3D position, MediaVector3D tangent,
        Orientation3D? first, Orientation3D? second, double fraction)
    {
        RoadContact? contact = null;
        if (_surfaceIndex != null && _surfaceIndex.TrySample(position.X + _originX, position.Z + _originY,
            position.Y + _originElevation, out var hit))
            contact = new(hit.ElevationMeters - _originElevation, hit.Surface.Grade ?? 0,
                hit.Surface.DisplayBankSlope ?? hit.Surface.BankSlope ?? 0, new(hit.ForwardX, 0, hit.ForwardY));
        return ScenePose.Resolve(position, tangent, contact, first, second, fraction);
    }

    private sealed record VehicleBinding(
        PreparedPath Path,
        ProgressKind ProgressKind,
        MatrixTransform3D Body,
        MatrixTransform3D Shadow,
        MatrixTransform3D Cast,
        ReplayGtDepth? Depth,
        GtCarRig Rig,
        ReplayGtMotion Motion);
}
