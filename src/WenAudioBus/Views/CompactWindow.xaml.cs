using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using WenAudioBus.Controls;
using WenAudioBus.Core.Localization;
using WenAudioBus.Core.Settings;
using WenAudioBus.Platform;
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
    /// <summary>The frame's height with the channel strips alone: icon, name, fader, switches.</summary>
    /// <remarks>
    /// A constant rather than a measurement because the strips are a fixed template: the same
    /// arithmetic has to run before the window is shown, when nothing has been laid out yet.
    /// </remarks>
    private const double FrameBaseHeight = 212;

    /// <summary>The rim plus a couple of pixels of slack around the strips.</summary>
    private const double FrameBaseWidth = 36;

    /// <summary>The output strip: ninety-two pixels and its margins.</summary>
    private const double FrameOutputWidth = 100;

    /// <summary>One application strip and its margins.</summary>
    private const double FrameStripWidth = 70;

    /// <summary>The band between the channels and the snapshot shelf.</summary>
    private const double FrameShelfGap = 8;

    private bool _frameMode;

    public CompactWindow()
    {
        InitializeComponent();

        // The shelf's height is the one part of the frame that changes while it is open: a fifth
        // snapshot wraps to a second row, and a frame that kept its height would clip the row it
        // just made room for. Only the shelf resizes the frame, so dragging the rim by hand still
        // sticks - the user's rectangle is not overwritten by a layout pass.
        SnapshotShelf.SizeChanged += OnSnapshotShelfSizeChanged;
    }

    /// <summary>
    /// Raised when the frame's backing plane is made more or less solid, so the composition root
    /// can write it down. The window does not own the settings store.
    /// </summary>
    public event EventHandler<double>? FrameOpacityChanged;

    /// <summary>Raised when the frame's own menu asks for the frame to go away.</summary>
    public event EventHandler? FrameCloseRequested;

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
    /// The output strip's device name: which devices there are, and which one is on.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The strip has room for about eight characters of a device name, so the press is where the
    /// whole name and the other devices live. Every device is listed, not only the current one,
    /// because "why is the sound on the monitor" is a question a list answers and a label cannot.
    /// </para>
    /// <para>
    /// Choosing a device here records the one the user wants and then opens the Windows page where
    /// the choice is actually made. WEN cannot move playback between devices without a private
    /// Windows interface, which is a dependency this product decided not to take; a menu item that
    /// silently changed nothing would be worse than one that finishes the job where the job lives.
    /// Picking the device Windows is already on records it and leaves the settings alone.
    /// </para>
    /// </remarks>
    private void OnOutputDeviceClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MixerViewModel model || sender is not FrameworkElement anchor)
        {
            return;
        }

        var menu = new ContextMenu
        {
            PlacementTarget = anchor,
            Placement = PlacementMode.Top,
        };

        menu.Items.Add(new MenuItem
        {
            Header = model.MasterRow?.DeviceName ?? Strings.Current["Compact.OutputDevice"],
            IsEnabled = false,
        });
        menu.Items.Add(new Separator());

        foreach (var device in model.OutputDevices)
        {
            var header = device.IsDefault
                ? device.Name + Strings.Current["Compact.OutputCurrent"]
                : device.Name;

            var item = new MenuItem { Header = header, IsEnabled = device.IsPresent };
            var id = device.Id;
            var isCurrent = device.IsDefault;

            item.Click += (_, _) =>
            {
                model.SetPreferredOutputDevice(id);

                if (!isCurrent)
                {
                    MixerViewModel.OpenWindowsSoundSettings();
                }
            };

            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem
        {
            Header = Strings.Current["Compact.OutputSwitchHint"],
            IsEnabled = false,
        });

        menu.IsOpen = true;
    }

    /// <summary>The snapshot library, from the panel's footer or the frame's menu.</summary>
    private void OnSnapshots(object sender, RoutedEventArgs e) => App.RequestSnapshots();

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
    /// here: a press anywhere that is not a control moves it, and the rim carries a thumb per edge.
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

        // No OS resizing, on purpose: CanResize gives the window a thick frame, and Windows 11
        // draws its own one-pixel border around anything that has one - a light rectangle traced
        // inside a widget that is supposed to have no edges at all. The thumbs below do the work.
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;

        // Bottom of the z-order, not the top. The frame is a piece of the desktop: it is looked at
        // when the desktop is looked at, and covered the moment anything is opened over it. A
        // widget pinned above the editor the user is working in is in the way on every screen at
        // once, which is the one thing desktop furniture must never be.
        //
        // Topmost = false is only half of that - it stops asking to be above, it does not stop the
        // window rising when it is clicked or shown. The desktop layer refuses the rise instead;
        // see Platform/DesktopLayer for why that has to be done inside WM_WINDOWPOSCHANGING.
        Topmost = false;
        SourceInitialized += (_, _) => DesktopLayer.StayAtBottom(this);
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                DesktopLayer.SendToBottom(this);
            }
        };

        FrameBack.Visibility = Visibility.Visible;

        // The panel's horizontal device row and its row of ways out stay with the panel. The output
        // is not lost with them: it is the frame's own first strip, right below.
        MasterCard.Visibility = Visibility.Collapsed;
        FooterRow.Visibility = Visibility.Collapsed;
        CompactEmptyHost.Visibility = Visibility.Collapsed;

        // The shelf stays, and it is the only furniture that does. It is not furniture while it is
        // empty - the box is collapsed until a snapshot puts something in it - and while it holds
        // snapshots it is the fastest way back to a known mix, which is exactly what a glance at
        // the desktop is for. No height limit here: the frame grows instead of scrolling.
        SnapshotScroll.MaxHeight = double.PositiveInfinity;

        // Output first, then the applications: the console's order, and the reading that says what
        // the faders beside it add up to. The two are different types, so one selector picks the
        // strip each one gets.
        if (DataContext is MixerViewModel mixer)
        {
            ChannelStrip.ItemTemplate = null;
            ChannelStrip.ItemTemplateSelector = new FrameStripTemplateSelector
            {
                OutputTemplate = (DataTemplate)FindResource("FrameOutputTemplate"),
                ChannelTemplate = (DataTemplate)FindResource("FrameChannelTemplate"),
            };
            ChannelStrip.ItemsSource = new CompositeCollection
            {
                new CollectionContainer { Collection = new object[] { mixer } },
                new CollectionContainer { Collection = mixer.CompactChannels },
            };
        }
        else
        {
            ChannelStrip.ItemTemplate = (DataTemplate)FindResource("FrameChannelTemplate");
        }

        ChannelScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;

        // A frameless window has no title bar to grab, so the rim of the plane is the handle.
        Body.Margin = new Thickness(16, 14, 16, 14);

        MinWidth = 210;
        MinHeight = 205;

        if (!restoreSize)
        {
            FitToChannels();
        }

        // On the surface, not on the window: a ContextMenu hung on a Window is opened by
        // ContextMenuService on the element that owns it, and a press that lands on a child never
        // reaches the window's own hit test at all.
        FrameSurface.ContextMenu = BuildFrameMenu();
        FrameSurface.PreviewMouseRightButtonDown += OnFrameRightButtonDown;
        PreviewMouseLeftButtonDown += OnFramePress;
        PreviewMouseWheel += OnFrameWheel;
        ResizeFrame.Visibility = Visibility.Visible;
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
        Height = FrameBaseHeight + ShelfHeight();
    }

    /// <summary>
    /// The width that shows the output strip and <paramref name="count"/> channels across.
    /// </summary>
    /// <remarks>
    /// The output strip is not counted as a channel: it is always there and it is wider, because a
    /// device name needs more than an application's icon-and-four-letters. The rest is the rim plus
    /// a couple of pixels of slack, because a strip that lands one pixel over the edge wraps to the
    /// next row and hides every channel after it.
    /// </remarks>
    private static double FrameWidthFor(int count) =>
        FrameBaseWidth + FrameOutputWidth + (Math.Max(1, count) * FrameStripWidth);

    /// <summary>
    /// What the snapshot shelf adds to the frame's height, or nothing when it is not showing.
    /// </summary>
    /// <remarks>
    /// Asked of the element rather than counted from the library: the shelf wraps, so the number of
    /// rows it takes depends on the frame's width, and only the layout knows that.
    /// </remarks>
    private double ShelfHeight() =>
        SnapshotShelf.Visibility == Visibility.Visible ? SnapshotShelf.ActualHeight + FrameShelfGap : 0;

    /// <summary>
    /// Keeps the frame tall enough for the shelf it is now showing.
    /// </summary>
    /// <remarks>
    /// A snapshot saved while the frame is open, or one deleted, changes the shelf's height and
    /// nothing else - so this is the one place the frame resizes itself. It deliberately does not
    /// run on a window resize: the rectangle the user dragged is theirs.
    /// </remarks>
    private void OnSnapshotShelfSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_frameMode)
        {
            return;
        }

        var extra = SnapshotShelf.Visibility == Visibility.Visible
            ? e.NewSize.Height + FrameShelfGap
            : 0;

        // Only grow when the shelf needs more room; never shrink back a frame the user dragged taller.
        var minimum = FrameBaseHeight + extra;
        if (Height < minimum)
        {
            Height = minimum;
        }
    }

    /// <summary>
    /// Widens a restored frame so its channels fit across, and never narrows it.
    /// </summary>
    /// <remarks>
    /// The remembered rectangle is the user's, but it was remembered against whatever was playing
    /// at the time. Opening at that size with more channels than it can hold means opening with a
    /// scroll, which is a state nobody chose. The height is left alone because a narrow frame may
    /// deliberately be tall - that is the shape somebody wanted - but never shorter than the
    /// strips and the shelf need, or the switches under each fader sit on the rounded edge.
    /// </remarks>
    public void EnsureFitsChannels()
    {
        var count = (DataContext as MixerViewModel)?.CompactChannels.Count ?? 0;
        var needed = FrameWidthFor(count);

        if (Width < needed)
        {
            Width = needed;
        }

        var minimum = FrameBaseHeight + ShelfHeight();
        if (Height < minimum)
        {
            Height = minimum;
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

        var mixer = new MenuItem { Header = Strings.Current["Menu.FullMixer"] };
        mixer.Click += (_, _) => App.RequestFullMixer();
        menu.Items.Add(mixer);

        // The second door into the snapshot library. The shelf is the first, but it only exists
        // when there is a snapshot to put on it - and the first one has to be saved from somewhere.
        var snapshots = new MenuItem { Header = Strings.Current["Menu.Snapshots"] };
        snapshots.Click += (_, _) => App.RequestSnapshots();
        menu.Items.Add(snapshots);

        var fit = new MenuItem { Header = Strings.Current["Menu.FitFrame"] };
        fit.Click += (_, _) => FitToChannels();
        menu.Items.Add(fit);

        var settings = new MenuItem { Header = Strings.Current["Menu.Settings"] };
        settings.Click += (_, _) => App.RequestSettings();
        menu.Items.Add(settings);

        menu.Items.Add(new Separator());

        var close = new MenuItem { Header = Strings.Current["Menu.CloseFrame"] };
        close.Click += (_, _) => FrameCloseRequested?.Invoke(this, EventArgs.Empty);
        menu.Items.Add(close);

        return menu;
    }

    /// <summary>
    /// Drags one edge or corner, so the frame can be any size the user wants.
    /// </summary>
    /// <remarks>
    /// The arithmetic is done here rather than by Windows, because a layered window - which is what
    /// a transparent frame is - never hands WM_NCHITTEST to the window procedure, so the usual
    /// trick of answering with the corner codes has nothing to answer. A thumb per edge is also
    /// the only way to keep the minimum enforceable while the window has no frame.
    /// </remarks>
    private void OnResizeThumb(object sender, DragDeltaEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string edge })
        {
            return;
        }

        var horizontal = e.HorizontalChange;
        var vertical = e.VerticalChange;

        if (edge.Contains("left", StringComparison.Ordinal) && Width - horizontal >= MinWidth)
        {
            Left += horizontal;
            Width -= horizontal;
        }
        else if (edge.Contains("right", StringComparison.Ordinal))
        {
            Width = Math.Max(MinWidth, Width + horizontal);
        }

        if (edge.Contains("top", StringComparison.Ordinal) && Height - vertical >= MinHeight)
        {
            Top += vertical;
            Height -= vertical;
        }
        else if (edge.Contains("bottom", StringComparison.Ordinal))
        {
            Height = Math.Max(MinHeight, Height + vertical);
        }
    }

    /// <summary>
    /// Wakes the frame up for its own menu.
    /// </summary>
    /// <remarks>
    /// The frame is shown without activation, because a widget that takes the focus out of whatever
    /// the user is typing in is a nuisance. A menu, though, is a popup, and a popup opened by an
    /// inactive window closes the moment it is drawn. So the one gesture that is unambiguously a
    /// request to interact with the frame is also the one that activates it.
    /// </remarks>
    private void OnFrameRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_frameMode && !IsActive)
        {
            Activate();
        }
    }

    /// <summary>
    /// Moves the frame.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Everywhere, not just on the rim. The press is taken at the window, before the element under
    /// the pointer sees it, and it is given back to that element whenever the point belongs to a
    /// control - a fader, a switch, a scroll bar - or falls inside the ring around a fader. Anything
    /// else is plane, and plane means move.
    /// </para>
    /// <para>
    /// Taken in preview rather than by the plane's own handler because the plane is the bottom of
    /// the stack: a press over the scroll viewer, a strip's padding or the space between two strips
    /// never reaches it, or reaches it after the element that owns the point has already handled the
    /// gesture. Asking "is there a control here" at the top is the only place the whole surface is
    /// still one surface.
    /// </para>
    /// </remarks>
    private void OnFramePress(object sender, MouseButtonEventArgs e)
    {
        if (!_frameMode || e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        if (FrameDragPolicy.IsControl(e.OriginalSource as DependencyObject))
        {
            return;
        }

        // The shelf is a border, not a control, and its press means "open the library". Without
        // this it would be read as plane and answer by moving the window - a box that drags the
        // frame when it is pressed instead of opening what it holds.
        if (IsWithinShelf(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (FrameDragPolicy.WithinFaderClearance(e.GetPosition(this), FaderBounds()))
        {
            return;
        }

        // The press is consumed so the element underneath does not also act on it: a frame that
        // moved and then scrolled, or moved and then jumped a fader, is two answers to one press.
        e.Handled = true;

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
    /// True when the pressed element sits inside the snapshot shelf.
    /// </summary>
    /// <remarks>
    /// Walked up from whatever was hit, the same way the control test is, because the shelf's
    /// content is a scroll viewer and a row of buttons: the press is rarely on the border itself.
    /// </remarks>
    private bool IsWithinShelf(DependencyObject? node)
    {
        while (node is not null and not Window)
        {
            if (ReferenceEquals(node, SnapshotShelf))
            {
                return true;
            }

            node = node is Visual
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }

        return false;
    }

    /// <summary>
    /// Where the frame's faders are, in window coordinates.
    /// </summary>
    /// <remarks>
    /// Asked at every press rather than cached: the frame is resized, the channel count changes
    /// while it is open, and a rectangle remembered from the last layout is a ring drawn in the
    /// wrong place - which is the one failure that would make a fader unreachable.
    /// </remarks>
    private List<Rect> FaderBounds()
    {
        var bounds = new List<Rect>();
        CollectFaders(ChannelStrip, bounds);
        return bounds;
    }

    private void CollectFaders(DependencyObject node, List<Rect> bounds)
    {
        if (node is Slider { IsVisible: true } slider)
        {
            bounds.Add(slider.TransformToAncestor(this).TransformBounds(new Rect(slider.RenderSize)));
        }

        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            CollectFaders(VisualTreeHelper.GetChild(node, i), bounds);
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
