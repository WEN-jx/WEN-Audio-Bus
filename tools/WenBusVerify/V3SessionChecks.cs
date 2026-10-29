using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Dsp.Routing;
using WenAudioBus.Core.Plugins;
using WenAudioBus.Core.Settings;
using WenAudioBus.ViewModels;

namespace WenBusVerify;

/// <summary>
/// V3-SS: a whole session — sources, plugins, faders, pan, solo, routing — closed and opened again.
/// </summary>
/// <remarks>
/// <para>
/// <b>What "restart" means here.</b> The product keeps nothing about a session in memory: on
/// startup it reads the settings file and rebuilds the mix from it. So a second
/// <see cref="SettingsStore"/> over the same folder, a new graph and a new rack is not an
/// approximation of a restart — it is the same code path the next launch runs, with one exception
/// noted at the end.
/// </para>
/// <para>
/// <b>Why the check is not "does the file have my values".</b> A file can hold everything and the
/// reopened mix still sound wrong, because the values have to reach the graph in the right order and
/// the plugins have to be rebuilt from the right bundle with their state put back. So the measure is
/// sound: the same mix is played before and after, and the two buses have to match sample for sample.
/// </para>
/// <para>
/// <b>The exception.</b> The process is not actually killed here. Everything above the file is
/// rebuilt from it, but a real launch also re-enumerates audio sessions and re-attaches captures,
/// which needs a sound card with something playing. That part is stated as unverified in the stage
/// report rather than implied by this case.
/// </para>
/// </remarks>
internal static class V3SessionChecks
{
    private const int SampleRate = 48000;
    private const int BlockFrames = 480;
    private const int Blocks = 8;

    public static IEnumerable<TestCase> All()
    {
        yield return AWholeSessionSurvivesARestart();
        yield return ANamedSnapshotCarriesSoloAndRouting();
        yield return ARoutingThatCannotExistIsDropped();
        yield return EveryPreferenceComesBack();
        yield return SavedClosedAndReopenedThreeTimes();
    }

    private static TestCase AWholeSessionSurvivesARestart() => new(
        "V3-SS-MOD-001",
        "A session comes back sounding the same after the product is closed and opened",
        CaseKind.Model,
        $"The fixture {MiniPluginFixture.Requirement} exists.",
        "Build four sources with different faders, pans, solos and plugins; play them; write the "
        + "session; throw the whole object graph away; open the folder again the way a launch does; "
        + "play it again.",
        "Same number of sources in the same order, same faders, same pans, same solo, same plugins "
        + "on the same sources with the same settings, same routing — and a bus that matches the "
        + "first run sample for sample, with the solo on and with it off.",
        ctx =>
        {
            try { return RoundTrip(ctx); }
            catch (Exception ex) { return CaseVerdict.Fail(ex.ToString()); }
        });

    private static CaseVerdict RoundTrip(VerifyContext ctx)
    {
        {
            var (descriptor, pluginClass, blocked) = LoadFixture();
            if (descriptor is null)
            {
                return blocked!;
            }

            var directory = Path.Combine(
                Path.GetTempPath(), "wenbusverify", "session-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(directory);

            try
            {
                List<float> beforeAll;
                List<float> beforeSolo;
                var beforeAlone = new Dictionary<string, List<float>>(StringComparer.Ordinal);
                int tracksBefore;

                // ---- the session as the user left it -------------------------------------------
                using (var manager = new Vst3PluginManager())
                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                using (var mix = new MixGraph(DspFormat.Create(SampleRate, 2, 1024)))
                {
                    mix.OutputMode = OutputCompressorMode.Off;

                    var rack = new PluginRackViewModel(store, mix, Loader(manager, descriptor, pluginClass!));

                    // The product arms its own saving by reading the file at startup, and it does
                    // not write over a session before it has read one. Doing the same here is what
                    // makes the first half of this case the same shape as a launch.
                    if (!rack.RestoreChains())
                    {
                        return CaseVerdict.Fail($"startup failed: {rack.StatusText}");
                    }

                    foreach (var (key, name) in new[]
                    {
                        ("app:one", "one"), ("app:two", "two"),
                        ("app:three", "three"), ("app:four", "four"),
                    })
                    {
                        rack.EnsureTrackFor(key, name, 1f);
                    }

                    SetGain(mix, "app:one", 1.2f);
                    SetGain(mix, "app:two", 0.6f);
                    SetGain(mix, "app:three", 0.95f);
                    SetGain(mix, "app:four", 0.4f);

                    mix.FindTrack("app:one")!.Balance = -0.5f;
                    mix.FindTrack("app:three")!.Balance = 0.3f;

                    // A plugin on two of the four, at two different settings, so a restore that
                    // gives every instance the same state cannot pass by accident.
                    var row = FixtureRow(descriptor, pluginClass!);
                    if (!rack.AddPluginToChain("app:one", row) || !rack.AddPluginToChain("app:three", row))
                    {
                        return CaseVerdict.Fail($"the inserts failed: {rack.StatusText}");
                    }

                    SetPluginGain(rack, "app:one", 0.5);
                    SetPluginGain(rack, "app:three", 0.25);

                    // Routing: one source leaves the master and feeds bus 2, which the mix folds
                    // back in at the end of the block. If the assignment were lost, the source
                    // would still be heard - so the case reads the assignment, not the level.
                    if (!mix.SetTrackBus("app:four", new BusId(2)))
                    {
                        return CaseVerdict.Fail("the mix refused bus 2");
                    }

                    beforeAll = Play(mix);
                    tracksBefore = mix.TrackCount;

                    foreach (var key in new[] { "app:one", "app:two", "app:three", "app:four" })
                    {
                        beforeAlone[key] = PlayAlone(mix, key);
                    }

                    mix.FindTrack("app:two")!.IsSoloed = true;
                    beforeSolo = Play(mix);

                    // What the product does when the user changes any of this.
                    rack.NoteChainEdited();
                    if (!store.Flush())
                    {
                        return CaseVerdict.Fail($"the session could not be written: {store.LastSaveError}");
                    }

                    var savedFile = File.ReadAllText(store.SettingsPath);
                    var savedChains = store.Settings.Chains;
                    int savedPayloads = savedChains
                        .SelectMany(c => c.Plugins)
                        .Count(p => !string.IsNullOrEmpty(p.StateBase64));
                    int savedPlugins = savedChains.Sum(c => c.Plugins.Count);
                    ctx.WriteEvidence(
                        "v3-ss-mod-001-file.json",
                        $"chains={savedChains.Count}; plugins={savedPlugins}; inlinePayloads={savedPayloads}; "
                        + $"solo={string.Join(",", savedChains.Where(c => c.Solo == true).Select(c => c.TrackKey))}; "
                        + $"buses={string.Join(",", savedChains.Where(c => c.OutputBus is not null).Select(c => c.TrackKey + "->" + c.OutputBus))}; "
                        + $"bytes={savedFile.Length}");
                }

                // ---- the next launch ------------------------------------------------------------
                using (var manager = new Vst3PluginManager())
                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                using (var mix = new MixGraph(DspFormat.Create(SampleRate, 2, 1024)))
                {
                    mix.OutputMode = OutputCompressorMode.Off;

                    var rack = new PluginRackViewModel(store, mix, Loader(manager, descriptor, pluginClass!));
                    if (!rack.RestoreChains())
                    {
                        return CaseVerdict.Fail($"the chains were not restored: {rack.StatusText}");
                    }

                    var problems = new List<string>();

                    if (mix.TrackCount != tracksBefore)
                    {
                        problems.Add($"{mix.TrackCount} sources came back, {tracksBefore} were saved");
                    }

                    var order = mix.Tracks.Select(t => t.Name).ToList();
                    var expectedOrder = new[] { "app:one", "app:two", "app:three", "app:four" };
                    if (!order.SequenceEqual(expectedOrder))
                    {
                        problems.Add($"the sources came back in a different order: [{string.Join(", ", order)}]");
                    }

                    CheckGain(mix, "app:one", 1.2f, problems);
                    CheckGain(mix, "app:two", 0.6f, problems);
                    CheckGain(mix, "app:three", 0.95f, problems);
                    CheckGain(mix, "app:four", 0.4f, problems);

                    CheckBalance(mix, "app:one", -0.5f, problems);
                    CheckBalance(mix, "app:three", 0.3f, problems);

                    if (mix.FindTrack("app:four")!.OutputBus.Number != 2)
                    {
                        problems.Add($"app:four feeds bus {mix.FindTrack("app:four")!.OutputBus.Number}");
                    }

                    var one = rack.Chains.FirstOrDefault(c => c.Key == "app:one");
                    var three = rack.Chains.FirstOrDefault(c => c.Key == "app:three");
                    if (one is null || one.Chain.Slots.Count != 1)
                    {
                        problems.Add($"app:one has {one?.Chain.Slots.Count ?? 0} plugin(s) instead of 1");
                    }

                    if (three is null || three.Chain.Slots.Count != 1)
                    {
                        problems.Add($"app:three has {three?.Chain.Slots.Count ?? 0} plugin(s) instead of 1");
                    }

                    // Solo first: the saved state had one source soloed, and the reopened mixer
                    // should behave as if it still did.
                    var solo = mix.FindTrack("app:two")!;
                    if (!solo.IsSoloed)
                    {
                        problems.Add("the solo on app:two did not come back");
                    }

                    foreach (var other in mix.Tracks.Where(t => t.Name != "app:two" && t.IsSoloed))
                    {
                        problems.Add($"{other.Name} came back soloed but was not");
                    }

                    var aloneDrift = new Dictionary<string, double>(StringComparer.Ordinal);
                    var aloneRms = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var key in beforeAlone.Keys)
                    {
                        var now = PlayAlone(mix, key);
                        aloneDrift[key] = MaxDifference(beforeAlone[key], now);
                        aloneRms[key] = $"{Rms(beforeAlone[key]):F4}->{Rms(now):F4}";
                    }

                    var afterSolo = Play(mix);
                    double soloDrift = MaxDifference(beforeSolo, afterSolo);

                    solo.IsSoloed = false;
                    var afterAll = Play(mix);
                    double allDrift = MaxDifference(beforeAll, afterAll);

                    string ParamOf(string key)
                    {
                        var stage = rack.Chains.FirstOrDefault(c => c.Key == key)?.Chain.Slots.FirstOrDefault()?.Stage;
                        return stage is IPluginParameterStage parameter
                            ? parameter.GetParameter(0).ToString("F3")
                            : "none";
                    }

                    var latencies = string.Join(
                        ", ", mix.Tracks.Select(t => $"{t.Name}:{t.LatencyFrames}"));

                    var evidence =
                        $"tracks={mix.TrackCount}/{tracksBefore}; order=[{string.Join(", ", order)}]; "
                        + $"params={ParamOf("app:one")}/{ParamOf("app:three")}; latencies=[{latencies}]; "
                        + $"alone={string.Join(",", aloneDrift.Select(p => $"{p.Key}:{p.Value:E1}"))}; "
                        + $"rms={string.Join(",", aloneRms.Select(p => $"{p.Key}:{p.Value}"))}; "
                        + $"plugins={one?.Chain.Slots.Count}/{three?.Chain.Slots.Count}; "
                        + $"bus2={mix.FindTrack("app:four")!.OutputBus.Number}; "
                        + $"soloDrift={soloDrift:E2}; allDrift={allDrift:E2}; "
                        + $"problems={problems.Count}";

                    ctx.WriteEvidence("v3-ss-mod-001-restart.json", evidence);

                    if (problems.Count > 0)
                    {
                        return CaseVerdict.Fail(string.Join("; ", problems), evidence);
                    }

                    if (soloDrift > 1e-4)
                    {
                        return CaseVerdict.Fail(
                            $"the reopened session sounds different with the solo on: worst sample "
                            + $"differs by {soloDrift:E2}", evidence);
                    }

                    if (allDrift > 1e-4)
                    {
                        return CaseVerdict.Fail(
                            $"the reopened session sounds different with the solo off: worst sample "
                            + $"differs by {allDrift:E2}", evidence);
                    }

                    return CaseVerdict.Pass(
                        $"four sources, two plugins, four faders, two pans, a solo and a bus "
                        + $"assignment came back; the bus matches to {allDrift:E1} with the solo off "
                        + $"and {soloDrift:E1} with it on", evidence);
                }
            }
            finally
            {
                TryDelete(directory);
            }
        }
    }

    private static TestCase ANamedSnapshotCarriesSoloAndRouting() => new(
        "V3-SS-MOD-002",
        "A named snapshot keeps the solo and the routing, not only the plugins",
        CaseKind.Model,
        $"The fixture {MiniPluginFixture.Requirement} exists.",
        "Save a snapshot of a mix with a solo and a non-master assignment, change both, then recall "
        + "the snapshot.",
        "The solo and the assignment come back. A snapshot that restores every fader and forgets "
        + "which sources were being auditioned is a snapshot of a different mix.",
        ctx =>
        {
            var (descriptor, pluginClass, blocked) = LoadFixture();
            if (descriptor is null)
            {
                return blocked!;
            }

            var directory = Path.Combine(
                Path.GetTempPath(), "wenbusverify", "snap-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(directory);

            try
            {
                using var manager = new Vst3PluginManager();
                using var store = SettingsStore.Load(ctx.Dispatcher, directory);
                using var mix = new MixGraph(DspFormat.Create(SampleRate, 2, 1024));
                mix.OutputMode = OutputCompressorMode.Off;

                var rack = new PluginRackViewModel(store, mix, Loader(manager, descriptor, pluginClass!));
                rack.EnsureTrackFor("app:x", "x", 1f);
                rack.EnsureTrackFor("app:y", "y", 1f);

                mix.FindTrack("app:y")!.IsSoloed = true;
                mix.SetTrackBus("app:x", new BusId(3));

                var chains = rack.CaptureChainsNow();
                var output = rack.CaptureOutputNow();

                var library = MixerSnapshotStore.Load(directory);
                var snapshot = new MixerSnapshot
                {
                    Name = "with solo",
                    Chains = chains,
                    Output = output,
                    CreatedUtc = DateTime.UtcNow,
                    UpdatedUtc = DateTime.UtcNow,
                };

                if (!library.Save(snapshot))
                {
                    return CaseVerdict.Fail($"the snapshot was not saved: {library.LastSaveError}");
                }

                // Change both, so a restore that does nothing cannot pass.
                mix.FindTrack("app:y")!.IsSoloed = false;
                mix.SetTrackBus("app:x", BusId.Master);

                var reloaded = MixerSnapshotStore.Load(directory).Find(snapshot.Id);
                if (reloaded is null)
                {
                    return CaseVerdict.Fail("the snapshot was not on disk after saving it");
                }

                new PluginSnapshotService().ApplySnapshot(mix, reloaded.Chains, reloaded.Output);

                var problems = new List<string>();
                if (!mix.FindTrack("app:y")!.IsSoloed)
                {
                    problems.Add("the solo was not in the snapshot");
                }

                if (mix.FindTrack("app:x")!.OutputBus.Number != 3)
                {
                    problems.Add($"app:x feeds bus {mix.FindTrack("app:x")!.OutputBus.Number}, not 3");
                }

                var evidence =
                    $"soloRestored={mix.FindTrack("app:y")!.IsSoloed}; "
                    + $"busRestored={mix.FindTrack("app:x")!.OutputBus.Number}; problems={problems.Count}";

                ctx.WriteEvidence("v3-ss-mod-002-snapshot.json", evidence);

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        "the snapshot carried the solo and the bus assignment as well as the chains",
                        evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            }
            finally
            {
                TryDelete(directory);
            }
        });

    private static TestCase ARoutingThatCannotExistIsDropped() => new(
        "V3-SS-MOD-003",
        "A routing number that cannot exist is dropped, not moved to another bus",
        CaseKind.Model,
        "None.",
        "Ask the snapshot reader to accept a track assigned to bus 0, to a negative bus, and to bus "
        + "99 in a space of 16.",
        "Only bus 0 survives, and it survives as 'no assignment'. A negative number clamped to the "
        + "nearest real bus would put a source on a bus its owner never chose.",
        ctx =>
        {
            var chains = PluginSnapshotSanitizer.Sanitize(
            [
                new PluginChainSnapshot { TrackKey = "app:a", OutputBus = 0 },
                new PluginChainSnapshot { TrackKey = "app:b", OutputBus = -3 },
                new PluginChainSnapshot { TrackKey = "app:c", OutputBus = 99 },
            ]);

            var kept = chains.ToDictionary(c => c.TrackKey, c => c.OutputBus);

            var evidence = string.Join(
                "; ", kept.Select(pair => $"{pair.Key}={pair.Value?.ToString() ?? "master"}"));

            ctx.WriteEvidence("v3-ss-mod-003-bus.txt", evidence);

            bool ok = kept["app:a"] is null && kept["app:b"] is null && kept["app:c"] is null;

            return ok
                ? CaseVerdict.Pass("every impossible assignment came back as 'no assignment'", evidence)
                : CaseVerdict.Fail($"an impossible assignment survived: {evidence}", evidence);
        });

    private static TestCase EveryPreferenceComesBack() => new(
        "V3-SS-MOD-004",
        "Every preference the file holds is a preference the next launch reads",
        CaseKind.Model,
        "A writable scratch directory.",
        "Set something distinctive in each preference the settings carry, write the file, open it "
        + "again, and compare every one of them.",
        "All of them come back. A preference that is written and never read is indistinguishable "
        + "from one that works, until the user notices the product forgot it - which is how the "
        + "output compressor, the remembered device, the rack's width and the language were all "
        + "being lost at once.",
        ctx =>
        {
            var directory = Path.Combine(
                Path.GetTempPath(), "wenbusverify", "prefs-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(directory);

            try
            {
                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                {
                    var settings = store.Settings;
                    settings.StartupEnabled = false;
                    settings.Language = WenAudioBus.Core.Localization.AppLanguage.English;
                    settings.PreferredOutputDeviceId = "{0.0.1.00000000}.{test-device}";
                    settings.RackSourceListWidth = 337;
                    settings.LastUiMode = WenAudioBus.Core.Settings.UiMode.Full;
                    settings.Output.Mode = OutputCompressorMode.Plugin;
                    settings.Output.ThresholdDb = -12.5F;
                    settings.Output.Ratio = 3.5F;

                    store.NoteChanged();
                    if (!store.Flush())
                    {
                        return CaseVerdict.Fail($"the file was not written: {store.LastSaveError}");
                    }
                }

                using var reopened = SettingsStore.Load(ctx.Dispatcher, directory);
                var now = reopened.Settings;
                var problems = new List<string>();

                void Expect(string name, object? actual, object? expected)
                {
                    if (!Equals(actual, expected))
                    {
                        problems.Add($"{name}: {actual ?? "(null)"} instead of {expected ?? "(null)"}");
                    }
                }

                Expect("StartupEnabled", now.StartupEnabled, false);
                Expect("Language", now.Language, WenAudioBus.Core.Localization.AppLanguage.English);
                Expect("PreferredOutputDeviceId", now.PreferredOutputDeviceId,
                    "{0.0.1.00000000}.{test-device}");
                Expect("RackSourceListWidth", Math.Round(now.RackSourceListWidth, 3), 337d);
                Expect("LastUiMode", now.LastUiMode, WenAudioBus.Core.Settings.UiMode.Full);
                Expect("Output.Mode", now.Output.Mode, OutputCompressorMode.Plugin);
                Expect("Output.ThresholdDb", Math.Round(now.Output.ThresholdDb, 2), -12.5);
                Expect("Output.Ratio", Math.Round(now.Output.Ratio, 2), 3.5);

                var evidence = $"preferences={8 - problems.Count}/8 restored; problems={problems.Count}";
                ctx.WriteEvidence("v3-ss-mod-004-preferences.txt", evidence);

                return problems.Count == 0
                    ? CaseVerdict.Pass("all eight preferences came back from the file", evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            }
            finally
            {
                TryDelete(directory);
            }
        });

    // ================================================================ helpers

    /// <summary>
    /// Plays the mix and returns the bus, so two runs of the same session can be compared.
    /// </summary>
    /// <remarks>
    /// Each source is given its own tone, so a mix that came back with two sources swapped would
    /// produce a different bus instead of the same sum in a different order.
    /// </remarks>
    private static List<float> Play(MixGraph mix)
    {
        int channels = mix.Format.Channels;
        var bus = new List<float>(Blocks * BlockFrames);
        var buffer = new float[BlockFrames * channels];

        // Two blocks nobody looks at, so every delay line - the plugins' and the compensators' -
        // is full before the first compared sample. Without them the comparison would depend on
        // which run happened to come first, because a plugin that was not processed does not fill.
        const int WarmupBlocks = 2;

        for (int pass = 0; pass < Blocks + WarmupBlocks; pass++)
        {
            mix.BeginBlock(BlockFrames);

            for (int index = 0; index < mix.TrackCount; index++)
            {
                double frequency = 220.0 * (index + 1);

                for (int frame = 0; frame < BlockFrames; frame++)
                {
                    float sample = (float)(0.15 * Math.Sin(
                        2 * Math.PI * frequency * ((pass * BlockFrames) + frame) / SampleRate));

                    for (int channel = 0; channel < channels; channel++)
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

            for (int frame = 0; frame < BlockFrames; frame++)
            {
                bus.Add(mix.Bus[frame * channels]);
            }
        }

        return bus;
    }

    /// <summary>Plays the mix with one source soloed, and puts every solo back afterwards.</summary>
    private static List<float> PlayAlone(MixGraph mix, string key)
    {
        var soloed = mix.Tracks.Where(t => t.IsSoloed).Select(t => t.Name).ToList();

        foreach (var track in mix.Tracks)
        {
            track.IsSoloed = string.Equals(track.Name, key, StringComparison.Ordinal);
        }

        var bus = Play(mix);

        foreach (var track in mix.Tracks)
        {
            track.IsSoloed = soloed.Contains(track.Name);
        }

        return bus;
    }

    /// <summary>Root-mean-square of a run, which says how loud it is without caring about phase.</summary>
    private static double Rms(List<float> samples)
        => samples.Count == 0 ? 0 : Math.Sqrt(samples.Sum(v => (double)v * v) / samples.Count);

    private static double MaxDifference(List<float> left, List<float> right)
    {
        if (left.Count != right.Count)
        {
            return double.PositiveInfinity;
        }

        double worst = 0;
        for (int i = 0; i < left.Count; i++)
        {
            double difference = Math.Abs(left[i] - right[i]);
            if (difference > worst)
            {
                worst = difference;
            }
        }

        return worst;
    }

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
            problems.Add($"{key} came back at {track.Gain:F3} instead of {expected:F3}");
        }
    }

    private static void CheckBalance(MixGraph mix, string key, float expected, List<string> problems)
    {
        var track = mix.FindTrack(key);
        if (track is null)
        {
            return;
        }

        if (Math.Abs(track.Balance - expected) > 0.001)
        {
            problems.Add($"{key} came back balanced {track.Balance:F3} instead of {expected:F3}");
        }
    }

    /// <summary>Sets the gain of the first plugin on a chain, through the plugin's own parameter.</summary>
    private static void SetPluginGain(PluginRackViewModel rack, string key, double normalized)
    {
        var row = rack.Chains.FirstOrDefault(c => c.Key == key);
        var stage = row?.Chain.Slots.FirstOrDefault()?.Stage;

        if (stage is IPluginParameterStage parameters)
        {
            parameters.SetParameter(0, normalized);
        }
    }

    /// <summary>A loader that rebuilds the fixture and nothing else, for restores to call.</summary>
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

    /// <summary>
    /// Three rounds of change, save, close and reopen, checking that each round keeps what the one
    /// before it left.
    /// </summary>
    /// <remarks>
    /// A single round trip proves the format is complete. It does not prove that repeated round
    /// trips are: a restore that adds an insert without removing the old one, or a save that writes
    /// from a model the load half-filled, is correct the first time and wrong the third. Each round
    /// here changes something, records the bus before saving, and requires the reopened mix to
    /// produce the same bus and hold every value from every earlier round.
    /// </remarks>
    private static TestCase SavedClosedAndReopenedThreeTimes() => new(
        "V3-SS-MOD-005",
        "Three rounds of save, close and reopen keep everything the earlier rounds put there",
        CaseKind.Model,
        $"The fixture {MiniPluginFixture.Requirement} exists.",
        "Round one builds three sources and inserts a plugin; round two moves a fader and the "
        + "plugin's parameter; round three pans a source and moves another fader. Each round plays "
        + "the mix, saves, closes everything, reopens and plays again.",
        "After every round the reopened mix sounds exactly like the one that was saved, and holds "
        + "every value set in that round and all the rounds before it - with still one plugin, not "
        + "one more each time.",
        ctx =>
        {
            try
            {
                return RepeatedRoundTrips(ctx);
            }
            catch (Exception ex)
            {
                return CaseVerdict.Fail(ex.ToString());
            }
        });

    private static CaseVerdict RepeatedRoundTrips(VerifyContext ctx)
    {
        var (descriptor, pluginClass, blocked) = LoadFixture();
        if (descriptor is null)
        {
            return blocked!;
        }

        var directory = Path.Combine(
            Path.GetTempPath(), "wenbusverify", "repeat-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(directory);

        var lines = new List<string>();

        try
        {
            for (var round = 1; round <= 3; round++)
            {
                List<float> before;
                int pluginsBefore;

                // ---- work, then save ---------------------------------------------------
                using (var manager = new Vst3PluginManager())
                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                using (var mix = new MixGraph(DspFormat.Create(SampleRate, 2, 1024)))
                {
                    mix.OutputMode = OutputCompressorMode.Off;

                    var rack = new PluginRackViewModel(store, mix, Loader(manager, descriptor, pluginClass!));
                    if (!rack.RestoreChains())
                    {
                        return CaseVerdict.Fail($"round {round}: startup failed: {rack.StatusText}");
                    }

                    foreach (var (key, name) in new[]
                             {
                                 ("app:one", "one"), ("app:two", "two"), ("app:three", "three"),
                             })
                    {
                        // Only when it is not already there. The product calls this with the gain the
                        // row already has, so it never resets one; passing 1.0 unconditionally here
                        // would be this case wiping the value it came to check.
                        if (mix.FindTrack(key) is null)
                        {
                            rack.EnsureTrackFor(key, name, 1f);
                        }
                    }

                    switch (round)
                    {
                        case 1:
                            SetGain(mix, "app:one", 1.1f);
                            SetGain(mix, "app:two", 0.7f);
                            SetGain(mix, "app:three", 0.9f);

                            var row = FixtureRow(descriptor, pluginClass!);
                            if (!rack.AddPluginToChain("app:one", row))
                            {
                                return CaseVerdict.Fail($"round 1: the insert failed: {rack.StatusText}");
                            }

                            SetPluginGain(rack, "app:one", 0.50);
                            break;

                        case 2:
                            SetGain(mix, "app:two", 0.45f);
                            SetPluginGain(rack, "app:one", 0.35);
                            break;

                        case 3:
                            mix.FindTrack("app:three")!.Balance = 0.4f;
                            SetGain(mix, "app:one", 1.2f);
                            break;
                    }

                    pluginsBefore = rack.Chains.First(c => c.Key == "app:one").Chain.Slots.Count;
                    before = Play(mix);

                    rack.NoteChainEdited();
                    if (!store.Flush())
                    {
                        return CaseVerdict.Fail($"round {round}: the session was not written: {store.LastSaveError}");
                    }
                }

                // ---- closed and opened again --------------------------------------------
                using (var manager = new Vst3PluginManager())
                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                using (var mix = new MixGraph(DspFormat.Create(SampleRate, 2, 1024)))
                {
                    mix.OutputMode = OutputCompressorMode.Off;

                    var rack = new PluginRackViewModel(store, mix, Loader(manager, descriptor, pluginClass!));
                    if (!rack.RestoreChains())
                    {
                        return CaseVerdict.Fail($"round {round}: the chains were not restored: {rack.StatusText}");
                    }

                    var problems = new List<string>();

                    if (mix.TrackCount != 3)
                    {
                        problems.Add($"{mix.TrackCount} sources");
                    }

                    // Every value any round has set so far, so a round that drops an earlier one
                    // fails here rather than only the round that set it.
                    switch (round)
                    {
                        case 1:
                            CheckGain(mix, "app:one", 1.1f, problems);
                            CheckGain(mix, "app:two", 0.7f, problems);
                            CheckGain(mix, "app:three", 0.9f, problems);
                            break;

                        case 2:
                            CheckGain(mix, "app:one", 1.1f, problems);
                            CheckGain(mix, "app:two", 0.45f, problems);
                            CheckGain(mix, "app:three", 0.9f, problems);
                            break;

                        case 3:
                            CheckGain(mix, "app:one", 1.2f, problems);
                            CheckGain(mix, "app:two", 0.45f, problems);
                            CheckGain(mix, "app:three", 0.9f, problems);
                            CheckBalance(mix, "app:three", 0.4f, problems);
                            break;
                    }

                    var chain = rack.Chains.FirstOrDefault(c => c.Key == "app:one");
                    var pluginsNow = chain?.Chain.Slots.Count ?? 0;

                    if (pluginsNow != pluginsBefore)
                    {
                        problems.Add($"{pluginsNow} plugin(s) after the round, {pluginsBefore} before");
                    }

                    var expectedParameter = round == 1 ? 0.50 : 0.35;
                    var parameter = chain?.Chain.Slots.FirstOrDefault()?.Stage is IPluginParameterStage p
                        ? p.GetParameter(0)
                        : double.NaN;

                    if (Math.Abs(parameter - expectedParameter) > 0.01)
                    {
                        problems.Add($"the plugin came back at {parameter:F2} instead of {expectedParameter:F2}");
                    }

                    if (problems.Count > 0)
                    {
                        return CaseVerdict.Fail(
                            $"round {round}: " + string.Join("; ", problems),
                            string.Join(Environment.NewLine, lines));
                    }

                    var after = Play(mix);
                    var drift = MaxDifference(before, after);
                    lines.Add($"round {round}: plugins={pluginsNow} param={parameter:F2} drift={drift:E1}");

                    if (drift > 1e-4)
                    {
                        return CaseVerdict.Fail(
                            $"round {round}: the reopened mix differs from the saved one by {drift:E2}",
                            string.Join(Environment.NewLine, lines));
                    }
                }
            }

            var evidence = string.Join("; ", lines);
            ctx.WriteEvidence("v3-ss-mod-005-rounds.txt", evidence);

            return CaseVerdict.Pass(
                "three rounds of change, save, close and reopen; every round kept the earlier ones and "
                + "sounded the same after reopening, with still one plugin", evidence);
        }
        finally
        {
            TryDelete(directory);
        }
    }
}
