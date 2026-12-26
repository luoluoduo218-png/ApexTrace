using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Vec = System.Windows.Media.Media3D.Vector3D;

namespace ApexTrace.Rendering;

public sealed partial class TrackReplay3DControl
{
    private enum Anchor { Ground, Driver, Reference }
    private Anchor _anchor;
    private ReplayOrbit? _manual;
    private ScenePose? _driverPose, _referencePose;
    private Point3D _pivot;
    private Point? _lastPointer;
    private MouseButton _dragButton;
    private bool _panning;
    private readonly CameraTools _tools = new();
    private readonly System.Windows.Shapes.Path _blueArrow = MakeArrow(ComparisonBlue);
    private readonly System.Windows.Shapes.Path _orangeArrow = MakeArrow(ComparisonOrange);
    private Point3D SceneOrigin => new(_originX, _originElevation, _originY);
    private double Aspect => Math.Clamp(ActualWidth / Math.Max(1, ActualHeight), .1, 15);
    private ReplayCamera View => new(_camera.Position, _camera.Position + _camera.LookDirection, _camera.UpDirection);
    private ScenePose? Subject => _anchor switch
    {
        Anchor.Driver => _driverPose,
        Anchor.Reference => _referencePose,
        _ => null
    };

    private void InitializeNavigation()
    {
        // This viewport accepts navigation keys, never text. With a Chinese
        // IME active, F and R otherwise start composing before KeyDown.
        InputMethod.SetIsInputMethodEnabled(this, false);
        Children.Add(new Canvas { IsHitTestVisible = false, Children = { _orangeArrow, _blueArrow } });
        Children.Add(_tools);
        _tools.Visibility = Visibility.Collapsed;
        _tools.Driver.Click += (_, _) => CenterVehicle();
        _tools.Reference.Click += (_, _) => CenterVehicle(true);
        _tools.Reset.Click += (_, _) => { FitToView(); Focus(); };
        // No mesh picking is needed. Even a drag over empty background or a
        // transparent part of the scene must reach the same input surface.
        _viewport.IsHitTestVisible = false;
        MouseDown += OnPointerDown;
        MouseUp += OnPointerUp;
        MouseMove += OnPointerMove;
        MouseWheel += (_, e) =>
        {
            ZoomBy(Math.Pow(1.22, e.Delta / 120d));
            e.Handled = true;
        };
        LostMouseCapture += (_, _) => { _lastPointer = null; Cursor = null; };
        KeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            switch (e.Key)
            {
                case Key.F: CenterVehicle(); break;
                case Key.R when IsComparison: CenterVehicle(true); break;
                case Key.Home: FitToView(); break;
                default: return;
            }
            e.Handled = true;
        };
    }

    private void ResetNavigation()
    {
        _manual = null;
        _anchor = Anchor.Ground;
        _lastPointer = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    private void OnPointerDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton is not (MouseButton.Left or MouseButton.Right or MouseButton.Middle)
            || _tools.IsMouseOver || _lastPointer != null) return;
        Focus();
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2)
        {
            FitToView();
            e.Handled = true;
            return;
        }
        if (!CaptureMouse()) return;
        _dragButton = e.ChangedButton;
        _panning = _dragButton != MouseButton.Left || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        _lastPointer = e.GetPosition(this);
        Cursor = _panning ? Cursors.SizeAll : Cursors.Hand;
        e.Handled = true;
    }

    private void OnPointerUp(object sender, MouseButtonEventArgs e)
    {
        if (_lastPointer == null || _dragButton != e.ChangedButton) return;
        DragTo(e.GetPosition(this));
        _lastPointer = null;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    private void OnPointerMove(object sender, MouseEventArgs e)
    {
        if (_lastPointer == null || !IsMouseCaptured) return;
        DragTo(e.GetPosition(this));
        e.Handled = true;
    }

    private void DragTo(Point point)
    {
        if (_lastPointer is not { } last || (point - last).LengthSquared < .001) return;
        _lastPointer = point;
        MoveCamera(last, point, _panning);
    }

    private void CaptureOrbit()
    {
        if (_manual != null) return;
        _anchor = CameraMode != Track3DCameraMode.Corner && _driverPose.HasValue ? Anchor.Driver : Anchor.Ground;
        _pivot = Subject?.Position ?? View.Target;
        _manual = ReplayOrbit.Capture(View, _pivot, Aspect, _camera.FieldOfView);
    }

    public void MoveCamera(Point from, Point to, bool pan)
    {
        if (!double.IsFinite(to.X - from.X) || !double.IsFinite(to.Y - from.Y)) return;
        CaptureOrbit();
        var orbit = _manual!.Value;
        if (pan)
        {
            // Release the vehicle on a deliberate pan. Retain the exact view
            // even if several input events arrive before the next render.
            var frame = orbit.Frame(Subject?.Position ?? _pivot, Aspect, _camera.FieldOfView, Subject?.SurfaceUp);
            if (_anchor != Anchor.Ground)
            {
                _anchor = Anchor.Ground;
                orbit = orbit with { Horizontal = 0, Vertical = 0 };
                _pivot = frame.Target;
            }
            _pivot += ReplayOrbit.Pan(frame, RenderSize, _camera.FieldOfView, from, to);
        }
        else orbit = orbit.Rotate(to.X - from.X, to.Y - from.Y);
        _manual = orbit;
        SchedulePoseUpdate(resetCamera: true);
    }

    public void ZoomBy(double factor)
    {
        if (!double.IsFinite(factor) || factor <= 0 || factor == 1) return;
        CaptureOrbit();
        _manual = _manual!.Value.Zoom(factor, Math.Max(1200, _sceneSpan * 14));
        SchedulePoseUpdate(resetCamera: true);
    }

    public void CenterVehicle(bool reference = false)
    {
        var pose = reference ? _referencePose : _driverPose;
        if (pose == null || reference && !IsComparison) return;
        Focus();
        _anchor = reference ? Anchor.Reference : Anchor.Driver;
        _pivot = pose.Value.Position;
        var orbit = _manual ?? ReplayOrbit.Capture(View, _pivot, Aspect, _camera.FieldOfView);
        // Return from a whole-track overview in one step, without resetting yaw.
        var range = Math.Clamp(orbit.Depth, 10, 16 * Math.Max(1, Aspect / 1.65));
        _manual = orbit.Center(range);
        SchedulePoseUpdate(resetCamera: true);
    }

    private void UpdateManualCamera()
    {
        if (_manual is not { } orbit) return;
        if (Subject is { } car) _pivot = car.Position;
        var view = orbit.Frame(_pivot, Aspect, _camera.FieldOfView, orbit.Depth < 90 ? Subject?.SurfaceUp : null);
        _camera.Position = view.Eye;
        _camera.LookDirection = view.Target - view.Eye;
        _camera.UpDirection = view.Up;
        _camera.NearPlaneDistance = Math.Clamp(orbit.Depth * .006, .20, 35);
        _camera.FarPlaneDistance = Math.Max(12_000, orbit.Depth * 2 + _sceneSpan * 2);
    }

    private void UpdateNavigation(Point3D? current, Point3D? reference)
    {
        var interactive = IsHitTestVisible && ActualWidth >= 225 && ActualHeight >= 110;
        _tools.Visibility = interactive && (current != null || _manual != null) ? Visibility.Visible : Visibility.Collapsed;
        _tools.Driver.Visibility = current != null ? Visibility.Visible : Visibility.Collapsed;
        _tools.Reference.Visibility = IsComparison && reference != null ? Visibility.Visible : Visibility.Collapsed;
        _tools.Label.Visibility = ActualWidth > (IsComparison ? 290 : 395) ? Visibility.Visible : Visibility.Collapsed;
        var distance = _camera.LookDirection.Length;
        bool overhead = CameraMode == Track3DCameraMode.Overview || _manual != null;
        bool ink = overhead && !_isGrowingDynamicScene && (IsComparison
            ? distance > ActualWidth * .38 : _focusBounds.IsEmpty && distance > 250)
            && -_camera.LookDirection.Y > distance * .24;
        _overviewInk.Visibility = ink ? Visibility.Visible : Visibility.Collapsed;
        if (ink) _overviewInk.Update(this, _world.TransformToAncestor(_viewport));

        PlaceMarker(_referenceMarker, _orangeArrow, IsComparison ? reference : null, overhead, 24);
        PlaceMarker(_currentMarker, _blueArrow, current, overhead, 11);
    }

    private static System.Windows.Shapes.Path MakeArrow(Color color) => new()
    {
        Data = Geometry.Parse("M 0,-7 L 16,0 0,7 3,0 Z"), Fill = new SolidColorBrush(color),
        Stroke = new SolidColorBrush(Color.FromRgb(5, 18, 31)), StrokeThickness = 1.4,
        RenderTransform = new MatrixTransform(), Visibility = Visibility.Collapsed
    };

    private void PlaceMarker(Border dot, System.Windows.Shapes.Path arrow, Point3D? world, bool overhead, double inset)
    {
        if (world == null || ActualWidth < 60 || ActualHeight < 60)
        {
            dot.Visibility = arrow.Visibility = Visibility.Collapsed;
            return;
        }
        var screen = View.Project(world.Value, RenderSize, _camera.FieldOfView, inset);
        if (!screen.Visible)
        {
            dot.Visibility = Visibility.Collapsed;
            var rotation = Matrix.Identity;
            rotation.Rotate(screen.Angle);
            rotation.Translate(screen.Pixel.X - 12 * Math.Cos(screen.Angle * Math.PI / 180),
                screen.Pixel.Y - 12 * Math.Sin(screen.Angle * Math.PI / 180));
            ((MatrixTransform)arrow.RenderTransform).Matrix = rotation;
            arrow.Visibility = Visibility.Visible;
            return;
        }

        arrow.Visibility = Visibility.Collapsed;
        // At close range leave the physical car unobscured.
        if (!overhead || screen.Depth < Math.Max(34, ActualWidth * .115))
        {
            dot.Visibility = Visibility.Collapsed;
            return;
        }
        var shift = (TranslateTransform)dot.RenderTransform;
        shift.X = screen.Pixel.X - dot.Width / 2;
        shift.Y = screen.Pixel.Y - dot.Height / 2;
        dot.Visibility = Visibility.Visible;
    }
}
