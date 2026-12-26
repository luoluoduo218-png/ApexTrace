using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ApexTrace.App.Controls;

/// <summary>
/// A replay slider that only writes back while the user is actively scrubbing.
/// Playback-driven target updates therefore cannot be echoed back as stale input.
/// </summary>
public sealed class ReplayProgressSlider : Slider
{
    public static readonly DependencyProperty IsScrubbingProperty = DependencyProperty.Register(
        nameof(IsScrubbing), typeof(bool), typeof(ReplayProgressSlider),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    private bool _isInteractionActive;

    public ReplayProgressSlider()
    {
        Unloaded += (_, _) => EndInteraction();
    }

    public bool IsScrubbing
    {
        get => (bool)GetValue(IsScrubbingProperty);
        set => SetValue(IsScrubbingProperty, value);
    }

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue);
        if (_isInteractionActive) CommitValue();
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        BeginInteraction();
        base.OnPreviewMouseLeftButtonDown(e);
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        EndInteraction();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        EndInteraction();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (IsProgressKey(e.Key)) BeginInteraction();
        base.OnPreviewKeyDown(e);
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        base.OnPreviewKeyUp(e);
        if (IsProgressKey(e.Key)) EndInteraction();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        EndInteraction();
    }

    private void BeginInteraction()
    {
        if (_isInteractionActive) return;
        _isInteractionActive = true;
        SetCurrentValue(IsScrubbingProperty, true);
    }

    private void EndInteraction()
    {
        if (!_isInteractionActive) return;
        CommitValue();
        _isInteractionActive = false;
        SetCurrentValue(IsScrubbingProperty, false);
    }

    private void CommitValue() => GetBindingExpression(ValueProperty)?.UpdateSource();

    private static bool IsProgressKey(Key key) => key is Key.Left or Key.Right or Key.Up or Key.Down
        or Key.PageUp or Key.PageDown or Key.Home or Key.End;
}
