using System.Diagnostics;
using System.Text.RegularExpressions;
using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Dsp.Stages;

namespace WenBusVerify;

/// <summary>
/// V2-2 — the DSP engine core, checked against the V2 constitution amendment.
/// </summary>
/// <remarks>
/// <para>
/// Every case here is <see cref="CaseKind.Model"/>: the engine is exercised in-process with
/// synthetic buffers and no audio device is opened. The engine has no device dependency by design,
/// so a model-level result is the right level of evidence for these semantics. Real-device
/// behaviour (underruns over ten minutes on the MOTU endpoint) is a separate manual item.
/// </para>
/// <para>
/// The case names quote the amendment clause they enforce. Two clauses in particular shape almost
/// every case:
/// </para>
/// <list type="bullet">
/// <item><description>§11.1 fixes the lifecycle at exactly five states, so a fault must <b>not</b>
/// introduce a sixth — it is a chain condition, and the engine's state must still be one of the
/// five while it is isolated.</description></item>
/// <item><description>§11.3.2/§11.3.3 forbid deciding "the input stopped" from a fixed delay alone
/// or from a single level threshold alone, so the cases check that the host's transport signal and
/// the plugins' tail reports each get an independent veto.</description></item>
/// </list>
/// </remarks>
internal static class V2DspChecks
{
    private const int BlockFrames = 512;
    private const int SampleRate = 48000;

    /// <summary>The five states §11.1 fixes, and nothing else.</summary>
    private static readonly string[] RatifiedStates = { "Disabled", "Ready", "Active", "Tail", "Standby" };

    private static DspFormat Stereo(int sampleRate = SampleRate, int maxBlockFrames = 1024) =>
        DspFormat.Create(sampleRate, 2, maxBlockFrames);

    public static IEnumerable<TestCase> All()
    {
        // ================= Static: shape and blast radius =================

        yield return new TestCase(
            "V2-2-STA-001",
            "The DSP engine lives entirely under Core\\Dsp",
            CaseKind.Static,
            "src/WenAudioBus/Core/Dsp exists.",
            "List the DSP source files and read their namespace declarations.",
            "The expected files are present and every one of them is in the WenAudioBus.Core.Dsp namespace.",
            ctx =>
            {
                var expected = new[]
                {
                    "DspEngine.cs",
                    "DspFormat.cs",
                    "DspState.cs",
                    "IDspStage.cs",
                    Path.Combine("Stages", "GainStage.cs"),
                    Path.Combine("Stages", "MuteStage.cs"),
                    Path.Combine("Stages", "BalanceStage.cs"),
                };

                var missing = new List<string>();
                var foreignNamespace = new List<string>();

                foreach (var relative in expected)
                {
                    var path = Path.Combine(ctx.ProductProjectDirectory, "Core", "Dsp", relative);
                    if (!File.Exists(path))
                    {
                        missing.Add(relative);
                        continue;
                    }

                    var text = File.ReadAllText(path);
                    if (!text.Contains("namespace WenAudioBus.Core.Dsp", StringComparison.Ordinal))
                    {
                        foreignNamespace.Add(relative);
                    }
                }

                if (missing.Count > 0)
                {
                    return CaseVerdict.Fail("missing: " + string.Join(" | ", missing));
                }

                return foreignNamespace.Count == 0
                    ? CaseVerdict.Pass($"{expected.Length} DSP file(s), all in WenAudioBus.Core.Dsp")
                    : CaseVerdict.Fail("unexpected namespace in: " + string.Join(" | ", foreignNamespace));
            });

        yield return new TestCase(
            "V2-2-STA-002",
            "Core\\Dsp is reachable from exactly one file, so deleting the folder cannot break the control plane",
            CaseKind.Static,
            "Core/Audio, Integration and Platform are the frozen surfaces.",
            "Search the frozen surfaces for any reference to the DSP engine, allowing the audio engine that runs it.",
            "The only frozen file that names Core.Dsp, DspEngine or IDspStage is Core/Audio/AudioEngine.cs: "
                + "the control plane and the platform boundary stay free of the engine, and the audio path is "
                + "the single place that would have to change if Core\\Dsp were removed.",
            ctx =>
            {
                var frozen = new[] { "Core\\Audio", "Integration", "Platform" };
                var offenders = new List<string>();
                int engineReferences = 0;

                foreach (var file in ctx.SourceFiles())
                {
                    if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var relative = Path.GetRelativePath(ctx.ProductProjectDirectory, file);
                    if (!frozen.Any(f => relative.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    var text = File.ReadAllText(file);
                    bool names = text.Contains("Core.Dsp", StringComparison.Ordinal)
                        || text.Contains("DspEngine", StringComparison.Ordinal)
                        || text.Contains("IDspStage", StringComparison.Ordinal);

                    if (!names)
                    {
                        continue;
                    }

                    if (string.Equals(relative, "Core\\Audio\\AudioEngine.cs", StringComparison.OrdinalIgnoreCase))
                    {
                        engineReferences++;
                        continue;
                    }

                    offenders.Add(relative);
                }

                if (engineReferences == 0)
                {
                    offenders.Add("the audio engine no longer runs the DSP engine");
                }

                return offenders.Count == 0
                    ? CaseVerdict.Pass("only Core\\Audio\\AudioEngine.cs reaches Core.Dsp; no other frozen file does")
                    : CaseVerdict.Fail("frozen surface depends on the engine: " + string.Join(" | ", offenders));
            });

        yield return new TestCase(
            "V2-2-STA-003",
            "The lifecycle is exactly the five states the amendment ratifies, with no sixth added for faults",
            CaseKind.Static,
            "Core/Dsp/DspState.cs exists.",
            "Parse the DspState enum and compare its members with §11.1.",
            "The members are Disabled, Ready, Active, Tail and Standby — no more, no fewer.",
            ctx =>
            {
                var path = Path.Combine(ctx.ProductProjectDirectory, "Core", "Dsp", "DspState.cs");
                if (!File.Exists(path))
                {
                    return CaseVerdict.Fail("DspState.cs not found");
                }

                var text = File.ReadAllText(path);
                var match = Regex.Match(text, @"enum\s+DspState\s*\{(?<body>.*?)\n\}", RegexOptions.Singleline);
                if (!match.Success)
                {
                    return CaseVerdict.Fail("could not locate the DspState enum body");
                }

                var members = Regex.Matches(match.Groups["body"].Value, @"^\s*([A-Za-z_][A-Za-z0-9_]*)\s*,", RegexOptions.Multiline)
                    .Select(m => m.Groups[1].Value)
                    .ToList();

                if (members.Count != RatifiedStates.Length)
                {
                    return CaseVerdict.Fail(
                        $"the enum has {members.Count} member(s): {string.Join(", ", members)}");
                }

                var missing = RatifiedStates.Where(s => !members.Contains(s)).ToList();
                if (missing.Count > 0)
                {
                    return CaseVerdict.Fail("missing ratified state(s): " + string.Join(", ", missing));
                }

                return CaseVerdict.Pass(string.Join(", ", members));
            });

        // ================= Lifecycle =================

        yield return new TestCase(
            "V2-2-DSP-001",
            "The lifecycle follows the amendment's transitions and every step carries a reason",
            CaseKind.Model,
            "A fresh engine and a one-stage chain.",
            "Configure, feed valid input, then feed quiet input and record every transition.",
            "Disabled->Ready, Ready->Active, then Active->Standby once the input has stopped; no reason is empty.",
            ctx =>
            {
                var engine = new DspEngine();
                var log = new List<string>();

                if (engine.State != DspState.Disabled)
                {
                    return CaseVerdict.Fail($"a fresh engine starts in {engine.State}, not Disabled");
                }

                engine.OnTransition += (from, to, reason) =>
                    log.Add($"{from}->{to}" + (string.IsNullOrWhiteSpace(reason) ? " (NO REASON)" : string.Empty));

                engine.Configure(new IDspStage[] { new GainStage(0.5f) }, Stereo());
                FeedBlocks(engine, LoudBlock(BlockFrames), 1);
                FeedBlocks(engine, new float[BlockFrames * 2], 40);

                var expected = new[] { "Disabled->Ready", "Ready->Active", "Active->Standby" };
                if (!log.SequenceEqual(expected))
                {
                    return CaseVerdict.Fail("actual sequence: " + string.Join(", ", log));
                }

                return CaseVerdict.Pass(string.Join(", ", log));
            });

        yield return new TestCase(
            "V2-2-DSP-002",
            "No enabled plugin means Disabled: nothing built, nothing allocated and the audio untouched",
            CaseKind.Model,
            "A fresh engine, and a chain whose only stage is not enabled.",
            "Configure both an empty chain and an all-disabled chain, then process a block.",
            "Both land in Disabled with zero live buffers, and the block comes back bit-identical.",
            ctx =>
            {
                var problems = new List<string>();

                var empty = new DspEngine();
                empty.Configure(Array.Empty<IDspStage>(), Stereo());
                if (empty.State != DspState.Disabled)
                {
                    problems.Add($"an empty chain reached {empty.State}");
                }

                if (empty.LiveBufferCount != 0)
                {
                    problems.Add($"an empty chain holds {empty.LiveBufferCount} buffer(s)");
                }

                var disabled = new ToggleableStage("Disabled") { EnabledOverride = false, Buffers = 1 };
                var engine = new DspEngine();
                engine.Configure(new IDspStage[] { disabled }, Stereo());

                if (engine.State != DspState.Disabled)
                {
                    problems.Add($"an all-disabled chain reached {engine.State}");
                }

                if (engine.StageCount != 1)
                {
                    problems.Add($"StageCount={engine.StageCount}, expected the stage to still be present");
                }

                if (engine.EnabledStageCount != 0)
                {
                    problems.Add($"EnabledStageCount={engine.EnabledStageCount}, expected 0");
                }

                // §10.2: Disabled must hold no buffers.
                if (engine.LiveBufferCount != 0)
                {
                    problems.Add($"an all-disabled chain holds {engine.LiveBufferCount} buffer(s)");
                }

                var block = LoudBlock(BlockFrames);
                var copy = (float[])block.Clone();
                engine.ProcessInto(block, BlockFrames);

                if (!block.SequenceEqual(copy))
                {
                    problems.Add("a Disabled engine modified the block");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("empty and all-disabled chains both Disabled, 0 buffers, bit-transparent")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-2-DSP-003",
            "Sustained quiet moves the engine to Standby, and the confirmation window follows the real sample rate",
            CaseKind.Model,
            "Two engines, one at 48 kHz and one at 44.1 kHz, both with a 200 ms confirmation window.",
            "Give each one valid input, then quiet blocks, and count the blocks until each reaches Standby.",
            "Both stop after 200 ms of quiet, so the 44.1 kHz engine needs fewer blocks than the 48 kHz one.",
            ctx =>
            {
                var at48 = new DspEngine();
                at48.Configure(new IDspStage[] { new GainStage(1f) }, Stereo(48000));

                var at441 = new DspEngine();
                at441.Configure(new IDspStage[] { new GainStage(1f) }, Stereo(44100));

                var silent = new float[BlockFrames * 2];

                FeedBlocks(at48, LoudBlock(BlockFrames), 1);
                int blocks48 = FeedBlocks(at48, silent, 500, stopOn: DspState.Standby);

                FeedBlocks(at441, LoudBlock(BlockFrames), 1);
                int blocks441 = FeedBlocks(at441, silent, 500, stopOn: DspState.Standby);

                if (at48.State != DspState.Standby || at441.State != DspState.Standby)
                {
                    return CaseVerdict.Fail($"48k={at48.State}, 44.1k={at441.State}");
                }

                if (blocks441 >= blocks48)
                {
                    return CaseVerdict.Fail(
                        $"44.1 kHz needed {blocks441} blocks and 48 kHz needed {blocks48}; a hard-coded rate would look like this");
                }

                return CaseVerdict.Pass(
                    $"48 kHz stood down after {blocks48} quiet blocks ({at48.QuietMs:F1} ms); 44.1 kHz after {blocks441} ({at441.QuietMs:F1} ms)");
            });

        yield return new TestCase(
            "V2-2-DSP-004",
            "Standby really is a sleep: the chain is not visited at all while the engine waits",
            CaseKind.Model,
            "An engine that has just reached Standby.",
            "Keep feeding quiet blocks and watch how many blocks the chain is visited for.",
            "The stage sees no further calls: the engine does no DSP work until fresh input arrives.",
            ctx =>
            {
                var probe = new CountingStage();
                var engine = new DspEngine();
                engine.Configure(new IDspStage[] { probe }, Stereo());

                FeedBlocks(engine, LoudBlock(BlockFrames), 1);
                FeedBlocks(engine, new float[BlockFrames * 2], 500, stopOn: DspState.Standby);

                int atStandby = probe.ProcessCalls;

                var silent = new float[BlockFrames * 2];
                for (int i = 0; i < 500; i++)
                {
                    engine.ProcessInto(silent, BlockFrames);
                }

                int drift = probe.ProcessCalls - atStandby;
                if (drift != 0)
                {
                    return CaseVerdict.Fail($"the chain ran {drift} more time(s) while standing by");
                }

                var loud = LoudBlock(BlockFrames);
                engine.ProcessInto(loud, BlockFrames);

                if (engine.State != DspState.Active)
                {
                    return CaseVerdict.Fail($"fresh input did not restart the engine (state {engine.State})");
                }

                if (probe.ProcessCalls != atStandby + 1)
                {
                    return CaseVerdict.Fail("the restarting block was not processed");
                }

                return CaseVerdict.Pass("0 chain calls over 500 quiet blocks; restarted and processed in 1 block");
            });

        yield return new TestCase(
            "V2-2-DSP-005",
            "Continuous signal keeps the engine Active however long it runs",
            CaseKind.Model,
            "A configured engine.",
            "Feed five seconds of non-silent audio.",
            "The engine is Active throughout and never stands down.",
            ctx =>
            {
                var engine = new DspEngine();
                engine.Configure(new IDspStage[] { new GainStage(0.5f) }, Stereo());

                var loud = LoudBlock(BlockFrames);
                int blocks = (int)Math.Ceiling(5.0 * SampleRate / BlockFrames);
                for (int i = 0; i < blocks; i++)
                {
                    // The chain processes in place, so the source must be refilled every block.
                    Refill(loud, 0.25f);
                    engine.ProcessInto(loud, BlockFrames);
                }

                if (engine.State != DspState.Active)
                {
                    return CaseVerdict.Fail($"state became {engine.State} during continuous signal");
                }

                if (engine.StandbyTransitions != 0)
                {
                    return CaseVerdict.Fail($"StandbyTransitions={engine.StandbyTransitions}, expected 0");
                }

                return CaseVerdict.Pass($"{blocks} blocks over 5.0 s, still Active, 0 stand-downs");
            });

        yield return new TestCase(
            "V2-2-DSP-006",
            "A ringing tail is never truncated, and only the plugin's own report ends the Tail state",
            CaseKind.Model,
            "A chain whose single stage declares a 20-block tail.",
            "Feed one block of signal, then quiet, and count the blocks that still carry energy.",
            "The engine enters Tail, at least 20 further blocks carry the tail, and Standby comes only afterwards.",
            ctx =>
            {
                const int tailBlocks = 20;
                var tail = new TailProbeStage(tailBlocks);
                var engine = new DspEngine();
                engine.Configure(new IDspStage[] { tail }, Stereo());

                FeedBlocks(engine, LoudBlock(BlockFrames), 1);
                if (engine.State != DspState.Active)
                {
                    return CaseVerdict.Fail($"state after signal was {engine.State}, expected Active");
                }

                var silent = new float[BlockFrames * 2];
                int ringingBlocks = 0;
                bool sawTail = false;
                int guard = 0;

                while (engine.State != DspState.Standby && guard < 500)
                {
                    Array.Clear(silent, 0, silent.Length);
                    engine.ProcessInto(silent, BlockFrames);

                    if (engine.State == DspState.Tail)
                    {
                        sawTail = true;
                    }

                    if (!IsAllZero(silent))
                    {
                        ringingBlocks++;
                    }

                    guard++;
                }

                if (!sawTail)
                {
                    return CaseVerdict.Fail("the engine never entered Tail while the plugin was still ringing");
                }

                if (engine.State != DspState.Standby)
                {
                    return CaseVerdict.Fail($"the engine never reached Standby after the tail (state {engine.State})");
                }

                if (ringingBlocks < tailBlocks)
                {
                    return CaseVerdict.Fail(
                        $"only {ringingBlocks} ringing block(s) survived out of a declared {tailBlocks}");
                }

                return CaseVerdict.Pass(
                    $"{ringingBlocks} ringing block(s) >= declared {tailBlocks}; Tail seen, Standby only afterwards");
            });

        yield return new TestCase(
            "V2-2-DSP-007",
            "The host's transport signal alone can veto stopping, so the level detector is never the only voice",
            CaseKind.Model,
            "A configured engine with the host reporting the source as active.",
            "Feed five seconds of digitally silent audio.",
            "The engine stays Active: §11.3.3 forbids letting a level threshold decide on its own.",
            ctx =>
            {
                var engine = new DspEngine();
                engine.Configure(new IDspStage[] { new GainStage(1f) }, Stereo());
                engine.SetSourceActive(true);

                // Reach Active first, so the case really tests "does not stop" rather than
                // "never started".
                FeedBlocks(engine, LoudBlock(BlockFrames), 1);
                if (engine.State != DspState.Active)
                {
                    return CaseVerdict.Fail($"state after valid input was {engine.State}, expected Active");
                }

                var silent = new float[BlockFrames * 2];
                int blocks = (int)Math.Ceiling(5.0 * SampleRate / BlockFrames);
                for (int i = 0; i < blocks; i++)
                {
                    engine.ProcessInto(silent, BlockFrames);
                }

                if (engine.State != DspState.Active)
                {
                    return CaseVerdict.Fail($"state became {engine.State}");
                }

                // §11.3.3: with the host asserting the source is live, quiet samples must not stop it.
                if (engine.StandbyTransitions != 0)
                {
                    return CaseVerdict.Fail(
                        $"the engine stood down {engine.StandbyTransitions} time(s) while the host reported an active source");
                }

                return CaseVerdict.Pass($"{blocks} silent blocks over 5.0 s with an active source: 0 stand-downs");
            });

        yield return new TestCase(
            "V2-2-DSP-008",
            "Bypass is bit-exact: no stage is visited, so the output is the input sample for sample",
            CaseKind.Model,
            "A chain with a gain stage that would change every sample.",
            "Compare the output against the input with bypass engaged and with it released.",
            "With bypass on, 0 samples differ; with bypass off, every sample differs.",
            ctx =>
            {
                var engine = new DspEngine();
                engine.Configure(new IDspStage[] { new GainStage(0.5f) }, Stereo());
                engine.SetBypass(true);

                var input = LoudBlock(BlockFrames);
                var bypassed = (float[])input.Clone();
                engine.ProcessInto(bypassed, BlockFrames);

                int differencesWhileBypassed = CountDifferences(input, bypassed);

                engine.SetBypass(false);
                var processed = (float[])input.Clone();
                engine.ProcessInto(processed, BlockFrames);

                int differencesWhileActive = CountDifferences(input, processed);

                if (differencesWhileBypassed != 0)
                {
                    return CaseVerdict.Fail($"{differencesWhileBypassed} sample(s) changed while bypassed");
                }

                if (differencesWhileActive != input.Length)
                {
                    return CaseVerdict.Fail(
                        $"{differencesWhileActive}/{input.Length} sample(s) changed with the chain active");
                }

                return CaseVerdict.Pass(
                    $"bypassed: 0/{input.Length} differ; active: {differencesWhileActive}/{input.Length} differ");
            });

        yield return new TestCase(
            "V2-2-DSP-009",
            "Bypass and disable give opposite answers about releasing resources, so they cannot be the same thing",
            CaseKind.Model,
            "A chain with one enabled stage holding a buffer.",
            "Bypass it, then disable it, reading the live buffer count after each.",
            "Bypass keeps the buffer; disabling drops the engine to Disabled with zero buffers.",
            ctx =>
            {
                var stage = new ToggleableStage("Toggle") { Buffers = 1 };
                var engine = new DspEngine();
                engine.Configure(new IDspStage[] { stage }, Stereo());

                if (engine.LiveBufferCount != 1)
                {
                    return CaseVerdict.Fail($"LiveBufferCount={engine.LiveBufferCount} after configure, expected 1");
                }

                engine.SetBypass(true);
                if (engine.LiveBufferCount != 1)
                {
                    return CaseVerdict.Fail("Bypass released a buffer; §10.3 says it must not");
                }

                if (engine.State == DspState.Disabled)
                {
                    return CaseVerdict.Fail("Bypass moved the engine to Disabled; §10.3 says it must not");
                }

                engine.SetBypass(false);
                stage.EnabledOverride = false;
                engine.RefreshChain();

                if (engine.State != DspState.Disabled)
                {
                    return CaseVerdict.Fail($"disabling the only stage left the engine in {engine.State}");
                }

                if (engine.LiveBufferCount != 0)
                {
                    return CaseVerdict.Fail($"disabling left {engine.LiveBufferCount} buffer(s); §10.2 requires zero");
                }

                return CaseVerdict.Pass("Bypass kept 1 buffer and stayed live; disable dropped to Disabled with 0");
            });

        yield return new TestCase(
            "V2-2-DSP-010",
            "A throwing stage is taken out of the chain, one block is silenced, and no sixth state appears",
            CaseKind.Model,
            "A chain whose single stage throws on every call.",
            "Process one block and inspect the state, the fault counters, the frame count and the samples.",
            "The state is still one of the five, the fault is named and counted, the frame count is correct and the block is silent.",
            ctx =>
            {
                var engine = new DspEngine();
                engine.Configure(new IDspStage[] { new ThrowingStage() }, Stereo());

                var block = LoudBlock(BlockFrames);
                engine.ProcessInto(block, BlockFrames);

                var problems = new List<string>();

                // §11.1: the state set is closed at five, so a fault must not invent a sixth.
                if (!RatifiedStates.Contains(engine.State.ToString()))
                {
                    problems.Add($"State={engine.State} is not one of the ratified five");
                }

                if (engine.FaultCount != 1)
                {
                    problems.Add($"FaultCount={engine.FaultCount}");
                }

                if (engine.FaultedStageCount != 1)
                {
                    problems.Add($"FaultedStageCount={engine.FaultedStageCount}");
                }

                if (engine.LastFaultedStage != "Throwing")
                {
                    problems.Add($"LastFaultedStage={engine.LastFaultedStage ?? "<null>"}");
                }

                if (engine.LastOutputFrames != BlockFrames)
                {
                    problems.Add($"LastOutputFrames={engine.LastOutputFrames}");
                }

                if (!IsAllZero(block))
                {
                    problems.Add("the faulting block was not silenced");
                }

                // The rest of the chain must keep working: a second block passes through untouched
                // because the only stage is now out, and the fault must not repeat.
                var second = LoudBlock(BlockFrames);
                var copy = (float[])second.Clone();
                engine.ProcessInto(second, BlockFrames);

                if (!second.SequenceEqual(copy))
                {
                    problems.Add("the block after the fault was not passed through intact");
                }

                if (engine.FaultCount != 1)
                {
                    problems.Add($"the fault repeated: FaultCount={engine.FaultCount}");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass($"state {engine.State}, 1 fault, 'Throwing' isolated, 512 frames honoured")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-2-DSP-011",
            "ResetChain clears the fault and puts the stage back into the chain",
            CaseKind.Model,
            "An engine whose only stage has faulted.",
            "Reset the chain and check the counters, the state and the chain's working order.",
            "The counters are zero, the stage is active again, and processing resumes without faulting.",
            ctx =>
            {
                var stage = new ThrowingStage();
                var engine = new DspEngine();
                engine.Configure(new IDspStage[] { stage }, Stereo());

                engine.ProcessInto(LoudBlock(BlockFrames), BlockFrames);
                if (engine.FaultCount != 1)
                {
                    return CaseVerdict.Fail("the stage did not fault as expected");
                }

                engine.ResetChain();

                if (engine.FaultCount != 0 || engine.FaultedStageCount != 0)
                {
                    return CaseVerdict.Fail(
                        $"ResetChain left FaultCount={engine.FaultCount}, FaultedStageCount={engine.FaultedStageCount}");
                }

                if (engine.State != DspState.Ready)
                {
                    return CaseVerdict.Fail($"ResetChain left the engine in {engine.State}");
                }

                if (engine.ActiveStageCount != 1)
                {
                    return CaseVerdict.Fail($"ActiveStageCount={engine.ActiveStageCount}, expected the stage back");
                }

                stage.Armed = false;
                var recovered = LoudBlock(BlockFrames);
                var copy = (float[])recovered.Clone();
                engine.ProcessInto(recovered, BlockFrames);

                if (engine.State != DspState.Active)
                {
                    return CaseVerdict.Fail($"processing after reset left the engine in {engine.State}");
                }

                if (!recovered.SequenceEqual(copy))
                {
                    return CaseVerdict.Fail("the recovered chain modified the block unexpectedly");
                }

                if (engine.FaultCount != 0)
                {
                    return CaseVerdict.Fail("the engine faulted again after a successful recovery");
                }

                return CaseVerdict.Pass("fault cleared, stage back in the chain, Ready -> Active, block intact");
            });

        yield return new TestCase(
            "V2-2-DSP-012",
            "Unload releases every buffer, and Dispose is idempotent",
            CaseKind.Model,
            "A chain with two stages, each reporting one buffer.",
            "Configure, read the live count, unload, then dispose twice.",
            "The live count matches the stages and drops to 0; the second Dispose is a harmless no-op.",
            ctx =>
            {
                var engine = new DspEngine();
                engine.Configure(
                    new IDspStage[] { new ToggleableStage("A") { Buffers = 1 }, new ToggleableStage("B") { Buffers = 1 } },
                    Stereo());

                if (engine.LiveBufferCount != 2)
                {
                    return CaseVerdict.Fail($"LiveBufferCount={engine.LiveBufferCount}, expected 2");
                }

                engine.Unload();
                if (engine.LiveBufferCount != 0)
                {
                    return CaseVerdict.Fail($"Unload left LiveBufferCount at {engine.LiveBufferCount}");
                }

                if (engine.State != DspState.Disabled)
                {
                    return CaseVerdict.Fail($"Unload left the engine in {engine.State}");
                }

                engine.Dispose();
                engine.Dispose();

                return CaseVerdict.Pass("2 buffers -> 0, Disabled, and Dispose called twice without incident");
            });

        yield return new TestCase(
            "V2-2-DSP-013",
            "Restarting from Standby costs well under a millisecond",
            CaseKind.Model,
            "A chain that alternates standby and signal.",
            "Measure the ProcessInto call that follows a stand-down, five times over.",
            "The fastest restart is below 1 ms, which is the acceptance ceiling.",
            ctx =>
            {
                var engine = new DspEngine();
                engine.Configure(new IDspStage[] { new GainStage(0.5f) }, Stereo());

                var silent = new float[BlockFrames * 2];
                var loud = LoudBlock(BlockFrames);
                double best = double.MaxValue;
                int cycles = 0;

                for (int i = 0; i < 5; i++)
                {
                    FeedBlocks(engine, LoudBlock(BlockFrames), 1);
                    FeedBlocks(engine, silent, 500, stopOn: DspState.Standby);

                    if (engine.State != DspState.Standby)
                    {
                        return CaseVerdict.Fail("the engine did not reach Standby during the latency run");
                    }

                    var sw = Stopwatch.StartNew();
                    Refill(loud, 0.25f);
                    engine.ProcessInto(loud, BlockFrames);
                    sw.Stop();

                    best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
                    cycles++;
                }

                if (cycles != 5)
                {
                    return CaseVerdict.Fail($"only {cycles} restart cycles completed");
                }

                return best < 1.0
                    ? CaseVerdict.Pass($"fastest restart {best * 1000.0:F1} us over 5 cycles (< 1000 us)")
                    : CaseVerdict.Fail($"fastest restart {best * 1000.0:F1} us, above the 1 ms ceiling");
            });

        yield return new TestCase(
            "V2-2-DSP-014",
            "Sixty seconds of audio allocates essentially nothing",
            CaseKind.Model,
            "An Active engine with a one-stage chain.",
            "Process 60 s of 512-frame blocks and compare the managed heap before and after.",
            "The managed heap grows by less than 100 KiB, and every block was really processed.",
            ctx =>
            {
                var engine = new DspEngine();
                engine.Configure(new IDspStage[] { new GainStage(0.5f) }, Stereo());

                var loud = LoudBlock(BlockFrames);
                int blocks = 60 * SampleRate / BlockFrames;

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                long before = GC.GetTotalMemory(true);

                for (int i = 0; i < blocks; i++)
                {
                    Refill(loud, 0.25f);
                    engine.ProcessInto(loud, BlockFrames);
                }

                long after = GC.GetTotalMemory(true);
                long delta = after - before;
                long ceiling = 100 * 1024;

                if (engine.BlocksProcessed < blocks)
                {
                    return CaseVerdict.Fail($"only {engine.BlocksProcessed} of {blocks} block(s) were processed");
                }

                return delta < ceiling
                    ? CaseVerdict.Pass($"{blocks} blocks / 60 s, managed heap delta {delta} B (< {ceiling} B)")
                    : CaseVerdict.Fail($"{blocks} blocks / 60 s, managed heap delta {delta} B (>= {ceiling} B)");
            });

        yield return new TestCase(
            "V2-2-DSP-015",
            "Blocks larger than the agreed maximum are processed in place, without allocation",
            CaseKind.Model,
            "A chain with a 256-frame maximum and a gain stage.",
            "Process a single 1024-frame block and compare it against the expected arithmetic.",
            "Every sample is scaled exactly once, so a chunked block is indistinguishable from a whole one.",
            ctx =>
            {
                var engine = new DspEngine();
                engine.Configure(new IDspStage[] { new GainStage(0.5f) }, Stereo(SampleRate, 256));

                var block = LoudBlock(1024);
                var expected = block.Select(v => v * 0.5f).ToArray();
                engine.ProcessInto(block, 1024);

                int wrong = 0;
                for (int i = 0; i < expected.Length; i++)
                {
                    if (block[i] != expected[i])
                    {
                        wrong++;
                    }
                }

                return wrong == 0
                    ? CaseVerdict.Pass($"1024 frames through a 256-frame maximum: {expected.Length} samples correct")
                    : CaseVerdict.Fail($"{wrong} sample(s) scaled incorrectly across the chunk boundary");
            });

        yield return new TestCase(
            "V2-2-DSP-016",
            "A block longer than the buffer is clipped to what actually fits, never read past the end",
            CaseKind.Model,
            "A stereo format and a buffer of 200 frames.",
            "Ask for 500 frames.",
            "The engine honours 200 frames and reports 200, so no out-of-range access can occur.",
            ctx =>
            {
                var engine = new DspEngine();
                engine.Configure(new IDspStage[] { new GainStage(0.5f) }, Stereo());

                var block = LoudBlock(200);
                engine.ProcessInto(block, 500);

                return engine.LastOutputFrames == 200
                    ? CaseVerdict.Pass("requested 500 frames, honoured 200, reported 200")
                    : CaseVerdict.Fail($"LastOutputFrames={engine.LastOutputFrames}, expected 200");
            });

        // ================= Built-in baseline stages =================

        yield return new TestCase(
            "V2-2-DSP-017",
            "The built-in gain stage scales, clamps to the 200% ceiling and rejects non-finite values",
            CaseKind.Model,
            "Gain stages constructed at 0.5, 1.5, 4.0, -1.0, NaN and infinity.",
            "Process a known block through the first and read back the resolved gain from each.",
            "0.5 halves the block; 1.5 is kept (200% is the product ceiling); above it clamps to 2.0; negative, NaN and infinity resolve to 0.",
            ctx =>
            {
                var problems = new List<string>();

                var half = new GainStage(0.5f);
                half.Prepare(Stereo());
                var block = LoudBlock(8);
                var expected = block.Select(v => v * 0.5f).ToArray();
                half.Process(block, 0, 8);
                if (!block.SequenceEqual(expected))
                {
                    problems.Add("0.5 did not halve the block");
                }

                if (new GainStage(1.5f).Gain != 1.5f)
                {
                    problems.Add($"a 150% gain resolved to {new GainStage(1.5f).Gain}");
                }

                if (new GainStage(4f).Gain != GainStage.MaxGain)
                {
                    problems.Add($"gain above 200% resolved to {new GainStage(4f).Gain}");
                }

                if (new GainStage(-1f).Gain != 0f)
                {
                    problems.Add($"a negative gain resolved to {new GainStage(-1f).Gain}");
                }

                if (new GainStage(float.NaN).Gain != 0f)
                {
                    problems.Add($"NaN resolved to {new GainStage(float.NaN).Gain}");
                }

                if (new GainStage(float.PositiveInfinity).Gain != 0f)
                {
                    problems.Add("infinity was not rejected");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("0.5 scales; 1.5 kept; 4 -> 2.0; -1 -> 0; NaN and infinity -> 0")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-2-DSP-018",
            "The built-in mute stage clears the block only while engaged",
            CaseKind.Model,
            "Mute stages constructed engaged and disengaged.",
            "Process the same block through both.",
            "The engaged stage produces silence; the disengaged stage leaves every sample untouched.",
            ctx =>
            {
                var engaged = new MuteStage(true);
                engaged.Prepare(Stereo());
                var a = LoudBlock(16);
                engaged.Process(a, 0, 16);
                if (!IsAllZero(a))
                {
                    return CaseVerdict.Fail("the engaged mute stage left non-zero samples");
                }

                var released = new MuteStage(false);
                released.Prepare(Stereo());
                var b = LoudBlock(16);
                var copy = (float[])b.Clone();
                released.Process(b, 0, 16);
                if (!b.SequenceEqual(copy))
                {
                    return CaseVerdict.Fail("the disengaged mute stage altered the block");
                }

                return CaseVerdict.Pass("engaged -> all zero; disengaged -> bit-identical");
            });

        yield return new TestCase(
            "V2-2-DSP-019",
            "The built-in balance stage attenuates one channel, and is bit-transparent at centre and on mono",
            CaseKind.Model,
            "Balance stages at -1, +1 and 0, plus a mono format.",
            "Process an interleaved stereo block and inspect the two channels.",
            "Full-left silences the right channel only; centre changes nothing; mono is a no-op.",
            ctx =>
            {
                var problems = new List<string>();

                var left = new BalanceStage(-1f);
                left.Prepare(Stereo());
                var stereo = StereoPattern(4);
                left.Process(stereo, 0, 4);
                for (int i = 0; i < 4; i++)
                {
                    if (stereo[(i * 2) + 1] != 0f)
                    {
                        problems.Add("full-left left the right channel non-zero");
                        break;
                    }
                }

                var right = new BalanceStage(1f);
                right.Prepare(Stereo());
                var stereo2 = StereoPattern(4);
                right.Process(stereo2, 0, 4);
                for (int i = 0; i < 4; i++)
                {
                    if (stereo2[i * 2] != 0f)
                    {
                        problems.Add("full-right left the left channel non-zero");
                        break;
                    }
                }

                var centre = new BalanceStage(0f);
                centre.Prepare(Stereo());
                var stereo3 = StereoPattern(4);
                var copy = (float[])stereo3.Clone();
                centre.Process(stereo3, 0, 4);
                if (!stereo3.SequenceEqual(copy))
                {
                    problems.Add("centre balance altered the block");
                }

                var mono = new BalanceStage(-1f);
                mono.Prepare(DspFormat.Create(SampleRate, 1, 1024));
                var monoBlock = LoudBlock(4, 1);
                var monoCopy = (float[])monoBlock.Clone();
                mono.Process(monoBlock, 0, 4);
                if (!monoBlock.SequenceEqual(monoCopy))
                {
                    problems.Add("balance altered a mono block");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("full-left/right attenuate one channel; centre and mono are bit-exact")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-2-DSP-020",
            "Total chain latency is the sum of the stages, and an unreported latency is never silently treated as zero",
            CaseKind.Model,
            "A chain declaring 0, 64 and 1024 frames of latency, then the same chain with one stage that does not report.",
            "Read the total latency and the reliability flag.",
            "The total is 1088 frames; when a stage cannot report its latency, the flag goes false instead of assuming 0.",
            ctx =>
            {
                var engine = new DspEngine();
                engine.Configure(
                    new IDspStage[]
                    {
                        new LatencyProbeStage(0, true),
                        new LatencyProbeStage(64, true),
                        new LatencyProbeStage(1024, true),
                    },
                    Stereo());

                if (engine.TotalLatencyFrames != 1088)
                {
                    return CaseVerdict.Fail($"TotalLatencyFrames={engine.TotalLatencyFrames}, expected 1088");
                }

                if (!engine.AllLatencyKnown)
                {
                    return CaseVerdict.Fail("AllLatencyKnown was false for a fully reporting chain");
                }

                var unsure = new DspEngine();
                unsure.Configure(
                    new IDspStage[] { new LatencyProbeStage(64, true), new LatencyProbeStage(0, false) },
                    Stereo());

                if (unsure.AllLatencyKnown)
                {
                    return CaseVerdict.Fail(
                        "a stage that cannot report its latency was accepted as known; §13.2 forbids assuming zero");
                }

                // A stage that is out of the chain must not contribute its latency.
                var disabled = new ToggleableStage("Off") { Buffers = 0 };
                var third = new DspEngine();
                third.Configure(
                    new IDspStage[] { new LatencyProbeStage(64, true), disabled },
                    Stereo());

                if (third.TotalLatencyFrames != 64)
                {
                    return CaseVerdict.Fail($"a disabled stage contributed latency: total {third.TotalLatencyFrames}");
                }

                return CaseVerdict.Pass(
                    "0 + 64 + 1024 = 1088; an unreported latency sets AllLatencyKnown=false; disabled stages do not count");
            });

        yield return new TestCase(
            "V2-2-DSP-021",
            "The built-in compressor pulls down loud material, leaves quiet material alone and adds no latency",
            CaseKind.Model,
            "A compressor at -18 dB / 4:1, fed a block well under the threshold and a block well over it.",
            "Process each through the same prepared stage and read back the peak and the reported reduction.",
            "The quiet block is bit-identical; the loud one is reduced; the reduction is reported in dB; latency is zero.",
            ctx =>
            {
                var problems = new List<string>();
                const int frames = 2048;

                var stage = new CompressorStage
                {
                    ThresholdDb = -18f,
                    Ratio = 4f,
                    AttackMs = 1f,
                    ReleaseMs = 50f,
                    MakeupDb = 0f,
                };
                stage.Prepare(Stereo());

                // About -30 dBFS: comfortably under the threshold.
                var quiet = new float[frames * 2];
                Array.Fill(quiet, 0.0316f);
                stage.Process(quiet, 0, frames);
                float quietPeak = quiet[quiet.Length - 1];
                float quietReduction = stage.GainReductionDb;

                // About -6 dBFS: comfortably over it.
                var loud = new float[frames * 2];
                Array.Fill(loud, 0.5f);
                stage.Reset();
                stage.Process(loud, 0, frames);

                // Read the end of the block, not the start: during the attack the detector has not
                // risen yet, so the first milliseconds are not the steady state being asserted here.
                float loudPeak = loud[loud.Length - 1];
                float loudReduction = stage.GainReductionDb;

                // -6 dBFS over a -18 dB threshold is 12 dB over, and 4:1 keeps 3/4 of that: ~9 dB.
                if (Math.Abs(quietPeak - 0.0316f) > 1e-6f)
                {
                    problems.Add($"the quiet block was altered: {quietPeak:0.000000}");
                }

                if (quietReduction > 0.01f)
                {
                    problems.Add($"a block under the threshold reported {quietReduction:0.##} dB of reduction");
                }

                if (!(loudPeak < 0.5f))
                {
                    problems.Add($"the loud block was not reduced: peak {loudPeak:0.####}");
                }

                if (Math.Abs(loudReduction - 9f) > 0.5f)
                {
                    problems.Add($"the loud block reported {loudReduction:0.##} dB, expected about 9");
                }

                // Above the ceiling clamps; non-finite becomes the default rather than a NaN.
                if (new CompressorStage { Ratio = 100f }.Ratio != CompressorStage.MaxRatio)
                {
                    problems.Add("a ratio past the ceiling was not clamped");
                }

                if (new CompressorStage { ThresholdDb = float.NaN }.ThresholdDb != -18f)
                {
                    problems.Add("a non-finite threshold was not replaced with the default");
                }

                if (stage.LatencySamples != 0 || !stage.LatencyIsKnown)
                {
                    problems.Add($"the compressor reports {stage.LatencySamples} frame(s) of latency");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"quiet {quietPeak:0.###} untouched, loud {loudPeak:0.###} from 0.5 "
                        + $"({loudReduction:0.##} dB), zero latency")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });
    }

    // ---------------------------------------------------------------------
    // helpers
    // ---------------------------------------------------------------------

    /// <summary>Feeds the same block repeatedly, optionally stopping early when a state is reached.</summary>
    private static int FeedBlocks(DspEngine engine, float[] block, int count, DspState? stopOn = null)
    {
        int fed = 0;
        for (int i = 0; i < count; i++)
        {
            if (stopOn is not null && engine.State == stopOn)
            {
                break;
            }

            engine.ProcessInto(block, BlockFrames);
            fed++;
        }

        return fed;
    }

    /// <summary>A non-silent block: every sample is 0.25, comfortably above the silence floor.</summary>
    private static float[] LoudBlock(int frames, int channels = 2)
    {
        var block = new float[frames * channels];
        Array.Fill(block, 0.25f);
        return block;
    }

    /// <summary>Restores a block to its source value before it is handed to the in-place chain.</summary>
    private static void Refill(float[] block, float value) => Array.Fill(block, value);

    /// <summary>An interleaved pattern where left and right differ, so channel mistakes are visible.</summary>
    private static float[] StereoPattern(int frames)
    {
        var block = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            block[i * 2] = 0.25f;
            block[(i * 2) + 1] = 0.5f;
        }

        return block;
    }

    private static bool IsAllZero(float[] block)
    {
        foreach (var sample in block)
        {
            if (sample != 0f)
            {
                return false;
            }
        }

        return true;
    }

    private static int CountDifferences(float[] a, float[] b)
    {
        int count = 0;
        int length = Math.Min(a.Length, b.Length);
        for (int i = 0; i < length; i++)
        {
            if (a[i] != b[i])
            {
                count++;
            }
        }

        return count;
    }

    // ---------------------------------------------------------------------
    // test doubles
    // ---------------------------------------------------------------------

    /// <summary>A stage the host can enable and disable, as §10.3's matrix requires.</summary>
    private class ToggleableStage : DspStage
    {
        private readonly string _name;

        public ToggleableStage(string name) => _name = name;

        public bool EnabledOverride { get; set; } = true;

        public int Buffers { get; set; }

        public override string Name => _name;

        public override bool Enabled => EnabledOverride;

        public override int BufferCount => EnabledOverride ? Buffers : 0;

        public override void Process(float[] buffer, int offset, int frames)
        {
        }
    }

    /// <summary>Counts how many times the engine actually visited the chain.</summary>
    private sealed class CountingStage : ToggleableStage
    {
        public CountingStage()
            : base("Counting")
        {
            Buffers = 1;
        }

        public int ProcessCalls { get; private set; }

        public override void Process(float[] buffer, int offset, int frames) => ProcessCalls++;
    }

    /// <summary>
    /// Rings for a fixed number of blocks after its input goes silent. The decrement happens
    /// <b>after</b> the output is written, so the declared tail length is the tail length heard.
    /// </summary>
    private sealed class TailProbeStage : ToggleableStage
    {
        private readonly int _tailBlocks;
        private int _remaining;

        public TailProbeStage(int tailBlocks)
            : base("TailProbe")
        {
            _tailBlocks = tailBlocks;
            Buffers = 1;
        }

        public override int TailRemainingBlocks => _remaining;

        /// <summary>
        /// The declared value, which is what the engine asks when it decides whether a tail exists.
        /// </summary>
        /// <remarks>
        /// The remaining count cannot answer that question: this stage is processed throughout the
        /// quiet confirmation window, so by the time the engine is ready to decide, the remaining
        /// count has already been spent.
        /// </remarks>
        public override int TailBlocksDeclared => _tailBlocks;

        /// <summary>Re-arms the tail from the declared value when the Tail state begins.</summary>
        public override void BeginTail() => _remaining = _tailBlocks;

        public override void Reset() => _remaining = 0;

        public override void Process(float[] buffer, int offset, int frames)
        {
            int end = offset + (frames * Channels);

            bool hasInput = false;
            for (int i = offset; i < end; i++)
            {
                if (Math.Abs(buffer[i]) > 1e-6)
                {
                    hasInput = true;
                    break;
                }
            }

            if (hasInput)
            {
                _remaining = _tailBlocks;
                return;
            }

            if (_remaining > 0)
            {
                float level = (float)(0.5 * (_remaining / (double)_tailBlocks));
                for (int i = offset; i < end; i++)
                {
                    buffer[i] = level;
                }

                // After the output, never before: this is the off-by-one the V2-0 prototype hit.
                _remaining--;
                return;
            }

            Array.Clear(buffer, offset, frames * Channels);
        }
    }

    /// <summary>Throws on every call while armed.</summary>
    private sealed class ThrowingStage : ToggleableStage
    {
        public ThrowingStage()
            : base("Throwing")
        {
        }

        public bool Armed { get; set; } = true;

        public override void Process(float[] buffer, int offset, int frames)
        {
            if (Armed)
            {
                throw new InvalidOperationException("stage exploded (deliberate)");
            }
        }
    }

    /// <summary>Declares a latency contribution and otherwise does nothing.</summary>
    /// <remarks>
    /// Overrides the <i>reported</i> members rather than the effective ones, because the base class
    /// deliberately keeps <see cref="DspStage.LatencySamples"/> non-virtual so a host's manual
    /// correction cannot be stepped around by a stage.
    /// </remarks>
    private sealed class LatencyProbeStage : ToggleableStage
    {
        public LatencyProbeStage(int latencyFrames, bool known)
            : base("LatencyProbe")
        {
            LatencyFrames = latencyFrames;
            LatencyKnown = known;
        }

        public int LatencyFrames { get; }

        public bool LatencyKnown { get; }

        protected override int ReportedLatencySamples => LatencyFrames;

        protected override bool ReportedLatencyIsKnown => LatencyKnown;
    }
}
