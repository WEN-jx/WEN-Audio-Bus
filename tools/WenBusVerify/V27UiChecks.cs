using System.Text.RegularExpressions;
using System.Windows;
using WenAudioBus.Core.Apps;
using WenAudioBus.Core.Audio;
using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Dsp.Stages;
using WenAudioBus.Core.Plugins;
using WenAudioBus.Core.Plugins.Bridge;
using WenAudioBus.Core.Settings;
using WenAudioBus.ViewModels;
using WenAudioBus.Views;

namespace WenBusVerify;

/// <summary>
/// V2-7 — the plugin rack in the UI, checked against §9 of the stage route and §10.3 of the
/// amendment.
/// </summary>
/// <remarks>
/// <para>
/// <b>What is actually being checked.</b> Not that a window draws something, but that the four
/// rules the panel is supposed to embody hold: an edit reaches the engine (not just the list), a
/// bypass keeps the instance, a plugin without a window still gets a usable parameter list, and an
/// unreported latency is shown as unknown rather than as zero. Each of those is a place where a
/// plausible-looking UI can be lying, so each one is asserted against the engine rather than
/// against the row.
/// </para>
/// <para>
/// <b>Why the plugin factory is injected.</b> A stand-in stage makes the rules testable without
/// loading a module, and the two runtime cases then exercise the real path — a real child process
/// of the real product with a real VST3 module — so the injection cannot hide a broken product.
/// </para>
/// <para>
/// Every case that needs settings uses a scratch directory and removes it afterwards. The user's
/// own <c>settings.json</c> is never read or written by this suite.
/// </para>
/// </remarks>
internal static class V27UiChecks
{
    private const int SampleRate = 48000;
    private const int BlockFrames = 512;

    /// <summary>The headless VST3 fixture V2-3 already uses.</summary>
    /// <summary>
    /// The plugin fixture, built by the V2-0 toolchain outside the product tree. Resolved rather
    /// than written down, because the tree it is built in has moved once already and twelve cases
    /// went unreachable the time it did.
    /// </summary>
    private static string? FixturePath => MiniPluginFixture.Path;

    private static DspFormat Stereo(int sampleRate = SampleRate, int maxBlockFrames = 1024) =>
        DspFormat.Create(sampleRate, 2, maxBlockFrames);

    public static IEnumerable<TestCase> All()
    {
        // ================= Static: where the rack lives and what it may not do =================

        yield return new TestCase(
            "V2-7-STA-001",
            "The rack exists as its own panel, theme and view model, and the mixer owns it",
            CaseKind.Static,
            "Views/PluginRackPanel.xaml, Themes/PluginRackTheme.xaml and ViewModels/PluginRackViewModel.cs present.",
            "Read the four files and the mixer's construction of the rack.",
            "All four exist; MixerViewModel constructs the rack and MixerWindow hosts the panel.",
            ctx =>
            {
                string[] files =
                [
                    Path.Combine("Views", "PluginRackPanel.xaml"),
                    Path.Combine("Views", "PluginRackPanel.xaml.cs"),
                    Path.Combine("Themes", "PluginRackTheme.xaml"),
                    Path.Combine("ViewModels", "PluginRackViewModel.cs"),
                ];

                var missing = files
                    .Where(relative => !File.Exists(Path.Combine(ctx.ProductProjectDirectory, relative)))
                    .ToList();

                if (missing.Count > 0)
                {
                    return CaseVerdict.Fail("missing: " + string.Join(", ", missing));
                }

                var mixerModel = ReadProduct(ctx, "ViewModels", "MixerViewModel.cs");
                var mixerView = ReadProduct(ctx, "Views", "MixerWindow.xaml");
                var app = ReadProduct(ctx, "App.xaml");

                var problems = new List<string>();

                // The constructor call, not a pinned argument list: the mixer is where the rack is
                // built and where everything it needs is supplied, and that stays true as what it
                // needs grows.
                if (!mixerModel.Contains("Plugins = new PluginRackViewModel(", StringComparison.Ordinal))
                {
                    problems.Add("MixerViewModel does not construct the rack");
                }

                if (!mixerView.Contains("<views:PluginRackPanel", StringComparison.Ordinal))
                {
                    problems.Add("MixerWindow does not host the panel");
                }

                if (!app.Contains("Themes/PluginRackTheme.xaml", StringComparison.Ordinal))
                {
                    problems.Add("the rack theme is not merged");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("panel, theme and view model present and wired")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-7-STA-002",
            "The rack is hidden by default, which is also its rollback",
            CaseKind.Static,
            "PluginRackViewModel.cs and MixerWindow.xaml present.",
            "Read the IsVisible backing field and the panel's visibility trigger.",
            "The field starts false and nothing in the product turns it on; the panel is collapsed unless the toggle is set.",
            ctx =>
            {
                var text = ReadProduct(ctx, "ViewModels", "PluginRackViewModel.cs");
                var problems = new List<string>();

                if (!Regex.IsMatch(text, @"private\s+bool\s+_visible\s*;"))
                {
                    problems.Add("_visible is not declared without an initial value");
                }

                if (Regex.IsMatch(text, @"_visible\s*=\s*true\s*;"))
                {
                    problems.Add("something initialises _visible to true");
                }

                var view = ReadProduct(ctx, "Views", "MixerWindow.xaml");
                if (!view.Contains("Binding Plugins.IsVisible", StringComparison.Ordinal))
                {
                    problems.Add("the toggle is not bound to the rack's IsVisible");
                }

                // The compact panel is a fixed 520x340 window with a six-channel cap. The rack is
                // deliberately not in it: there is no room, and V1's layout is a ratified shape.
                var compact = ReadProduct(ctx, "Views", "CompactWindow.xaml");
                if (compact.Contains("PluginRackPanel", StringComparison.Ordinal))
                {
                    problems.Add("the rack was mounted into the fixed compact panel");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("hidden by default, toggle-bound, and absent from the compact panel")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-7-STA-006",
            "The full mixer is a console: one column per application, one fader, and the output in a column of its own",
            CaseKind.Static,
            "MixerWindow.xaml, MixerTheme.xaml, InsertSlotStrip.xaml(.cs) and CompactWindow.xaml present.",
            "Read the mixer's column template, its one fader, its insert cells and the master column.",
            "Every application is drawn as a column with exactly one fader, 0-200% with unity marked, and with "
            + "its own insert cells under the name; the output is a column; and the compact panel still uses "
            + "V1's shared channel template, so a channel is the same channel in both windows.",
            ctx =>
            {
                // The shape asserted here changed with the product owner's V2-7 requests: the two faders
                // of one column (Windows volume + WEN gain) were replaced by one 0-200% fader whose upper
                // half is the gain, and the single insert line was replaced by DAW-style insert cells —
                // an empty cell inserts, a filled one opens that plugin. The assertions below follow the
                // shape that was asked for, not the one this case was first written against.
                var view = ReadProduct(ctx, "Views", "MixerWindow.xaml");
                var compact = ReadProduct(ctx, "Views", "CompactWindow.xaml");
                var theme = ReadProduct(ctx, "Themes", "MixerTheme.xaml");
                var cells = ReadProduct(ctx, "Views", "InsertSlotStrip.xaml");
                var cellsCode = ReadProduct(ctx, "Views", "InsertSlotStrip.xaml.cs");

                var problems = new List<string>();

                // The strips: a template of their own, used for the channel list, laid out sideways.
                if (!view.Contains("x:Key=\"ConsoleChannelTemplate\"", StringComparison.Ordinal))
                {
                    problems.Add("the console column template is missing");
                }

                if (!view.Contains("ItemTemplate=\"{StaticResource ConsoleChannelTemplate}\"", StringComparison.Ordinal))
                {
                    problems.Add("the channel list does not use the console column template");
                }

                if (!view.Contains("ItemsSource=\"{Binding MixerChannels}\"", StringComparison.Ordinal))
                {
                    problems.Add("the console does not bind the channel list");
                }

                // One fader per column, two-way, over the whole 0-200% travel.
                if (Count(view, "Binding Fader, Mode=TwoWay") != 1)
                {
                    problems.Add($"the column has {Count(view, "Binding Fader, Mode=TwoWay")} two-way faders, expected 1");
                }

                if (!view.Contains("BasedOn=\"{StaticResource ConsoleFaderSlider}\"", StringComparison.Ordinal))
                {
                    problems.Add("the column does not use the 0-200% console fader");
                }

                if (!theme.Contains("x:Key=\"ConsoleFaderSlider\"", StringComparison.Ordinal)
                    || !theme.Contains("x:Key=\"VerticalFaderSlider\"", StringComparison.Ordinal))
                {
                    problems.Add("the 0-200% fader styles are missing from the theme");
                }

                // The second fader is gone: one channel must not carry two volume controls.
                if (view.Contains("Binding Gain, Mode=TwoWay", StringComparison.Ordinal))
                {
                    problems.Add("the column still carries a second gain fader");
                }

                // Under the name: the insert cells, wired to the composition root rather than to a
                // button that asks the user to go somewhere else.
                if (!view.Contains("<views:InsertSlotStrip", StringComparison.Ordinal))
                {
                    problems.Add("the console column has no insert cells");
                }

                if (!theme.Contains("<views:InsertSlotStrip", StringComparison.Ordinal))
                {
                    problems.Add("the compact panel's channel has no insert cells");
                }

                if (!cells.Contains("ItemsSource=\"{Binding Inserts}\"", StringComparison.Ordinal)
                    || !cells.Contains("Click=\"OnCellClick\"", StringComparison.Ordinal))
                {
                    problems.Add("the cell strip does not bind the cells or their click");
                }

                if (!cellsCode.Contains("App.RequestPluginPicker(", StringComparison.Ordinal)
                    || !cellsCode.Contains("App.RequestPluginEditor(", StringComparison.Ordinal))
                {
                    problems.Add("a cell click does not reach the picker and the plugin's window");
                }

                // The output is a column too, not a row above the channels.
                if (!view.Contains("DataContext=\"{Binding MasterRow}\"", StringComparison.Ordinal))
                {
                    problems.Add("the output column does not bind the master row");
                }

                if (!view.Contains("ConsoleVolumeSlider", StringComparison.Ordinal))
                {
                    problems.Add("the output column does not use a vertical fader");
                }

                // V1 keeps its own channel template: the console is an addition, not a re-skin of the
                // compact panel, whose shape is ratified. Both draw the same cells.
                if (!compact.Contains("MixerChannelTemplate", StringComparison.Ordinal))
                {
                    problems.Add("the compact panel stopped using V1's channel template");
                }

                if (!theme.Contains("x:Key=\"MixerChannelTemplate\"", StringComparison.Ordinal))
                {
                    problems.Add("V1's shared channel template was removed from the theme");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("console columns with one 0-200% fader and insert cells, master column, V1 template intact")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-7-STA-007",
            "The console adds and opens a plugin from its own insert cells, through the rack's own path",
            CaseKind.Static,
            "InsertSlotStrip.xaml(.cs), App.xaml.cs, MixerWindow.xaml(.cs), PluginPickerWindow.xaml(.cs), "
            + "PluginPickerViewModel.cs, PluginRackViewModel.cs and AudioAppViewModel.cs present.",
            "Read the cell strip, the composition root, the picker window, the picker's view model and the channel view model.",
            "An empty cell opens the picker and a filled cell opens that plugin's window; the output column "
            + "reaches the same picker; the picker inserts through PluginRackViewModel.AddPluginToChain "
            + "rather than touching a chain itself; and a disabled fader shows its reason on the strip.",
            ctx =>
            {
                var mixer = ReadProduct(ctx, "Views", "MixerWindow.xaml");
                var app = ReadProduct(ctx, "App.xaml.cs");
                var cellsCode = ReadProduct(ctx, "Views", "InsertSlotStrip.xaml.cs");
                var picker = ReadProduct(ctx, "Views", "PluginPickerWindow.xaml");
                var pickerCode = ReadProduct(ctx, "Views", "PluginPickerWindow.xaml.cs");
                var pickerModel = ReadProduct(ctx, "ViewModels", "PluginPickerViewModel.cs");
                var rackModel = ReadProduct(ctx, "ViewModels", "PluginRackViewModel.cs");
                var appModel = ReadProduct(ctx, "ViewModels", "AudioAppViewModel.cs");

                var problems = new List<string>();

                // The cells are the way in: an empty one asks for the picker, a filled one asks for the
                // plugin's window, and the composition root is the only part that owns windows.
                if (!cellsCode.Contains("App.RequestPluginPicker(", StringComparison.Ordinal))
                {
                    problems.Add("an empty cell does not ask for the picker");
                }

                if (!cellsCode.Contains("App.RequestPluginEditor(", StringComparison.Ordinal))
                {
                    problems.Add("a filled cell does not ask for the plugin's window");
                }

                if (!app.Contains("new PluginPickerWindow(", StringComparison.Ordinal))
                {
                    problems.Add("nothing opens the picker");
                }

                if (!app.Contains("OpenEditor(", StringComparison.Ordinal))
                {
                    problems.Add("nothing opens the plugin's own window");
                }

                // The output column is not a channel, so it keeps its own way in — the same picker.
                if (!mixer.Contains("Click=\"OnQuickAddMasterPlugin\"", StringComparison.Ordinal))
                {
                    problems.Add("the output column has no quick-add button");
                }

                // The picker inserts through the rack, not around it: one path means one replan,
                // one output-compressor hand-over and one save.
                if (!pickerModel.Contains("_rack.AddPluginToChain(", StringComparison.Ordinal))
                {
                    problems.Add("the picker does not insert through AddPluginToChain");
                }

                if (pickerModel.Contains(".Chain.AddPlugin(", StringComparison.Ordinal))
                {
                    problems.Add("the picker adds to a chain behind the rack's back");
                }

                if (!rackModel.Contains("public bool AddPluginToChain(", StringComparison.Ordinal))
                {
                    problems.Add("the rack lost AddPluginToChain");
                }

                // Closing on failure would leave the user with a plugin that did not arrive and no
                // message, so the window stays open and shows the rack's reason.
                if (!pickerCode.Contains("if (_model.Insert())", StringComparison.Ordinal))
                {
                    problems.Add("the picker does not keep itself open when an insert fails");
                }

                if (!picker.Contains("WenPluginPickerInsert", StringComparison.Ordinal))
                {
                    problems.Add("the picker has no insert control");
                }

                // A fader that cannot move says why, on the strip itself.
                if (!mixer.Contains("{Binding ControlBadge}", StringComparison.Ordinal)
                    || !mixer.Contains("{Binding HasControlBadge}", StringComparison.Ordinal))
                {
                    problems.Add("the strip does not show why a fader is disabled");
                }

                if (!appModel.Contains("public string ControlBadge", StringComparison.Ordinal))
                {
                    problems.Add("the channel view model has no ControlBadge");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("cells open the picker and the plugin window; insert goes through AddPluginToChain; a disabled fader explains itself")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-7-STA-003",
            "The rack spends none of the product's timer or thread budget",
            CaseKind.Static,
            "src/ readable.",
            "Count DispatcherTimer constructions and 'new Thread' occurrences across the product.",
            "The rack itself adds none: its own files construct no timer and no thread, and it "
            + "refreshes from the mixer's existing discovery tick. The product total is 4 and 5 — "
            + "the extra thread over V2 is the audio path's capture opener, and the last pair of "
            + "one timer and one thread belongs to the input waveform's metering stream. The rack "
            + "touches none of them.",
            ctx =>
            {
                int timers = 0;
                int threads = 0;
                int rackTimers = 0;
                int rackThreads = 0;
                var where = new List<string>();

                foreach (var file in ctx.SourceFiles())
                {
                    if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var text = File.ReadAllText(file);
                    int t = Count(text, "new DispatcherTimer");
                    int n = Count(text, "new Thread");

                    if (t > 0 || n > 0)
                    {
                        where.Add($"{Path.GetFileName(file)}: {t} timer(s), {n} thread(s)");
                    }

                    timers += t;
                    threads += n;

                    // The property this case is about is "the rack spends none of the budget", so
                    // the rack's own contribution is asserted directly. The product total is only a
                    // tripwire against a timer or thread appearing somewhere else; it moves when
                    // the audio path legitimately gains one (V3-0 added the capture opener), and
                    // that movement must never be able to hide a rack addition.
                    if (Path.GetFileName(file).StartsWith("PluginRack", StringComparison.Ordinal))
                    {
                        rackTimers += t;
                        rackThreads += n;
                    }
                }

                return timers == 4 && threads == 5 && rackTimers == 0 && rackThreads == 0
                    ? CaseVerdict.Pass($"{timers} DispatcherTimer(s), {threads} new Thread(s), "
                        + $"rack {rackTimers}/{rackThreads}: " + string.Join(", ", where))
                    : CaseVerdict.Fail($"{timers} DispatcherTimer(s) and {threads} new Thread(s), "
                        + $"rack {rackTimers} timer(s) / {rackThreads} thread(s) "
                        + "(expected product 4 and 5, rack 0 and 0): " + string.Join(", ", where));
            });

        yield return new TestCase(
            "V2-7-STA-004",
            "The rack's view model reaches the engine through Core\\Dsp, never through Core Audio",
            CaseKind.Static,
            "ViewModels/PluginRackViewModel.cs and ViewModels/PluginChainViewModel.cs present.",
            "Scan the two files for Core Audio interop names and for a direct Core\\Audio using.",
            "No Core Audio name appears: the rack edits a mix graph, and the graph is not a COM object.",
            ctx =>
            {
                string[] needles =
                [
                    "ISimpleAudioVolume", "IMMDevice", "IAudioEndpointVolume", "IAudioSession",
                    "IAudioClient", "CoreAudioInterop", "CoreAudioGuids", "WenAudioBus.Core.Audio",
                ];

                var hits = new List<string>();

                foreach (var name in new[] { "PluginRackViewModel.cs", "PluginChainViewModel.cs" })
                {
                    var text = ReadProduct(ctx, "ViewModels", name);
                    foreach (var needle in needles)
                    {
                        if (text.Contains(needle, StringComparison.Ordinal))
                        {
                            hits.Add($"{name}:{needle}");
                        }
                    }
                }

                return hits.Count == 0
                    ? CaseVerdict.Pass("no Core Audio type is referenced from the rack's view models")
                    : CaseVerdict.Fail(string.Join(" | ", hits));
            });

        yield return new TestCase(
            "V2-7-STA-005",
            "The state words the panel shows come from the ratified five states and nothing else",
            CaseKind.Static,
            "ViewModels/PluginChainViewModel.cs and Core/Dsp/DspState.cs present.",
            "Read the mapping switch and the enum it switches on.",
            "Exactly Disabled, Ready, Active, Tail and Standby are mapped; the prototype's Idle/Running/Sleeping/Faulted appear nowhere.",
            ctx =>
            {
                var model = ReadProduct(ctx, "ViewModels", "PluginChainViewModel.cs");
                var problems = new List<string>();

                foreach (var state in new[] { "DspState.Active", "DspState.Tail", "DspState.Ready", "DspState.Standby", "DspState.Disabled" })
                {
                    if (!model.Contains(state, StringComparison.Ordinal))
                    {
                        problems.Add($"{state} is not mapped");
                    }
                }

                foreach (var prototype in new[] { "DspState.Idle", "DspState.Running", "DspState.Sleeping", "DspState.Faulted" })
                {
                    if (model.Contains(prototype, StringComparison.Ordinal))
                    {
                        problems.Add($"the prototype name {prototype} is still used");
                    }
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("all five ratified states are mapped, no prototype name survives")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        // ================= Model: what an edit actually does =================

        yield return new TestCase(
            "V2-7-MOD-001",
            "Adding a plugin reaches the engine, not just the list",
            CaseKind.Model,
            "A rack over a default mix graph and a stand-in stage.",
            "Add one plugin to a track and compare the chain's count with the engine's count.",
            "Both are 1: the chain holds the plugin and the engine was re-prepared with it.",
            ctx => WithRack(ctx, "add", (path, index) => new RackStage("Half", gain: 0.5f), (rack, _, mix) =>
            {
                rack.SyncTracks([("app:one", "One")]);
                var track = rack.FindRow("app:one")!;
                rack.SelectedChain = track;

                if (!rack.AddSelected())
                {
                    return CaseVerdict.Fail($"the add was refused: {rack.StatusText}");
                }

                // Both totals, always: V2-4 and V2-5 each shipped a defect where the chain had the
                // plugin and the engine did not, and the list looked perfectly correct. The engine
                // holds one stage more than the chain because the latency compensator is a stage
                // too — it has to be in the signal path to align the track — so the relationship,
                // not the raw number, is what gets asserted.
                int inChain = track.Chain.Slots.Count;
                int inEngine = mix.FindTrack("app:one")!.Engine.StageCount;

                // And the audio itself: a plugin that is listed but not processed would pass a
                // count-only check whenever the counts happened to line up.
                var buffer = new float[BlockFrames * 2];
                Array.Fill(buffer, 0.8f);
                mix.FindTrack("app:one")!.ProcessInto(buffer, BlockFrames);
                float output = buffer[0];

                return inChain == 1 && inEngine == inChain + 1 && Math.Abs(output - 0.4f) < 1e-6
                    ? CaseVerdict.Pass($"chain={inChain}, engine={inEngine} (1 plugin + compensator), output {output:0.####}")
                    : CaseVerdict.Fail($"chain={inChain}, engine={inEngine}, output {output:0.####} (expected 1, 2, 0.4)");
            }));

        int made = 0;

        yield return new TestCase(
            "V2-7-MOD-002",
            "Reordering a chain reorders what the engine processes",
            CaseKind.Model,
            "A track with two plugins, A then B.",
            "Move B up and compare the chain order with the engine's order.",
            "The chain reads B, A and the engine's first stage is B.",
            ctx => WithRack(
                ctx,
                "move",
                // Two stages that do not commute: squaring then doubling is 0.5, doubling then
                // squaring is 1.0. With two gains the order would be unobservable and the case
                // would pass while the engine processed the wrong order.
                (path, index) => ++made == 1 ? new RackStage("Square", square: true) : new RackStage("Double", gain: 2f),
                (rack, _, mix) =>
                {
                    rack.SyncTracks([("app:two", "Two")]);
                    var track = rack.FindRow("app:two")!;
                    rack.SelectedChain = track;
                    rack.AddSelected();
                    rack.AddSelected();

                    var slots = track.Chain.Slots;
                    if (slots.Count != 2)
                    {
                        return CaseVerdict.Fail($"expected two slots, found {slots.Count}");
                    }

                    var first = slots[0].InstanceKey;
                    var second = slots[1].InstanceKey;
                    var dspTrack = mix.FindTrack("app:two")!;

                    float Run()
                    {
                        var buffer = new float[BlockFrames * 2];
                        Array.Fill(buffer, 0.5f);
                        dspTrack.ProcessInto(buffer, BlockFrames);
                        return buffer[0];
                    }

                    float before = Run();

                    if (!slots[1].MoveUp())
                    {
                        return CaseVerdict.Fail("the move was refused");
                    }

                    float after = Run();

                    var order = string.Join(",", track.Chain.Slots.Select(s => s.InstanceKey));
                    bool reordered = track.Chain.Slots[0].InstanceKey == second
                        && track.Chain.Slots[1].InstanceKey == first;

                    int engineStages = dspTrack.Engine.StageCount;

                    bool audio = Math.Abs(before - 0.5f) < 1e-6 && Math.Abs(after - 1.0f) < 1e-6;

                    return reordered && audio && engineStages == 3
                        ? CaseVerdict.Pass($"order {order}, output {before:0.###} -> {after:0.###}, engine stages {engineStages}")
                        : CaseVerdict.Fail($"order {order}, output {before:0.###} -> {after:0.###}, engine stages {engineStages} (expected 0.5 -> 1.0 and 3)");
                }));

        yield return new TestCase(
            "V2-7-MOD-003",
            "Removing a plugin leaves the engine as empty as the chain",
            CaseKind.Model,
            "A track with one plugin.",
            "Remove it and compare both totals.",
            "The chain is empty, only the compensator is left in the engine, and the audio passes through.",
            ctx => WithRack(ctx, "remove", StandIn, (rack, _, mix) =>
            {
                rack.SyncTracks([("app:three", "Three")]);
                var track = rack.FindRow("app:three")!;
                rack.SelectedChain = track;
                rack.AddSelected();

                var key = track.Chain.Slots[0].InstanceKey;
                if (!rack.Remove(key))
                {
                    return CaseVerdict.Fail("the removal was refused");
                }

                int inChain = track.Chain.Slots.Count;
                var dspTrack = mix.FindTrack("app:three")!;
                int inEngine = dspTrack.Engine.StageCount;

                var buffer = new float[BlockFrames * 2];
                Array.Fill(buffer, 0.8f);
                dspTrack.ProcessInto(buffer, BlockFrames);
                float output = buffer[0];

                // One stage is left: the compensator, which stays in the path so the track keeps
                // its place in the mix. What must be gone is the plugin, in the list and in the
                // audio alike.
                return inChain == 0 && inEngine == 1 && Math.Abs(output - 0.8f) < 1e-6
                    ? CaseVerdict.Pass($"chain={inChain}, engine={inEngine} (compensator only), output {output:0.####}")
                    : CaseVerdict.Fail($"chain={inChain}, engine={inEngine}, output {output:0.####} (expected 0, 1, 0.8)");
            }));

        yield return new TestCase(
            "V2-7-MOD-004",
            "Bypass keeps the instance and its latency, and only stops the processing (§10.3)",
            CaseKind.Model,
            "A track with one plugin that reports 64 frames of latency.",
            "Toggle bypass and compare the stage object, the latency and the engine's enabled count.",
            "Same object, same latency; the engine holds the plugin and the compensator, and only the plugin is disabled.",
            ctx => WithRack(ctx, "bypass", (path, index) => new RackStage("Delay", latencySamples: 64), (rack, _, mix) =>
            {
                rack.SyncTracks([("app:four", "Four")]);
                var track = rack.FindRow("app:four")!;
                rack.SelectedChain = track;
                rack.AddSelected();

                var slot = track.Chain.Slots[0];
                var stageBefore = slot.Stage;
                int latencyBefore = slot.LatencyFrames;

                slot.Bypassed = true;

                var engine = mix.FindTrack("app:four")!.Engine;
                var slotAfter = track.Chain.Slots[0];

                var problems = new List<string>();
                if (!ReferenceEquals(stageBefore, slotAfter.Stage))
                {
                    problems.Add("the instance was replaced rather than bypassed");
                }

                if (slotAfter.LatencyFrames != latencyBefore)
                {
                    problems.Add($"latency moved from {latencyBefore} to {slotAfter.LatencyFrames}");
                }

                // Two stages are expected: the bypassed plugin and the compensator, which is not
                // bypassed because the track must stay aligned either way.
                if (engine.StageCount != 2 || engine.EnabledStageCount != 1)
                {
                    problems.Add($"engine holds {engine.StageCount} stage(s) with {engine.EnabledStageCount} enabled");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass($"instance kept, latency {latencyBefore} frame(s), 2 stages / 1 enabled")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            }));

        yield return new TestCase(
            "V2-7-MOD-005",
            "A parameter write reaches the plugin, and the row shows what the plugin says",
            CaseKind.Model,
            "A stand-in plugin with three parameters that quantises to quarter steps.",
            "Write 0.6 to the first parameter and read the row back.",
            "The plugin holds 0.5 and the row shows 0.5, not the 0.6 the user asked for.",
            ctx => WithRack(ctx, "param", (path, index) => new RackStage("Param", parameterCount: 3, quantise: 0.25), (rack, _, _) =>
            {
                rack.SyncTracks([("app:five", "Five")]);
                var track = rack.FindRow("app:five")!;
                rack.SelectedChain = track;
                rack.AddSelected();

                var slot = track.Chain.Slots[0];
                slot.ShowParameters = true;

                if (slot.Parameters.Count != 3)
                {
                    return CaseVerdict.Fail($"the row shows {slot.Parameters.Count} parameter(s), expected 3");
                }

                var parameter = slot.Parameters[0];
                parameter.Value = 0.6;

                var pluginValue = ((RackStage)slot.Stage!).GetParameter(parameter.Id);

                return Math.Abs(pluginValue - 0.5) < 1e-9 && Math.Abs(parameter.Value - 0.5) < 1e-9
                    ? CaseVerdict.Pass($"plugin={pluginValue:0.###}, row={parameter.Value:0.###}")
                    : CaseVerdict.Fail($"plugin={pluginValue:0.###}, row={parameter.Value:0.###} (both must be 0.5)");
            }));

        yield return new TestCase(
            "V2-7-MOD-006",
            "A plugin with no parameters and no window still has a usable row",
            CaseKind.Model,
            "A stand-in stage that publishes no parameters.",
            "Open the parameter list, then bypass and remove the plugin.",
            "The list says so in words, and the row's other actions still work.",
            ctx => WithRack(ctx, "degrade", StandIn, (rack, _, _) =>
            {
                rack.SyncTracks([("app:six", "Six")]);
                var track = rack.FindRow("app:six")!;
                rack.SelectedChain = track;
                rack.AddSelected();

                var slot = track.Chain.Slots[0];
                slot.ShowParameters = true;

                var problems = new List<string>();

                if (slot.HasParameters)
                {
                    problems.Add("HasParameters is true for a plugin that publishes none");
                }

                if (string.IsNullOrWhiteSpace(slot.NoParametersText))
                {
                    problems.Add("NoParametersText is empty, so the panel would show a blank box");
                }

                slot.Bypassed = true;
                if (!slot.Bypassed)
                {
                    problems.Add("bypass did not take");
                }

                if (!slot.Remove())
                {
                    problems.Add("removal did not take");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("fallback text present, bypass and removal still work")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            }));

        yield return new TestCase(
            "V2-7-MOD-007",
            "An unreported latency reads as unknown, and the correction is entered in milliseconds",
            CaseKind.Model,
            "A stand-in plugin that refuses to report a latency.",
            "Read the row, then enter 21.3333 ms and read it again.",
            "First it says unknown; then it reports 1024 frames at 48 kHz, labelled as the host's correction.",
            ctx => WithRack(ctx, "latency", (path, index) => new RackStage("Mute", latencyKnown: false), (rack, _, _) =>
            {
                rack.SyncTracks([("app:seven", "Seven")]);
                var track = rack.FindRow("app:seven")!;
                rack.SelectedChain = track;
                rack.AddSelected();

                var slot = track.Chain.Slots[0];
                if (!slot.LatencyIsUnknown)
                {
                    return CaseVerdict.Fail($"an unreported latency reads as '{slot.LatencyText}'");
                }

                string before = slot.LatencyText;

                slot.LatencyOverrideText = "21.3333";

                bool frames = slot.LatencyFrames == 1024;
                bool corrected = slot.LatencyIsCorrected;

                return frames && corrected
                    ? CaseVerdict.Pass($"before: '{before}'; after: {slot.LatencyFrames} frame(s) / {slot.LatencyMs:0.###} ms (corrected)")
                    : CaseVerdict.Fail($"before: '{before}'; after: {slot.LatencyFrames} frame(s), corrected={corrected} (expected 1024 and true)");
            }));

        yield return new TestCase(
            "V2-7-MOD-008",
            "The panel's state words follow the engine through the states it can reach",
            CaseKind.Model,
            "A track with one plugin and a 48 kHz stereo format.",
            "Read the word for a fresh chain, a configured one, a playing one, a sleeping one, and a bypassed one.",
            "ready, ready, running, sleeping, bypassed — in that order, with no buffer held while idle.",
            ctx => WithRack(ctx, "states", StandIn, (rack, _, mix) =>
            {
                rack.SyncTracks([("app:eight", "Eight")]);
                var track = rack.FindRow("app:eight")!;
                rack.SelectedChain = track;
                var chain = track.Chain;
                var engine = mix.FindTrack("app:eight")!.Engine;

                var observed = new List<string> { chain.EngineStateText };

                // A track is never Disabled: its chain always carries the latency compensator, so
                // the engine is configured from the moment the track exists. "Ready with no
                // buffer" is the state that has to hold the zero-resource promise instead.
                int idleBuffers = engine.LiveBufferCount;

                rack.AddSelected();
                observed.Add(chain.EngineStateText);

                var dspTrack = mix.FindTrack("app:eight")!;
                var buffer = new float[BlockFrames * 2];
                Array.Fill(buffer, 0.5f);
                dspTrack.ProcessInto(buffer, BlockFrames);
                observed.Add(chain.EngineStateText);

                // 40 blocks of silence is well past the 200 ms confirmation window.
                Array.Clear(buffer);
                for (int i = 0; i < 40; i++)
                {
                    dspTrack.ProcessInto(buffer, BlockFrames);
                }

                observed.Add(chain.EngineStateText);

                chain.Slots[0].Bypassed = true;
                observed.Add(chain.Slots[0].StateText);

                var expected = new[] { "ready", "ready", "running", "sleeping", "bypassed" };
                bool ok = observed.SequenceEqual(expected) && idleBuffers == 0;

                return ok
                    ? CaseVerdict.Pass(string.Join(" -> ", observed) + $"; {idleBuffers} buffer(s) while idle; engine now {engine.State}")
                    : CaseVerdict.Fail(
                        "observed " + string.Join(" -> ", observed)
                        + $", {idleBuffers} idle buffer(s); expected " + string.Join(" -> ", expected) + " and 0 buffers");
            }));

        yield return new TestCase(
            "V2-7-MOD-009",
            "A track follows its application, and outlives it",
            CaseKind.Model,
            "A rack with no tracks.",
            "Sync two applications, add a plugin to one, then sync with only the other.",
            "Three rows (two tracks and the master); the vanished application keeps its row and its plugin, marked not live.",
            ctx => WithRack(ctx, "tracks", StandIn, (rack, _, _) =>
            {
                rack.SyncTracks([("app:a", "Alpha"), ("app:b", "Beta")]);

                var alpha = rack.FindRow("app:a");
                if (alpha is null)
                {
                    return CaseVerdict.Fail("the first application got no row");
                }

                rack.SelectedChain = alpha;
                rack.AddSelected();

                rack.SyncTracks([("app:b", "Beta")]);

                var problems = new List<string>();

                if (rack.Chains.Count != 3)
                {
                    problems.Add($"{rack.Chains.Count} row(s), expected 3 (two tracks and the master)");
                }

                var after = rack.FindRow("app:a");
                if (after is null)
                {
                    problems.Add("the row for the quiet application was removed, taking its chain with it");
                }
                else
                {
                    if (after.IsLive)
                    {
                        problems.Add("the row still claims to be live");
                    }

                    if (after.Chain.Slots.Count != 1)
                    {
                        problems.Add("the quiet application lost its plugin");
                    }
                }

                if (!rack.Master.IsMaster)
                {
                    problems.Add("the master row is not marked as the master");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("3 rows; the quiet application kept its row and its 1 plugin")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            }));

        yield return new TestCase(
            "V2-7-MOD-010",
            "The track cap is refused out loud, not silently",
            CaseKind.Model,
            "A rack over a graph whose limit is 64 tracks.",
            "Sync 66 applications.",
            "64 tracks exist and the status says the mix is at its limit.",
            ctx => WithRack(ctx, "cap", StandIn, (rack, _, mix) =>
            {
                var apps = Enumerable.Range(0, 66).Select(i => ($"app:{i}", $"App {i}")).ToList();
                rack.SyncTracks(apps);

                int tracks = mix.TrackCount;
                bool refused = rack.StatusText.Contains("limited to", StringComparison.OrdinalIgnoreCase);

                return tracks == MixGraph.DefaultMaxTracks && refused
                    ? CaseVerdict.Pass($"{tracks} tracks, status: '{rack.StatusText}'")
                    : CaseVerdict.Fail($"{tracks} tracks, status: '{rack.StatusText}' (expected 64 and a refusal)");
            }));

        yield return new TestCase(
            "V2-7-MOD-011",
            "A chain and its preset survive a save and come back through the rack",
            CaseKind.Model,
            "A rack with one track holding one plugin whose state is 0.5.",
            "Capture, then build a second rack over the same settings and restore.",
            "The second rack has the same track, one plugin, and the preset 0.5.",
            ctx => InScratch(ctx, "roundtrip", directory =>
            {
                float restored;
                string captured = "(not captured)";

                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                using (var mix = new MixGraph(Stereo()))
                {
                    var rack = new PluginRackViewModel(store, mix, (path, index) => new RackStage("Stateful", value: 0.5f));
                    try
                    {
                        // The product's own order: restore first (nothing saved yet), then edit.
                        rack.RestoreChains();
                        rack.SelectedPlugin = StandInChoice();
                        rack.SyncTracks([("app:snap", "Snap")]);
                        var track = rack.FindRow("app:snap")!;
                        rack.SelectedChain = track;
                        rack.AddSelected();

                        if (track.Chain.Slots.Count != 1)
                        {
                            return CaseVerdict.Fail("the plugin was not added");
                        }

                        rack.CaptureChains();

                        if (store.Settings.Chains.Count == 0)
                        {
                            return CaseVerdict.Fail("the capture wrote no chain");
                        }

                        captured = string.Join(
                            "; ",
                            store.Settings.Chains.Select(c => $"{c.TrackKey}:{c.Plugins.Count}"));

                        store.Flush();
                    }
                    finally
                    {
                        rack.Dispose();
                    }
                }

                // A second rack over the same directory, as a restart would build.
                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                using (var mix = new MixGraph(Stereo()))
                {
                    var rack = new PluginRackViewModel(store, mix, (path, index) => new RackStage("Stateful", value: 0f));
                    try
                    {
                        rack.SelectedPlugin = StandInChoice();
                        rack.RestoreChains();

                        var row = rack.FindRow("app:snap");
                        if (row is null)
                        {
                            return CaseVerdict.Fail(
                                $"the chain was not restored: {rack.StatusText}; captured {captured}; "
                                + $"reloaded {store.Settings.LoadNote} / {store.Settings.Chains.Count} chain(s)");
                        }

                        if (row.Chain.Slots.Count != 1)
                        {
                            return CaseVerdict.Fail($"{row.Chain.Slots.Count} plugin(s) restored, expected 1; captured {captured}");
                        }

                        restored = ((RackStage)row.Chain.Slots[0].Stage!).Value;
                    }
                    finally
                    {
                        rack.Dispose();
                    }
                }

                return Math.Abs(restored - 0.5f) < 1e-6
                    ? CaseVerdict.Pass($"restored preset {restored:0.###} after a save and a reload")
                    : CaseVerdict.Fail($"restored preset {restored:0.###}, expected 0.5");
            }));

        yield return new TestCase(
            "V2-7-MOD-012",
            "The add button refuses to act, and says why, when it has nothing to add",
            CaseKind.Model,
            "A rack with no scanned plugin and no selection.",
            "Call add with nothing selected, then select a plugin but no chain.",
            "Both are refused with a status, and no plugin is created.",
            ctx => WithRack(ctx, "refuse", StandIn, (rack, _, _) =>
            {
                // The helper installs a picker selection; this case is about having none.
                rack.SelectedPlugin = null;

                var problems = new List<string>();

                if (rack.CanAdd)
                {
                    problems.Add("CanAdd is true with nothing selected");
                }

                if (rack.AddSelected())
                {
                    problems.Add("the add succeeded with nothing selected");
                }

                if (string.IsNullOrWhiteSpace(rack.StatusText))
                {
                    problems.Add("the refusal was silent");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass($"refused with: '{rack.StatusText}'")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            }));

        yield return new TestCase(
            "V2-7-MOD-013",
            "Opening the rack re-reads the plugins instead of showing a stale row",
            CaseKind.Model,
            "A rack whose plugin has changed behind its back.",
            "Change the plugin's value directly, then open the panel.",
            "The row shows the new value after the panel opens.",
            ctx => WithRack(ctx, "reopen", (path, index) => new RackStage("Param", parameterCount: 1), (rack, _, _) =>
            {
                rack.SyncTracks([("app:reopen", "Reopen")]);
                var track = rack.FindRow("app:reopen")!;
                rack.SelectedChain = track;
                rack.AddSelected();

                var slot = track.Chain.Slots[0];
                slot.ShowParameters = true;

                var id = slot.Parameters[0].Id;
                ((RackStage)slot.Stage!).SetParameter(id, 0.75);

                if (Math.Abs(slot.Parameters[0].Value - 0.75) < 1e-9)
                {
                    return CaseVerdict.Fail("the row updated without being asked, so this case cannot tell");
                }

                rack.IsVisible = true;

                return Math.Abs(slot.Parameters[0].Value - 0.75) < 1e-9
                    ? CaseVerdict.Pass("the row re-read 0.75 when the panel opened")
                    : CaseVerdict.Fail($"the row still shows {slot.Parameters[0].Value:0.###}");
            }));

        yield return new TestCase(
            "V2-7-MOD-014",
            "Starting a session does not write over the chains it has not restored yet",
            CaseKind.Model,
            "A settings file that already holds one track chain with one plugin.",
            "Build a rack over it and read the saved chains before restoring.",
            "The saved chains are still there: building the rack records nothing.",
            ctx => InScratch(ctx, "startup", directory =>
            {
                // Phase 1: produce a settings file that has something to lose.
                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                using (var mix = new MixGraph(Stereo()))
                {
                    var rack = new PluginRackViewModel(store, mix, (path, index) => new RackStage("Stateful", value: 0.25f));
                    try
                    {
                        rack.RestoreChains();
                        rack.SelectedPlugin = StandInChoice();
                        rack.SyncTracks([("app:keep", "Keep")]);
                        rack.SelectedChain = rack.FindRow("app:keep");
                        rack.AddSelected();
                        rack.CaptureChains();
                        store.Flush();
                    }
                    finally
                    {
                        rack.Dispose();
                    }
                }

                // Phase 2: a new session. Building the rack must not touch the file's chains.
                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                using (var mix = new MixGraph(Stereo()))
                {
                    var rack = new PluginRackViewModel(store, mix, (path, index) => new RackStage("Stateful", value: 0f));
                    try
                    {
                        int beforeRestore = store.Settings.Chains.Count;
                        int pluginsBefore = store.Settings.Chains.Sum(c => c.Plugins.Count);

                        rack.RestoreChains();

                        var row = rack.FindRow("app:keep");
                        int pluginsAfter = row?.Chain.Slots.Count ?? 0;

                        return beforeRestore == 2 && pluginsBefore == 1 && pluginsAfter == 1
                            ? CaseVerdict.Pass(
                                $"before restore: {beforeRestore} chain(s) / {pluginsBefore} plugin(s); "
                                + $"after restore: {pluginsAfter} plugin(s) on the track")
                            : CaseVerdict.Fail(
                                $"before restore: {beforeRestore} chain(s) / {pluginsBefore} plugin(s), "
                                + $"after restore: {pluginsAfter} plugin(s) (expected 2 / 1 / 1)");
                    }
                    finally
                    {
                        rack.Dispose();
                    }
                }
            }));

        yield return new TestCase(
            "V2-7-MOD-015",
            "A chain with no live application shows a readable name, not its key",
            CaseKind.Model,
            "Keys in each of the forms the product builds: sys:, proc:, exe: and inst:.",
            "Ask the row's name helper what each key should show, then ask it about a name it has already learned.",
            "Every key unpacks to something a person can read, a real name is never replaced, and the key itself is untouched.",
            ctx =>
            {
                string[] keys =
                [
                    "sys:sounds",
                    "proc:cloudmusic",
                    "proc:pallas",
                    @"exe:c:\users\w e n\appdata\local\programs\@opencodedesktop\opencode.exe",
                    @"exe:E:\WEN Sound Library\src\WenSoundLibrary.App\bin\Release\net10.0-windows\WenSoundLibrary.App.exe",
                    "inst:{8a1f3c2e}",
                ];

                var unpacked = keys
                    .Select(k => new { Key = k, Name = RackTrackViewModel.ReadableName(k, k) })
                    .ToArray();

                // A name the product has learned from a live session must survive untouched.
                string learned = RackTrackViewModel.ReadableName("proc:neteasemusic", "网易云音乐");

                // An empty name is the same as "only the key is known".
                string empty = RackTrackViewModel.ReadableName("proc:cloudmusic", null);

                var evidence =
                    $"keys: {string.Join(" | ", unpacked.Select(u => $"{u.Key} -> {u.Name}"))}; "
                    + $"learned: {learned}; empty: {empty}";

                ctx.WriteEvidence("V2-7-chain-names.txt", evidence);

                var problems = new List<string>();

                foreach (var row in unpacked)
                {
                    if (row.Key.StartsWith("sys:", StringComparison.Ordinal) && row.Name != "System Sounds")
                    {
                        problems.Add($"{row.Key} showed '{row.Name}'");
                    }

                    if (row.Key.StartsWith("proc:", StringComparison.Ordinal)
                        && row.Name != row.Key[5..])
                    {
                        problems.Add($"{row.Key} showed '{row.Name}'");
                    }

                    if (row.Key.StartsWith("exe:", StringComparison.Ordinal))
                    {
                        // The file's own name, without the folder and without the extension.
                        if (row.Name.Contains('\\') || row.Name.Contains(':'))
                        {
                            problems.Add($"{row.Key} still showed a path: '{row.Name}'");
                        }

                        if (row.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            problems.Add($"{row.Key} still showed an extension: '{row.Name}'");
                        }
                    }
                }

                if (learned != "网易云音乐")
                {
                    problems.Add($"a learned name was replaced by '{learned}'");
                }

                if (empty != "cloudmusic")
                {
                    problems.Add($"an empty name produced '{empty}'");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"keys unpack to {string.Join(", ", unpacked.Select(u => u.Name))}; "
                        + "a learned name is kept", evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            });

        yield return new TestCase(
            "V2-7-MOD-016",
            "A channel has one fader (0-200%) and reads its chain as insert cells",
            CaseKind.Model,
            "A channel row with a live session, and a track whose chain grows past the strip's cells.",
            "Move the one fader across unity, then hand the row its chain, then hand it five plugins.",
            "Below unity only the session volume is written; above it the session is left at full and WEN's "
            + "gain is written; the value stops at the 200% ceiling; the cells name the chain in order and "
            + "the last cell counts what does not fit instead of dropping it.",
            ctx => WithRack(ctx, "cells", StandIn, (rack, _, _) =>
            {
                var writes = new List<string>();

                var row = new AudioAppViewModel(
                    new AudioAppSnapshot(
                        "app:cells",
                        "Cells",
                        @"C:\apps\cells.exe",
                        "cells",
                        AppState.Playing,
                        1,
                        4242,
                        DateTime.UtcNow,
                        DateTime.UtcNow,
                        VolumeControlAvailability.Available,
                        "session-cells",
                        0.35f,
                        false,
                        true,
                        [new AudioSessionRow("session-cells", 4242, AudioSessionStateKind.Active, 0.35f, false, true, null, null)]),
                    (_, volume) => writes.Add($"volume {volume:0.###}"),
                    (_, mute) => writes.Add($"mute {mute}"),
                    null,
                    (_, gain) => writes.Add($"gain {gain:0.###}"));

                var problems = new List<string>();

                // One fader, two mechanisms, never both: below unity the session, above it the gain.
                if (Math.Abs(row.Fader - 0.35f) > 0.0005f || row.FaderText != "35%")
                {
                    problems.Add($"a 35% session showed fader {row.Fader:0.###} / '{row.FaderText}'");
                }

                writes.Clear();
                row.Fader = 0.8f;
                if (Math.Abs(row.Volume - 0.8f) > 0.0005f
                    || Math.Abs(row.Gain - 1f) > 0.0005f
                    || writes.Count != 1
                    || writes[0] != "volume 0.8")
                {
                    problems.Add($"80% wrote [{string.Join(", ", writes)}] and left "
                        + $"{row.Volume:0.###}/{row.Gain:0.###}");
                }

                writes.Clear();
                row.Fader = 1.5f;
                if (Math.Abs(row.Volume - 1f) > 0.0005f
                    || Math.Abs(row.Gain - 1.5f) > 0.0005f
                    || !writes.Contains("gain 1.5"))
                {
                    problems.Add($"150% wrote [{string.Join(", ", writes)}] and left "
                        + $"{row.Volume:0.###}/{row.Gain:0.###}");
                }

                if (!row.FaderText.Contains("150%", StringComparison.Ordinal)
                    || !row.FaderText.Contains("+3.5 dB", StringComparison.Ordinal))
                {
                    problems.Add($"150% read as '{row.FaderText}'");
                }

                row.Fader = 3f;
                if (Math.Abs(row.Fader - GainStage.MaxGain) > 0.0005f)
                {
                    problems.Add($"300% resolved to {row.Fader:0.###}, expected the {GainStage.MaxGain} ceiling");
                }

                row.Fader = 0.5f;
                if (Math.Abs(row.Gain - 1f) > 0.0005f)
                {
                    problems.Add($"returning to 50% left WEN's gain at {row.Gain:0.###}");
                }

                // The chain, read as cells.
                rack.SelectedPlugin = StandInChoice();
                rack.SyncTracks([("app:cells", "Cells")]);
                var track = rack.FindRow("app:cells")!;
                rack.SelectedChain = track;
                rack.AddSelected();
                rack.AddSelected();

                row.ApplyChain(track.Chain.Slots);

                // Two plugins read as two cells and one empty one — not a rack of empty cells.
                if (row.Inserts.Count != 3)
                {
                    problems.Add($"{row.Inserts.Count} cells for two plugins, expected 3");
                }

                if (!row.Inserts[0].Label.StartsWith("Gain", StringComparison.Ordinal)
                    || row.Inserts[0].IsEmpty
                    || row.Inserts[0].InstanceKey is null)
                {
                    problems.Add($"cell 0 read '{row.Inserts[0].Label}' (empty={row.Inserts[0].IsEmpty})");
                }

                if (!row.Inserts[2].IsEmpty || row.Inserts[2].InstanceKey is not null)
                {
                    problems.Add($"the cell after two plugins read '{row.Inserts[2].Label}'");
                }

                rack.AddSelected();
                rack.AddSelected();
                rack.AddSelected();
                row.ApplyChain(track.Chain.Slots);

                var last = row.Inserts[AudioAppViewModel.InsertSlotCount - 1];
                if (!last.IsOverflow || !last.Label.Contains('2'))
                {
                    problems.Add($"five plugins ended in '{last.Label}' (overflow={last.IsOverflow})");
                }

                // Nothing stale when the chain is gone: one empty cell, and no plugin left behind.
                row.ApplyChain(null);
                if (row.Inserts.Count != 1 || !row.Inserts.All(c => c.IsEmpty && c.InstanceKey is null))
                {
                    problems.Add($"a cleared chain showed {row.Inserts.Count} cell(s): "
                        + string.Join(", ", row.Inserts.Select(c => $"'{c.Label}'")));
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"0.35/0.8/1.5/'{row.FaderText}' fader moves wrote [{string.Join(", ", writes)}]; "
                        + $"5 plugins read as '{row.Inserts[0].Label}' + 2 more + '{last.Label}'")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            }));

        // ================= Runtime: the real plugin, in a real child process =================

        yield return new TestCase(
            "V2-7-RUN-001",
            "A real plugin's own window opens inside its child process, and its parameters stay readable",
            CaseKind.Runtime,
            $"The VST3 fixture at {MiniPluginFixture.Requirement} and a built product executable.",
            "Load the fixture into a child of the product, open its editor, then read its parameters.",
            "The editor opens, the parameter list is not empty, and the child is still answering.",
            ctx => WithRealPlugin(ctx, (stage, bridge) =>
            {
                var problems = new List<string>();

                bool opened = stage.OpenRemoteEditor();
                if (!opened)
                {
                    problems.Add("the editor could not be opened");
                }

                var parameters = stage.ReadParameters();
                if (parameters.Count == 0)
                {
                    problems.Add("the parameter list is empty, so the fallback UI would show nothing");
                }

                if (!bridge.IsAlive)
                {
                    problems.Add("the child died while the editor was open");
                }

                stage.CloseRemoteEditor();

                return problems.Count == 0
                    ? CaseVerdict.Pass($"editor opened in child {bridge.ChildProcessId}, {parameters.Count} parameter(s) published, child alive")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            }));

        yield return new TestCase(
            "V2-7-RUN-002",
            "Opening and closing the editor three times neither throws nor kills the child (I-03)",
            CaseKind.Runtime,
            $"The VST3 fixture at {MiniPluginFixture.Requirement} and a built product executable.",
            "Cycle open/close three times and compare the child before and after.",
            "No exception, the child is still answering, and the parameter list is unchanged.",
            ctx => WithRealPlugin(ctx, (stage, bridge) =>
            {
                int before = stage.ReadParameters().Count;
                var problems = new List<string>();

                for (int i = 0; i < 3; i++)
                {
                    try
                    {
                        stage.OpenRemoteEditor();
                        stage.CloseRemoteEditor();
                    }
                    catch (Exception ex)
                    {
                        problems.Add($"cycle {i + 1} threw {ex.GetType().Name}: {ex.Message}");
                        break;
                    }
                }

                if (!bridge.IsAlive)
                {
                    problems.Add("the child did not survive the cycles");
                }

                int after = stage.ReadParameters().Count;
                if (after != before)
                {
                    problems.Add($"the parameter list changed from {before} to {after}");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass($"3 open/close cycles, child pid {bridge.ChildProcessId} still alive, {after} parameter(s)")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            }));

        yield return new TestCase(
            "V2-7-RUN-004",
            "The rack panel and the full mixer load, and every style they name resolves",
            CaseKind.Runtime,
            "A built product assembly with its BAML and both theme dictionaries.",
            "Merge the themes, build a rack with one plugin, bind the panel to it, then measure and arrange it; construct the mixer window.",
            "Everything loads and lays out without an exception: no XAML error, no missing StaticResource, no failing template.",
            ctx => InScratch(ctx, "xaml", directory =>
            {
                System.Windows.Application? created = null;

                try
                {
                    if (System.Windows.Application.Current is null)
                    {
                        created = new System.Windows.Application();
                    }

                    var resources = System.Windows.Application.Current!.Resources;

                    resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/WENAudioBus;component/Themes/MixerTheme.xaml"),
                    });

                    resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/WENAudioBus;component/Themes/PluginRackTheme.xaml"),
                    });

                    using var store = SettingsStore.Load(ctx.Dispatcher, directory);
                    using var mix = new MixGraph(Stereo());
                    var rack = new PluginRackViewModel(store, mix, (path, index) => new RackStage("Panel", parameterCount: 2));
                    try
                    {
                        rack.RestoreChains();
                        rack.SelectedPlugin = StandInChoice();
                        rack.SyncTracks([("app:panel", "Panel")]);
                        rack.SelectedChain = rack.FindRow("app:panel");
                        rack.AddSelected();

                        // Expand the parameter list so its template is built too: a template that
                        // only fails when it is instantiated would otherwise go unnoticed.
                        rack.FindRow("app:panel")!.Chain.Slots[0].ShowParameters = true;
                        rack.IsVisible = true;

                        var panel = new WenAudioBus.Views.PluginRackPanel { DataContext = rack };
                        panel.Measure(new System.Windows.Size(760, 420));
                        panel.Arrange(new System.Windows.Rect(0, 0, 760, 420));

                        // Constructing the window parses its XAML, which is where a missing style
                        // key or a bad binding path would surface. It is never shown.
                        var window = new WenAudioBus.Views.MixerWindow();

                        return CaseVerdict.Pass(
                            $"panel laid out at {panel.DesiredSize.Width:0}x{panel.DesiredSize.Height:0}, "
                            + $"mixer window constructed ({window.Width:0}x{window.Height:0})");
                    }
                    finally
                    {
                        rack.Dispose();
                    }
                }
                catch (Exception ex)
                {
                    return CaseVerdict.Fail($"{ex.GetType().Name}: {ex.Message}");
                }
                finally
                {
                    // A second Application cannot be created later in the process, so the one this
                    // case made is kept for any case that follows.
                    _ = created;
                }
            }));

        yield return new TestCase(
            "V2-7-RUN-003",
            "The panel lays out correctly at 103% display scaling",
            CaseKind.Runtime,
            "A display set to 103% scaling.",
            "Lay the rack panel out at the logical space 103% scaling leaves for the same physical "
            + "window, and at a narrower one still, and measure what it asks for.",
            "The panel fits inside each constraint instead of demanding more room than it was given, "
            + "and has a real size at every one of them.",
            ctx => PanelFitsItsLogicalSpace(ctx));
    }

    // ================= helpers =================

    private static string ReadProduct(VerifyContext ctx, params string[] parts) =>
        File.ReadAllText(Path.Combine([ctx.ProductProjectDirectory, .. parts]));

    private static int Count(string text, string needle)
    {
        int count = 0;
        int index = 0;

        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }

    /// <summary>The default stand-in: a gain stage that publishes nothing.</summary>
    private static DspStage? StandIn(string binaryPath, int classIndex) => new RackStage("Gain");

    /// <summary>
    /// A descriptor for the stand-in, so the picker has something to select without a scan.
    /// </summary>
    /// <remarks>
    /// The descriptor is plain data by design — scanning produces one and nothing else — which is
    /// what lets a case stand in for the picker without touching the file system.
    /// </remarks>
    private static PluginCatalogRowViewModel StandInChoice()
    {
        var pluginClass = new PluginClass(
            "Stand-in",
            "Audio Module Class",
            0,
            "00112233445566778899aabbccddeeff",
            PluginClassKind.AudioModule);

        var descriptor = new PluginDescriptor(
            "/fixture/rack-stage.vst3",
            "/fixture/rack-stage.vst3",
            "WEN",
            string.Empty,
            string.Empty,
            0,
            [pluginClass]);

        return new PluginCatalogRowViewModel(descriptor, pluginClass);
    }

    /// <summary>
    /// Runs <paramref name="body"/> against a rack over a scratch settings directory.
    /// </summary>
    /// <remarks>
    /// The store, the graph and the rack are all disposed in the reverse order they were built, and
    /// the scratch directory is removed afterwards, so no case can leave state behind for the next
    /// one — or for the user's own settings.
    /// </remarks>
    private static CaseVerdict WithRack(
        VerifyContext ctx,
        string label,
        Func<string, int, DspStage?> factory,
        Func<PluginRackViewModel, SettingsStore, MixGraph, CaseVerdict> body)
    {
        return InScratch(ctx, label, directory =>
        {
            SettingsStore? store = null;
            MixGraph? mix = null;
            PluginRackViewModel? rack = null;

            try
            {
                store = SettingsStore.Load(ctx.Dispatcher, directory);
                mix = new MixGraph(Stereo());
                rack = new PluginRackViewModel(store, mix, factory);

                // The picker's selection is what "add" uses, so a descriptor is installed directly:
                // scanning the machine is a different concern, and it is checked on its own.
                rack.SelectedPlugin = StandInChoice();

                return body(rack, store, mix);
            }
            catch (Exception ex)
            {
                return CaseVerdict.Fail($"unhandled {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                rack?.Dispose();
                mix?.Dispose();
                store?.Dispose();
            }
        });
    }

    private static CaseVerdict InScratch(VerifyContext ctx, string label, Func<string, CaseVerdict> body)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "wenbusverify-v27-" + label + "-" + Guid.NewGuid().ToString("N")[..8]);

        try
        {
            Directory.CreateDirectory(directory);
            return body(directory);
        }
        catch (Exception ex)
        {
            return CaseVerdict.Fail($"unhandled {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
            catch
            {
                // A leftover scratch directory is not a verification failure.
            }
        }
    }

    /// <summary>
    /// Starts a real child of the real product, loads the real fixture into it, and runs
    /// <paramref name="body"/>.
    /// </summary>
    private static CaseVerdict WithRealPlugin(
        VerifyContext ctx,
        Func<RemoteVst3PluginStage, PluginHostBridgeProcess, CaseVerdict> body)
    {
        if (ctx.ProductExecutablePath is null)
        {
            return CaseVerdict.Blocked(
                "the product executable could not be located, so no child of the product could be started. "
                + "Build it with: dotnet build src/WenAudioBus/WenAudioBus.csproj, "
                + "or pass --product <path to WENAudioBus.exe>.");
        }

        if (FixturePath is not { } fixture || !File.Exists(fixture))
        {
            return CaseVerdict.Blocked(MiniPluginFixture.MissingReason);
        }

        var scanner = new PluginScanner();
        var entry = scanner.Inspect(fixture);

        if (entry.Descriptor is not { } descriptor)
        {
            return CaseVerdict.Blocked($"the fixture could not be read: {entry.Failure}");
        }

        var pluginClass = descriptor.AudioModules.FirstOrDefault();
        if (pluginClass is null)
        {
            return CaseVerdict.Blocked("the fixture publishes no audio module");
        }

        IsolatedPluginHost? host = null;
        RemoteVst3PluginStage? stage = null;

        try
        {
            host = new IsolatedPluginHost(ctx.ProductExecutablePath!);
            stage = host.Load(descriptor, pluginClass, "v27-fixture");

            if (stage is null)
            {
                return CaseVerdict.Blocked($"the product could not load the fixture: {host.LastFailure}");
            }

            // Prepare is what makes the child configure the plugin, and configuring is what makes
            // it publish a latency, a tail and a parameter list.
            stage.Prepare(Stereo());

            var bridge = FindBridge(host, stage);
            if (bridge is null)
            {
                return CaseVerdict.Fail("the stage is not backed by a child process");
            }

            return body(stage, bridge);
        }
        catch (Exception ex)
        {
            return CaseVerdict.Fail($"unhandled {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            stage?.Dispose();
            host?.Dispose();
        }
    }

    /// <summary>
    /// Finds the child that carries a stage, so a case can ask whether it is still alive.
    /// </summary>
    /// <remarks>
    /// The host keeps that mapping private on purpose; the case only needs the process id and the
    /// liveness answer, both of which the bridge process already exposes.
    /// </remarks>
    private static PluginHostBridgeProcess? FindBridge(IsolatedPluginHost host, RemoteVst3PluginStage stage)
    {
        var field = typeof(IsolatedPluginHost).GetField(
            "_loaded",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        if (field?.GetValue(host) is not System.Collections.IEnumerable items)
        {
            return null;
        }

        foreach (var item in items)
        {
            var type = item?.GetType();
            var stageProperty = type?.GetProperty("Stage");
            if (stageProperty?.GetValue(item) is not RemoteVst3PluginStage candidate
                || !ReferenceEquals(candidate, stage))
            {
                continue;
            }

            return type?.GetProperty("Bridge")?.GetValue(item) as PluginHostBridgeProcess;
        }

        return null;
    }

    /// <summary>
    /// A stand-in plugin: a gain stage that can publish parameters, a latency, a preset and a
    /// preset that quantises.
    /// </summary>
    /// <remarks>
    /// Deliberately one type with flags rather than several types, so a case reads as "a plugin
    /// that reports no latency" instead of as a class name the reader has to look up.
    /// </remarks>
    private sealed class RackStage : DspStage, IPluginStateStage, IPluginParameterStage, IBypassableStage
    {
        private readonly string _name;
        private readonly List<PluginParameterInfo> _parameters = [];
        private readonly Dictionary<uint, double> _values = new();
        private readonly double _quantise;
        private readonly float _gain;
        private readonly int _latencySamples;
        private readonly bool _latencyKnown;
        private readonly bool _square;

        public RackStage(
            string name,
            int parameterCount = 0,
            double quantise = 0.0,
            float gain = 1f,
            int latencySamples = 0,
            bool latencyKnown = true,
            float value = 0f,
            bool square = false)
        {
            _name = name;
            _quantise = quantise;
            _gain = gain;
            _latencySamples = latencySamples;
            _latencyKnown = latencyKnown;
            _square = square;
            Value = value;

            for (int i = 0; i < parameterCount; i++)
            {
                var info = new PluginParameterInfo(i, (uint)(i + 1), $"Param {i + 1}", string.Empty, 0, 0.0);
                _parameters.Add(info);
                _values[info.Id] = 0.0;
            }
        }

        public override string Name => _name;

        /// <summary>
        /// Bypass is a routing decision (§10.3): the stage stops being visited, and nothing about
        /// it is released or reset. The base class reports Enabled, which is what the engine reads.
        /// </summary>
        public bool Bypassed { get; private set; }

        public void SetBypass(bool bypass) => Bypassed = bypass;

        public override bool Enabled => !Bypassed;

        /// <summary>A gain, so the engine sees a non-silent block and leaves Standby.</summary>
        public override void Process(float[] buffer, int offset, int frames)
        {
            int samples = frames * 2;
            for (int i = 0; i < samples; i++)
            {
                float sample = buffer[offset + i] * _gain;
                buffer[offset + i] = _square ? sample * sample : sample;
            }
        }

        protected override int ReportedLatencySamples => _latencySamples;

        protected override bool ReportedLatencyIsKnown => _latencyKnown;

        public string? PluginBinaryPath => "/fixture/rack-stage.vst3";

        public string? PluginClassId => "00112233445566778899aabbccddeeff";

        public float Value { get; set; }

        public byte[]? CaptureState() => BitConverter.GetBytes(Value);

        public bool RestoreState(byte[] state)
        {
            if (state is null || state.Length < sizeof(float))
            {
                return false;
            }

            Value = BitConverter.ToSingle(state);
            return true;
        }

        public IReadOnlyList<PluginParameterInfo> ReadParameters(int limit = 512) =>
            _parameters.Take(limit).ToList();

        public double GetParameter(uint id) => _values.TryGetValue(id, out var value) ? value : 0.0;

        public bool SetParameter(uint id, double normalized)
        {
            if (!_values.ContainsKey(id))
            {
                return false;
            }

            var clamped = Math.Clamp(normalized, 0.0, 1.0);
            if (_quantise > 0.0)
            {
                clamped = Math.Round(clamped / _quantise) * _quantise;
            }

            _values[id] = clamped;
            return true;
        }
    }

    /// <summary>
    /// Lays the rack panel out at the logical space a scaled display leaves it, and says what it
    /// asks for.
    /// </summary>
    /// <remarks>
    /// Changing the machine's display scaling is a system-wide setting this stage does not touch,
    /// and it is also the wrong thing to measure: a window is laid out in device-independent units,
    /// so 103% does not change the layout - it changes how many of those units fit in the same
    /// physical window. That is the question worth answering, and it can be answered without
    /// touching the display at all: constrain the panel to 505x292 units instead of 520x300 and see
    /// whether it fits or demands more room than it was given.
    /// </remarks>
    private static CaseVerdict PanelFitsItsLogicalSpace(VerifyContext ctx)
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "wenbusverify", "scale-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(directory);

        try
        {
            using var store = SettingsStore.Load(ctx.Dispatcher, directory);
            using var mix = new MixGraph(DspFormat.Create(48000, 2, 1024));

            var rack = new PluginRackViewModel(store, mix, (_, _) => (WenAudioBus.Core.Dsp.DspStage?)null);
            _ = rack.RestoreChains();

            foreach (var (key, name) in new[]
                     {
                         ("app:one", "one"), ("app:two", "two"), ("app:three", "three"),
                     })
            {
                rack.EnsureTrackFor(key, name, 1f);
            }

            ProductTheme.Ensure();
            var panel = new PluginRackPanel { DataContext = rack };

            var constraints = new[] { (505.0, 292.0), (600.0, 400.0), (420.0, 260.0) };
            var problems = new List<string>();
            var lines = new List<string>();

            foreach (var (width, height) in constraints)
            {
                panel.Measure(new Size(width, height));
                panel.Arrange(new Rect(0, 0, width, height));
                panel.UpdateLayout();

                var desired = panel.DesiredSize;
                lines.Add(
                    $"{width:0}x{height:0}: wants {desired.Width:0.#}x{desired.Height:0.#}, "
                    + $"has {panel.ActualWidth:0.#}x{panel.ActualHeight:0.#}");

                if (desired.Width > width + 0.5 || desired.Height > height + 0.5)
                {
                    problems.Add($"at {width:0}x{height:0} it wants {desired.Width:0.#}x{desired.Height:0.#}");
                }

                if (panel.ActualWidth <= 0 || panel.ActualHeight <= 0)
                {
                    problems.Add($"at {width:0}x{height:0} it has no size");
                }
            }

            var evidence = string.Join("; ", lines);

            return problems.Count == 0
                ? CaseVerdict.Pass(
                    "the panel fits every constraint, including the space 103% scaling leaves for a "
                    + "520x300 window", evidence)
                : CaseVerdict.Fail(string.Join("; ", problems), evidence);
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
