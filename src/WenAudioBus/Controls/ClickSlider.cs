using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using WenAudioBus.ViewModels;

namespace WenAudioBus.Controls;

/// <summary>
/// A volume slider with the interaction model M4 requires: a click anywhere on
/// the track jumps the value to that point, and holding the button keeps the
/// value following the pointer.
/// </summary>
/// <remarks>
/// <para>
/// WPF's stock slider only moves by <c>LargeChange</c> when the track is
/// clicked, so the click-to-position behaviour is implemented here.
/// </para>
/// <para>
/// Vertical is the mixer channel form and horizontal is the system master volume
/// form; both use the same interaction rules, so there is one control rather
/// than two that drift apart.
/// </para>
/// <para>
/// The mouse wheel does nothing unless <see cref="WheelAdjustsValue"/> is set, and that is the
/// default because a channel — and the master volume — must not change while the user is
/// scrolling the panel. Where the wheel has nothing else to do (the compact panel's master row)
/// the property turns it into a gesture.
/// </para>
/// <para>
/// While a gesture is in progress the row is told about it
/// (<see cref="IMixerDragSink.BeginUserDrag"/>), so a background model update
/// cannot yank the thumb back to an older value. This is the whole of the
/// "user interaction priority" rule — one flag, no state machine.
/// </para>
/// </remarks>
internal sealed class ClickSlider : Slider
{
    private bool _dragging;

    public ClickSlider()
    {
        PreviewMouseLeftButtonDown += OnPointerDown;
        PreviewMouseMove += OnPointerMove;
        PreviewMouseLeftButtonUp += OnPointerUp;
        LostMouseCapture += (_, _) => EndDrag();
    }

    /// <summary>True while the user is holding the slider.</summary>
    public bool IsDragging => _dragging;

    private void OnPointerDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        // Take the interaction lock first: writing the value below raises a
        // volume callback, and the model must already know a gesture is in
        // flight before that callback can reach the channel collections.
        _dragging = true;
        BeginUserDrag();

        // A click anywhere on the channel jumps straight to that position, so the
        // user never has to grab the thumb first.
        Value = ValueFromPoint(e.GetPosition(this));

        CaptureMouse();
        e.Handled = true;
    }

    private void OnPointerMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        Value = ValueFromPoint(e.GetPosition(this));
        e.Handled = true;
    }

    private void OnPointerUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        Value = ValueFromPoint(e.GetPosition(this));
        EndDrag();
        e.Handled = true;
    }

    private void EndDrag()
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;

        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        (DataContext as IMixerDragSink)?.EndUserDrag();
    }

    private void BeginUserDrag() => (DataContext as IMixerDragSink)?.BeginUserDrag();

    /// <summary>
    /// Converts a pointer position on the slider into a value, using the track
    /// geometry from the template so the result matches what the user sees.
    /// </summary>
    /// <remarks>
    /// Any geometry that is not measurable (a template that is not applied yet,
    /// an element that has left the visual tree) yields a non-finite result
    /// rather than a wrong one, and the current value is kept. A mixer must never
    /// turn "I cannot tell where the pointer is" into "volume 0".
    /// </remarks>
    private double ValueFromPoint(Point point)
    {
        var track = Template?.FindName("PART_Track", this) as Track;
        var thumb = track?.Thumb;

        if (track is null || thumb is null)
        {
            return Value;
        }

        return Orientation == Orientation.Horizontal
            ? HorizontalValueFromPoint(point, track, thumb)
            : VerticalValueFromPoint(point, track, thumb);
    }

    /// <summary>Minimum on the left, maximum on the right.</summary>
    private double HorizontalValueFromPoint(Point point, Track track, Thumb thumb)
    {
        if (track.ActualWidth <= 0 || thumb.ActualWidth <= 0)
        {
            return Value;
        }

        var left = track.TranslatePoint(new Point(0, 0), this).X;
        var usable = track.ActualWidth - thumb.ActualWidth;

        if (!double.IsFinite(left) || usable <= 0)
        {
            return Value;
        }

        var offset = point.X - left - thumb.ActualWidth / 2.0;
        var ratio = offset / usable;

        if (!double.IsFinite(ratio))
        {
            return Value;
        }

        ratio = Math.Clamp(ratio, 0.0, 1.0);

        return Minimum + ratio * (Maximum - Minimum);
    }

    /// <summary>Minimum at the bottom, maximum at the top.</summary>
    private double VerticalValueFromPoint(Point point, Track track, Thumb thumb)
    {
        if (track.ActualHeight <= 0 || thumb.ActualHeight <= 0)
        {
            return Value;
        }

        var top = track.TranslatePoint(new Point(0, 0), this).Y;
        var usable = track.ActualHeight - thumb.ActualHeight;

        if (!double.IsFinite(top) || usable <= 0)
        {
            return Value;
        }

        // Vertical sliders put the minimum at the bottom, so the ratio is inverted.
        var offset = point.Y - top - thumb.ActualHeight / 2.0;
        var ratio = 1.0 - offset / usable;

        if (!double.IsFinite(ratio))
        {
            return Value;
        }

        ratio = Math.Clamp(ratio, 0.0, 1.0);

        return Minimum + ratio * (Maximum - Minimum);
    }

    /// <summary>
    /// Whether the wheel steps this slider's value.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Off by default, and that default is load-bearing: the channel strips live inside a
    /// scrolling list, and a wheel that both scrolls and adjusts would change a track's volume
    /// every time the user scrolled past its fader.
    /// </para>
    /// <para>
    /// On where the slider is the only thing under the pointer and the wheel has nothing else to
    /// do — the compact panel's master row, which is where a user reaches for the volume without
    /// opening the mixer.
    /// </para>
    /// </remarks>
    public static readonly DependencyProperty WheelAdjustsValueProperty =
        DependencyProperty.Register(
            nameof(WheelAdjustsValue),
            typeof(bool),
            typeof(ClickSlider),
            new PropertyMetadata(false));

    public bool WheelAdjustsValue
    {
        get => (bool)GetValue(WheelAdjustsValueProperty);
        set => SetValue(WheelAdjustsValueProperty, value);
    }

    /// <summary>
    /// How many notches cover the slider's whole travel. Forty notches is two and a half percent
    /// a step, which is the size of one press of the keyboard's volume key.
    /// </summary>
    private const double WheelNotches = 40.0;

    /// <summary>
    /// The wheel as a gesture: it goes through the same begin/end pair a drag does, so the model
    /// knows a hand is on the fader and leaves the session alone while it is there.
    /// </summary>
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (!WheelAdjustsValue || !IsEnabled || e.Delta == 0)
        {
            // Consumed and ignored: the parent panel keeps scrolling normally, and a slider that
            // does not take the wheel never changes a level by it. Not calling base is deliberate
            // — the base moves nothing either, and a slider inside a scroller must not start
            // bubbling a wheel the scroller should have had.
            return;
        }

        double travel = Maximum - Minimum;

        if (!double.IsFinite(travel) || travel <= 0)
        {
            return;
        }

        double next = Value + (Math.Sign(e.Delta) * travel / WheelNotches);
        next = Math.Clamp(next, Minimum, Maximum);

        if (next == Value)
        {
            e.Handled = true;
            return;
        }

        BeginUserDrag();
        Value = next;
        EndDrag();

        e.Handled = true;
    }
}
