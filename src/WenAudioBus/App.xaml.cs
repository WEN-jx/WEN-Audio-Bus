using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using WenAudioBus.Core;
using WenAudioBus.Core.Settings;
using WenAudioBus.Integration;
using WenAudioBus.Platform;
using WenAudioBus.ViewModels;
using WenAudioBus.Views;

namespace WenAudioBus;

/// <summary>
/// Composition root. WEN is a resident tray program, so it owns its own
/// lifetime: the windows are created once, hidden and shown rather than closed,
/// and the process ends only when the tray's Exit command says so.
/// </summary>
/// <remarks>
/// <para>
/// Startup order matters and is deliberate: settings are read <b>before</b>
/// audio discovery starts, so the saved values are already in hand when the
/// first sessions appear. WEN then stays quiet in the notification area — a
/// sign-in launch must never put a window on screen.
/// </para>
/// </remarks>
public partial class App : Application
{
    /// <summary>
    /// How long the compact panel waits before honouring a focus loss.
    /// </summary>
    /// <remarks>
    /// Clicking away should hide the panel, but so does clicking the tray icon —
    /// and the tray click is itself a show/hide toggle. The shell takes
    /// activation when the tray is pressed, so hiding immediately on focus loss
    /// would hide the panel and then let the toggle show it again, and the
    /// toggle would never appear to turn off. Waiting a moment lets the tray
    /// press arrive first and cancel the hide; the delay is far below the
    /// threshold at which a person would notice the panel lingering.
    /// </remarks>
    private const int CompactHideDelayMilliseconds = 120;

    private SingleInstance? _instance;
    private IDisposable? _remoteQuit;
    private SettingsStore? _settings;
    private MixerViewModel? _viewModel;
    private PlatformAdapter? _platform;
    private TrayIcon? _tray;
    private ContextMenu? _trayMenu;
    private MenuItem? _startupMenuItem;
    private CompactWindow? _compact;
    private CompactWindow? _frame;
    private MenuItem? _frameMenuItem;
    private MixerWindow? _mixer;
    private PluginRackWindow? _rackWindow;
    private MixerSnapshotWindow? _snapshotWindow;
    private SettingsWindow? _settingsWindow;
    private PluginPresetWindow? _presetWindow;
    private DispatcherTimer? _compactHideTimer;
    private string? _startupError;
    private bool _mixerGeometryRestored;

    /// <summary>
    /// True while the process is genuinely ending. Window closing handlers check
    /// this to tell "hide" apart from "really close".
    /// </summary>
    internal static bool IsShuttingDown { get; private set; }

    /// <summary>Asks the resident instance to bring up the full mixer.</summary>
    /// <remarks>
    /// Used by the compact panel's own button. Routed through the dispatcher so
    /// the click finishes first — opening the mixer takes focus away from the
    /// panel, and re-entering the window while its own event handler is still
    /// running is needless risk.
    /// </remarks>
    internal static void RequestFullMixer()
    {
        if (Current is App app)
        {
            app.Dispatcher.BeginInvoke(new Action(app.ShowMixer));
        }
    }

    /// <summary>
    /// Asks the resident instance for one track's plugin chain, in its own window.
    /// </summary>
    /// <remarks>
    /// The last insert cell of a chain longer than the strip. It goes through the composition root
    /// for the same reason the other window requests do: a cell does not own windows, and the chain
    /// it wants to see belongs to the mixer's view model.
    /// </remarks>
    internal static void RequestChainPlugins(string trackKey)
    {
        if (Current is App app)
        {
            app.Dispatcher.BeginInvoke(new Action(() => app.ShowChainPlugins(trackKey)));
        }
    }

    /// <summary>
    /// Asks the resident instance to put a plugin on one track — what an empty insert cell means.
    /// </summary>
    internal static void RequestPluginPicker(string trackKey, string trackName)
    {
        if (Current is App app)
        {
            app.Dispatcher.BeginInvoke(new Action(() => app.ShowPluginPicker(trackKey, trackName)));
        }
    }

    /// <summary>
    /// Asks the resident instance to open one plugin's own window — what a filled insert cell means.
    /// </summary>
    internal static void RequestPluginEditor(string trackKey, string instanceKey)
    {
        if (Current is App app)
        {
            app.Dispatcher.BeginInvoke(new Action(() => app.ShowPluginEditor(trackKey, instanceKey)));
        }
    }

    /// <summary>
    /// Asks the resident instance for the named snapshot library.
    /// </summary>
    /// <remarks>
    /// Both surfaces call this. The library belongs to the mixer's view model, so neither one owns
    /// a copy, and whichever the user is looking at is reading the same shelf.
    /// </remarks>
    internal static void RequestSnapshots()
    {
        if (Current is App app)
        {
            app.Dispatcher.BeginInvoke(new Action(app.ShowSnapshots));
        }
    }

    /// <summary>
    /// Asks the resident instance for one plugin's own presets.
    /// </summary>
    /// <remarks>
    /// The library belongs to the rack, so this only has to find the slot and keep one window. A
    /// cell does not own windows, and a preset saved from the compact panel has to land in the same
    /// library as one saved from the mixer.
    /// </remarks>
    internal static void RequestPluginPresets(string instanceKey)
    {
        if (Current is App app)
        {
            app.Dispatcher.BeginInvoke(new Action(() => app.ShowPluginPresets(instanceKey)));
        }
    }

    /// <summary>
    /// Asks the resident instance for the settings window.
    /// </summary>
    internal static void RequestSettings()
    {
        if (Current is App app)
        {
            app.Dispatcher.BeginInvoke(new Action(app.ShowSettings));
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // 0. A bridge invocation is a second instance of this executable, started by the resident
        //    product to host plugins out of process. It must be recognised before the
        //    single-instance mutex, before the tray and before any window: a bridge that went down
        //    the ordinary startup path would find the resident product, ask it to show its panel,
        //    and exit without hosting anything. See PluginHostRole for why the bridge is this
        //    executable rather than a second project.
        if (PluginHostRole.TryRunBridge(e.Args, Dispatcher))
        {
            return;
        }

        // 0b. A scan child reads one plugin module, answers, and exits. It has to be recognised
        //     here for the same reason as the bridge: it must not take the mutex, start discovery
        //     or touch the tray. The scan runs it once per module so that a module which crashes
        //     (ten of them do, on this machine) costs one entry instead of the whole session.
        if (PluginHostRole.TryRunScanModule(e.Args))
        {
            return;
        }

        // 0c. A view probe answers one question about one plugin: does it create an editor? It is a
        //     diagnostic, and it must run before the mutex for the same reason as the scan child.
        if (PluginHostRole.TryRunViewProbe(e.Args))
        {
            return;
        }

        // 0d. A create probe loads one plugin and processes one block, in a child, so that a plugin
        //     which faults on create is found out before the product loads it in its own process.
        //     Recognised here for the same reason as the others: it must not take the mutex.
        if (PluginHostRole.TryRunCreateProbe(e.Args))
        {
            return;
        }

        // 1. Only one WEN may be resident.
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

        // 1b. The automated verification's exit, and only when the command line asked for it. A
        //     copy started the way a user starts it is not listening, so nothing gains a switch
        //     that could end the product from outside. See RemoteQuit.
        if (RemoteQuit.Requested(e.Args))
        {
            _remoteQuit = RemoteQuit.Arm(
                () => Dispatcher.BeginInvoke(new Action(ExitApplication)));
        }

        // 2. Settings, before anything touches audio, so a session that appears
        //    during the very first enumeration can be restored straight away.
        _settings = SettingsStore.Load(Dispatcher);

        // 2a. The language, before any window exists: the first paint is already in the right one,
        //     so nothing has to be translated after the user has seen it.
        Core.Localization.Strings.Current.SetLanguage(_settings.Settings.Language);

        // 2b. The palette, for the same reason and before the same windows: the first paint is
        //     already the theme the user chose, so no window is ever shown in the other one first.
        Core.Theming.ThemeManager.Apply(_settings.Settings.Theme, force: true);

        // 2c. Tooltips, before any window exists. The delay is applied as each element loads, so
        //     a window created before this ran would keep the system's much shorter default and
        //     the two halves of the product would feel like different programs.
        Controls.ToolTipDelay.Register();

        // 3. Startup registration, driven by the stored preference.
        ApplyStartupRegistration();

        // 4. Model. The restore coordinator is wired inside, against the same
        //    registry the UI uses — there is no second discovery anywhere.
        _viewModel = new MixerViewModel(Dispatcher, _settings);
        _viewModel.Start();

        // Capture plugin chains and flush settings if Windows shuts down or reboots before OnExit runs.
        SessionEnding += OnSessionEnding;

        // Both windows share one view model, so they share the rows, the control
        // objects and the ordering.
        _compact = new CompactWindow { DataContext = _viewModel };
        _mixer = new MixerWindow { DataContext = _viewModel };

        // Clicking away hides the panel; clicking the tray toggles it. See
        // CompactHideDelayMilliseconds for why the two have to be reconciled.
        _compactHideTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(CompactHideDelayMilliseconds),
        };

        _compactHideTimer.Tick += (_, _) =>
        {
            _compactHideTimer.Stop();
            HideCompact();
        };

        _compact.Deactivated += (_, _) => OnCompactDeactivated();

        // The full mixer remembers where the user left it.
        _mixer.LocationChanged += (_, _) => CaptureMixerGeometry();
        _mixer.SizeChanged += (_, _) => CaptureMixerGeometry();

        // The frame is not raised for the mixer, because it is never raised at all: it lives on the
        // desktop layer, below every window, and the mixer opening over it is exactly right. See
        // CompactWindow.UseFrameChrome and Platform/DesktopLayer.

        // 5. Tray.
        _tray = new TrayIcon(ProductInfo.Name);
        _tray.PointerDown += CancelPendingCompactHide;
        _tray.LeftClick += ToggleCompact;
        _tray.RightClick += ShowTrayMenu;

        if (!_tray.Install())
        {
            // Without a tray icon the product would have no entry point at all.
            // Keep running, but leave the full mixer open so nothing is invisible.
            _mixer.Show();
        }

        _instance.Activated += () => Dispatcher.BeginInvoke(new Action(ShowCompact));

        UpdateStartupStatus();

        // 6. Persist whatever the load produced (a first-run default file, or a
        //    recovery) so the user always has a readable settings file.
        _settings.Flush();

        // 7. WEN Audio Platform boundary (docs/V1/v1-scope.md §6.1, B-01 … B-09).
        //    This is the only place in the product that touches the Platform, and
        //    it is deliberately last, deliberately not awaited and deliberately
        //    not retried. The Bus is fully functional with no Platform present,
        //    so a missing host must cost one bounded, off-thread attempt and
        //    nothing else — no retry loop, no background polling, no window on
        //    screen. See docs/Product Constitution.md §9.3.
        _platform = new PlatformAdapter();
        _ = _platform.ConnectAsync();

        // The rack reports probe outcomes as plain data; only this file is allowed to
        // know the Platform exists, so the forwarding lives here, fire-and-forget.
        if (_viewModel is not null)
        {
            _viewModel.Plugins.PluginProbed += OnPluginProbed;
        }

        // Start quiet: WEN is resident in the notification area and shows nothing
        // until the tray asks for the panel. A sign-in launch must not put a
        // window on screen, even if the full mixer was the last thing used.

        // The frame is the one exception, and it is not really one: it is furniture the user put on
        // the desktop, so it comes back where it was left. Nothing appears unless it was asked for.
        if (_frame is null && _settings?.Settings.CompactFrameEnabled == true)
        {
            ToggleFrame();
        }
    }

    // -----------------------------------------------------------------
    // Startup registration
    // -----------------------------------------------------------------

    private void ApplyStartupRegistration()
    {
        if (_settings is null)
        {
            return;
        }

        if (!_settings.Settings.CanSave)
        {
            // The settings file belongs to a newer WEN; do not act on its behalf.
            _startupError = "settings file is from a newer version; startup left untouched";
            return;
        }

        if (_settings.Settings.StartupEnabled)
        {
            if (!StartupRegistration.IsEnabled() && !StartupRegistration.Enable(out var error))
            {
                // Never claim it worked. The failure is recorded and surfaced.
                _startupError = error;
            }
        }
        else if (StartupRegistration.IsEnabled() && !StartupRegistration.Disable(out var error))
        {
            _startupError = error;
        }
    }

    private void ToggleStartup(MenuItem item)
    {
        var enable = item.IsChecked;
        string? error;

        var ok = enable
            ? StartupRegistration.Enable(out error)
            : StartupRegistration.Disable(out error);

        if (ok)
        {
            _startupError = null;
            _settings?.NoteStartup(enable);
        }
        else
        {
            _startupError = error;

            // Show what is actually true, not what was asked for.
            item.IsChecked = StartupRegistration.IsEnabled();
        }

        UpdateStartupStatus();
    }

    private void UpdateStartupStatus()
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_startupError is not null)
        {
            _viewModel.StartupStatus = "error: " + _startupError;
            return;
        }

        _viewModel.StartupStatus = StartupRegistration.IsEnabled() ? "on" : "off";
    }

    // -----------------------------------------------------------------
    // Compact panel
    // -----------------------------------------------------------------

    private void ToggleCompact()
    {
        CancelPendingCompactHide();

        if (_compact is null)
        {
            return;
        }

        if (_compact.IsVisible)
        {
            HideCompact();
            return;
        }

        ShowCompact();
    }

    private void OnCompactDeactivated()
    {
        if (IsShuttingDown || _compact is null || !_compact.IsVisible)
        {
            return;
        }

        // Arm the one-shot hide. A tray press in the meantime cancels it, which
        // is what keeps "click the tray to close the panel" working.
        _compactHideTimer?.Stop();
        _compactHideTimer?.Start();
    }

    private void CancelPendingCompactHide() => _compactHideTimer?.Stop();

    private void ShowCompact()
    {
        CancelPendingCompactHide();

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

        _settings?.NoteUiMode(UiMode.Compact);
    }

    private void HideCompact()
    {
        _compactHideTimer?.Stop();
        _compact?.Hide();
    }

    // -----------------------------------------------------------------
    // Desktop frame
    // -----------------------------------------------------------------

    /// <summary>
    /// Turns the desktop frame on or off, and remembers the answer.
    /// </summary>
    /// <remarks>
    /// A second window over the same view model, not a second panel: the frame has to stay put
    /// while the tray panel comes and goes, and a window cannot be in two places at once. Created
    /// on first use so a user who never asks for it never pays for it.
    /// </remarks>
    private void ToggleFrame()
    {
        EnsureFrame();

        if (_frame is null)
        {
            return;
        }

        if (_frame.IsVisible)
        {
            _frame.Hide();
        }
        else
        {
            _frame.Show();
        }

        // Shown without activating: the frame is a surface to glance at, and taking the focus out
        // of whatever the user was typing in would make it a nuisance the first time it appeared.
        _settings?.NoteCompactFrameEnabled(_frame.IsVisible);

        if (_frameMenuItem is not null)
        {
            _frameMenuItem.IsChecked = _frame.IsVisible;
        }
    }

    private void EnsureFrame()
    {
        if (_frame is not null || _viewModel is null)
        {
            return;
        }

        var savedValue = _settings?.Settings.CompactFrame;

        _frame = new CompactWindow { DataContext = _viewModel };

        // A remembered rectangle is the user's own answer to "how big"; fitting the content on
        // every start would overwrite it with ours.
        _frame.UseFrameChrome(savedValue is not null);
        _frame.SetFrameOpacity(
            _settings?.Settings.CompactFrameOpacity ?? WenSettings.DefaultCompactFrameOpacity);

        _frame.FrameOpacityChanged += (_, value) => _settings?.NoteCompactFrameOpacity(value);
        _frame.FrameCloseRequested += (_, _) => ToggleFrame();

        // The frame remembers where it was left, but only if the last position still overlaps a
        // working area - an unplugged monitor must not strand it off-screen.
        if (savedValue is not null)
        {
            _frame.WindowStartupLocation = WindowStartupLocation.Manual;
            WindowPlacement.TryApplyPhysicalRect(_frame, savedValue.X, savedValue.Y, savedValue.Width, savedValue.Height);
        }
        else
        {
            // First time it is asked for: bottom-right of the working area, clear of the edges and
            // out of the way of whatever is being worked in. Manual, because a centred widget lands
            // in the middle of the desktop and stays in the way of the first thing opened.
            var area = SystemParameters.WorkArea;
            _frame.WindowStartupLocation = WindowStartupLocation.Manual;
            _frame.Left = Math.Max(area.Left, area.Right - _frame.Width - 24);
            _frame.Top = Math.Max(area.Top, area.Bottom - _frame.Height - 24);
        }

        // A remembered size belongs to the channels that were playing when it was chosen; today's
        // may not fit across, and opening with a scroll nobody asked for is worse than being wider.
        _frame.EnsureFitsChannels();

        _frame.LocationChanged += (_, _) => CaptureFrameGeometry();
        _frame.SizeChanged += (_, _) => CaptureFrameGeometry();
    }

    private void CaptureFrameGeometry()
    {
        if (_frame is null || _settings is null || !_frame.IsVisible)
        {
            return;
        }

        if (!WindowPlacement.TryCapturePhysicalRect(_frame, out var x, out var y, out var width, out var height))
        {
            return;
        }

        _settings.NoteCompactFrame(new WindowGeometry
        {
            X = x,
            Y = y,
            Width = width,
            Height = height,
        });
    }

    // -----------------------------------------------------------------
    // Full mixer
    // -----------------------------------------------------------------

    /// <summary>
    /// Opens the plugin rack on one track's chain, in a window of its own.
    /// </summary>
    /// <remarks>
    /// One window is kept and re-pointed rather than one per click: the panel inside owns a native
    /// child window for an embedded editor, and a fresh one on every click would leave that
    /// machinery running once for each click. The chain itself is always the mixer's own view model,
    /// so the window never edits a second copy of the user's settings.
    /// </remarks>
    private void ShowChainPlugins(string trackKey)
    {
        if (_viewModel?.Plugins is not { } rack)
        {
            return;
        }

        if (_rackWindow is null)
        {
            _rackWindow = new PluginRackWindow(rack, trackKey);
        }
        else
        {
            _rackWindow.ShowChain(trackKey);
        }

        _rackWindow.Show();
        _rackWindow.Activate();
    }

    /// <summary>
    /// Opens the named snapshot library in a window of its own.
    /// </summary>
    /// <remarks>
    /// One window is kept and re-shown, like the rack: the library is the mixer's own, so a second
    /// window would be a second view of one shelf rather than a second shelf, and there is nothing
    /// in it that needs a fresh instance.
    /// </remarks>
    /// <summary>
    /// Opens the settings window, or brings the one that exists forward.
    /// </summary>
    /// <remarks>
    /// One window, kept for the life of the process. Closing it hides it, because a settings window
    /// that is rebuilt every time would rebuild its model too, and the point of the model is that it
    /// is the settings store's own view.
    /// </remarks>
    private void ShowSettings()
    {
        if (_settings is null)
        {
            return;
        }

        if (_settingsWindow is null)
        {
            var model = new ViewModels.SettingsViewModel(_settings);

            // The slider drives the frame that is already on the desktop, rather than describing a
            // value the frame will read at the next start.
            model.FrameOpacityChanged += (_, value) => _frame?.SetFrameOpacity(value);

            _settingsWindow = new SettingsWindow
            {
                DataContext = model,
                DataDirectory = _settings.DataDirectory,
            };

            // Closing hides rather than destroys, so the same window comes back with the same model.
            _settingsWindow.Closing += (_, args) =>
            {
                args.Cancel = true;
                _settingsWindow?.Hide();
            };
        }

        if (_mixer?.IsVisible == true)
        {
            _settingsWindow.Owner = _mixer;
        }
        else
        {
            _settingsWindow.Owner = null;
            _settingsWindow.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void ShowSnapshots()
    {
        if (_viewModel is null)
        {
            return;
        }

        if (_snapshotWindow is null)
        {
            _snapshotWindow = new MixerSnapshotWindow(_viewModel.Snapshots);
        }

        if (_mixer?.IsVisible == true)
        {
            _snapshotWindow.Owner = _mixer;
        }
        else
        {
            _snapshotWindow.Owner = null;
            _snapshotWindow.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        _snapshotWindow.Show();
        _snapshotWindow.Activate();
    }

    /// <summary>
    /// Opens one plugin's preset library in a window of its own.
    /// </summary>
    private void ShowPluginPresets(string instanceKey)
    {
        if (_viewModel?.Plugins is not { } rack)
        {
            return;
        }

        if (_presetWindow is null)
        {
            _presetWindow = new PluginPresetWindow(rack.Presets);
        }

        var slot = rack.SelectedChain?.Chain.Slots
            .FirstOrDefault(s => string.Equals(s.InstanceKey, instanceKey, StringComparison.Ordinal));

        _presetWindow.ShowSlot(slot);

        if (_mixer?.IsVisible == true)
        {
            _presetWindow.Owner = _mixer;
        }
        else
        {
            _presetWindow.Owner = null;
            _presetWindow.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        _presetWindow.Show();
        _presetWindow.Activate();
    }

    /// <summary>
    /// Opens the plugin picker for one track: what an empty insert cell does.
    /// </summary>
    /// <remarks>
    /// The picker is modal and inserts through the rack's own path, so this method only decides who
    /// owns it and what happens to the panel underneath. The compact panel hides itself when it
    /// loses focus, which is exactly what happens when the picker appears; if it was the panel the
    /// user was working in, it is brought back afterwards, so the plugin they just added is visible
    /// in its cell.
    /// </remarks>
    private void ShowPluginPicker(string trackKey, string trackName)
    {
        if (_viewModel?.Plugins is not { } rack)
        {
            return;
        }

        bool restorePanel = _compact?.IsVisible == true;

        var picker = new PluginPickerWindow(rack, trackKey, trackName);

        if (_mixer?.IsVisible == true)
        {
            picker.Owner = _mixer;
        }
        else
        {
            picker.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        picker.ShowDialog();

        if (restorePanel)
        {
            ShowCompact();
        }
    }

    /// <summary>
    /// Opens one plugin's own window, from its insert cell.
    /// </summary>
    /// <remarks>
    /// The plugin is shown inside the rack window's editor pane when it offers an interface, because
    /// that is the pane a resize and the plugin's own scaling were built for. A plugin that publishes
    /// no window still gets the pane's place: the row, its parameters and the reason, in its own
    /// words, rather than a click that does nothing.
    /// </remarks>
    private void ShowPluginEditor(string trackKey, string instanceKey)
    {
        if (_viewModel?.Plugins is not { } rack)
        {
            return;
        }

        // The plugin's own window, first and alone. A click on a filled insert cell names one
        // plugin; the chain behind it is a different question the user did not ask. The rack
        // window only opens when there is no window to show — the plugin left the chain, or it
        // has no view — and then it is the useful thing to show, because the parameter list
        // underneath the row is the only surface a viewless plugin has.
        if (rack.OpenPluginWindow(trackKey, instanceKey))
        {
            return;
        }

        if (_rackWindow is null)
        {
            _rackWindow = new PluginRackWindow(rack, trackKey);
        }
        else
        {
            _rackWindow.ShowChain(trackKey);
        }

        _rackWindow.Show();
        _rackWindow.Activate();
        _rackWindow.OpenEditor(instanceKey);
    }

    private void ShowMixer()
    {        if (_mixer is null)
        {
            return;
        }

        if (!_mixerGeometryRestored)
        {
            _mixerGeometryRestored = true;

            // The window centres itself on its first show, and centring recomputes
            // the position, which would silently discard a remembered rectangle.
            // Switch to a manual position before the first show when there is one
            // to honour; a first run keeps the centred default.
            if (_settings?.Settings.FullWindow is not null)
            {
                _mixer.WindowStartupLocation = WindowStartupLocation.Manual;
            }

            RestoreMixerGeometry();
        }

        _mixer.Show();

        if (_mixer.WindowState == WindowState.Minimized)
        {
            _mixer.WindowState = WindowState.Normal;
        }

        _mixer.Activate();

        _settings?.NoteUiMode(UiMode.Full);
    }

    private void RestoreMixerGeometry()
    {
        if (_mixer is null || _settings?.Settings.FullWindow is not { } saved)
        {
            return;
        }

        // Rejected when the remembered rectangle no longer overlaps a working
        // area (for example a monitor that has been unplugged). The window then
        // keeps its declared default instead of landing somewhere odd.
        WindowPlacement.TryApplyPhysicalRect(_mixer, saved.X, saved.Y, saved.Width, saved.Height);
    }

    private void CaptureMixerGeometry()
    {
        if (_mixer is null || _settings is null || !_mixer.IsVisible)
        {
            return;
        }

        if (!WindowPlacement.TryCapturePhysicalRect(_mixer, out var x, out var y, out var width, out var height))
        {
            return;
        }

        _settings.NoteFullWindow(new WindowGeometry
        {
            X = x,
            Y = y,
            Width = width,
            Height = height,
        });
    }

    // -----------------------------------------------------------------
    // Tray menu
    // -----------------------------------------------------------------

    private void ShowTrayMenu()
    {
        if (_tray is null)
        {
            return;
        }

        _trayMenu ??= BuildTrayMenu();

        if (_startupMenuItem is not null)
        {
            // Reflect reality every time the menu opens, in case the shortcut
            // was added or removed outside WEN.
            _startupMenuItem.IsChecked = StartupRegistration.IsEnabled();
        }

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
        menu.Items.Add(MenuItem("打开完整混音器", ShowMixer));

        // The frame: the panel, parked on the desktop, so reaching the mixer does not start with
        // finding the tray icon. Checkable, because it is a thing that is either there or not.
        _frameMenuItem = new MenuItem
        {
            Header = "桌面小框",
            IsCheckable = true,
            IsChecked = _frame?.IsVisible == true,
        };

        _frameMenuItem.Click += (_, _) => ToggleFrame();

        menu.Items.Add(_frameMenuItem);
        menu.Items.Add(new Separator());

        _startupMenuItem = new MenuItem
        {
            Header = "开机自启",
            IsCheckable = true,
            IsChecked = StartupRegistration.IsEnabled(),
        };

        _startupMenuItem.Click += (_, _) => ToggleStartup(_startupMenuItem);

        menu.Items.Add(_startupMenuItem);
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

        CaptureMixerGeometry();
        _settings?.Flush();

        Shutdown();
    }

    /// <summary>
    /// Forwards one probe outcome to the capability catalog. Deliberately not awaited:
    /// the audio path must never wait on a platform round trip, and a vanished host is
    /// simply a failed reply rather than an exception or a retry loop.
    /// </summary>
    private void OnPluginProbed(PluginProbeObservation observation)
    {
        if (_platform is not { IsConnected: true } platform)
        {
            return;
        }

        var payload = new PluginProbePayload
        {
            Cid = observation.ClassId,
            Name = observation.Name,
            Load = observation.Usable
                ? "Loaded"
                : observation.Crashed
                    ? "CrashedHost"
                    : "Failed",
            AudioProcessed = observation.Usable ? true : null,
            Notes = observation.Notes,
        };

        _ = platform.TryReportPluginProbeAsync(payload);
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        // Synchronous flush on shutdown/reboot so newly added plugins and parameters always survive reboot.
        _viewModel?.Plugins.CaptureChains();
        _settings?.Flush();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        IsShuttingDown = true;
        SessionEnding -= OnSessionEnding;

        if (_viewModel is not null)
        {
            _viewModel.Plugins.PluginProbed -= OnPluginProbed;
        }

        _compactHideTimer?.Stop();
        _compactHideTimer = null;

        CaptureMixerGeometry();

        // V2: the plugin chains and their presets are read from the live instances, which is only
        // possible before the children are ended, and then written by the flush below.
        _viewModel?.Plugins.CaptureChains();

        // The audio path goes down before the flush: it is what clears the crash record of the
        // sessions it lowered, and the flush below is the only write this process gets.
        _viewModel?.ShutdownAudioPath();

        // Bounded and synchronous: one small file. Nothing here can hang the exit.
        _settings?.Flush();

        // Closes the pipe if a Platform host ever answered. Never waits on the
        // host and never blocks the exit.
        _platform?.Dispose();
        _platform = null;

        _tray?.Dispose();
        _tray = null;

        _remoteQuit?.Dispose();
        _remoteQuit = null;

        _trayMenu = null;
        _startupMenuItem = null;

        _viewModel?.Dispose();
        _viewModel = null;

        _settings?.Dispose();
        _settings = null;

        _instance?.Dispose();
        _instance = null;

        Core.Theming.ThemeManager.Shutdown();

        base.OnExit(e);
    }
}
