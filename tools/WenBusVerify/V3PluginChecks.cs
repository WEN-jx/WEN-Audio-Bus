using System.Windows.Threading;
using WenAudioBus.Core.Settings;
using WenAudioBus.ViewModels;

namespace WenBusVerify;

/// <summary>
/// V3 plugin stage: an inserted plugin starts working, and one that cannot be created costs a
/// refusal, not the session.
/// </summary>
/// <remarks>
/// Three of these cases are static because the defects they guard were wiring: a chain edit that
/// never reached the audio path, a status line written before the captures arrived, and a load
/// that ran untested native code in the product's own process. None of them can be held in place by
/// a model test, because the failure is that a call is missing, not that a call is wrong. The
/// fourth is a model test of the two-window consistency the V3 requirement asks for.
/// </remarks>
internal static class V3PluginChecks
{
    public static IEnumerable<TestCase> All()
    {
        yield return new TestCase(
            "V3-P-STA-001",
            "A chain edit tells the audio path, so an inserted plugin starts at once",
            CaseKind.Static,
            "PluginRackViewModel.cs and MixerViewModel.cs present.",
            "Read both files.",
            "The rack declares CarryingChanged, raises it on a chain edit and on Remove, and the "
            + "mixer subscribes it to SyncAudio.",
            ctx =>
            {
                var rack = Source(ctx, "ViewModels", "PluginRackViewModel.cs");
                var mixer = Source(ctx, "ViewModels", "MixerViewModel.cs");

                var declared = rack.Contains("internal event Action? CarryingChanged;", StringComparison.Ordinal);
                var edited = rack.Contains("CarryingChanged?.Invoke();", StringComparison.Ordinal);
                var subscribed = mixer.Contains("Plugins.CarryingChanged += SyncAudio;", StringComparison.Ordinal);

                return declared && edited && subscribed
                    ? CaseVerdict.Pass("CarryingChanged declared, raised on edit and remove, subscribed to SyncAudio")
                    : CaseVerdict.Fail($"declared={declared} edited={edited} subscribed={subscribed}");
            });

        yield return new TestCase(
            "V3-P-STA-002",
            "The engine's status line is rewritten where the carried set changes",
            CaseKind.Static,
            "AudioEngine.cs present.",
            "Read the engine.",
            "NoteStatus exists and is called from Reconcile and DrainOpened, not from RenderBlock.",
            ctx =>
            {
                var engine = Source(ctx, "Core", "Audio", "AudioEngine.cs");

                var method = engine.Contains("private void NoteStatus()", StringComparison.Ordinal);

                // The method must be called from the two control-plane moments, and it must not be
                // called from the block: a string built per block is an allocation on the audio thread.
                var renderBlock = Slice(engine, "private bool RenderBlock(", "private void NoteWrite()");
                var inBlock = renderBlock.Contains("NoteStatus(", StringComparison.Ordinal);

                var calls = engine.Split(["NoteStatus();"], StringSplitOptions.None).Length - 1;

                return method && !inBlock && calls >= 2
                    ? CaseVerdict.Pass($"NoteStatus called {calls}x outside the block, none inside it")
                    : CaseVerdict.Fail($"method={method} inBlock={inBlock} calls={calls}");
            });

        yield return new TestCase(
            "V3-P-STA-003",
            "A plugin that kills its own process is refused before it reaches the product",
            CaseKind.Static,
            "PluginCreateProbe.cs, PluginHostRole.cs, PluginRackViewModel.cs and App.xaml.cs present.",
            "Read the four files.",
            "The probe exists, LoadInProcess runs it and refuses on !Usable with the reason, and the "
            + "product's startup recognises the child role.",
            ctx =>
            {
                var probe = Source(ctx, "Core", "Plugins", "PluginCreateProbe.cs");
                var role = Source(ctx, "PluginHostRole.cs");
                var rack = Source(ctx, "ViewModels", "PluginRackViewModel.cs");
                var app = Source(ctx, "App.xaml.cs");

                var exists = probe.Contains("public const string Argument = \"--plugin-create-probe\"", StringComparison.Ordinal)
                             && probe.Contains("public static int RunAsChild", StringComparison.Ordinal);
                var wired = rack.Contains("PluginCreateProbe.Run(", StringComparison.Ordinal)
                            && rack.Contains("if (!probe.Usable)", StringComparison.Ordinal);
                var refused = rack.Contains("插件在独立进程中崩溃", StringComparison.Ordinal);
                var roleRegistered = role.Contains("TryRunCreateProbe", StringComparison.Ordinal);
                var appRegistered = app.Contains("PluginHostRole.TryRunCreateProbe", StringComparison.Ordinal);

                return exists && wired && refused && roleRegistered && appRegistered
                    ? CaseVerdict.Pass("probe exists, is run before the in-process create, and is a startup role")
                    : CaseVerdict.Fail($"exists={exists} wired={wired} refused={refused} "
                        + $"role={roleRegistered} app={appRegistered}");
            });

        yield return new TestCase(
            "V3-P-STA-004",
            "Both surfaces add plugins: the shared channel template carries the insert strip",
            CaseKind.Static,
            "MixerTheme.xaml and CompactWindow.xaml present.",
            "Read the two.",
            "The compact panel's channel template is MixerChannelTemplate, and that template draws "
            + "the insert strip whose empty cell opens the picker.",
            ctx =>
            {
                var theme = Source(ctx, "Themes", "MixerTheme.xaml");
                var compact = Source(ctx, "Views", "CompactWindow.xaml");
                var strip = Source(ctx, "Views", "InsertSlotStrip.xaml.cs");

                var shared = compact.Contains("ItemTemplate=\"{StaticResource MixerChannelTemplate}\"", StringComparison.Ordinal);
                var stripDrawn = theme.Contains("<views:InsertSlotStrip", StringComparison.Ordinal);
                var opensPicker = strip.Contains("App.RequestPluginPicker(channel.Key, channel.DisplayName)", StringComparison.Ordinal);

                return shared && stripDrawn && opensPicker
                    ? CaseVerdict.Pass("compact uses the shared template; the template draws the strip; a cell opens the picker")
                    : CaseVerdict.Fail($"shared={shared} stripDrawn={stripDrawn} opensPicker={opensPicker}");
            });

        yield return new TestCase(
            "V3-P-STA-005",
            "A carried application asks for unity, not for the pin it is sitting on",
            CaseKind.Static,
            "MixerViewModel.cs present.",
            "Read how the track request is built.",
            "The level handed to the engine comes from LevelFor, and LevelFor answers unity for a "
            + "carried key: the pin makes the session report 1e-4, and asking for that level cancels "
            + "the restore exactly (÷1e-4 then ×1e-4), which is an application leaving the output "
            + "80 dB down — measured at a bus peak of 1.66e-5 where 0.08 was expected.",
            ctx =>
            {
                var mixer = Source(ctx, "ViewModels", "MixerViewModel.cs");

                var used = mixer.Contains("LevelFor(candidate.Key, candidate.Volume)", StringComparison.Ordinal);
                var declared = mixer.Contains("private float LevelFor(string key, float observed)", StringComparison.Ordinal);
                var unity = mixer.Contains("_carried.Contains(key) ? 1f : observed", StringComparison.Ordinal);

                // The raw row volume must no longer be handed over on its own: that number is the
                // pin while the application is carried, and it is what made the restore come out at 1.
                var raw = mixer.Contains(
                    "                    candidate.Volume,\n                    DivisorFor(candidate.Key)))",
                    StringComparison.Ordinal);

                return used && declared && unity && !raw
                    ? CaseVerdict.Pass("the request carries LevelFor, which answers unity while the pin is holding")
                    : CaseVerdict.Fail($"used={used} declared={declared} unity={unity} rawVolumeStillSent={raw}");
            });

        yield return new TestCase(
            "V3-P-RUN-001",
            "The compact slice and the full mixer show the same channel objects",
            CaseKind.Runtime,
            "A playback device is enabled; a scratch settings directory is writable; at least one "
            + "application is using Windows Audio.",
            "Start the mixer view model against the real machine, let its first pass settle, and "
            + "compare the rows the two collections hold.",
            "Every compact row is the same AudioAppViewModel the mixer shows: one object, one "
            + "fader, one set of inserts, so the two surfaces cannot disagree about a plugin.",
            ctx =>
            {
                var scratch = Path.Combine(ctx.OutputDirectory, "v3p-scratch");
                Directory.CreateDirectory(scratch);

                using var settings = SettingsStore.Load(ctx.Dispatcher, scratch);
                using var mixer = new MixerViewModel(ctx.Dispatcher, settings);
                mixer.Start();

                // The first enumeration is not synchronous; wait for it the way the harness does.
                Pump(ctx.Dispatcher, TimeSpan.FromSeconds(2.5));

                var compactKeys = mixer.CompactChannels.Select(row => row.Key).ToList();

                foreach (var compact in mixer.CompactChannels)
                {
                    var same = mixer.MixerChannels.SingleOrDefault(row => row.Key == compact.Key);
                    if (!ReferenceEquals(same, compact))
                    {
                        return CaseVerdict.Fail($"compact row {compact.Key} is not the mixer's row object");
                    }
                }

                return mixer.MixerChannels.Count > 0
                    ? CaseVerdict.Pass($"compact [{string.Join(", ", compactKeys)}] share objects with "
                        + $"the mixer's {mixer.MixerChannels.Count} row(s)")
                    : CaseVerdict.Fail("the mixer shows nothing: nothing was playing to compare against");
            });

    }

    // ----------------------------------------------------------------------
    // helpers
    // ----------------------------------------------------------------------

    internal static string Source(VerifyContext ctx, params string[] parts) =>
        File.ReadAllText(Path.Combine(ctx.ProductProjectDirectory, Path.Combine(parts)));

    /// <summary>The text between two markers, so a call can be checked inside one method only.</summary>
    private static string Slice(string text, string from, string to)
    {
        var start = text.IndexOf(from, StringComparison.Ordinal);
        if (start < 0)
        {
            return string.Empty;
        }

        var end = text.IndexOf(to, start, StringComparison.Ordinal);
        return end < 0 ? text[start..] : text[start..end];
    }

    /// <summary>Lets a dispatcher finish its posted work before the answer is read.</summary>
    private static void Pump(Dispatcher dispatcher, TimeSpan duration)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var stop = DateTime.UtcNow + duration;

        var timer = new DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(100),
        };

        timer.Tick += (_, _) =>
        {
            if (DateTime.UtcNow >= stop)
            {
                timer.Stop();
                frame.Continue = false;
            }
        };

        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }
}
