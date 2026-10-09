using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using WenAudioBus.Core;
using WenAudioBus.Platform;
using WenAudioBus.ViewModels;
using WenAudioBus.Views;

namespace WenAudioBus;

/// <summary>
/// Composition root. WEN is a resident tray program, so it owns its own
/// lifetime: the windows are created once, hidden and shown rather than closed,
/// and the process ends only when the tray's Exit command says so.
/// </summary>
public partial class App : Application
{
    private SingleInstance? _instance;
    private MixerViewModel? _viewModel;
    private TrayIcon? _tray;
    private ContextMenu? _trayMenu;
    private CompactWindow? _compact;
    private MixerWindow? _mixer;

    /// <summary>
    /// True while the process is genuinely ending. Window closing handlers check
    /// this to tell "hide" apart from "really close".
    /// </summary>
    internal static bool IsShuttingDown { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        _instance = SingleInstance.Acquire();

        if (!_instance.IsPrimary)
        {
            // Another WEN is already resident. Ask it to show itself, then leave
            // without starting a second discovery, tray icon or audio controller.
            _instance.SignalPrimary();
            _instance.Dispose();
            _instance = null;

            Shutdown();
            return;
        }

        _viewModel = new MixerViewModel(Dispatcher);
        _viewModel.Start();

        // Both windows share one view model, so they share the rows, the control
        // objects and the ordering. There is no second discovery anywhere.
        _compact = new CompactWindow { DataContext = _viewModel };
        _mixer = new MixerWindow { DataContext = _viewModel };

        _tray = new TrayIcon(ProductInfo.Name);
        _tray.LeftClick += ToggleCompact;
        _tray.RightClick += ShowTrayMenu;

        if (!_tray.Install())
        {
            // Without a tray icon the product would have no entry point at all.
            // Keep running, but leave the full mixer open so nothing is invisible.
            _mixer.Show();
        }

        _instance.Activated += () => Dispatcher.BeginInvoke(new Action(ShowCompact));

        // Start quiet: WEN is resident in the notification area and shows nothing
        // until the tray asks for the panel. Launching WEN again is the other way
        // in — the second launch activates this instance and the panel appears.
    }

    private void ToggleCompact()
    {
        if (_compact is null)
        {
            return;
        }

        if (_compact.IsVisible)
        {
            _compact.Hide();
            return;
        }

        ShowCompact();
    }

    private void ShowCompact()
    {
        if (_compact is null)
        {
            return;
        }

        // Place it against the notification area, inside the working area.
        WindowPlacement.PlaceNearCursor(_compact);

        _compact.Show();

        if (_compact.WindowState == WindowState.Minimized)
        {
            _compact.WindowState = WindowState.Normal;
        }

        _compact.Activate();

        // A tray click does not make our process foreground, so Activate alone can
        // be ignored. Flipping Topmost for one frame is the standard way to bring
        // the panel up reliably.
        _compact.Topmost = true;
        _compact.Topmost = false;
    }

    private void ShowMixer()
    {
        if (_mixer is null)
        {
            return;
        }

        _mixer.Show();

        if (_mixer.WindowState == WindowState.Minimized)
        {
            _mixer.WindowState = WindowState.Normal;
        }

        _mixer.Activate();
    }

    private void ShowTrayMenu()
    {
        if (_tray is null)
        {
            return;
        }

        _trayMenu ??= BuildTrayMenu();

        // A WPF menu opened from a tray click only dismisses correctly when our
        // process owns the foreground.
        _tray.TakeForeground();

        _trayMenu.Placement = PlacementMode.MousePoint;
        _trayMenu.IsOpen = true;
    }

    private ContextMenu BuildTrayMenu()
    {
        var menu = new ContextMenu();

        menu.Items.Add(MenuItem("打开 WEN Audio Bus", ShowCompact));
        menu.Items.Add(MenuItem("打开完整 Mixer", ShowMixer));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem("退出", ExitApplication));

        return menu;
    }

    private static MenuItem MenuItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private void ExitApplication()
    {
        IsShuttingDown = true;
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        IsShuttingDown = true;

        _tray?.Dispose();
        _tray = null;

        _trayMenu = null;

        _viewModel?.Dispose();
        _viewModel = null;

        _instance?.Dispose();
        _instance = null;

        base.OnExit(e);
    }
}
