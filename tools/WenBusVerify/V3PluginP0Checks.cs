using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Plugins;
using WenAudioBus.Core.Settings;
using WenAudioBus.ViewModels;

namespace WenBusVerify;

/// <summary>
/// V3-P: the plugin path as a track experiences it — one real VST3, real samples, a real mix.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this exists next to V2-3.</b> V2-3 proves the host can carry audio through a plugin, but
/// it proves it about a bare <see cref="DspEngine"/> — plugin, format, block. The product never runs
/// that shape. What it runs is a track: the capture's block goes into the track's chain, comes out,
/// gets trimmed by the fader and the balance, is summed into a bus, and only then is the master's
/// chain run over it. A plugin can work perfectly in the first shape and be inaudible in the second,
/// and the space between them is exactly where "the plugin is loaded but nothing happens" lives.
/// </para>
/// <para>
/// <b>How the numbers are judged.</b> The fixture is a gain: one parameter, one multiply. That makes
/// it possible to say what the output <i>should</i> be rather than only that it is not silence. At
/// half gain the bus has to be half the input, delayed by the latency the plugin declared and by
/// nothing else; bypassed, it has to be the input exactly; removed, it has to be the input exactly
/// and immediately, with no leftover delay.
/// </para>
/// <para>
/// <b>What this does not prove.</b> There is no sound card in this loop, so it proves the arithmetic
/// and the ordering, not that a speaker moved. The report says so rather than implying more.
/// </para>
/// </remarks>
internal static class V3PluginP0Checks
{
    private const int SampleRate = 48000;
    private const int BlockFrames = 480;
    private const int Blocks = 6;

    public static IEnumerable<TestCase> All()
    {
        yield return APluginInsideATrackScalesThatTrack();
        yield return BypassLetsTheOriginalThroughUntouched();
        yield return RemovingThePluginLeavesTheTrackClean();
        yield return TheParameterSurvivesARecreate();
        yield return MovingAParameterChangesTheSoundAtOnce();
        yield return BothPanelsInsertByTheSameKeyThroughTheSamePath();
        yield return TheCompactPanelUsesTheMixersOwnInsertCells();
    }

    // ================================================================ audio

    private static TestCase APluginInsideATrackScalesThatTrack() => new(
        "V3-PL-RUN-001",
        "A real plugin on a track halves that track, and only that track",
        CaseKind.Runtime,
        $"The fixture {MiniPluginFixture.Requirement} exists.",
        "Build a mix with two identical tracks, put the fixture on the first at 0.5 gain, feed both "
        + "the same 440 Hz tone, and compare the bus against what the two tracks should sum to.",
        "The first track contributes half of its input, the second contributes all of it, and the "
        + "sum is what a listener would hear. A plugin that loads but does not process shows up here "
        + "as a bus that is too loud, not as silence.",
        ctx =>
        {
            var (descriptor, pluginClass, blocked) = LoadFixture();
            if (descriptor is null)
            {
                return blocked!;
            }

            using var manager = new Vst3PluginManager();
            var stage = manager.Load(descriptor, pluginClass!);
            if (stage.SlotState == PluginSlotState.Failed)
            {
                return CaseVerdict.Fail($"the fixture did not load: {stage.Failure}");
            }

            // One parameter, and it is a gain: 0.5 is half, not "somewhere quieter".
            if (!stage.SetParameter(0, 0.5))
            {
                return CaseVerdict.Fail("the fixture refused its gain parameter");
            }

            using var mix = new MixGraph(DspFormat.Create(SampleRate, 2, 1024));
            mix.OutputMode = OutputCompressorMode.Off;

            var first = mix.AddTrack("with-plugin");
            var second = mix.AddTrack("clean");

            first.Chain.Append("p1", stage);
            first.Refresh();
            first.SetSourceActive(true);
            second.SetSourceActive(true);
            mix.Replan();

            var run = RunBothTracks(mix, first, second);
            if (run.Failure is not null)
            {
                return CaseVerdict.Fail(run.Failure);
            }

            int latency = first.LatencyFrames;
            double expected = 1.5;
            double measured = run.MeasuredRatio;

            var evidence =
                $"trackLatency={latency}; pluginLatency={stage.LatencySamples}; "
                + $"expectedRatio={expected:F3}; measuredRatio={measured:F4}; "
                + $"inputPeak={run.InputPeak:F4}; busPeak={run.BusPeak:F4}; "
                + $"alignment={mix.Describe()}";

            ctx.WriteEvidence("v3-pl-run-001-track-gain.json", evidence);

            if (Math.Abs(measured - expected) > 0.02)
            {
                return CaseVerdict.Fail(
                    $"the two tracks should sum to {expected:F3}x the input, and summed to "
                    + $"{measured:F4}x. A plugin that loads without processing reads exactly like "
                    + "this", evidence);
            }

            return CaseVerdict.Pass(
                $"two identical tracks, one with the fixture at half gain, sum to {measured:F4}x "
                + $"the input (expected {expected:F2}x), delayed by the declared {latency} frame(s)",
                evidence);
        });

    private static TestCase BypassLetsTheOriginalThroughUntouched() => new(
        "V3-PL-RUN-002",
        "Bypassing the plugin gives back the original signal, sample for sample",
        CaseKind.Runtime,
        $"The fixture {MiniPluginFixture.Requirement} exists.",
        "Halve the gain, then bypass the plugin, then compare the bus against the input.",
        "The bus is the input, delayed by the plugin's latency and otherwise identical. A bypass "
        + "that only turns the effect down is the difference between a control that works and one "
        + "that lies about what it does.",
        ctx =>
        {
            var (descriptor, pluginClass, blocked) = LoadFixture();
            if (descriptor is null)
            {
                return blocked!;
            }

            using var manager = new Vst3PluginManager();
            var stage = manager.Load(descriptor, pluginClass!);
            if (stage.SlotState == PluginSlotState.Failed)
            {
                return CaseVerdict.Fail($"the fixture did not load: {stage.Failure}");
            }

            stage.SetParameter(0, 0.25);

            using var mix = new MixGraph(DspFormat.Create(SampleRate, 2, 1024));
            mix.OutputMode = OutputCompressorMode.Off;

            var track = mix.AddTrack("bypassed");
            track.Chain.Append("p1", stage);
            track.Refresh();
            track.SetSourceActive(true);
            mix.Replan();

            // Let the plugin's own delay line fill before the comparison, so the only thing being
            // measured is the bypass and not the fill.
            RunBothTracks(mix, track, null);

            if (!track.Chain.SetBypass("p1", true))
            {
                return CaseVerdict.Fail("the chain refused the bypass");
            }

            track.Refresh();
            mix.Replan();

            var run = RunBothTracks(mix, track, null);
            if (run.Failure is not null)
            {
                return CaseVerdict.Fail(run.Failure);
            }

            int latency = track.LatencyFrames;
            var evidence =
                $"latency={latency}; bypassedRatio={run.MeasuredRatio:F5}; "
                + $"maxErrorAgainstDelayedInput={run.MaxError:E2}; samples={run.Compared}";

            ctx.WriteEvidence("v3-pl-run-002-bypass.json", evidence);

            if (run.MaxError > 1e-6)
            {
                return CaseVerdict.Fail(
                    $"a bypassed plugin still changed the signal: worst sample differs by "
                    + $"{run.MaxError:E2} from the input delayed by {latency}", evidence);
            }

            return CaseVerdict.Pass(
                $"bypassed output matches the input delayed by {latency} frame(s) exactly "
                + $"({run.Compared} samples, worst error {run.MaxError:E1})", evidence);
        });

    private static TestCase RemovingThePluginLeavesTheTrackClean() => new(
        "V3-PL-RUN-003",
        "Removing the plugin restores the track, and takes its latency with it",
        CaseKind.Runtime,
        $"The fixture {MiniPluginFixture.Requirement} exists.",
        "Run the fixture on a track, remove it, and compare the bus against the undelayed input.",
        "The bus is the input with no delay and no gain change, and the track is still there. A "
        + "removal that leaves the delay line in the path would shift this track against all the "
        + "others, which is a bug nobody would think to look for.",
        ctx =>
        {
            var (descriptor, pluginClass, blocked) = LoadFixture();
            if (descriptor is null)
            {
                return blocked!;
            }

            using var manager = new Vst3PluginManager();
            var stage = manager.Load(descriptor, pluginClass!);
            if (stage.SlotState == PluginSlotState.Failed)
            {
                return CaseVerdict.Fail($"the fixture did not load: {stage.Failure}");
            }

            stage.SetParameter(0, 0.5);

            using var mix = new MixGraph(DspFormat.Create(SampleRate, 2, 1024));
            mix.OutputMode = OutputCompressorMode.Off;

            var track = mix.AddTrack("removable");
            track.Chain.Append("p1", stage);
            track.Refresh();
            track.SetSourceActive(true);
            mix.Replan();

            RunBothTracks(mix, track, null);

            if (!track.Chain.Remove("p1"))
            {
                return CaseVerdict.Fail("the chain refused the removal");
            }

            track.Refresh();
            mix.Replan();

            var run = RunBothTracks(mix, track, null);
            if (run.Failure is not null)
            {
                return CaseVerdict.Fail(run.Failure);
            }

            var evidence =
                $"tracks={mix.TrackCount}; chainCount={track.Chain.Count}; "
                + $"latency={track.LatencyFrames}; ratio={run.MeasuredRatio:F5}; "
                + $"maxError={run.MaxError:E2}; samples={run.Compared}";

            ctx.WriteEvidence("v3-pl-run-003-remove.json", evidence);

            if (mix.TrackCount != 1)
            {
                return CaseVerdict.Fail($"the track went with the plugin: {mix.TrackCount} left", evidence);
            }

            if (track.LatencyFrames != 0)
            {
                return CaseVerdict.Fail(
                    $"the track still reports {track.LatencyFrames} frame(s) of latency after the "
                    + "plugin that caused it was removed", evidence);
            }

            if (run.MaxError > 1e-6)
            {
                return CaseVerdict.Fail(
                    $"the track is not the input again: worst sample differs by {run.MaxError:E2}",
                    evidence);
            }

            return CaseVerdict.Pass(
                $"the plugin is gone, the track remains, latency is back to 0 and the signal is the "
                + $"input again ({run.Compared} samples, worst error {run.MaxError:E1})", evidence);
        });

    private static TestCase TheParameterSurvivesARecreate() => new(
        "V3-PL-RUN-004",
        "A plugin's settings survive being closed and created again",
        CaseKind.Runtime,
        $"The fixture {MiniPluginFixture.Requirement} exists.",
        "Set the gain to a quarter, capture the plugin's state, throw the instance away, create a "
        + "new one from the same bundle and give it back that state.",
        "The new instance processes at a quarter gain too. Measured by processing, not by reading "
        + "the parameter back: a state blob that restores the number and not the sound is the "
        + "failure this is here to catch.",
        ctx =>
        {
            var (descriptor, pluginClass, blocked) = LoadFixture();
            if (descriptor is null)
            {
                return blocked!;
            }

            byte[]? state;
            double before;

            using (var manager = new Vst3PluginManager())
            {
                var stage = manager.Load(descriptor, pluginClass!);
                if (stage.SlotState == PluginSlotState.Failed)
                {
                    return CaseVerdict.Fail($"the fixture did not load: {stage.Failure}");
                }

                stage.SetParameter(0, 0.25);
                state = stage.CaptureState();

                if (state is null || state.Length == 0)
                {
                    return CaseVerdict.Fail("the fixture produced no state to carry");
                }

                before = MeasureTrackGain(stage);
            }

            using var second = new Vst3PluginManager();
            var recreated = second.Load(descriptor, pluginClass!);
            if (recreated.SlotState == PluginSlotState.Failed)
            {
                return CaseVerdict.Fail($"the fixture did not load a second time: {recreated.Failure}");
            }

            if (!recreated.RestoreState(state))
            {
                return CaseVerdict.Fail("the second instance refused the state");
            }

            double after = MeasureTrackGain(recreated);

            var evidence =
                $"stateBytes={state.Length}; firstInstanceGain={before:F4}; "
                + $"secondInstanceGain={after:F4}";

            ctx.WriteEvidence("v3-pl-run-004-state.json", evidence);

            if (Math.Abs(before - 0.25) > 0.02)
            {
                return CaseVerdict.Fail(
                    $"the first instance did not run at a quarter gain: {before:F4}", evidence);
            }

            if (Math.Abs(after - before) > 0.01)
            {
                return CaseVerdict.Fail(
                    $"the recreated instance runs at {after:F4} where the original ran at "
                    + $"{before:F4}; {state.Length} bytes of state were not enough", evidence);
            }

            return CaseVerdict.Pass(
                $"a quarter gain was carried across {state.Length} bytes of state: "
                + $"{before:F4} before, {after:F4} after", evidence);
        });

    private static TestCase MovingAParameterChangesTheSoundAtOnce() => new(
        "V3-PL-RUN-005",
        "Moving a plugin's parameter from WEN changes the sound before anything is reloaded",
        CaseKind.Runtime,
        $"The fixture {MiniPluginFixture.Requirement} exists.",
        "Put the fixture on a track, play it, then move its only parameter twice through the same "
        + "call the parameter list uses, and measure the track after each move.",
        "Each new value is what comes out. A parameter list that moves a slider and leaves the "
        + "sound alone is a control that lies, and it is the plugin feature failing in the quietest "
        + "possible way.",
        ctx =>
        {
            var (descriptor, pluginClass, blocked) = LoadFixture();
            if (descriptor is null)
            {
                return blocked!;
            }

            using var manager = new Vst3PluginManager();
            var stage = manager.Load(descriptor, pluginClass!);
            if (stage.SlotState == PluginSlotState.Failed)
            {
                return CaseVerdict.Fail($"the fixture did not load: {stage.Failure}");
            }

            using var mix = new MixGraph(DspFormat.Create(SampleRate, 2, 1024));
            mix.OutputMode = OutputCompressorMode.Off;

            var track = mix.AddTrack("moved");
            track.Chain.Append("p1", stage);
            track.Refresh();
            track.SetSourceActive(true);
            mix.Replan();

            // The value the plugin was created with, then three moves, all through the host. The
            // track is built once, because a graph owns the stages in its chains and disposing it
            // would take the plugin with it - the parameter list has to keep working on a live one.
            var steps = new List<(double Set, double Expected)> { (1.0, 1.0) };

            foreach (double value in new[] { 0.5, 0.25, 0.8 })
            {
                steps.Add((value, value));
            }

            var seen = new List<string>();
            var problems = new List<string>();

            foreach (var step in steps)
            {
                if (!stage.SetParameter(0, step.Set))
                {
                    return CaseVerdict.Fail(
                        $"the fixture refused {step.Set}; readsBack={stage.GetParameter(0):F3}; "
                        + $"seen=[{string.Join(", ", seen)}]");
                }

                var run = RunBothTracks(mix, track, null);
                if (run.Failure is not null)
                {
                    return CaseVerdict.Fail(run.Failure);
                }

                double measured = run.MeasuredRatio;
                seen.Add($"{step.Set:F2}->{measured:F4}");

                if (Math.Abs(measured - step.Expected) > 0.02)
                {
                    problems.Add($"set {step.Set:F2} and the track played at {measured:F4}");
                }
            }

            var evidence = string.Join(", ", seen);
            ctx.WriteEvidence("v3-pl-run-005-live-parameter.txt", evidence);

            return problems.Count == 0
                ? CaseVerdict.Pass($"every change was heard immediately: {evidence}", evidence)
                : CaseVerdict.Fail(string.Join("; ", problems), evidence);
        });

    // ================================================================ panels

    private static TestCase BothPanelsInsertByTheSameKeyThroughTheSamePath() => new(
        "V3-PL-MOD-001",
        "An insert lands on the channel it was clicked on, from either window",
        CaseKind.Model,
        "A rack with two saved chains.",
        "Add the fixture to the second chain by key — the way the compact panel's insert cell asks "
        + "for it — and look at both chains and at the mix graph.",
        "The plugin is on the second chain only, and the graph agrees. The compact panel and the "
        + "console both call this by key, which is why one of them cannot be missing a feature the "
        + "other has.",
        ctx => WithTwoChains(ctx, (rack, mix) =>
        {
            var row = FixtureRow();
            if (row is null)
            {
                return CaseVerdict.Blocked(MiniPluginFixture.MissingReason);
            }

            if (!rack.AddPluginToChain("app:second", row))
            {
                return CaseVerdict.Fail($"the insert failed: {rack.StatusText}");
            }

            var first = rack.Chains.FirstOrDefault(c => c.Key == "app:first");
            var second = rack.Chains.FirstOrDefault(c => c.Key == "app:second");

            if (first is null || second is null)
            {
                return CaseVerdict.Fail("a chain disappeared during the insert");
            }

            int firstSlots = first.Chain.Slots.Count;
            int secondSlots = second.Chain.Slots.Count;

            var firstTrack = mix.FindTrack("app:first");
            var secondTrack = mix.FindTrack("app:second");
            int firstGraph = firstTrack?.Chain.Count ?? -1;
            int secondGraph = secondTrack?.Chain.Count ?? -1;

            var evidence =
                $"firstChainSlots={firstSlots}; secondChainSlots={secondSlots}; "
                + $"firstGraphStages={firstGraph}; secondGraphStages={secondGraph}";

            ctx.WriteEvidence("v3-pl-mod-001-target.json", evidence);

            if (firstSlots != 0 || secondSlots != 1)
            {
                return CaseVerdict.Fail(
                    $"the insert went to the wrong chain: first={firstSlots}, second={secondSlots}",
                    evidence);
            }

            if (firstGraph != 0 || secondGraph != 1)
            {
                return CaseVerdict.Fail(
                    $"the graph does not match the chains: first={firstGraph}, second={secondGraph}",
                    evidence);
            }

            return CaseVerdict.Pass(
                "the plugin is on the clicked chain and only there, in the list and in the graph",
                evidence);
        }));

    private static TestCase TheCompactPanelUsesTheMixersOwnInsertCells() => new(
        "V3-PL-STA-001",
        "The compact panel has no plugin path of its own, and cannot drift from the mixer's",
        CaseKind.Static,
        "None.",
        "Read the compact window, the channel template and the insert cell control, and see what "
        + "each one refers to.",
        "The compact channel is the same template the console uses, the cells in it are the same "
        + "control, and that control hands every click to the composition root rather than to a "
        + "window. A second implementation is the only way these two could disagree, so the case "
        + "looks for the second implementation and expects not to find one.",
        ctx =>
        {
            var compact = Path.Combine(ctx.ProductProjectDirectory, "Views", "CompactWindow.xaml");
            var theme = Path.Combine(ctx.ProductProjectDirectory, "Themes", "MixerTheme.xaml");
            var strip = Path.Combine(ctx.ProductProjectDirectory, "Views", "InsertSlotStrip.xaml.cs");

            foreach (var file in new[] { compact, theme, strip })
            {
                if (!File.Exists(file))
                {
                    return CaseVerdict.Fail($"missing {Path.GetRelativePath(ctx.RepoRoot, file)}");
                }
            }

            var compactText = File.ReadAllText(compact);
            var themeText = File.ReadAllText(theme);
            var stripText = File.ReadAllText(strip);

            var problems = new List<string>();

            if (!compactText.Contains("{StaticResource MixerChannelTemplate}", StringComparison.Ordinal))
            {
                problems.Add("the compact panel draws its channels with its own template");
            }

            int templateStart = themeText.IndexOf(
                "x:Key=\"MixerChannelTemplate\"", StringComparison.Ordinal);
            if (templateStart < 0)
            {
                problems.Add("MixerChannelTemplate is gone, so the two panels cannot share it");
            }
            else
            {
                int templateEnd = themeText.IndexOf("</DataTemplate>", templateStart, StringComparison.Ordinal);
                var body = templateEnd > templateStart
                    ? themeText[templateStart..templateEnd]
                    : themeText[templateStart..];

                if (!body.Contains("views:InsertSlotStrip", StringComparison.Ordinal))
                {
                    problems.Add("the shared channel template has no insert cells in it");
                }
            }

            foreach (var call in new[] { "App.RequestPluginPicker", "App.RequestPluginEditor", "App.RequestChainPlugins" })
            {
                if (!stripText.Contains(call, StringComparison.Ordinal))
                {
                    problems.Add($"the insert cell does not ask {call}, so some window is doing it itself");
                }
            }

            // The cell must not know which window it is in: that is what keeps one panel from
            // growing a private behaviour the other does not have.
            if (stripText.Contains("MixerWindow", StringComparison.Ordinal)
                || stripText.Contains("CompactWindow", StringComparison.Ordinal))
            {
                problems.Add("the insert cell names a window, so it behaves differently per panel");
            }

            if (!stripText.Contains("App.RequestPluginPicker(channel.Key", StringComparison.Ordinal))
            {
                problems.Add("the insert cell does not pass the channel it was clicked on");
            }

            var evidence =
                $"compactUsesSharedTemplate={compactText.Contains("{StaticResource MixerChannelTemplate}", StringComparison.Ordinal)}; "
                + $"templateHasCells={themeText.Contains("views:InsertSlotStrip", StringComparison.Ordinal)}; "
                + $"problems={problems.Count}";

            ctx.WriteEvidence("v3-pl-sta-001-panels.txt", evidence);

            return problems.Count == 0
                ? CaseVerdict.Pass(
                    "both panels draw the same channel template, the same insert cells, and the "
                    + "cells insert by key through the composition root")
                : CaseVerdict.Fail(string.Join("; ", problems), evidence);
        });

    // ================================================================ helpers

    /// <summary>What one run of a mix produced, measured against what went in.</summary>
    private readonly record struct RunResult(
        string? Failure,
        double MeasuredRatio,
        double MaxError,
        int Compared,
        double InputPeak,
        double BusPeak);

    /// <summary>
    /// Feeds the same tone to two tracks, sums them, and reports the bus against the input.
    /// </summary>
    /// <remarks>
    /// The comparison is made after the tracks' own latency, because a chain that adds 128 frames of
    /// delay is not wrong — it is late, and the mix compensates for that elsewhere. Comparing the
    /// bus to the input without allowing for it would call every working plugin a failure.
    /// </remarks>
    private static RunResult RunBothTracks(MixGraph mix, DspTrack first, DspTrack? second)
    {
        try
        {
            return RunBothTracksCore(mix, first, second);
        }
        catch (Exception ex)
        {
            return new RunResult(ex.ToString(), 0, 0, 0, 0, 0);
        }
    }

    private static RunResult RunBothTracksCore(MixGraph mix, DspTrack first, DspTrack? second)
    {
        int channels = mix.Format.Channels;
        int samples = BlockFrames * channels;
        int delay = Math.Max(first.LatencyFrames, second?.LatencyFrames ?? 0);

        var input = new List<float>();
        var output = new List<float>();

        var block = new float[samples];
        var copy = new float[samples];

        for (int pass = 0; pass < Blocks; pass++)
        {
            int baseFrame = pass * BlockFrames;

            for (int frame = 0; frame < BlockFrames; frame++)
            {
                float sample = (float)(0.4 * Math.Sin(
                    2 * Math.PI * 440.0 * (baseFrame + frame) / SampleRate));

                input.Add(sample);

                for (int channel = 0; channel < channels; channel++)
                {
                    block[(frame * channels) + channel] = sample;
                    copy[(frame * channels) + channel] = sample;
                }
            }

            mix.BeginBlock(BlockFrames);
            mix.ProcessTrack(first.Index, block, BlockFrames);

            if (second is not null)
            {
                // A second, identical block: the first one was consumed in place.
                mix.ProcessTrack(second.Index, copy, BlockFrames);
            }

            mix.EndBlock(BlockFrames);

            for (int frame = 0; frame < BlockFrames; frame++)
            {
                output.Add(mix.Bus[frame * channels]);
            }
        }

        int compared = 0;
        double maxError = 0;
        double ratioNumerator = 0;
        double ratioDenominator = 0;

        for (int index = delay + 1; index < output.Count; index++)
        {
            double reference = input[index - delay];
            double error = Math.Abs(output[index] - reference);
            if (error > maxError)
            {
                maxError = error;
            }

            ratioNumerator += output[index] * output[index];
            ratioDenominator += reference * reference;
            compared++;
        }

        if (compared <= 0)
        {
            return new RunResult("the comparison window was empty", 0, 0, 0, 0, 0);
        }

        double ratio = ratioDenominator > 0 ? Math.Sqrt(ratioNumerator / ratioDenominator) : 0;

        double inputPeak = input.Max(v => (double)Math.Abs(v));
        double busPeak = output.Max(v => (double)Math.Abs(v));

        return new RunResult(null, ratio, maxError, compared, inputPeak, busPeak);
    }

    /// <summary>Runs one plugin on one track and returns the gain it actually applied.</summary>
    private static double MeasureTrackGain(DspStage stage)
    {
        using var mix = new MixGraph(DspFormat.Create(SampleRate, 2, 1024));
        mix.OutputMode = OutputCompressorMode.Off;

        var track = mix.AddTrack("measured");
        track.Chain.Append("p1", stage);
        track.Refresh();
        track.SetSourceActive(true);
        mix.Replan();

        var run = RunBothTracks(mix, track, null);
        return run.Failure is null ? run.MeasuredRatio : 0;
    }

    /// <summary>A catalogue row for the fixture, as the picker would produce it.</summary>
    private static PluginCatalogRowViewModel? FixtureRow()
    {
        if (!MiniPluginFixture.Exists)
        {
            return null;
        }

        var entries = new PluginScanner().Scan(new[] { MiniPluginFixture.Directory! });
        var entry = entries.FirstOrDefault(e =>
            e.Path.EndsWith("WenMiniPlugin.vst3", StringComparison.OrdinalIgnoreCase));

        var pluginClass = entry?.Descriptor?.AudioModules.FirstOrDefault();
        return entry?.Descriptor is { } descriptor && pluginClass is not null
            ? new PluginCatalogRowViewModel(descriptor, pluginClass)
            : null;
    }

    /// <summary>
    /// Builds a rack over a scratch store with two saved chains, and a graph to match.
    /// </summary>
    private static CaseVerdict WithTwoChains(
        VerifyContext ctx,
        Func<PluginRackViewModel, MixGraph, CaseVerdict> body)
    {
        var directory = Path.Combine(Path.GetTempPath(), "wenbusverify", "p0-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(directory);

        try
        {
            using var store = SettingsStore.Load(ctx.Dispatcher, directory);
            store.Settings.Chains.Add(new PluginChainSnapshot { TrackKey = "app:first", Name = "first" });
            store.Settings.Chains.Add(new PluginChainSnapshot { TrackKey = "app:second", Name = "second" });
            store.NoteChanged();

            using var mix = new MixGraph(DspFormat.Create(SampleRate, 2, 1024));

            // The product loads a plugin behind a create probe, which re-launches this process
            // with --plugin-create-probe. In the verifier that argument is not the product's, so
            // the probe times out and the insert is refused - an artefact of where this runs, not
            // of what it is checking. The probe has its own cases; this one is about which chain
            // the insert lands on, so it is handed a loader that does the loading and nothing else.
            using var manager = new Vst3PluginManager();
            var (descriptor, pluginClass, blocked) = LoadFixture();
            if (descriptor is null)
            {
                return blocked!;
            }

            DspStage? Load(string bundlePath, int classIndex)
            {
                if (!bundlePath.EndsWith("WenMiniPlugin.vst3", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                var stage = manager.Load(descriptor, pluginClass!);
                return stage.SlotState == PluginSlotState.Failed ? null : stage;
            }

            var rack = new PluginRackViewModel(store, mix, Load);

            rack.EnsureTrackFor("app:first", "first", 1f);
            rack.EnsureTrackFor("app:second", "second", 1f);

            return body(rack, mix);
        }
        catch (Exception ex)
        {
            return CaseVerdict.Fail($"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // A scratch folder left behind is not a verdict.
            }
        }
    }

    /// <summary>Reads the fixture through the product scanner, or says why it could not.</summary>
    private static (PluginDescriptor? Descriptor, PluginClass? PluginClass, CaseVerdict? Blocked) LoadFixture()
    {
        if (!MiniPluginFixture.Exists)
        {
            return (null, null, CaseVerdict.Blocked(MiniPluginFixture.MissingReason));
        }

        var entries = new PluginScanner().Scan(new[] { MiniPluginFixture.Directory! });
        var entry = entries.FirstOrDefault(e =>
            e.Path.EndsWith("WenMiniPlugin.vst3", StringComparison.OrdinalIgnoreCase));

        if (entry is null)
        {
            return (null, null, CaseVerdict.Blocked(
                $"the scanner did not find WenMiniPlugin.vst3 in {MiniPluginFixture.Directory}"));
        }

        if (!entry.Succeeded)
        {
            return (null, null, CaseVerdict.Fail($"the fixture was found but not readable: {entry.Failure}"));
        }

        var pluginClass = entry.Descriptor?.AudioModules.FirstOrDefault();
        if (pluginClass is null)
        {
            return (null, null, CaseVerdict.Fail("the fixture publishes no audio module class"));
        }

        return (entry.Descriptor, pluginClass, null);
    }
}
