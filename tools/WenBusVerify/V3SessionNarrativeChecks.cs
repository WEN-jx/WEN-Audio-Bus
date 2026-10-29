using WenAudioBus.Core.Audio.Wasapi;
using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Dsp.Routing;
using WenAudioBus.Core.Plugins;
using WenAudioBus.Core.Settings;
using WenAudioBus.ViewModels;

namespace WenBusVerify;

/// <summary>
/// V3-SS-RUN-001: one session, told from the beginning, in twelve steps, ending at the sound card.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this exists next to V3-SS-MOD-001.</b> That case proves each part separately: the file
/// holds the chains, the reopened mix matches sample for sample. It is a set of measurements, and a
/// set of measurements can all pass while the thing a user does — build a mix, close the program,
/// open it, press play — is broken somewhere between them. This case performs that sequence once,
/// in order, with the previous step's real output as the next step's input, and records what
/// happened at each one.
/// </para>
/// <para>
/// <b>The last step is the sound card.</b> Every other session case compares two buffers in memory,
/// which proves the mix is right but not that anything ever reaches a device. Here the final block
/// is handed to the same <see cref="RenderStream"/> the product opens when the user presses play,
/// and the case fails unless the device accepts every frame.
/// </para>
/// <para>
/// <b>What it does to the machine.</b> It opens the default output endpoint, writes roughly eighty
/// milliseconds of the mix, and closes it. The mix is at low level, the stream is shared mode, so
/// anything else playing continues to play; the volume of that brief block follows the user's own
/// device volume. Nothing is installed, no device is changed, and no session volume is touched.
/// </para>
/// </remarks>
internal static class V3SessionNarrativeChecks
{
    private const int BlockFrames = 480;
    private const int Blocks = 8;

    /// <summary>Two blocks nobody compares, so every delay line is full before measurement.</summary>
    private const int WarmupBlocks = 2;

    /// <summary>Kept low: this block really is audible for as long as it takes to write it.</summary>
    private const double DeviceLevel = 0.06;

    public static IEnumerable<TestCase> All()
    {
        yield return TheWholeStory();
    }

    private static TestCase TheWholeStory() => new(
        "V3-SS-RUN-001",
        "A session is built, saved, reopened, checked and played to the sound card in one run",
        CaseKind.Runtime,
        $"The fixture {MiniPluginFixture.Requirement} exists, and the machine has a default "
        + "output endpoint that opens in shared mode.",
        "Twelve steps in order: open an empty folder, build four sources, set four faders, two pans, "
        + "a solo and a bus assignment, insert two real VST3s, move their parameters, play, save, "
        + "close everything, reopen, check, replay, and hand the result to the output device.",
        "Every step passes on the output of the step before it. The reopened mix matches the closed "
        + "one sample for sample, and the device accepts every frame of the same mix.",
        ctx =>
        {
            try
            {
                return Run(ctx);
            }
            catch (Exception ex)
            {
                return CaseVerdict.Fail(ex.ToString());
            }
        });

    private static CaseVerdict Run(VerifyContext ctx)
    {
        var (descriptor, pluginClass, blocked) = LoadFixture();
        if (descriptor is null)
        {
            return blocked!;
        }

        var directory = Path.Combine(
            Path.GetTempPath(), "wenbusverify", "narrative-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(directory);

        var steps = new List<string>();

        void Step(string id, string what, string outcome, string detail)
            => steps.Add($"{id}\t{what}\t{outcome}\t{detail}");

        try
        {
            // ---- the device decides the rate, because the device is where this ends ----------
            //
            // Opening it first is not politeness: a mix built at 48 kHz and written into a 44.1 kHz
            // endpoint would play at the wrong speed, and the last step would then be proving that
            // the wrong sound reached the card. The session is built at whatever the card runs at.
            RenderStream? device = null;
            string? deviceFailure = null;
            var deviceUsable = false;

            try
            {
                device = RenderStream.Open(200, out deviceFailure);
                deviceUsable = device is not null
                               && device.Format.IsFloat
                               && device.Format.Channels == 2;
            }
            catch (Exception ex)
            {
                deviceFailure = $"{ex.GetType().Name}: {ex.Message}";
                device = null;
            }

            var rate = deviceUsable ? device!.Format.SampleRate : 48000;
            var deviceText = device is null
                ? $"no device: {deviceFailure}"
                : device.Format.Describe() + (deviceUsable ? string.Empty : " (not stereo float)");

            Step("01", "open an empty folder", "PASS",
                device is null ? $"device unavailable: {deviceFailure}; mixing at {rate} Hz"
                               : $"device {deviceText}; mixing at {rate} Hz");

            List<float> beforeAll;
            List<float> beforeSolo;
            var beforeAlone = new Dictionary<string, List<float>>(StringComparer.Ordinal);
            string fileText;
            int pluginsSaved;

            // ---- steps 2 to 10: the session as the user builds it ---------------------------
            using (var manager = new Vst3PluginManager())
            using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
            using (var mix = new MixGraph(DspFormat.Create(rate, 2, 1024)))
            {
                mix.OutputMode = OutputCompressorMode.Off;

                var rack = new PluginRackViewModel(store, mix, Loader(manager, descriptor, pluginClass!));
                if (!rack.RestoreChains())
                {
                    return CaseVerdict.Fail($"startup failed: {rack.StatusText}");
                }

                if (mix.TrackCount != 0)
                {
                    return CaseVerdict.Fail($"a fresh folder already had {mix.TrackCount} source(s)");
                }

                Step("02", "four sources appear in the order they are added", "PASS",
                    "the folder was empty, so the mix started with nothing");

                foreach (var (key, name) in new[]
                         {
                             ("app:one", "one"), ("app:two", "two"),
                             ("app:three", "three"), ("app:four", "four"),
                         })
                {
                    rack.EnsureTrackFor(key, name, 1f);
                }

                if (mix.TrackCount != 4)
                {
                    return CaseVerdict.Fail($"{mix.TrackCount} sources were built instead of 4");
                }

                Step("03", "four sources with four faders", "PASS",
                    BuildOrder(mix));

                SetGain(mix, "app:one", 1.2f);
                SetGain(mix, "app:two", 0.6f);
                SetGain(mix, "app:three", 0.95f);
                SetGain(mix, "app:four", 0.4f);
                Step("04", "four faders at four different heights", "PASS", GainMap(mix));

                mix.FindTrack("app:one")!.Balance = -0.5f;
                mix.FindTrack("app:three")!.Balance = 0.3f;
                Step("05", "two sources panned off centre", "PASS",
                    $"one={mix.FindTrack("app:one")!.Balance:F2} three={mix.FindTrack("app:three")!.Balance:F2}");

                if (!mix.SetTrackBus("app:four", new BusId(2)))
                {
                    return CaseVerdict.Fail("the mix refused bus 2");
                }

                Step("06", "one source routed away from the master", "PASS",
                    $"four->bus{mix.FindTrack("app:four")!.OutputBus.Number}");

                var row = FixtureRow(descriptor, pluginClass!);
                if (!rack.AddPluginToChain("app:one", row) || !rack.AddPluginToChain("app:three", row))
                {
                    return CaseVerdict.Fail($"the inserts failed: {rack.StatusText}");
                }

                var oneSlot = rack.Chains.First(c => c.Key == "app:one").Chain.Slots.Count;
                var threeSlot = rack.Chains.First(c => c.Key == "app:three").Chain.Slots.Count;
                Step("07", "a real VST3 on two of the four", "PASS",
                    $"slots one={oneSlot} three={threeSlot}");

                // Step 8 measures rather than trusts: the parameter is moved and the source is
                // heard alone before and after, so "the plugin is inserted" cannot stand in for
                // "the plugin is doing something".
                var quietBefore = Rms(PlayAlone(mix, "app:one", rate));
                SetPluginGain(rack, "app:one", 0.50);
                var atHalf = Rms(PlayAlone(mix, "app:one", rate));
                SetPluginGain(rack, "app:one", 0.25);
                var atQuarter = Rms(PlayAlone(mix, "app:one", rate));
                SetPluginGain(rack, "app:three", 0.25);

                var halved = quietBefore > 0 ? atHalf / quietBefore : 0;
                var quartered = atHalf > 0 ? atQuarter / atHalf : 0;

                if (halved is < 0.45 or > 0.55 || quartered is < 0.45 or > 0.55)
                {
                    return CaseVerdict.Fail(
                        $"the plugin did not follow its parameter: {quietBefore:F4} -> {atHalf:F4} "
                        + $"-> {atQuarter:F4} (ratios {halved:F2}, {quartered:F2})",
                        string.Join(Environment.NewLine, steps));
                }

                Step("08", "a parameter moved, and the sound follows at once", "PASS",
                    $"rms {quietBefore:F4}->{atHalf:F4}->{atQuarter:F4} "
                    + $"(ratios {halved:F2}/{quartered:F2})");

                beforeAll = Play(mix, rate);
                foreach (var key in new[] { "app:one", "app:two", "app:three", "app:four" })
                {
                    beforeAlone[key] = PlayAlone(mix, key, rate);
                }

                mix.FindTrack("app:two")!.IsSoloed = true;
                beforeSolo = Play(mix, rate);

                if (Rms(beforeAll) <= 0.001)
                {
                    return CaseVerdict.Fail("the mix produced silence before it was saved");
                }

                Step("09", "the mix is played and its bus kept", "PASS",
                    $"all={Rms(beforeAll):F4} solo={Rms(beforeSolo):F4} frames={beforeAll.Count}");

                rack.NoteChainEdited();
                if (!store.Flush())
                {
                    return CaseVerdict.Fail($"the session could not be written: {store.LastSaveError}");
                }

                fileText = File.ReadAllText(store.SettingsPath);
                pluginsSaved = store.Settings.Chains.Sum(c => c.Plugins.Count);
                var inline = store.Settings.Chains
                    .SelectMany(c => c.Plugins)
                    .Count(p => !string.IsNullOrEmpty(p.StateBase64));

                if (pluginsSaved != 2 || inline != 2)
                {
                    return CaseVerdict.Fail(
                        $"the file holds {pluginsSaved} plugin(s) and {inline} inline state(s)");
                }

                Step("10", "the session is written, plugins and all", "PASS",
                    $"chains={store.Settings.Chains.Count} plugins={pluginsSaved} "
                    + $"inlineState={inline} bytes={fileText.Length}");
            }

            // ---- step 11: the program is closed and opened again ----------------------------
            List<float> afterAll;
            List<float> afterSolo;

            using (var manager = new Vst3PluginManager())
            using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
            using (var mix = new MixGraph(DspFormat.Create(rate, 2, 1024)))
            {
                mix.OutputMode = OutputCompressorMode.Off;

                var rack = new PluginRackViewModel(store, mix, Loader(manager, descriptor, pluginClass!));
                if (!rack.RestoreChains())
                {
                    return CaseVerdict.Fail($"the chains were not restored: {rack.StatusText}");
                }

                var problems = new List<string>();

                var order = mix.Tracks.Select(t => t.Name).ToList();
                if (!order.SequenceEqual(new[] { "app:one", "app:two", "app:three", "app:four" }))
                {
                    problems.Add($"[{string.Join(", ", order)}]");
                }

                CheckGain(mix, "app:one", 1.2f, problems);
                CheckGain(mix, "app:two", 0.6f, problems);
                CheckGain(mix, "app:three", 0.95f, problems);
                CheckGain(mix, "app:four", 0.4f, problems);
                CheckBalance(mix, "app:one", -0.5f, problems);
                CheckBalance(mix, "app:three", 0.3f, problems);

                if (mix.FindTrack("app:four")!.OutputBus.Number != 2)
                {
                    problems.Add($"four->bus{mix.FindTrack("app:four")!.OutputBus.Number}");
                }

                if (!mix.FindTrack("app:two")!.IsSoloed)
                {
                    problems.Add("the solo did not come back");
                }

                var one = rack.Chains.FirstOrDefault(c => c.Key == "app:one");
                var three = rack.Chains.FirstOrDefault(c => c.Key == "app:three");
                if (one?.Chain.Slots.Count != 1 || three?.Chain.Slots.Count != 1)
                {
                    problems.Add($"plugins {one?.Chain.Slots.Count ?? 0}/{three?.Chain.Slots.Count ?? 0}");
                }

                var oneParam = ParameterOf(one);
                var threeParam = ParameterOf(three);
                if (Math.Abs(oneParam - 0.25) > 0.01 || Math.Abs(threeParam - 0.25) > 0.01)
                {
                    problems.Add($"parameters {oneParam:F2}/{threeParam:F2}");
                }

                if (problems.Count > 0)
                {
                    return CaseVerdict.Fail(
                        "the reopened session is not the one that was saved: " + string.Join("; ", problems),
                        string.Join(Environment.NewLine, steps));
                }

                afterSolo = Play(mix, rate);
                mix.FindTrack("app:two")!.IsSoloed = false;
                afterAll = Play(mix, rate);

                var soloDrift = MaxDifference(beforeSolo, afterSolo);
                var allDrift = MaxDifference(beforeAll, afterAll);

                if (soloDrift > 1e-4 || allDrift > 1e-4)
                {
                    return CaseVerdict.Fail(
                        $"the reopened mix sounds different: solo {soloDrift:E2}, all {allDrift:E2}",
                        string.Join(Environment.NewLine, steps));
                }

                Step("11", "closed and opened again, the same mix comes back", "PASS",
                    $"order=[{string.Join(", ", order)}] plugins=1/1 params={oneParam:F2}/{threeParam:F2} "
                    + $"soloDrift={soloDrift:E1} allDrift={allDrift:E1}");

                // ---- step 12: the same bus, handed to the sound card ------------------------
                if (!deviceUsable)
                {
                    Step("12", "the mix is handed to the output device", "BLOCKED", deviceText);
                    Write(steps, directory, ctx);
                    return CaseVerdict.Blocked(
                        $"the session was built, saved, reopened and matched, but no stereo output "
                        + $"device was available to play it to: {deviceText}");
                }

                var interleaved = PlayInterleaved(mix, rate);

                // Only the copy that goes to the card is turned down. The comparison above was made
                // on the mix as it is, so it means the same thing on both sides of the restart.
                var quiet = new float[interleaved.Length];
                for (var i = 0; i < interleaved.Length; i++)
                {
                    quiet[i] = interleaved[i] * (float)DeviceLevel;
                }

                var (accepted, frames, failure) = WriteToDevice(device!, quiet);

                if (!accepted)
                {
                    Step("12", "the mix is handed to the output device", "FAIL", failure);
                    Write(steps, directory, ctx);
                    return CaseVerdict.Fail($"the device refused the mix: {failure}");
                }

                Step("12", "the mix is handed to the output device", "PASS",
                    $"{deviceText}; wrote {frames} frames, the device accepted every one");

                Write(steps, directory, ctx);
                device?.Dispose();
                device = null;

                return CaseVerdict.Pass(
                    $"twelve steps; four sources, two plugins at 0.25, a pan pair, a solo and a bus "
                    + $"assignment survived a close and reopen to {allDrift:E1}, and {frames} frames "
                    + $"of the reopened mix were accepted by {deviceText}");
            }
        }
        finally
        {
            TryDelete(directory);
        }
    }

    private static void Write(List<string> steps, string directory, VerifyContext ctx)
    {
        ctx.WriteEvidence("v3-ss-run-001-steps.txt", string.Join(Environment.NewLine, steps));

        // The folder is scratch; a copy of it next to the evidence is what a reader can look at
        // after the case has cleaned up after itself.
        var settings = Path.Combine(directory, "settings.json");
        if (File.Exists(settings))
        {
            ctx.WriteEvidence("v3-ss-run-001-settings.json", File.ReadAllText(settings));
        }
    }

    // -------------------------------------------------------------------------
    // the sound card
    // -------------------------------------------------------------------------

    /// <summary>Writes the whole buffer into the device, waiting for room when it is full.</summary>
    private static (bool Accepted, int Frames, string Failure) WriteToDevice(RenderStream device, float[] data)
    {
        var total = data.Length / 2;
        var offset = 0;
        var deadline = DateTime.UtcNow.AddSeconds(3);

        while (offset < total)
        {
            if (DateTime.UtcNow > deadline)
            {
                return (false, offset, $"the device stopped asking for data after {offset} of {total} frames");
            }

            int available = device.Available();
            if (available <= 0)
            {
                Thread.Sleep(2);
                continue;
            }

            var frames = Math.Min(available, total - offset);
            var slice = new float[frames * 2];
            Array.Copy(data, offset * 2, slice, 0, frames * 2);

            if (!device.Write(slice, frames, 2))
            {
                return (false, offset, $"the device refused a block at frame {offset}");
            }

            offset += frames;
        }

        return (true, offset, string.Empty);
    }

    // -------------------------------------------------------------------------
    // playing
    // -------------------------------------------------------------------------

    private static List<float> Play(MixGraph mix, int rate)
    {
        var interleaved = PlayInterleaved(mix, rate);
        var mono = new List<float>(Blocks * BlockFrames);

        for (var frame = 0; frame < interleaved.Length / 2; frame++)
        {
            mono.Add(interleaved[frame * 2]);
        }

        return mono;
    }

    /// <summary>
    /// Plays the mix and returns the master bus interleaved, at a low level so step 12 is not loud.
    /// </summary>
    private static float[] PlayInterleaved(MixGraph mix, int rate)
    {
        int channels = mix.Format.Channels;
        var bus = new float[Blocks * BlockFrames * channels];
        var buffer = new float[BlockFrames * channels];

        for (var pass = 0; pass < Blocks + WarmupBlocks; pass++)
        {
            mix.BeginBlock(BlockFrames);

            for (var index = 0; index < mix.TrackCount; index++)
            {
                // A different tone per source: a mix that came back with two sources swapped would
                // produce a different bus instead of the same sum in a different order.
                double frequency = 220.0 * (index + 1);

                for (var frame = 0; frame < BlockFrames; frame++)
                {
                    float sample = (float)(0.15 * Math.Sin(
                        2 * Math.PI * frequency * ((pass * BlockFrames) + frame) / rate));

                    for (var channel = 0; channel < channels; channel++)
                    {
                        buffer[(frame * channels) + channel] = sample;
                    }
                }

                mix.ProcessTrack(index, buffer, BlockFrames);
            }

            mix.EndBlock(BlockFrames);

            if (pass < WarmupBlocks)
            {
                continue;
            }

            var destination = (pass - WarmupBlocks) * BlockFrames * channels;
            for (var frame = 0; frame < BlockFrames; frame++)
            {
                for (var channel = 0; channel < channels; channel++)
                {
                    bus[destination + (frame * channels) + channel] = mix.Bus[(frame * channels) + channel];
                }
            }
        }

        return bus;
    }

    private static List<float> PlayAlone(MixGraph mix, string key, int rate)
    {
        var soloed = mix.Tracks.Where(t => t.IsSoloed).Select(t => t.Name).ToList();

        foreach (var track in mix.Tracks)
        {
            track.IsSoloed = string.Equals(track.Name, key, StringComparison.Ordinal);
        }

        var bus = Play(mix, rate);

        foreach (var track in mix.Tracks)
        {
            track.IsSoloed = soloed.Contains(track.Name);
        }

        return bus;
    }

    private static double Rms(List<float> samples)
        => samples.Count == 0 ? 0 : Math.Sqrt(samples.Sum(v => (double)v * v) / samples.Count);

    private static double MaxDifference(List<float> left, List<float> right)
    {
        if (left.Count != right.Count)
        {
            return double.PositiveInfinity;
        }

        double worst = 0;
        for (var i = 0; i < left.Count; i++)
        {
            var difference = Math.Abs(left[i] - right[i]);
            if (difference > worst)
            {
                worst = difference;
            }
        }

        return worst;
    }

    // -------------------------------------------------------------------------
    // small helpers
    // -------------------------------------------------------------------------

    private static string BuildOrder(MixGraph mix)
        => "[" + string.Join(", ", mix.Tracks.Select(t => t.Name)) + "]";

    private static string GainMap(MixGraph mix)
        => string.Join(" ", mix.Tracks.Select(t => $"{t.Name}={t.Gain:F2}"));

    private static double ParameterOf(RackTrackViewModel? row)
        => row?.Chain.Slots.FirstOrDefault()?.Stage is IPluginParameterStage p
            ? p.GetParameter(0)
            : double.NaN;

    private static void SetGain(MixGraph mix, string key, float gain)
    {
        if (mix.FindTrack(key) is { } track)
        {
            track.Gain = gain;
        }
    }

    private static void CheckGain(MixGraph mix, string key, float expected, List<string> problems)
    {
        var track = mix.FindTrack(key);
        if (track is null)
        {
            problems.Add($"{key} did not come back");
            return;
        }

        if (Math.Abs(track.Gain - expected) > 0.001)
        {
            problems.Add($"{key}={track.Gain:F3}");
        }
    }

    private static void CheckBalance(MixGraph mix, string key, float expected, List<string> problems)
    {
        var track = mix.FindTrack(key);
        if (track is not null && Math.Abs(track.Balance - expected) > 0.001)
        {
            problems.Add($"{key} pan={track.Balance:F3}");
        }
    }

    private static void SetPluginGain(PluginRackViewModel rack, string key, double normalized)
    {
        var stage = rack.Chains.FirstOrDefault(c => c.Key == key)?.Chain.Slots.FirstOrDefault()?.Stage;

        if (stage is IPluginParameterStage parameters)
        {
            parameters.SetParameter(0, normalized);
        }
    }

    private static Func<string, int, DspStage?> Loader(
        Vst3PluginManager manager,
        PluginDescriptor descriptor,
        PluginClass pluginClass)
        => (bundlePath, classIndex) =>
        {
            if (!bundlePath.EndsWith("WenMiniPlugin.vst3", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var stage = manager.Load(descriptor, pluginClass);
            return stage.SlotState == PluginSlotState.Failed ? null : stage;
        };

    private static PluginCatalogRowViewModel FixtureRow(PluginDescriptor descriptor, PluginClass pluginClass)
        => new(descriptor, pluginClass);

    private static (PluginDescriptor? Descriptor, PluginClass? PluginClass, CaseVerdict? Blocked) LoadFixture()
    {
        if (!MiniPluginFixture.Exists)
        {
            return (null, null, CaseVerdict.Blocked(MiniPluginFixture.MissingReason));
        }

        var entries = new PluginScanner().Scan(new[] { MiniPluginFixture.Directory! });
        var entry = entries.FirstOrDefault(e =>
            e.Path.EndsWith("WenMiniPlugin.vst3", StringComparison.OrdinalIgnoreCase));

        if (entry?.Descriptor is null || !entry.Succeeded)
        {
            return (null, null, CaseVerdict.Blocked(
                $"the fixture was not readable: {MiniPluginFixture.MissingReason}"));
        }

        var pluginClass = entry.Descriptor.AudioModules.FirstOrDefault();
        return pluginClass is null
            ? (null, null, CaseVerdict.Fail("the fixture publishes no audio module class"))
            : (entry.Descriptor, pluginClass, null);
    }

    private static void TryDelete(string directory)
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
