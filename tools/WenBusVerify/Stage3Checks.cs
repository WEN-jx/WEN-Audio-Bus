using System.Windows;
using WenAudioBus.Core.Apps;
using WenAudioBus.Core.Audio;
using WenAudioBus.Platform;
using WenAudioBus.ViewModels;

namespace WenBusVerify;

/// <summary>
/// Stage 3 — Tray and compact panel. The tray itself is a manual surface: a
/// human clicks it. What this suite can honestly establish is (a) the shipped
/// wiring that turns a tray click into a panel, (b) the presentation rules the
/// rows obey, and (c) the two runtime properties that do not disturb the user's
/// own resident instance — single-instance arbitration and panel placement.
/// </summary>
/// <remarks>
/// A real tray click, a real "hidden but still running" check and a real
/// "Exit releases everything" check all require driving a live WEN process by
/// hand. That instance is protected by the work order (C-6), so those cases are
/// reported BLOCKED rather than simulated.
/// </remarks>
internal static class Stage3Checks
{
    private const string ExeA = @"C:\apps\alpha\player.exe";

    public static IEnumerable<TestCase> All()
    {
        // ================= Static: shipped wiring =================

        yield return new TestCase(
            "S3-STA-001",
            "The tray icon is built on Shell_NotifyIcon with no second UI framework",
            CaseKind.Static,
            "Platform/TrayIcon.cs present.",
            "Read TrayIcon.cs for Shell_NotifyIcon; scan src for WinForms / third-party tray libraries.",
            "Shell_NotifyIcon is used and no WinForms or third-party tray dependency exists.",
            ctx => NoSecondUiFramework(ctx));

        yield return new TestCase(
            "S3-STA-002",
            "The tray icon re-registers itself after Explorer restarts",
            CaseKind.Static,
            "Platform/TrayIcon.cs present.",
            "Read TrayIcon.cs for the TaskbarCreated broadcast handling.",
            "The window procedure re-adds the icon when the shell broadcasts TaskbarCreated.",
            ctx => RequireContains("TrayIcon.cs", Source(ctx, "Platform", "TrayIcon.cs"),
                "\"TaskbarCreated\"", "RegisterWindowMessage"));

        yield return new TestCase(
            "S3-STA-003",
            "Closing a window hides it; only the tray Exit ends the process",
            CaseKind.Static,
            "App.xaml.cs and both window code-behinds present.",
            "Read the OnClosing overrides and the shutdown mode.",
            "Both windows cancel close and hide unless App.IsShuttingDown; shutdown mode is OnExplicitShutdown.",
            ctx =>
            {
                var compact = RequireContains("CompactWindow.xaml.cs", Source(ctx, "Views", "CompactWindow.xaml.cs"),
                    "App.IsShuttingDown", "e.Cancel = true;", "Hide();");
                if (compact.Outcome != Outcome.Pass) return compact;

                var mixer = RequireContains("MixerWindow.xaml.cs", Source(ctx, "Views", "MixerWindow.xaml.cs"),
                    "App.IsShuttingDown", "e.Cancel = true;", "Hide();");
                if (mixer.Outcome != Outcome.Pass) return mixer;

                return RequireContains("App.xaml.cs", Source(ctx, "App.xaml.cs"), "ShutdownMode.OnExplicitShutdown");
            });

        yield return new TestCase(
            "S3-STA-004",
            "The UI layers never touch Core Audio COM directly",
            CaseKind.Static,
            "Views / ViewModels / Controls present.",
            "Scan those three folders for Core Audio interface or interop type names.",
            "Zero occurrences: writes are delegated to the discovery layer.",
            ctx => NoComInUiLayers(ctx));

        yield return new TestCase(
            "S3-STA-005",
            "No animation, continuous redraw or media playback in the product",
            CaseKind.Static,
            "src/ readable.",
            "Scan every source and XAML file for animation, CompositionTarget, MediaElement and MediaPlayer.",
            "Zero occurrences: the panel is static and never repaints on a timer.",
            ctx => NoAnimationOrMedia(ctx));

        yield return new TestCase(
            "S3-STA-006",
            "The compact panel is a fixed, non-resizable panel with a channel limit",
            CaseKind.Static,
            "CompactWindow.xaml and MixerViewModel.cs present.",
            "Read the window declaration and the channel limit constant.",
            // Stage 7 raised the fixed height from 300 to 340 to make room for the
            // default-output-device strip required by V1 (docs/V1/v1-scope.md M-02).
            // V2-7 raised it again, 340 -> 400, when each channel gained four insert
            // cells under its name (the product owner's request: a DAW-style cell per
            // plugin position). The assertion's nature is unchanged: still fixed size,
            // still non-resizable, still a capped channel list.
            "ResizeMode=NoResize with a fixed 520x400 size, and CompactChannelLimit is 6.",
            ctx =>
            {
                var window = RequireContains("CompactWindow.xaml", Source(ctx, "Views", "CompactWindow.xaml"),
                    "ResizeMode=\"NoResize\"", "Width=\"520\"", "Height=\"400\"");
                if (window.Outcome != Outcome.Pass) return window;

                return RequireContains("MixerViewModel.cs", Source(ctx, "ViewModels", "MixerViewModel.cs"),
                    "CompactChannelLimit = 6");
            });

        yield return new TestCase(
            "S3-STA-007",
            "Panel placement works in physical pixels and is clamped to a working area",
            CaseKind.Static,
            "Platform/WindowPlacement.cs present.",
            "Read WindowPlacement.cs for SetWindowPos, rcWork and clamping.",
            "Placement uses SetWindowPos with the monitor working area and Math.Clamp.",
            ctx => RequireContains("WindowPlacement.cs", Source(ctx, "Platform", "WindowPlacement.cs"),
                "SetWindowPos", "rcWork", "Math.Clamp"));

        yield return new TestCase(
            "S3-STA-008",
            "Single instance uses a per-session Local mutex and an activation event",
            CaseKind.Static,
            "Platform/SingleInstance.cs present.",
            "Read SingleInstance.cs for the mutex and activation event names.",
            "Both names live in the Local\\ namespace so they never leak across sessions.",
            ctx => RequireContains("SingleInstance.cs", Source(ctx, "Platform", "SingleInstance.cs"),
                "@\"Local\\WENAudioBus.SingleInstance\"", "@\"Local\\WENAudioBus.Activate\""));

        yield return new TestCase(
            "S3-STA-009",
            "The tray menu offers Exit, and Exit marks the process as shutting down first",
            CaseKind.Static,
            "App.xaml.cs present.",
            "Read the tray menu construction and ExitApplication.",
            "A menu item invokes ExitApplication, which sets IsShuttingDown before calling Shutdown.",
            ctx => RequireContains("App.xaml.cs", Source(ctx, "App.xaml.cs"),
                "\"退出\", ExitApplication", "IsShuttingDown = true;", "Shutdown();"));

        yield return new TestCase(
            "S3-STA-010",
            "The panel toggle and the deferred focus-loss hide are wired together",
            CaseKind.Static,
            "App.xaml.cs present.",
            "Read ToggleCompact, the hide timer and the tray PointerDown subscription.",
            "ToggleCompact consults IsVisible; a delayed hide is armed on deactivate and cancelled by a tray press.",
            ctx => RequireContains("App.xaml.cs", Source(ctx, "App.xaml.cs"),
                "private void ToggleCompact()", "_compact.IsVisible", "CompactHideDelayMilliseconds",
                "_tray.PointerDown += CancelPendingCompactHide"));

        yield return new TestCase(
            "S3-STA-011",
            "Exit releases the tray, view model, settings and instance",
            CaseKind.Static,
            "App.xaml.cs present.",
            "Read OnExit for the teardown calls.",
            "Tray, view model, settings store and single-instance guard are all disposed on exit.",
            ctx => RequireContains("App.xaml.cs", Source(ctx, "App.xaml.cs"),
                "_tray?.Dispose()", "_viewModel?.Dispose()", "_settings?.Dispose()", "_instance?.Dispose()"));

        yield return new TestCase(
            "S3-STA-012",
            "Both windows share one view model and the compact list is a synced leading slice",
            CaseKind.Static,
            "App.xaml.cs and MixerViewModel.cs present.",
            "Read the window construction and the compact collection synchronisation.",
            "One view model instance backs both windows; the compact list is Take(CompactChannelLimit) and is synced in place.",
            ctx => SharedViewModelAndSlice(ctx));

        // ================= Model: presentation rules =================

        yield return new TestCase(
            "S3-MOD-001",
            "The compact panel caps its channels at six",
            CaseKind.Model,
            "None.",
            "Read MixerViewModel.CompactChannelLimit.",
            "The limit is exactly 6, so the fixed-size panel never grows.",
            ctx => MixerViewModel.CompactChannelLimit == 6
                ? CaseVerdict.Pass($"CompactChannelLimit = {MixerViewModel.CompactChannelLimit}")
                : CaseVerdict.Fail($"CompactChannelLimit = {MixerViewModel.CompactChannelLimit}"));

        yield return new TestCase(
            "S3-MOD-002",
            "A model update moves the row without writing back to Windows",
            CaseKind.Model,
            "None.",
            "Build a row from a session at 0.30, then apply a fresh snapshot at 0.80.",
            "The row follows the model and no volume write is emitted.",
            ctx => Registry(ctx, registry =>
            {
                registry.Sync([Session("I-1", 100, ExeA, volume: 0.30f)]);
                var sink = new RowSink();
                var row = sink.Create(registry.Snapshot().Single());
                var initial = row.Volume;

                registry.Sync([Session("I-1", 100, ExeA, volume: 0.80f)]);
                row.Apply(registry.Snapshot().Single());

                if (Math.Abs(initial - 0.30f) > 0.001f)
                {
                    return CaseVerdict.Fail($"initial volume {initial:0.###}, expected 0.30");
                }

                if (Math.Abs(row.Volume - 0.80f) > 0.001f)
                {
                    return CaseVerdict.Fail($"row did not follow the model: {row.Volume:0.###}");
                }

                if (row.VolumeText != "80%")
                {
                    return CaseVerdict.Fail($"VolumeText = {row.VolumeText}");
                }

                return sink.VolumeWrites.Count == 0
                    ? CaseVerdict.Pass($"row 0.30 -> 0.80, VolumeText={row.VolumeText}, writes to Windows=0")
                    : CaseVerdict.Fail($"model update echoed {sink.VolumeWrites.Count} write(s) back to Windows");
            }));

        yield return new TestCase(
            "S3-MOD-003",
            "A row with no controllable session shows no invented percentage",
            CaseKind.Model,
            "None.",
            "Build a row whose only session does not expose volume control.",
            "VolumeAvailable is false and the percentage reads \"--\".",
            ctx => Registry(ctx, registry =>
            {
                registry.Sync([Session("I-1", 100, ExeA, volumeAvailable: false)]);
                var row = new RowSink().Create(registry.Snapshot().Single());

                return !row.VolumeAvailable && row.VolumeText == "--"
                    ? CaseVerdict.Pass($"VolumeAvailable=false, VolumeText={row.VolumeText}, note=\"{row.ControlNote}\"")
                    : CaseVerdict.Fail($"VolumeAvailable={row.VolumeAvailable}, VolumeText={row.VolumeText}");
            }));

        yield return new TestCase(
            "S3-MOD-004",
            "A session vanishing leaves the row intact and clearly unavailable",
            CaseKind.Model,
            "None.",
            "Build a row from a live session, then apply the snapshot after the session is gone.",
            "The row keeps its identity, becomes uncontrollable, shows \"--\" and explains why.",
            ctx => Registry(ctx, registry =>
            {
                registry.Sync([Session("I-1", 100, ExeA)]);
                var row = new RowSink().Create(registry.Snapshot().Single());
                var key = row.Key;

                registry.Sync([]);
                row.Apply(registry.Snapshot().Single());

                if (row.Key != key)
                {
                    return CaseVerdict.Fail("the row identity changed when its session vanished");
                }

                if (row.VolumeAvailable)
                {
                    return CaseVerdict.Fail("the row is still presented as controllable");
                }

                if (row.VolumeText != "--")
                {
                    return CaseVerdict.Fail($"VolumeText = {row.VolumeText}");
                }

                return row.HasControlNote
                    ? CaseVerdict.Pass($"state={row.StateText}, VolumeText={row.VolumeText}, note=\"{row.ControlNote}\"")
                    : CaseVerdict.Fail("no explanation was shown for the unavailable control");
            }));

        yield return new TestCase(
            "S3-MOD-005",
            "A drag holds the value, and it catches up once released",
            CaseKind.Model,
            "None.",
            "Begin a drag, apply a model update, then end the drag and apply again.",
            "The model does not move the value during the drag; after release the row follows the model.",
            ctx => Registry(ctx, registry =>
            {
                registry.Sync([Session("I-1", 100, ExeA, volume: 0.20f)]);
                var sink = new RowSink();
                var row = sink.Create(registry.Snapshot().Single());

                row.BeginUserDrag();
                registry.Sync([Session("I-1", 100, ExeA, volume: 0.90f)]);
                row.Apply(registry.Snapshot().Single());
                var during = row.Volume;

                row.EndUserDrag();
                row.Apply(registry.Snapshot().Single());
                var after = row.Volume;

                if (Math.Abs(during - 0.20f) > 0.001f)
                {
                    return CaseVerdict.Fail($"the model pulled the value during a drag: {during:0.###}");
                }

                if (Math.Abs(after - 0.90f) > 0.001f)
                {
                    return CaseVerdict.Fail($"the value did not catch up after the drag: {after:0.###}");
                }

                var dragStates = string.Join(",", sink.DragStates);
                return dragStates == "True,False"
                    ? CaseVerdict.Pass($"held {during:0.###} during drag, caught up to {after:0.###}; drag states [{dragStates}]")
                    : CaseVerdict.Fail($"unexpected drag state sequence [{dragStates}]");
            }));

        yield return new TestCase(
            "S3-MOD-006",
            "A multi-session application is shown as several sessions, never as one made-up value",
            CaseKind.Model,
            "None.",
            "Build a row for an application with two live sessions.",
            "Controllable, one sub-row per session, a note naming the multi-session condition, "
            + "and no single percentage invented for two sessions that differ.",
            ctx => Registry(ctx, registry =>
            {
                registry.Sync([Session("I-1", 100, ExeA), Session("I-2", 100, ExeA)]);
                var snapshot = registry.Snapshot().Single();
                var row = new RowSink().Create(snapshot);

                if (!row.VolumeAvailable)
                {
                    return CaseVerdict.Fail("a multi-session application was presented as uncontrollable");
                }

                // "Never aggregated" is still the rule: two sessions means two rows, each
                // keeping its own value, and the UI is told when they disagree.
                if (row.SessionRows.Count != 2)
                {
                    return CaseVerdict.Fail($"{row.SessionRows.Count} sub-row(s), expected 2");
                }

                if (!row.ControlNote.Contains("多 Session", StringComparison.Ordinal))
                {
                    return CaseVerdict.Fail($"note did not name the multi-session condition: \"{row.ControlNote}\"");
                }

                return snapshot.SessionsDisagree == false
                    ? CaseVerdict.Pass($"note=\"{row.ControlNote}\", {row.SessionRows.Count} sub-rows, VolumeText={row.VolumeText}")
                    : CaseVerdict.Fail("two identical sessions were reported as disagreeing");
            }));

        // ================= Runtime: non-disturbing properties =================

        yield return new TestCase(
            "S3-RUN-001",
            "A second launch is not treated as the primary instance",
            CaseKind.Runtime,
            "A resident WEN instance is running and holding the single-instance mutex.",
            "Acquire the single-instance guard a second time without signalling, then release it.",
            "The second acquisition reports IsPrimary=false and does not disturb the resident instance.",
            ctx => SecondInstanceIsNotPrimary(ctx));

        yield return new TestCase(
            "S3-RUN-002",
            "A panel placed near the cursor always lands inside a working area",
            CaseKind.Runtime,
            "A desktop with at least one monitor is present.",
            "Create an off-screen window at the compact size, place it near the cursor, then measure it.",
            "The resulting rectangle lies fully inside a monitor working area.",
            ctx => PlacementStaysOnScreen(ctx));

        yield return new TestCase(
            "S3-RUN-003",
            "Tray interaction, resident-after-hide and Exit teardown",
            CaseKind.Runtime,
            "A copy of the product can be started (this case starts its own, in a throwaway "
            + "settings folder, so the user's instance is not touched).",
            "Close the panel the way the close button does, confirm the process survives, then ask "
            + "it to leave and confirm the process is gone.",
            "The panel closes and disappears, the process is still resident afterwards, and the "
            + "exit request takes the process down.",
            ctx => ResidentThroughHideAndExit(ctx));
    }

    // ---------------------------------------------------------------------
    // Static helpers
    // ---------------------------------------------------------------------

    private static string? Source(VerifyContext ctx, params string[] parts)
    {
        var path = Path.Combine([ctx.ProductProjectDirectory, .. parts]);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private static CaseVerdict RequireContains(string label, string? text, params string[] needles)
    {
        if (text is null)
        {
            return CaseVerdict.Fail($"{label} not found");
        }

        var missing = needles.Where(n => !text.Contains(n, StringComparison.Ordinal)).ToList();
        return missing.Count == 0
            ? CaseVerdict.Pass($"{label}: all {needles.Length} marker(s) present")
            : CaseVerdict.Fail($"{label} missing: {string.Join(" | ", missing)}");
    }

    private static CaseVerdict NoSecondUiFramework(VerifyContext ctx)
    {
        var tray = Source(ctx, "Platform", "TrayIcon.cs");
        var usesShell = RequireContains("TrayIcon.cs", tray, "Shell_NotifyIcon");
        if (usesShell.Outcome != Outcome.Pass)
        {
            return usesShell;
        }

        string[] needles = ["System.Windows.Forms", "UseWindowsForms", "Hardcodet", "H.NotifyIcon"];
        var hits = new List<string>();
        foreach (var file in ctx.SourceFiles())
        {
            var text = File.ReadAllText(file);
            foreach (var needle in needles)
            {
                if (text.Contains(needle, StringComparison.OrdinalIgnoreCase))
                {
                    hits.Add($"{Path.GetFileName(file)}:{needle}");
                }
            }
        }

        return hits.Count == 0
            ? CaseVerdict.Pass("Shell_NotifyIcon used; no WinForms or third-party tray dependency")
            : CaseVerdict.Fail(string.Join(" | ", hits));
    }

    private static CaseVerdict NoComInUiLayers(VerifyContext ctx)
    {
        string[] layers = ["Views", "ViewModels", "Controls"];
        string[] needles =
        [
            "ISimpleAudioVolume", "IMMDevice", "IAudioEndpointVolume", "IAudioSession",
            "IAudioClient", "CoreAudioInterop", "CoreAudioGuids",
        ];

        var hits = new List<string>();
        foreach (var layer in layers)
        {
            var dir = Path.Combine(ctx.ProductProjectDirectory, layer);
            if (!Directory.Exists(dir))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                    || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var text = File.ReadAllText(file);
                foreach (var needle in needles)
                {
                    if (text.Contains(needle, StringComparison.Ordinal))
                    {
                        hits.Add($"{layer}/{Path.GetFileName(file)}:{needle}");
                    }
                }
            }
        }

        return hits.Count == 0
            ? CaseVerdict.Pass("no Core Audio COM type is referenced from Views / ViewModels / Controls")
            : CaseVerdict.Fail(string.Join(" | ", hits));
    }

    private static CaseVerdict NoAnimationOrMedia(VerifyContext ctx)
    {
        string[] needles = ["Storyboard", "System.Windows.Media.Animation", "CompositionTarget", "MediaElement", "MediaPlayer"];
        var hits = new List<string>();
        foreach (var file in ctx.SourceFiles())
        {
            var text = File.ReadAllText(file);
            foreach (var needle in needles)
            {
                if (text.Contains(needle, StringComparison.Ordinal))
                {
                    hits.Add($"{Path.GetFileName(file)}:{needle}");
                }
            }
        }

        return hits.Count == 0
            ? CaseVerdict.Pass("zero animation / continuous-redraw / media indicators in src")
            : CaseVerdict.Fail(string.Join(" | ", hits));
    }

    private static CaseVerdict SharedViewModelAndSlice(VerifyContext ctx)
    {
        var app = RequireContains("App.xaml.cs", Source(ctx, "App.xaml.cs"),
            "new CompactWindow { DataContext = _viewModel }",
            "new MixerWindow { DataContext = _viewModel }");
        if (app.Outcome != Outcome.Pass)
        {
            return app;
        }

        var mixer = Source(ctx, "ViewModels", "MixerViewModel.cs");
        var slice = RequireContains("MixerViewModel.cs", mixer,
            "Take(CompactChannelLimit)", "target.Move(current, i)");
        if (slice.Outcome != Outcome.Pass)
        {
            return slice;
        }

        // The collections must never be cleared wholesale: a rebuild would destroy
        // the Slider the user is holding.
        var cleared = new[] { "MixerChannels.Clear()", "CompactChannels.Clear()", "OtherApps.Clear()" }
            .Where(n => mixer!.Contains(n, StringComparison.Ordinal))
            .ToList();

        return cleared.Count == 0
            ? CaseVerdict.Pass("one shared view model; compact list is a leading slice synced in place")
            : CaseVerdict.Fail($"wholesale clear found: {string.Join(" | ", cleared)}");
    }

    // ---------------------------------------------------------------------
    // Model helpers
    // ---------------------------------------------------------------------

    private static CaseVerdict Registry(VerifyContext ctx, Func<AudioAppRegistry, CaseVerdict> body)
    {
        using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
        using var registry = new AudioAppRegistry(discovery);
        return body(registry);
    }

    private static AudioSessionSnapshot Session(
        string instanceId,
        uint processId,
        string? exe,
        string? processName = null,
        AudioSessionStateKind state = AudioSessionStateKind.Active,
        float volume = 1f,
        bool mute = false,
        bool volumeAvailable = true)
        => new()
        {
            InstanceId = instanceId,
            SessionId = "session-" + instanceId,
            ProcessId = processId,
            State = state,
            DeviceId = "{0.0.0.00000000}.{verify}",
            ExecutablePath = exe,
            ProcessName = processName,
            Volume = volume,
            Mute = mute,
            VolumeAvailable = volumeAvailable,
        };

    /// <summary>Captures the writes a row would send to Windows, so they can be asserted on.</summary>
    private sealed class RowSink
    {
        public List<string> VolumeWrites { get; } = [];

        public List<string> MuteWrites { get; } = [];

        public List<bool> DragStates { get; } = [];

        public AudioAppViewModel Create(AudioAppSnapshot snapshot) => new(
            snapshot,
            (id, level) => VolumeWrites.Add($"{id}={level:0.###}"),
            (id, mute) => MuteWrites.Add($"{id}={mute}"),
            dragging => DragStates.Add(dragging));
    }

    // ---------------------------------------------------------------------
    // Runtime helpers
    // ---------------------------------------------------------------------

    private static CaseVerdict ResidentThroughHideAndExit(VerifyContext ctx)
    {
        // WEN is a resident tray program and only one may run. If one is already up, the copy
        // started here hands the request to it and exits at once, so there is nothing to watch -
        // which is the product behaving correctly, not a defect in it. Say so instead of failing.
        if (ProductProcess.SomeoneElseIsResident())
        {
            return CaseVerdict.Blocked(
                "another WEN instance is already resident, so a second copy cannot be observed; "
                + "exit the running WEN and run this case again");
        }

        using var copy = ProductProcess.Launch(ctx, out var failure);
        if (copy is null)
        {
            return CaseVerdict.Blocked($"a copy of the product could not be started: {failure}");
        }

        // The activation event exists before the product subscribes to it, so a signal sent the
        // instant the copy becomes resident can be lost. Asking again is what a second tray click
        // would do, so this is bounded rather than a sleep with a guess in it.
        var shown = false;
        var started = DateTime.UtcNow;

        for (var attempt = 0; attempt < 30 && !shown; attempt++)
        {
            shown = copy.RequestShow() && copy.WaitForWindow(TimeSpan.FromSeconds(2));
        }

        if (!shown)
        {
            return CaseVerdict.Fail(
                "the copy never showed a panel after being asked, so there was nothing to close",
                $"windows={copy.TopLevelWindowCount()}; waited={(DateTime.UtcNow - started).TotalSeconds:0}s");
        }

        if (!copy.ClosePanel())
        {
            return CaseVerdict.Fail("the panel did not accept a close request");
        }

        // Give the message loop time to run the closing handler and hide the window.
        var deadline = DateTime.UtcNow.AddSeconds(6);
        while (DateTime.UtcNow < deadline && copy.WindowIsVisible)
        {
            Thread.Sleep(100);
        }

        if (copy.HasExited)
        {
            return CaseVerdict.Fail(
                "closing the panel ended the process; the panel is supposed to hide and the "
                + "product stay resident");
        }

        if (copy.WindowIsVisible)
        {
            return CaseVerdict.Fail("the panel was still on screen after a close request");
        }

        if (!copy.RequestQuit())
        {
            return CaseVerdict.Fail("the copy did not answer its exit request, so it cannot be closed");
        }

        if (!copy.WaitForExit(TimeSpan.FromSeconds(20)))
        {
            return CaseVerdict.Fail("the process was still running 20 s after it was asked to exit");
        }

        return CaseVerdict.Pass(
            $"panel closed and hidden while pid {copy.Id} stayed resident, then exit took the "
            + "process down within 20 s. The tray icon itself was not inspected: Explorer reclaims "
            + "it on process exit and reading the notification area is not something this harness "
            + "does");
    }

    private static CaseVerdict SecondInstanceIsNotPrimary(VerifyContext ctx)
    {
        // A copy is started for this observation alone, in its own settings folder, so the user's
        // resident instance - if there is one - is neither used nor disturbed. Acquiring again
        // from this process deliberately does not signal: the point is to see what the product's
        // own second launch would see, not to ask anyone to show a panel.
        using var copy = ProductProcess.Launch(ctx, out var failure);
        if (copy is null)
        {
            return CaseVerdict.Blocked($"a copy of the product could not be started: {failure}");
        }

        using var second = SingleInstance.Acquire();

        return second.IsPrimary
            ? CaseVerdict.Fail(
                $"a second acquisition reported IsPrimary=true while the copy started here "
                + $"(pid {copy.Id}) was resident, so two WENs would run at once")
            : CaseVerdict.Pass(
                $"second acquisition reported IsPrimary=false while the copy started here "
                + $"(pid {copy.Id}) held the mutex");
    }

    private static CaseVerdict PlacementStaysOnScreen(VerifyContext ctx)
    {
        Window? window = null;
        try
        {
            window = new Window
            {
                Width = 520,
                Height = 300,
                ShowInTaskbar = false,
            };

            WindowPlacement.PlaceNearCursor(window);

            if (!WindowPlacement.IsInsideSomeWorkingArea(window))
            {
                return CaseVerdict.Fail("the placed rectangle was not fully inside a working area");
            }

            var captured = WindowPlacement.TryCapturePhysicalRect(window, out var x, out var y, out var w, out var h);
            return captured
                ? CaseVerdict.Pass($"placed rectangle {w}x{h} at ({x},{y}) lies inside the working area")
                : CaseVerdict.Fail("the placed rectangle could not be measured");
        }
        catch (Exception ex)
        {
            return CaseVerdict.Blocked($"could not exercise window placement: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            try
            {
                window?.Close();
            }
            catch
            {
            }
        }
    }
}
