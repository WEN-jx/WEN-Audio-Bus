using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using WenAudioBus.Controls;
using WenAudioBus.Core.Settings;
using WenAudioBus.ViewModels;

namespace WenAudioBus.Views;

/// <summary>
/// The compact mixer panel.
/// </summary>
/// <remarks>
/// <para>
/// Closing it hides it. That is the whole point of the window: WEN stays
/// resident in the tray and keeps controlling volume, and only the tray's Exit
/// command ends the process.
/// </para>
/// <para>
/// The panel also disappears when the user clicks somewhere else. That is
/// handled by the composition root, which owns both the panel and the tray icon
/// and is therefore the only place that can tell "clicked away" apart from
/// "pressed the tray icon".
/// </para>
/// </remarks>
public partial class CompactWindow : Window
{
    private const int WmNcHitTest = 0x0084;
    private const int HtLeft = 10;
    private const int HtRight = 11;
    private const int HtTop = 12;
    private const int HtTopLeft = 13;
    private const int HtTopRight = 14;
    private const int HtBottom = 15;
    private const int HtBottomLeft = 16;
    private const int HtBottomRight = 17;

    /// <summary>How close to an edge a press has to be before it means "resize".</summary>
    private const double ResizeBorder = 6;

    private bool _frameMode;
    private HwndSource? _source;

    public CompactWindow() => InitializeComponent();

    /// <summary>
    /// Raised when the frame's backing plane is made more or less solid, so the composition root
    /// can write it down. The window does not own the settings store.
    /// </summary>
    public event EventHandler<double>? FrameOpacityChanged;

    /// <summary>Raised when the frame's own menu asks for the frame to go away.</summary>
    public event EventHandler? FrameCloseRequested;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _source = (HwndSource?)PresentationSource.FromVisual(this);
        _source?.AddHook(WindowProc);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!App.IsShuttingDown)
        {
            e.Cancel = true;
            Hide();
        }

        base.OnClosing(e);
    }

    /// <summary>
    /// Opens the full mixer. The panel does not do this itself — it asks the
    /// composition root, which owns the window.
    /// </summary>
    /// <summary>
    /// Opens the master chain — output compression and whatever is on the master bus.
    /// </summary>
    /// <remarks>
    /// The compact panel is the surface people actually use, and reaching the output from it used to
    /// mean opening the full mixer first. It is the same rack panel over the same view model, so a
    /// plugin put on the master here is on the master in the mixer.
    /// </remarks>
    private void OnOutput(object sender, RoutedEventArgs e) =>
        App.RequestChainPlugins(PluginRackViewModel.MasterKey);

    /// <summary>
    /// The desktop frame: the same panel, with no window around it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The frame and the tray panel are one window class on purpose - they show the same view
    /// model, so they can never drift apart - but they are two windows, because they have
    /// different jobs. The panel appears on a tray click and goes away when the pointer leaves;
    /// the frame stays where it was put, so reaching for the mixer does not mean finding the tray
    /// first.
    /// </para>
    /// <para>
    /// It shows the application faders and nothing else. The tray panel is the one place that
    /// carries the whole picture - which device the master belongs to, the snapshot shelf, the ways
    /// out - because it is opened on purpose and closed again. Furniture on a desktop is looked at
    /// in passing, so it holds only what changes while the user is not looking at it: the channels
    /// and their levels.
    /// </para>
    /// <para>
    /// Transparent, because a frame that paints a solid rectangle is just a window with the title
    /// bar filed off; and resizable, because how many channels are worth showing is the user's
    /// judgement, not a constant. A frameless window gets neither from the OS, so both are done
    /// here: the plane carries DragMove, and <see cref="WindowProc"/> answers the edges.
    /// </para>
    /// </remarks>
    /// <param name="restoreSize">
    /// True when a rectangle was already remembered. A frame that fits its content on every start
    /// would throw away a size the user chose, which is the one thing a remembered geometry exists
    /// to prevent.
    /// </param>
    public void UseFrameChrome(bool restoreSize)
    {
        _frameMode = true;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        FrameBack.Visibility = Visibility.Visible;

        // Faders only: the device row, the snapshot shelf and the row of ways out stay with the
        // panel they belong to.
        MasterCard.Visibility = Visibility.Collapsed;
        SnapshotShelf.Visibility = Visibility.Collapsed;
        FooterRow.Visibility = Visibility.Collapsed;

        // The frame's own strip: mark, name, fader, switches. The panel's reading of the same
        // channel - level, insert cell - is what the frame exists to leave out.
        ChannelStrip.ItemTemplate = (DataTemplate)FindResource("FrameChannelTemplate");
        ChannelScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;

        // A frameless window has no title bar to grab, so the rim of the plane is the handle.
        Body.Margin = new Thickness(16, 14, 16, 14);

        MinWidth = 210;
        MinHeight = 205;

        if (!restoreSize)
        {
            FitToChannels();
        }

        ContextMenu = BuildFrameMenu();
        PreviewMouseWheel += OnFrameWheel;
    }

    /// <summary>
    /// Sizes the frame to the channels it is showing.
    /// </summary>
    /// <remarks>
    /// Wide enough for every channel in one row - six is the panel's limit - because a frame whose
    /// content has already wrapped is a frame that opens with a scroll it did not need. A strip is
    /// its fifty-eight pixels plus four of margin either side; the rest is the rim.
    /// </remarks>
    public void FitToChannels()
    {
        var count = (DataContext as MixerViewModel)?.CompactChannels.Count ?? 0;

        Width = FrameWidthFor(count);
        Height = 212;
    }

    /// <summary>
    /// The width that shows <paramref name="count"/> strips across.
    /// </summary>
    /// <remarks>
    /// A strip is fifty-eight pixels and four of margin either side; the rest is the rim plus a
    /// couple of pixels of slack, because a strip that lands one pixel over the edge wraps to the
    /// next row and hides every channel after it.
    /// </remarks>
    private static double FrameWidthFor(int count) => 36 + (Math.Max(1, count) * 66);

    /// <summary>
    /// Widens a restored frame so its channels fit across, and never narrows it.
    /// </summary>
    /// <remarks>
    /// The remembered rectangle is the user's, but it was remembered against whatever was playing
    /// at the time. Opening at that size with more channels than it can hold means opening with a
    /// scroll, which is a state nobody chose. The height is left alone because a narrow frame may
    /// deliberately be tall - that is the shape somebody wanted.
    /// </remarks>
    public void EnsureFitsChannels()
    {
        var count = (DataContext as MixerViewModel)?.CompactChannels.Count ?? 0;
        var needed = FrameWidthFor(count);

        if (Width < needed)
        {
            Width = needed;
        }

        // Short enough and the switches under each fader sit on the rounded edge, half cut off.
        if (Height < 205)
        {
            Height = 212;
        }
    }

    /// <summary>
    /// Makes the frame's backing plane more or less solid.
    /// </summary>
    /// <remarks>
    /// Only the plane moves. The cards above it keep their own colours, so a faint frame is still
    /// a readable one: what changes is how much wallpaper comes through the gaps between them.
    /// </remarks>
    public void SetFrameOpacity(double opacity)
    {
        var clamped = Math.Clamp(opacity, WenSettings.MinCompactFrameOpacity, 1.0);

        FrameBack.Opacity = clamped;
        FrameOpacityChanged?.Invoke(this, clamped);
    }

    /// <summary>Ctrl+wheel makes the plane more or less solid, in tenths of a step.</summary>
    private void OnFrameWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_frameMode || (Keyboard.Modifiers & ModifierKeys.Control) == 0)
        {
            return;
        }

        SetFrameOpacity(FrameBack.Opacity + (e.Delta > 0 ? 0.05 : -0.05));
        e.Handled = true;
    }

    /// <summary>
    /// The frame's own menu.
    /// </summary>
    /// <remarks>
    /// Kept to the things a widget needs and the tray does not answer quickly: going to the mixer,
    /// putting the size back, and closing the frame. Not the mix itself - that is the faders, and
    /// they are already on the surface.
    /// </remarks>
    private ContextMenu BuildFrameMenu()
    {
        var menu = new ContextMenu();

        var mixer = new MenuItem { Header = "打开完整 Mixer" };
        mixer.Click += (_, _) => App.RequestFullMixer();
        menu.Items.Add(mixer);

        var fit = new MenuItem { Header = "大小适配当前通道" };
        fit.Click += (_, _) => FitToChannels();
        menu.Items.Add(fit);

        var settings = new MenuItem { Header = "设置…" };
        settings.Click += (_, _) => App.RequestSettings();
        menu.Items.Add(settings);

        menu.Items.Add(new Separator());

        var close = new MenuItem { Header = "关闭小框" };
        close.Click += (_, _) => FrameCloseRequested?.Invoke(this, EventArgs.Empty);
        menu.Items.Add(close);

        return menu;
    }

    /// <summary>
    /// Turns the edges of a frameless window into resize handles.
    /// </summary>
    /// <remarks>
    /// <see cref="WindowStyle.None"/> means Windows draws no frame, and a window with no frame has
    /// no border to drag: every press arrives as a client press. Answering WM_NCHITTEST with the
    /// corner and edge codes hands the job back to the OS, which then runs its own sizing loop -
    /// the same one any ordinary window gets, with no layout code of ours involved.
    /// </remarks>
    private nint WindowProc(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != WmNcHitTest || !_frameMode)
        {
            return 0;
        }

        var screenX = (short)((long)lParam & 0xFFFF);
        var screenY = (short)(((long)lParam >> 16) & 0xFFFF);

        if (!GetWindowRect(hwnd, out var bounds))
        {
            return 0;
        }

        var border = (int)Math.Round(ResizeBorder * VisualTreeHelper.GetDpi(this).DpiScaleX);

        var left = screenX - bounds.Left;
        var right = bounds.Right - screenX;
        var top = screenY - bounds.Top;
        var bottom = bounds.Bottom - screenY;

        if (left < 0 || right < 0 || top < 0 || bottom < 0)
        {
            return 0;
        }

        var onLeft = left <= border;
        var onRight = right <= border;
        var onTop = top <= border;
        var onBottom = bottom <= border;

        var hit = (onLeft, onRight, onTop, onBottom) switch
        {
            (true, _, true, _) => HtTopLeft,
            (_, true, true, _) => HtTopRight,
            (true, _, _, true) => HtBottomLeft,
            (_, true, _, true) => HtBottomRight,
            (true, _, _, _) => HtLeft,
            (_, true, _, _) => HtRight,
            (_, _, true, _) => HtTop,
            (_, _, _, true) => HtBottom,
            _ => 0,
        };

        if (hit == 0)
        {
            return 0;
        }

        handled = true;
        return hit;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint handle, out Rect rect);

    /// <summary>Moves the frame. Only the empty parts of the plane reach this.</summary>
    private void OnFrameDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        // DragMove throws when the button comes up before the drag loop starts, which a fast click
        // does often enough to be worth swallowing rather than turning into a crash report.
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
        }
    }

    /// <summary>
    /// The snapshot shelf: the box itself, pressed where there is no mark under the pointer.
    /// </summary>
    /// <remarks>
    /// One press, one destination - the library - because the shelf is a place the snapshots live
    /// and not a control that produces them. The mark under the pointer swallows its own press, so
    /// recalling a snapshot never opens the library by accident.
    /// </remarks>
    private void OnSnapshotShelfPress(object sender, MouseButtonEventArgs e) => App.RequestSnapshots();

    /// <summary>
    /// Recalls the snapshot whose mark was pressed.
    /// </summary>
    /// <remarks>
    /// One press, one recall: the panel no longer asks the user to open a list first. The same mark
    /// can be pressed again straight away, which matters because recalling one is how whatever has
    /// been changed since gets undone.
    /// </remarks>
    private void OnSnapshotChip(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MixerSnapshotItemViewModel item }
            && DataContext is MixerViewModel model)
        {
            model.Snapshots.Recall(item.Id);
        }
    }

    /// <summary>Settings, from the compact panel: the one place a preference can be changed.</summary>
    private void OnSettings(object sender, RoutedEventArgs e) => App.RequestSettings();

    private void OnOpenFullMixer(object sender, RoutedEventArgs e) => App.RequestFullMixer();
}
