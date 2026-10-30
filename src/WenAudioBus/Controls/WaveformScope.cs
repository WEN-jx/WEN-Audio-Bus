using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using WenAudioBus.Core.Audio;
using WenAudioBus.Core.Theming;

namespace WenAudioBus.Controls;

/// <summary>
/// A small rolling waveform for one input: what is arriving on the device, drawn where the fader is.
/// </summary>
/// <remarks>
/// <para>
/// The shape is a level history, not a sample-accurate oscilloscope, and it is drawn that way on
/// purpose. Reading samples would mean opening a capture stream per input, which would fight the
/// engine's own capture for the device and cost a thread each; the endpoint meter Windows already
/// maintains answers the question the picture is there to answer — <i>is anything arriving, and how
/// loud</i> — for free. Sixty-odd peaks a second, mirrored about a centre line, read as a waveform
/// and are honest about what they are.
/// </para>
/// <para>
/// <b>A missing meter is not silence.</b> When the source reports no reading the control draws a
/// dotted baseline and nothing else; a flat line in the middle of a speech waveform would say the
/// microphone is quiet when in fact WEN cannot see it at all.
/// </para>
/// <para>
/// The clock is the control's own and it only runs while the control is on screen: a hidden window
/// must not keep a timer awake, and the harness renders these windows off screen all the time.
/// </para>
/// </remarks>
internal sealed class WaveformScope : FrameworkElement
{
    /// <summary>How many peaks the width is divided into.</summary>
    private const int BarCount = 64;

    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(33);

    private static readonly SolidColorBrush WellBrush = Frozen(46);

    private readonly float[] _peaks = new float[BarCount];
    private readonly DispatcherTimer _timer;

    private int _cursor;
    private bool _hasReading;

    public WaveformScope()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Tick };
        _timer.Tick += OnTick;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnIsVisibleChanged;
    }

    /// <summary>A frozen black of a given alpha: the well behind the trace, built once.</summary>
    private static SolidColorBrush Frozen(byte alpha)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0));
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// The thing to read levels from: anything implementing the product's peak source.
    /// </summary>
    /// <remarks>
    /// Typed as <see cref="object"/> so the dependency property can be published by a control while
    /// the interface itself stays inside the assembly — the only thing that may set it is the input
    /// channel, and a binding does not need to know more than "hand this over".
    /// </remarks>
    public static readonly DependencyProperty SourceProperty =
        DependencyProperty.Register(
            nameof(Source),
            typeof(object),
            typeof(WaveformScope),
            new FrameworkPropertyMetadata(null, OnSourceChanged));

    public object? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <summary>Drops the history, so a different device never inherits the previous one's shape.</summary>
    private static void OnSourceChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is WaveformScope scope)
        {
            Array.Clear(scope._peaks);
            scope._cursor = 0;
            scope._hasReading = false;
            scope.InvalidateVisual();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (IsVisible)
        {
            _timer.Start();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => _timer.Stop();

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if ((bool)e.NewValue)
        {
            _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (Source is not IPeakSource source || !source.TryReadPeak(out float peak))
        {
            _hasReading = false;
            _peaks[_cursor] = 0f;
        }
        else
        {
            _hasReading = true;

            // A peak per tick is a 30 Hz sample of a signal that changes far faster; the previous
            // value is carried forward a little so the shape does not flicker between neighbouring
            // bars while someone is talking.
            _peaks[_cursor] = Math.Max(peak, _peaks[_cursor] * 0.55f);
        }

        _cursor = (_cursor + 1) % BarCount;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        double width = ActualWidth;
        double height = ActualHeight;

        if (width <= 1 || height <= 1)
        {
            return;
        }

        // The area itself: a shallow well, so the waveform reads as an instrument and not as
        // decoration floating on the strip.
        drawing.DrawRoundedRectangle(WellBrush, null, new Rect(0, 0, width, height), 3, 3);

        var accent = PaletteBrushes.For("AccentBrush").Color;
        var lineColour = Color.FromArgb(_hasReading ? (byte)150 : (byte)90, accent.R, accent.G, accent.B);
        var centrePen = new Pen(new SolidColorBrush(lineColour), 1)
        {
            DashStyle = _hasReading ? DashStyles.Solid : DashStyles.Dash,
        };

        double middle = height / 2;
        drawing.DrawLine(centrePen, new Point(2, middle), new Point(width - 2, middle));

        if (!_hasReading)
        {
            // Nothing to draw: the dashed centre line is the whole statement.
            return;
        }

        var fillBrush = PaletteBrushes.For("AccentBrightBrush");
        double step = width / BarCount;
        double barWidth = Math.Max(1.0, step - 1);
        double half = middle - 3;

        // One geometry for every bar and one gradient over the whole width: the history fades out
        // to the left, which is how a level history reads, and it costs one fill instead of sixty.
        var bars = new StreamGeometry();
        using (var context = bars.Open())
        {
            for (int i = 0; i < BarCount; i++)
            {
                // Oldest on the left: the picture scrolls right to left, like a level meter's history.
                int index = (_cursor + i) % BarCount;
                float peak = _peaks[index];

                if (peak <= 0.0005f)
                {
                    continue;
                }

                // A square-root curve, because a linear one draws speech as a thin line at the bottom:
                // the ear hears loudness roughly logarithmically, and the picture should agree.
                double amplitude = Math.Sqrt(Math.Min(1f, peak)) * half;
                double x = i * step;
                context.BeginFigure(new Point(x, middle - amplitude), true, true);
                context.LineTo(new Point(x + barWidth, middle - amplitude), true, false);
                context.LineTo(new Point(x + barWidth, middle + amplitude), true, false);
                context.LineTo(new Point(x, middle + amplitude), true, false);
            }
        }

        bars.Freeze();

        var fill = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
        };

        var start = fillBrush.Color;
        fill.GradientStops.Add(new GradientStop(Color.FromArgb(70, start.R, start.G, start.B), 0));
        fill.GradientStops.Add(new GradientStop(Color.FromArgb(235, start.R, start.G, start.B), 1));
        fill.Freeze();

        drawing.DrawGeometry(fill, null, bars);
    }
}
