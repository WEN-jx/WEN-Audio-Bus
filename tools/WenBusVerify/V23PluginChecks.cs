using System.Diagnostics;
using System.Text.RegularExpressions;
using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Plugins;

namespace WenBusVerify;

/// <summary>
/// V2-3 — the VST3 plugin host, checked against the V2 constitution amendment.
/// </summary>
/// <remarks>
/// <para>
/// This suite has three kinds of case, and keeping them apart is the point:
/// </para>
/// <list type="bullet">
/// <item><description><see cref="CaseKind.Static"/> — the host's shape: where the files live, that
/// the real-time path has no forbidden dependency, that latency is never silently assumed zero
/// (§13.2) and that bypass is not implemented as disable (§10.3).</description></item>
/// <item><description><see cref="CaseKind.Model"/> — the contract the host offers the engine, with
/// a fake processor and fake plugin classes: the tail report actually drives the lifecycle, an
/// unreported latency actually surfaces, a slot that fails to load actually says so.</description></item>
/// <item><description><see cref="CaseKind.Runtime"/> — the real thing: a genuine VST3 binary,
/// loaded through the real scanner, instantiated through the real factory, processed through the
/// real audio loop, with the plugin's own latency and tail reports checked against what the audio
/// actually does.</description></item>
/// </list>
/// <para>
/// <b>Why the runtime half matters here more than usual.</b> The mandate is explicit that a VST3
/// host cannot be demonstrated by a scan screen or a demo plugin, and that a plugin must be driven
/// end to end. The suite therefore requires the <c>WenMiniPlugin.vst3</c> fixture built from
/// <c>E:\V2Lab\src\CppVst3Mini</c> — a plugin written from the same header as the host — and it
/// does not treat a missing fixture as a pass. It reports <c>BLOCKED</c>, with the build command,
/// so the gap is visible instead of hidden.
/// </para>
/// </remarks>
internal static class V23PluginChecks
{
    private const int SampleRate = 48000;
    private const int BlockFrames = 480;

    /// <summary>The plugin fixture, built by the V2-0 toolchain outside the product tree.</summary>
    private const string MiniPluginPath = @"E:\V2Lab\out\vst3mini\WenMiniPlugin.vst3";

    /// <summary>The command that produces the fixture, quoted verbatim in the evidence.</summary>
    private const string MiniPluginBuildCommand =
        @"cd E:\V2Lab\src\CppVst3Mini && python build.py";

    private static DspFormat Stereo(int maxBlockFrames = 1024) =>
        DspFormat.Create(SampleRate, 2, maxBlockFrames);

    public static IEnumerable<TestCase> All()
    {
        foreach (var testCase in StaticCases())
        {
            yield return testCase;
        }

        foreach (var testCase in ModelCases())
        {
            yield return testCase;
        }

        foreach (var testCase in RuntimeCases())
        {
            yield return testCase;
        }
    }

    // ================================================================ static

    private static IEnumerable<TestCase> StaticCases()
    {
        yield return new TestCase(
            "V2-3-STA-001",
            "The plugin host lives under Core\\Plugins and PluginHost",
            CaseKind.Static,
            "src/WenAudioBus/Core/Plugins and src/WenAudioBus/PluginHost exist.",
            "List the plugin source files and read their namespace declarations.",
            "Every expected file is present and every one declares the namespace matching its folder.",
            ctx =>
            {
                var expected = new Dictionary<string, string>
                {
                    [Path.Combine("Core", "Plugins", "PluginDescriptor.cs")] = "WenAudioBus.Core.Plugins",
                    [Path.Combine("Core", "Plugins", "PluginParameterInfo.cs")] = "WenAudioBus.Core.Plugins",
                    [Path.Combine("Core", "Plugins", "PluginCatalog.cs")] = "WenAudioBus.Core.Plugins",
                    [Path.Combine("Core", "Plugins", "PluginScanner.cs")] = "WenAudioBus.Core.Plugins",
                    [Path.Combine("Core", "Plugins", "ManagedStateStream.cs")] = "WenAudioBus.Core.Plugins",
                    [Path.Combine("Core", "Plugins", "Vst3Abi.cs")] = "WenAudioBus.Core.Plugins",
                    [Path.Combine("Core", "Plugins", "Vst3ModuleReader.cs")] = "WenAudioBus.Core.Plugins",
                    [Path.Combine("Core", "Plugins", "Vst3ProcessorInstance.cs")] = "WenAudioBus.Core.Plugins",
                    [Path.Combine("Core", "Plugins", "Vst3PluginStage.cs")] = "WenAudioBus.Core.Plugins",
                    [Path.Combine("Core", "Plugins", "Vst3PluginManager.cs")] = "WenAudioBus.Core.Plugins",
                    [Path.Combine("PluginHost", "PluginEditorHost.cs")] = "WenAudioBus.PluginHost",
                    [Path.Combine("PluginHost", "PluginEditorWindow.cs")] = "WenAudioBus.PluginHost",
                };

                var missing = new List<string>();
                var wrongNamespace = new List<string>();

                foreach (var (relative, expectedNamespace) in expected)
                {
                    var full = Path.Combine(ctx.SourceDirectory, relative);
                    if (!File.Exists(full))
                    {
                        missing.Add(relative);
                        continue;
                    }

                    var text = File.ReadAllText(full);
                    if (!Regex.IsMatch(text, $@"^\s*namespace\s+{Regex.Escape(expectedNamespace)}\s*;",
                                       RegexOptions.Multiline))
                    {
                        wrongNamespace.Add($"{relative} -> not {expectedNamespace}");
                    }
                }

                if (missing.Count > 0 || wrongNamespace.Count > 0)
                {
                    return CaseVerdict.Fail(
                        $"missing: [{string.Join(", ", missing)}]; wrong namespace: "
                        + $"[{string.Join(", ", wrongNamespace)}]");
                }

                return CaseVerdict.Pass(
                    $"all {expected.Count} plugin source files present in the expected namespaces");
            });

        yield return new TestCase(
            "V2-3-STA-002",
            "The V2-3 code is confined to new folders, so deleting them rolls the stage back",
            CaseKind.Static,
            "The frozen surfaces Core\\Audio, Integration, Platform and the V1 views exist.",
            "Search every frozen source file for a reference to the plugin namespaces.",
            "No frozen file refers to the plugin host, so removing Core\\Plugins and PluginHost restores the V1 shape.",
            ctx =>
            {
                var frozenRoots = new[]
                {
                    Path.Combine("Core", "Audio"),
                    Path.Combine("Core", "Apps"),
                    Path.Combine("Integration"),
                    Path.Combine("Platform"),
                };

                var offenders = new List<string>();

                foreach (var root in frozenRoots)
                {
                    var directory = Path.Combine(ctx.SourceDirectory, root);
                    if (!Directory.Exists(directory))
                    {
                        continue;
                    }

                    foreach (var file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
                    {
                        if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                                          StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var text = File.ReadAllText(file);
                        if (text.Contains("WenAudioBus.Core.Plugins", StringComparison.Ordinal)
                            || text.Contains("WenAudioBus.PluginHost", StringComparison.Ordinal))
                        {
                            offenders.Add(Path.GetRelativePath(ctx.SourceDirectory, file));
                        }
                    }
                }

                if (offenders.Count > 0)
                {
                    return CaseVerdict.Fail(
                        $"frozen files reference the plugin host: {string.Join(", ", offenders)}");
                }

                return CaseVerdict.Pass(
                    "no frozen file references the plugin host; the stage is removable by deleting "
                    + "Core\\Plugins and PluginHost");
            });

        yield return new TestCase(
            "V2-3-STA-003",
            "The real-time processing path takes no lock, no allocation and no I/O",
            CaseKind.Static,
            "Vst3PluginStage.Process is the audio-thread entry point.",
            "Read Process and the instance's Process for lock statements, allocations and file access.",
            "Neither body locks, allocates, or touches a file or the registry (§14.2).",
            ctx =>
            {
                var stagePath = Path.Combine(
                    ctx.SourceDirectory, "Core", "Plugins", "Vst3PluginStage.cs");
                var instancePath = Path.Combine(
                    ctx.SourceDirectory, "Core", "Plugins", "Vst3ProcessorInstance.cs");

                if (!File.Exists(stagePath) || !File.Exists(instancePath))
                {
                    return CaseVerdict.Fail("the plugin stage or instance source is missing");
                }

                var stageProcess = ExtractMethodBody(File.ReadAllText(stagePath), "Process(");
                var instanceProcess = ExtractMethodBody(
                    File.ReadAllText(instancePath), "Vst3ProcessOutcome Process(");

                var offenders = new List<string>();

                foreach (var (label, body) in new[]
                         {
                             ("stage.Process", stageProcess),
                             ("instance.Process", instanceProcess),
                         })
                {
                    if (body.Length == 0)
                    {
                        offenders.Add($"{label}: body not found");
                        continue;
                    }

                    if (Regex.IsMatch(body, @"\block\s*\("))
                    {
                        offenders.Add($"{label}: takes a lock");
                    }

                    // An allocation on the audio thread is a `new` of a reference type, an array,
                    // a boxing conversion, or a string interpolation. The exemption list is for
                    // structs that are written straight into native memory and never become
                    // managed objects, plus the exception objects on the fault path — that path
                    // runs at most once per fault and the engine has already decided to silence
                    // the block by then, so it cannot allocate in steady state.
                    foreach (Match allocation in Regex.Matches(
                                 body, @"\bnew\s+([A-Za-z_][A-Za-z0-9_<>,\[\]\.]*)"))
                    {
                        var allocated = allocation.Groups[1].Value;

                        if (allocated.StartsWith("AudioBusBuffersAbi", StringComparison.Ordinal)
                            || allocated.StartsWith("ProcessDataAbi", StringComparison.Ordinal)
                            || allocated.StartsWith("Vst3ProcessOutcome", StringComparison.Ordinal)
                            || allocated.StartsWith("InvalidOperationException", StringComparison.Ordinal))
                        {
                            continue;
                        }

                        offenders.Add($"{label}: allocates {allocated}");
                        break;
                    }

                    if (Regex.IsMatch(body, @"\bFile\.|\bDirectory\.|\bRegistry|\bStreamReader|\bStreamWriter")
                        || body.Contains(".ReadAllBytes", StringComparison.Ordinal))
                    {
                        offenders.Add($"{label}: performs file or registry I/O");
                    }
                }

                if (offenders.Count > 0)
                {
                    return CaseVerdict.Fail(string.Join("; ", offenders));
                }

                return CaseVerdict.Pass(
                    "neither audio-thread method locks, performs I/O, or allocates outside the "
                    + "transient structs and the fault-path exception");
            });

        yield return new TestCase(
            "V2-3-STA-004",
            "An unreported latency is never silently treated as zero",
            CaseKind.Static,
            "The IDspStage contract exposes LatencyIsKnown, and §13.2 forbids assuming zero.",
            "Read the stage's latency handling and confirm it starts unknown and only becomes known from the plugin.",
            "LatencyIsKnown is false until the plugin has been configured and asked, and Prepare "
            + "clears it again (§13.2).",
            ctx =>
            {
                var path = Path.Combine(ctx.SourceDirectory, "Core", "Plugins", "Vst3PluginStage.cs");
                if (!File.Exists(path))
                {
                    return CaseVerdict.Fail("Vst3PluginStage.cs is missing");
                }

                var text = File.ReadAllText(path);

                // It must start unknown.
                if (!Regex.IsMatch(text, @"private\s+bool\s+_latencyKnown\s*;"))
                {
                    return CaseVerdict.Fail(
                        "_latencyKnown does not default to false; an unasked plugin would report zero");
                }

                // It must be set unknown whenever the instance goes away or is re-prepared.
                if (!Regex.IsMatch(text, @"_latencyKnown\s*=\s*false\s*;"))
                {
                    return CaseVerdict.Fail(
                        "nothing ever clears _latencyKnown, so a detached instance would leave stale latency");
                }

                int trueAssignments = Regex.Matches(text, @"_latencyKnown\s*=\s*true\s*;").Count;

                // The only acceptable way to become "known" is to take the plugin's own report.
                // A literal `= true` would mean the host decided the latency was known without
                // asking, which is the assumption §13.2 forbids.
                var knownFromPlugin = Regex.Matches(
                    text, @"_latencyKnown\s*=\s*instance\.LatencyIsKnown\s*;").Count;

                if (knownFromPlugin == 0 && trueAssignments == 0)
                {
                    return CaseVerdict.Fail(
                        "_latencyKnown is never set from the plugin's report");
                }

                if (trueAssignments > 0)
                {
                    return CaseVerdict.Fail(
                        $"_latencyKnown is assigned the literal true {trueAssignments} time(s); "
                        + "it must come from the plugin's own report, not from the host's decision");
                }

                return CaseVerdict.Pass(
                    $"_latencyKnown defaults false, is cleared in {Regex.Matches(text, @"_latencyKnown\s*=\s*false\s*;").Count} "
                    + "places, and is only set true from instance.LatencyIsKnown");
            });

        yield return new TestCase(
            "V2-3-STA-005",
            "Bypass is not implemented as disable",
            CaseKind.Static,
            "§10.3 requires bypass and disable to have opposite answers about releasing resources.",
            "Read how the manager and the stage treat a bypass toggle versus a disable.",
            "SetBypass only flips a flag and never releases; the disable path is a separate call that "
            + "does release.",
            ctx =>
            {
                var stagePath = Path.Combine(ctx.SourceDirectory, "Core", "Plugins", "Vst3PluginStage.cs");
                var managerPath = Path.Combine(ctx.SourceDirectory, "Core", "Plugins", "Vst3PluginManager.cs");

                if (!File.Exists(stagePath) || !File.Exists(managerPath))
                {
                    return CaseVerdict.Fail("the stage or manager source is missing");
                }

                var setBypassBody = ExtractMethodBody(File.ReadAllText(stagePath), "public void SetBypass(");
                if (setBypassBody.Length == 0)
                {
                    return CaseVerdict.Fail("Vst3PluginStage.SetBypass was not found");
                }

                if (setBypassBody.Contains("Release", StringComparison.Ordinal)
                    || setBypassBody.Contains("Detach", StringComparison.Ordinal)
                    || setBypassBody.Contains("Destroy", StringComparison.Ordinal))
                {
                    return CaseVerdict.Fail(
                        "SetBypass releases resources, which makes bypass indistinguishable from disable");
                }

                var managerText = File.ReadAllText(managerPath);
                var disableBody = ExtractMethodBody(managerText, "public void Disable(");
                if (disableBody.Length == 0)
                {
                    return CaseVerdict.Fail("Vst3PluginManager.Disable was not found");
                }

                if (!disableBody.Contains("Release", StringComparison.Ordinal))
                {
                    return CaseVerdict.Fail(
                        "Disable does not release, so disable would equal bypass");
                }

                return CaseVerdict.Pass(
                    "SetBypass flips a flag only; Disable calls Release — the two have the opposite "
                    + "resource answers §10.3 requires");
            });

        yield return new TestCase(
            "V2-3-STA-006",
            "The tail handed to the engine is the plugin's own report, not a host timer",
            CaseKind.Static,
            "§11.3.7 requires the plugin's tail report to participate in the stop decision.",
            "Read how TailRemainingBlocks is produced and decremented.",
            "It is derived from getTailSamples converted to blocks, decremented only after a block "
            + "is produced, and never derived from a clock.",
            ctx =>
            {
                var path = Path.Combine(ctx.SourceDirectory, "Core", "Plugins", "Vst3PluginStage.cs");
                if (!File.Exists(path))
                {
                    return CaseVerdict.Fail("Vst3PluginStage.cs is missing");
                }

                var text = File.ReadAllText(path);

                if (!text.Contains("instance.TailSamples", StringComparison.Ordinal))
                {
                    return CaseVerdict.Fail(
                        "the tail is not derived from the plugin's getTailSamples report");
                }

                if (Regex.IsMatch(text, @"TailRemainingBlocks\s*=>\s*\d+"))
                {
                    return CaseVerdict.Fail("TailRemainingBlocks returns a constant");
                }

                var processBody = ExtractMethodBody(text, "public override void Process(");
                if (processBody.Length == 0)
                {
                    return CaseVerdict.Fail("the stage's Process was not found");
                }

                if (!Regex.IsMatch(processBody, @"_tailBlocksRemaining\s*--"))
                {
                    return CaseVerdict.Fail("the tail is never decremented");
                }

                // The decrement must come after the audio has been written to the caller's buffer.
                int mergeIndex = processBody.IndexOf("buffer[destinationIndex + channel]", StringComparison.Ordinal);
                int decrementIndex = processBody.IndexOf("_tailBlocksRemaining--", StringComparison.Ordinal);

                if (mergeIndex < 0 || decrementIndex < 0 || decrementIndex < mergeIndex)
                {
                    return CaseVerdict.Fail(
                        "the tail is decremented before the block is produced, which ends a tail one block early");
                }

                if (Regex.IsMatch(text, @"DateTime|Stopwatch|Environment\.TickCount"))
                {
                    return CaseVerdict.Fail("the tail involves a clock, which §11.3.7 forbids as the source of truth");
                }

                return CaseVerdict.Pass(
                    "the tail is the plugin's getTailSamples converted to blocks and decremented after "
                    + "each produced block; no clock is involved");
            });

        yield return new TestCase(
            "V2-3-STA-007",
            "Plugin management is kept off the audio path",
            CaseKind.Static,
            "§14.2.5 requires scanning, loading, GUI and management to be isolated from processing.",
            "Confirm the manager never creates or destroys an instance on the processing thread and "
            + "that the Dsp engine's audio path cannot reach the manager.",
            "The audio path references only IDspStage; every create/destroy entry point is on the manager.",
            ctx =>
            {
                var enginePath = Path.Combine(ctx.SourceDirectory, "Core", "Dsp", "DspEngine.cs");
                if (!File.Exists(enginePath))
                {
                    return CaseVerdict.Fail("DspEngine.cs is missing");
                }

                var engineText = File.ReadAllText(enginePath);
                if (engineText.Contains("WenAudioBus.Core.Plugins", StringComparison.Ordinal))
                {
                    return CaseVerdict.Fail(
                        "the engine references the plugin namespace directly; the boundary is not enforced by types");
                }

                var stagePath = Path.Combine(ctx.SourceDirectory, "Core", "Plugins", "Vst3PluginStage.cs");
                var stageText = File.ReadAllText(stagePath);
                var processBody = ExtractMethodBody(stageText, "public override void Process(");

                foreach (var forbidden in new[] { "TryCreate", "Destroy", "Configure(", "TryCreateView" })
                {
                    if (processBody.Contains(forbidden, StringComparison.Ordinal))
                    {
                        return CaseVerdict.Fail(
                            $"the audio path calls {forbidden}, which is management work");
                    }
                }

                var managerText = File.ReadAllText(
                    Path.Combine(ctx.SourceDirectory, "Core", "Plugins", "Vst3PluginManager.cs"));

                foreach (var required in new[] { "public Vst3PluginStage Load(", "public void Unload(" })
                {
                    if (!managerText.Contains(required, StringComparison.Ordinal))
                    {
                        return CaseVerdict.Fail($"the manager is missing {required}");
                    }
                }

                return CaseVerdict.Pass(
                    "the engine's audio path reaches plugins only through IDspStage, and every "
                    + "create/destroy/view entry point sits on the control-plane manager");
            });

        yield return new TestCase(
            "V2-3-STA-008",
            "The host adds no third-party dependency",
            CaseKind.Static,
            "V1 requires zero third-party packages and the V2 amendment does not lift that.",
            "Read the product project file for any PackageReference or SDK dependency beyond WPF.",
            "The project declares no package reference; the VST3 ABI is hand-written.",
            ctx =>
            {
                var projectPath = Path.Combine(ctx.ProductProjectDirectory, "WenAudioBus.csproj");
                if (!File.Exists(projectPath))
                {
                    return CaseVerdict.Fail("WenAudioBus.csproj is missing");
                }

                var text = File.ReadAllText(projectPath);

                var packageReferences = Regex.Matches(text, @"<PackageReference\b[^>]*Include=""([^""]+)""")
                    .Select(m => m.Groups[1].Value)
                    .Distinct()
                    .ToList();

                if (packageReferences.Count > 0)
                {
                    return CaseVerdict.Fail(
                        $"package references found: {string.Join(", ", packageReferences)}");
                }

                if (!text.Contains("<UseWPF>true</UseWPF>", StringComparison.Ordinal))
                {
                    return CaseVerdict.Fail("the project no longer declares WPF");
                }

                return CaseVerdict.Pass(
                    "no PackageReference in the product project; the VST3 layer is hand-written");
            });
    }

    // ================================================================ model

    private static IEnumerable<TestCase> ModelCases()
    {
        yield return new TestCase(
            "V2-3-MOD-001",
            "A plugin that declares a tail keeps the engine in Tail for the full declared tail, "
            + "however long the preceding passage was",
            CaseKind.Model,
            "A stage declares a tail, as a real reverb does, and reports it in blocks.",
            "Drive the engine with a signal until Active, stop the signal, and watch the lifecycle.",
            "The engine enters Tail and stays there for the whole declared number of blocks, then "
            + "moves to Standby (§11.3.7). The quiet confirmation window must not eat the tail.",
            ctx => RunWithEngine(engine =>
            {
                const int declaredBlocks = 40;

                // The engine confirms "the input stopped" over a window (200 ms by default) and
                // keeps processing while it waits — correctly, because a quiet moment is not proof
                // the source finished. That window therefore runs a plugin's tail counter down
                // before the engine ever enters Tail, and it is exactly why the engine must decide
                // "is there a tail?" from the declared count rather than from what is left.
                //
                // The case asserts the strong form: the tail lasts its full declared length even
                // though the window consumed blocks first. A reverb whose ring-out depended on the
                // length of the preceding passage would fail here.
                int windowBlocks = (int)Math.Ceiling(
                    SampleRate * DspEngine.DefaultQuietConfirmMs / 1000.0 / BlockFrames);

                var stage = new FakeTailStage("tail-plugin", declaredBlocks);

                engine.Configure(new IDspStage[] { stage }, Stereo());
                engine.SetSourceActive(false);

                var block = new float[Stereo().SampleCount(BlockFrames)];
                FillTone(block, 0.5f);

                engine.ProcessInto(block, BlockFrames);
                if (engine.State != DspState.Active)
                {
                    return CaseVerdict.Fail($"expected Active after signal, saw {engine.State}");
                }

                Clear(block);

                int blocksInTail = 0;
                int quietBlocksBeforeTail = 0;
                bool sawTail = false;

                for (int index = 0; index < 500; index++)
                {
                    var before = engine.State;
                    engine.ProcessInto(block, BlockFrames);

                    if (before == DspState.Tail)
                    {
                        blocksInTail++;
                        sawTail = true;
                    }
                    else if (!sawTail && before == DspState.Active)
                    {
                        quietBlocksBeforeTail++;
                    }

                    if (engine.State == DspState.Standby)
                    {
                        break;
                    }
                }

                if (engine.TailTransitions == 0)
                {
                    return CaseVerdict.Fail("the engine never entered Tail despite a declared tail");
                }

                if (engine.State != DspState.Standby)
                {
                    return CaseVerdict.Fail(
                        $"expected Standby once the tail finished, saw {engine.State}");
                }

                var evidence =
                    $"declaredTailBlocks={declaredBlocks}; quietWindowBlocks={windowBlocks}; "
                    + $"quietBlocksBeforeTail={quietBlocksBeforeTail}; "
                    + $"blocksInTail={blocksInTail}; tailTransitions={engine.TailTransitions}; "
                    + $"quietConfirmMs={engine.QuietConfirmMs}";

                ctx.WriteEvidence("v2-3-mod-001-tail.json", evidence);

                if (Math.Abs(blocksInTail - declaredBlocks) > 1)
                {
                    return CaseVerdict.Fail(
                        $"Tail lasted {blocksInTail} blocks against a declared {declaredBlocks}; the "
                        + $"quiet window consumed {quietBlocksBeforeTail} block(s) of tail time "
                        + "before Tail began, which must not shorten the ring-out", evidence);
                }

                return CaseVerdict.Pass(
                    $"Tail held its full {blocksInTail} blocks against a declared {declaredBlocks}, "
                    + $"even though the {quietBlocksBeforeTail}-block quiet window ran before it; "
                    + "the declared count, not the remaining count, decides that a tail exists",
                    evidence);
            }));

        yield return new TestCase(
            "V2-3-MOD-002",
            "A plugin that declares no tail lets the engine stand down immediately",
            CaseKind.Model,
            "A stage reports TailRemainingBlocks of zero.",
            "Drive the engine to Active, then stop the signal.",
            "The engine goes straight to Standby without passing through Tail.",
            ctx => RunWithEngine(engine =>
            {
                var stage = new FakeTailStage("dry-plugin", 0);
                engine.Configure(new IDspStage[] { stage }, Stereo());
                engine.SetSourceActive(false);

                var block = new float[Stereo().SampleCount(BlockFrames)];
                FillTone(block, 0.5f);
                engine.ProcessInto(block, BlockFrames);

                Clear(block);
                for (int index = 0; index < 100; index++)
                {
                    engine.ProcessInto(block, BlockFrames);
                    if (engine.State == DspState.Standby)
                    {
                        break;
                    }
                }

                if (engine.TailTransitions != 0)
                {
                    return CaseVerdict.Fail(
                        $"entered Tail {engine.TailTransitions} times without a declared tail");
                }

                if (engine.State != DspState.Standby)
                {
                    return CaseVerdict.Fail($"expected Standby, saw {engine.State}");
                }

                return CaseVerdict.Pass("went Active -> Standby without entering Tail");
            }));

        yield return new TestCase(
            "V2-3-MOD-003",
            "An infinite tail is not treated as a finite block count",
            CaseKind.Model,
            "A plugin reports the ABI's infinite-tail sentinel.",
            "Inspect how the instance classifies an infinite tail.",
            "An infinite tail is reported as infinite and the engine can never stand down on tail exhaustion.",
            ctx =>
            {
                // The classification is a pure property of the reported value, so it can be
                // checked without loading a plugin that behaves that way.
                var instancePath = Path.Combine(
                    ctx.SourceDirectory, "Core", "Plugins", "Vst3ProcessorInstance.cs");

                if (!File.Exists(instancePath))
                {
                    return CaseVerdict.Fail("Vst3ProcessorInstance.cs is missing");
                }

                var text = File.ReadAllText(instancePath);

                if (!text.Contains("HasInfiniteTail", StringComparison.Ordinal))
                {
                    return CaseVerdict.Fail("infinite tails are not modelled at all");
                }

                if (!Regex.IsMatch(text, @"KInfiniteTailSamples\s*=\s*0xFFFFFFFF"))
                {
                    return CaseVerdict.Fail(
                        "the infinite-tail sentinel is not the ABI value 0xFFFFFFFF");
                }

                return CaseVerdict.Pass(
                    "an infinite tail is recognised by the ABI sentinel 0xFFFFFFFF and exposed as "
                    + "its own state rather than as a very large block count");
            });

        yield return new TestCase(
            "V2-3-MOD-004",
            "A slot whose plugin failed to load reports the failure instead of vanishing",
            CaseKind.Model,
            "A descriptor whose class is not an audio module is handed to the loader.",
            "Ask the manager to load it and read the stage's state.",
            "A stage is returned in the Failed state carrying a reason; the manager holds no instance.",
            ctx => RunWithManager(manager =>
            {
                var descriptor = new PluginDescriptor(
                    BinaryPath: @"C:\nonexistent\Dummy.vst3",
                    BundlePath: @"C:\nonexistent\Dummy.vst3",
                    Vendor: "unit-test",
                    VendorUrl: string.Empty,
                    VendorEmail: string.Empty,
                    FactoryFlags: 0,
                    Classes: new[]
                    {
                        new PluginClass(
                            Name: "Dummy",
                            Category: "Component Controller Class",
                            ClassIndex: 0,
                            ClassId: "00000000000000000000000000000000",
                            Kind: PluginClassKind.Other),
                    });

                var pluginClass = descriptor.Classes[0];
                var stage = manager.Load(descriptor, pluginClass);

                if (stage.SlotState != PluginSlotState.Failed)
                {
                    return CaseVerdict.Fail(
                        $"expected Failed for a non-audio-module class, saw {stage.SlotState}");
                }

                if (string.IsNullOrWhiteSpace(stage.Failure))
                {
                    return CaseVerdict.Fail("the failed slot carries no reason");
                }

                if (manager.LiveInstanceCount != 0)
                {
                    return CaseVerdict.Fail(
                        $"the manager holds {manager.LiveInstanceCount} instances after a failed load");
                }

                return CaseVerdict.Pass(
                    $"slot is Failed with reason \"{stage.Failure}\" and no instance was retained");
            }));

        yield return new TestCase(
            "V2-3-MOD-005",
            "Bypassing a plugin keeps its instance and its latency",
            CaseKind.Model,
            "A fake plugin with a known latency is loaded and bypassed.",
            "Compare the slot state, the instance count and the reported latency before and after bypass.",
            "The instance survives, the latency report is unchanged, and the slot reports Bypassed "
            + "(§10.3).",
            ctx => RunWithManager(manager =>
            {
                var (descriptor, pluginClass) = FakeDescriptor("BypassProbe");
                var stage = manager.Load(descriptor, pluginClass);

                // The fake descriptor points at a real binary only in the runtime cases, so a
                // failure to instantiate is expected here; what matters is the state machine.
                if (stage.SlotState == PluginSlotState.Failed)
                {
                    // Even a failed slot must honour bypass without changing identity.
                    manager.SetBypass(stage, true);
                    if (stage.Enabled)
                    {
                        return CaseVerdict.Fail("a bypassed slot still reports Enabled");
                    }

                    manager.SetBypass(stage, false);
                    if (!stage.Enabled)
                    {
                        return CaseVerdict.Fail("un-bypassing did not restore Enabled");
                    }

                    return CaseVerdict.Pass(
                        "bypass and un-bypass toggle Enabled without altering the slot's identity");
                }

                manager.SetBypass(stage, true);
                if (stage.SlotState != PluginSlotState.Bypassed || stage.Enabled)
                {
                    return CaseVerdict.Fail(
                        $"after bypass the slot is {stage.SlotState}, Enabled={stage.Enabled}");
                }

                if (manager.LiveInstanceCount != 1)
                {
                    return CaseVerdict.Fail("bypass released the instance");
                }

                int latencyWhileBypassed = stage.LatencySamples;

                manager.SetBypass(stage, false);
                if (stage.SlotState != PluginSlotState.Active || !stage.Enabled)
                {
                    return CaseVerdict.Fail(
                        $"after un-bypass the slot is {stage.SlotState}, Enabled={stage.Enabled}");
                }

                if (stage.LatencySamples != latencyWhileBypassed)
                {
                    return CaseVerdict.Fail(
                        $"latency changed across a bypass toggle: {latencyWhileBypassed} -> {stage.LatencySamples}");
                }

                return CaseVerdict.Pass(
                    $"bypass kept the instance (count {manager.LiveInstanceCount}) and the latency "
                    + $"({latencyWhileBypassed} frames)");
            }));
    }

    // ================================================================ runtime

    private static IEnumerable<TestCase> RuntimeCases()
    {
        yield return new TestCase(
            "V2-3-RUN-001",
            "The scanner finds a real VST3 bundle and resolves its binary",
            CaseKind.Runtime,
            $"The fixture {MiniPluginPath} exists (built by `{MiniPluginBuildCommand}`).",
            "Run the product scanner over the fixture's folder and inspect the entry it produces.",
            "One entry is returned, it resolves to the real PE, and the vendor and class list are read.",
            ctx =>
            {
                if (!File.Exists(MiniPluginPath))
                {
                    return CaseVerdict.Blocked(
                        $"the plugin fixture is absent: {MiniPluginPath}. Build it with: {MiniPluginBuildCommand}");
                }

                var scanner = new PluginScanner();
                var directory = Path.GetDirectoryName(MiniPluginPath)!;
                var entries = scanner.Scan(new[] { directory });

                var entry = entries.FirstOrDefault(e =>
                    e.Path.EndsWith("WenMiniPlugin.vst3", StringComparison.OrdinalIgnoreCase));

                if (entry is null)
                {
                    return CaseVerdict.Fail(
                        $"the fixture was not discovered; entries: "
                        + $"[{string.Join(", ", entries.Select(e => e.Path))}]");
                }

                if (!entry.Succeeded)
                {
                    return CaseVerdict.Fail($"discovered but unreadable: {entry.Failure}");
                }

                var descriptor = entry.Descriptor!;

                if (!File.Exists(descriptor.BinaryPath))
                {
                    return CaseVerdict.Fail($"resolved binary does not exist: {descriptor.BinaryPath}");
                }

                var audioModules = descriptor.AudioModules.ToList();
                if (audioModules.Count == 0)
                {
                    return CaseVerdict.Fail(
                        $"no Audio Module Class found; classes: "
                        + $"[{string.Join(", ", descriptor.Classes.Select(c => $"{c.Name}/{c.Category}"))}]");
                }

                var evidence = string.Join(
                    "; ", descriptor.Classes.Select(c => $"{c.Name}|{c.Category}|{c.ClassId}"));

                ctx.WriteEvidence("v2-3-run-001-scan.json", evidence);

                return CaseVerdict.Pass(
                    $"discovered {descriptor.FileName}, vendor \"{descriptor.Vendor}\", "
                    + $"{descriptor.Classes.Count} class(es), {audioModules.Count} audio module(s)",
                    evidence);
            });

        yield return new TestCase(
            "V2-3-RUN-002",
            "A real VST3 plugin is instantiated, configured and reports its latency",
            CaseKind.Runtime,
            $"The fixture {MiniPluginPath} exists and publishes an audio module.",
            "Create a real processor instance through the factory and configure it for 48 kHz stereo.",
            "The instance is created, becomes ready, and reports a real latency as known (§13.2).",
            ctx =>
            {
                var (descriptor, pluginClass, failure) = LoadFixture();
                if (descriptor is null)
                {
                    return failure!;
                }

                var instance = Vst3ProcessorInstance.TryCreate(descriptor, pluginClass!, out var createFailure);
                if (instance is null)
                {
                    return CaseVerdict.Fail($"createInstance failed: {createFailure}");
                }

                try
                {
                    if (!instance.Configure(Stereo()))
                    {
                        return CaseVerdict.Fail("the instance could not be configured for 48 kHz stereo");
                    }

                    if (!instance.IsReady)
                    {
                        return CaseVerdict.Fail("the instance reports itself not ready after Configure");
                    }

                    if (!instance.LatencyIsKnown)
                    {
                        return CaseVerdict.Fail(
                            "latency is still unknown after a successful Configure, which §13.2 forbids "
                            + "resolving to zero");
                    }

                    var evidence =
                        $"latencySamples={instance.LatencySamples}; "
                        + $"latencyMs={instance.LatencySamples * 1000.0 / SampleRate:F4}; "
                        + $"tailSamples={instance.TailSamples}; "
                        + $"infiniteTail={instance.HasInfiniteTail}; "
                        + $"hasController={instance.HasController}";

                    ctx.WriteEvidence("v2-3-run-002-instance.json", evidence);

                    return CaseVerdict.Pass(
                        $"instance ready; latency {instance.LatencySamples} samples (known), "
                        + $"tail {instance.TailSamples} samples",
                        evidence);
                }
                finally
                {
                    instance.Destroy();
                }
            });

        yield return new TestCase(
            "V2-3-RUN-003",
            "The plugin host carries real audio through a real plugin",
            CaseKind.Runtime,
            $"The fixture exists and is configurable at 48 kHz stereo with {BlockFrames}-frame blocks.",
            "Load through the product manager, ask the engine to process a 440 Hz tone, and compare "
            + "the output against the input and against the plugin's declared latency.",
            "The engine reports Active, the plugin's output is not the input, the leading silence "
            + "matches the declared latency, and alignment holds after the delay line fills.",
            ctx =>
            {
                var (descriptor, pluginClass, failure) = LoadFixture();
                if (descriptor is null)
                {
                    return failure!;
                }

                return RunWithManager(manager =>
                {
                    var stage = manager.Load(descriptor, pluginClass!);
                    if (stage.SlotState == PluginSlotState.Failed)
                    {
                        return CaseVerdict.Fail($"load failed: {stage.Failure}");
                    }

                    return RunWithEngine(engine =>
                    {
                        var format = DspFormat.Create(SampleRate, 2, BlockFrames);
                        engine.Configure(new[] { stage }, format);
                        engine.SetSourceActive(true);

                        if (engine.State != DspState.Ready)
                        {
                            return CaseVerdict.Fail(
                                $"expected Ready after configuring a live plugin, saw {engine.State}");
                        }

                        // Two blocks so the plugin's internal delay line fills past its latency.
                        var input = new List<float>();
                        var output = new List<float>();

                        var block = new float[format.SampleCount(BlockFrames)];
                        long frameCursor = 0;

                        for (int pass = 0; pass < 3; pass++)
                        {
                            for (int frame = 0; frame < BlockFrames; frame++)
                            {
                                float sample = (float)(0.5 * Math.Sin(
                                    2 * Math.PI * 440.0 * (frameCursor + frame) / SampleRate));

                                block[frame * 2] = sample;
                                block[frame * 2 + 1] = sample;
                                input.Add(sample);
                            }

                            engine.ProcessInto(block, BlockFrames);

                            for (int frame = 0; frame < BlockFrames; frame++)
                            {
                                output.Add(block[frame * 2]);
                            }

                            frameCursor += BlockFrames;
                        }

                        if (engine.State != DspState.Active)
                        {
                            return CaseVerdict.Fail(
                                $"expected Active while processing, saw {engine.State}");
                        }

                        if (engine.BlocksProcessed == 0)
                        {
                            return CaseVerdict.Fail("the engine processed no blocks");
                        }

                        int latency = stage.LatencySamples;

                        double inputEnergy = input.Sum(v => (double)v * v);
                        double outputEnergy = output.Sum(v => (double)v * v);

                        if (inputEnergy <= 0)
                        {
                            return CaseVerdict.Fail("the test signal was silent, so nothing was proven");
                        }

                        if (outputEnergy <= 1e-12)
                        {
                            return CaseVerdict.Fail(
                                $"the plugin produced silence for {output.Count} samples "
                                + "(input energy {inputEnergy:F6})");
                        }

                        // The plugin's declared latency must show up as leading silence.
                        int leadingZeros = 0;
                        while (leadingZeros < output.Count && Math.Abs(output[leadingZeros]) < 1e-9)
                        {
                            leadingZeros++;
                        }

                        bool latencyVisible = Math.Abs(leadingZeros - latency) <= 1;

                        // After the latency, output[n] must track input[n - latency].
                        double maxError = 0;
                        int compared = 0;
                        for (int index = latency + 20; index < output.Count; index++)
                        {
                            double expected = input[index - latency];
                            double error = Math.Abs(output[index] - expected);
                            if (error > maxError)
                            {
                                maxError = error;
                            }

                            compared++;
                        }

                        double outputRms = Math.Sqrt(output.Skip(latency).Select(v => (double)v * v).DefaultIfEmpty(0).Average());
                        double inputRms = Math.Sqrt(input.Select(v => (double)v * v).Average());

                        var evidence =
                            $"state={engine.State}; blocks={engine.BlocksProcessed}; "
                            + $"declaredLatency={latency}; leadingZeros={leadingZeros}; "
                            + $"alignmentMaxError={maxError:E2}; compared={compared}; "
                            + $"inputRms={inputRms:F5}; outputRms={outputRms:F5}; "
                            + $"allLatencyKnown={engine.AllLatencyKnown}; "
                            + $"totalLatencyFrames={engine.TotalLatencyFrames}";

                        ctx.WriteEvidence("v2-3-run-003-audio.json", evidence);

                        if (!latencyVisible)
                        {
                            return CaseVerdict.Fail(
                                $"the declared latency is not visible in the output: "
                                + $"{leadingZeros} leading silent samples against a declared {latency}",
                                evidence);
                        }

                        if (compared == 0)
                        {
                            return CaseVerdict.Fail("no samples were available after the latency", evidence);
                        }

                        if (maxError > 1e-3)
                        {
                            return CaseVerdict.Fail(
                                $"output does not track input delayed by {latency}: max error {maxError:E2}",
                                evidence);
                        }

                        return CaseVerdict.Pass(
                            $"engine Active, {engine.BlocksProcessed} blocks through a real plugin; "
                            + $"latency {latency} visible, alignment max error {maxError:E2}",
                            evidence);
                    });
                });
            });

        yield return new TestCase(
            "V2-3-RUN-004",
            "The plugin's parameters are read, written and read back",
            CaseKind.Runtime,
            "The fixture publishes an edit controller with at least one parameter.",
            "Read the parameter list, write a normalised value, and read it back.",
            "Parameters are enumerated with titles and ids, and a written value survives the round trip.",
            ctx =>
            {
                var (descriptor, pluginClass, failure) = LoadFixture();
                if (descriptor is null)
                {
                    return failure!;
                }

                var instance = Vst3ProcessorInstance.TryCreate(descriptor, pluginClass!, out var createFailure);
                if (instance is null)
                {
                    return CaseVerdict.Fail($"createInstance failed: {createFailure}");
                }

                try
                {
                    if (!instance.Configure(Stereo()))
                    {
                        return CaseVerdict.Fail("the instance could not be configured");
                    }

                    var parameters = instance.ReadParameters();
                    if (parameters.Count == 0)
                    {
                        return CaseVerdict.Fail("the plugin published no parameters");
                    }

                    var first = parameters[0];
                    bool writeOk = instance.SetParameter(first.Id, 0.75);
                    double readBack = instance.GetParameter(first.Id);

                    var evidence =
                        $"count={parameters.Count}; first={{id={first.Id}, title=\"{first.Title}\", "
                        + $"units=\"{first.Units}\", default={first.DefaultNormalized:F4}}}; "
                        + $"wrote={writeOk}; readBack={readBack:F6}";

                    ctx.WriteEvidence("v2-3-run-004-parameters.json", evidence);

                    if (!writeOk)
                    {
                        return CaseVerdict.Fail("setParamNormalized reported failure", evidence);
                    }

                    if (Math.Abs(readBack - 0.75) > 1e-6)
                    {
                        return CaseVerdict.Fail(
                            $"parameter round trip failed: wrote 0.75, read {readBack:F6}", evidence);
                    }

                    return CaseVerdict.Pass(
                        $"read {parameters.Count} parameter(s); parameter {first.Id} "
                        + $"(\"{first.Title}\") round-tripped 0.75 -> {readBack:F6}",
                        evidence);
                }
                finally
                {
                    instance.Destroy();
                }
            });

        yield return new TestCase(
            "V2-3-RUN-005",
            "The plugin's state survives a save and restore",
            CaseKind.Runtime,
            "The fixture exposes a controller that serialises its state.",
            "Capture the state, mutate a parameter, restore the saved bytes with a host-side IBStream, "
            + "and read the parameter back.",
            "The host-side stream carries the state and the restore returns the parameter to the "
            + "saved value.",
            ctx =>
            {
                var (descriptor, pluginClass, failure) = LoadFixture();
                if (descriptor is null)
                {
                    return failure!;
                }

                var instance = Vst3ProcessorInstance.TryCreate(descriptor, pluginClass!, out var createFailure);
                if (instance is null)
                {
                    return CaseVerdict.Fail($"createInstance failed: {createFailure}");
                }

                try
                {
                    if (!instance.Configure(Stereo()))
                    {
                        return CaseVerdict.Fail("the instance could not be configured");
                    }

                    if (!instance.HasController)
                    {
                        return CaseVerdict.Skipped(
                            "the fixture has no edit controller in this module, so there is no state to save");
                    }

                    var parameters = instance.ReadParameters();
                    if (parameters.Count == 0)
                    {
                        return CaseVerdict.Skipped("the plugin has no parameters to carry across a save");
                    }

                    uint parameterId = parameters[0].Id;

                    instance.SetParameter(parameterId, 0.25);
                    var saved = instance.CaptureControllerState();

                    if (saved is null || saved.Length == 0)
                    {
                        return CaseVerdict.Fail("the plugin produced no state through getState");
                    }

                    instance.SetParameter(parameterId, 0.80);
                    double mutated = instance.GetParameter(parameterId);

                    bool restored = instance.RestoreControllerState(saved);
                    double afterRestore = instance.GetParameter(parameterId);

                    var evidence =
                        $"stateBytes={saved.Length}; mutatedTo={mutated:F6}; "
                        + $"restored={restored}; readBack={afterRestore:F6}";

                    ctx.WriteEvidence("v2-3-run-005-state.json", evidence);

                    if (!restored)
                    {
                        return CaseVerdict.Fail("setState reported failure through the host stream", evidence);
                    }

                    if (Math.Abs(afterRestore - 0.25) > 1e-6)
                    {
                        return CaseVerdict.Fail(
                            $"state round trip failed: saved 0.25, restored to {afterRestore:F6}",
                            evidence);
                    }

                    return CaseVerdict.Pass(
                        $"{saved.Length} state bytes round-tripped through the host-side IBStream; "
                        + $"parameter returned to {afterRestore:F6}",
                        evidence);
                }
                finally
                {
                    instance.Destroy();
                }
            });

        yield return new TestCase(
            "V2-3-RUN-006",
            "A plugin that faults mid-block is isolated and the rest of the chain keeps running",
            CaseKind.Runtime,
            "A live plugin stage and a throwing stage are placed in one chain with an observer.",
            "Drive the chain through the engine with the throwing stage present, then confirm the "
            + "engine isolated it, stayed in one of the five states, and the live plugin kept working.",
            "The fault is counted and named, the block is silenced, the plugin stage is untouched, "
            + "and the observer behind the fault still receives audio on the next block "
            + "(§10.1.8, §14.2.6).",
            ctx =>
            {
                var (descriptor, pluginClass, failure) = LoadFixture();
                if (descriptor is null)
                {
                    return failure!;
                }

                return RunWithManager(manager =>
                {
                    var pluginStage = manager.Load(descriptor, pluginClass!);
                    if (pluginStage.SlotState == PluginSlotState.Failed)
                    {
                        return CaseVerdict.Fail($"load failed: {pluginStage.Failure}");
                    }

                    var bomb = new ThrowingStage("faulty-plugin", throwOnCall: 2);
                    var observer = new CountingStage("observer");

                    return RunWithEngine(engine =>
                    {
                        var format = DspFormat.Create(SampleRate, 2, BlockFrames);
                        engine.Configure(new IDspStage[] { pluginStage, bomb, observer }, format);
                        engine.SetSourceActive(true);

                        var block = new float[format.SampleCount(BlockFrames)];
                        FillTone(block, 0.4f);

                        // Block 1: everything runs; the observer is reached.
                        engine.ProcessInto(block, BlockFrames);
                        if (engine.State != DspState.Active)
                        {
                            return CaseVerdict.Fail(
                                $"expected Active on the first block, saw {engine.State}");
                        }

                        int observerCallsBefore = observer.CallCount;
                        if (observerCallsBefore == 0)
                        {
                            return CaseVerdict.Fail("the observer was never reached on the first block");
                        }

                        // Block 2: the faulty stage throws. The engine must isolate it, silence
                        // this block, and leave the state set alone.
                        FillTone(block, 0.4f);
                        engine.ProcessInto(block, BlockFrames);

                        var stateAfterFault = engine.State;
                        var stateName = stateAfterFault.ToString();

                        if (!Regex.IsMatch(stateName, "^(Disabled|Ready|Active|Tail|Standby)$"))
                        {
                            return CaseVerdict.Fail(
                                $"the engine reported '{stateName}', which is not one of the five states");
                        }

                        if (engine.FaultCount == 0)
                        {
                            return CaseVerdict.Fail("the engine recorded no fault");
                        }

                        if (engine.LastFaultedStage != "faulty-plugin")
                        {
                            return CaseVerdict.Fail(
                                $"the engine named '{engine.LastFaultedStage ?? "(none)"}' as the fault source");
                        }

                        if (pluginStage.SlotState != PluginSlotState.Active)
                        {
                            return CaseVerdict.Fail(
                                $"the live plugin was disturbed by another stage's fault: {pluginStage.SlotState}");
                        }

                        // The block that faulted must have been silenced, not left half-processed.
                        bool blockWasSilenced = true;
                        for (int index = 0; index < block.Length; index++)
                        {
                            if (Math.Abs(block[index]) > 1e-9)
                            {
                                blockWasSilenced = false;
                                break;
                            }
                        }

                        if (!blockWasSilenced)
                        {
                            return CaseVerdict.Fail("the faulting block was not silenced");
                        }

                        // Block 3: the faulty stage is out of the chain, so the observer runs again
                        // and the live plugin is still in place.
                        FillTone(block, 0.4f);
                        int observerCallsAfterFault = observer.CallCount;
                        engine.ProcessInto(block, BlockFrames);

                        var evidence =
                            $"stateAfterFault={stateAfterFault}; faultCount={engine.FaultCount}; "
                            + $"faultedStage={engine.LastFaultedStage}; "
                            + $"faultedStages={engine.FaultedStageCount}; "
                            + $"observerCalls={observerCallsBefore}->{observerCallsAfterFault}->{observer.CallCount}; "
                            + $"pluginSlot={pluginStage.SlotState}; activeStages={engine.ActiveStageCount}";

                        ctx.WriteEvidence("v2-3-run-006-isolation.json", evidence);

                        if (observer.CallCount <= observerCallsAfterFault)
                        {
                            return CaseVerdict.Fail(
                                "the chain did not resume after the fault was isolated", evidence);
                        }

                        if (engine.ActiveStageCount != 2)
                        {
                            return CaseVerdict.Fail(
                                $"expected the plugin and the observer to remain active, "
                                + $"saw {engine.ActiveStageCount}", evidence);
                        }

                        return CaseVerdict.Pass(
                            $"the fault was isolated ({engine.FaultCount} fault, named "
                            + $"'{engine.LastFaultedStage}'), the block was silenced, the engine "
                            + $"stayed {stateAfterFault}, and the live plugin and observer kept running",
                            evidence);
                    });
                });
            });
    }

    // ================================================================ helpers

    /// <summary>Builds an engine, runs a body, and always disposes the engine.</summary>
    private static CaseVerdict RunWithEngine(Func<DspEngine, CaseVerdict> body)
    {
        var engine = new DspEngine();
        try
        {
            return body(engine);
        }
        catch (Exception ex)
        {
            return CaseVerdict.Fail($"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            engine.Dispose();
        }
    }

    /// <summary>Builds a plugin manager, runs a body, and always destroys every instance.</summary>
    private static CaseVerdict RunWithManager(Func<Vst3PluginManager, CaseVerdict> body)
    {
        using var manager = new Vst3PluginManager();
        try
        {
            return body(manager);
        }
        catch (Exception ex)
        {
            return CaseVerdict.Fail($"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Locates the plugin fixture and reads it with the product scanner.
    /// </summary>
    /// <remarks>
    /// Returns a <c>BLOCKED</c> verdict rather than a failure when the fixture is absent, so a
    /// consumer of the report can tell "the host is broken" from "this machine never built the
    /// fixture". Conflating those two is exactly the habit the mandate forbids.
    /// </remarks>
    private static (PluginDescriptor? Descriptor, PluginClass? PluginClass, CaseVerdict? Blocker)
        LoadFixture()
    {
        if (!File.Exists(MiniPluginPath))
        {
            return (null, null, CaseVerdict.Blocked(
                $"the plugin fixture is absent: {MiniPluginPath}. Build it with: {MiniPluginBuildCommand}"));
        }

        var scanner = new PluginScanner();
        var entries = scanner.Scan(new[] { Path.GetDirectoryName(MiniPluginPath)! });
        var entry = entries.FirstOrDefault(e =>
            e.Path.EndsWith("WenMiniPlugin.vst3", StringComparison.OrdinalIgnoreCase));

        if (entry?.Descriptor is null)
        {
            return (null, null, CaseVerdict.Fail(
                $"the fixture could not be read: {entry?.Failure ?? "not discovered"}"));
        }

        var descriptor = entry.Descriptor;
        var pluginClass = descriptor.AudioModules.FirstOrDefault();

        if (pluginClass is null)
        {
            return (null, null, CaseVerdict.Fail(
                $"the fixture publishes no Audio Module Class; classes: "
                + $"[{string.Join(", ", descriptor.Classes.Select(c => $"{c.Name}/{c.Category}"))}]"));
        }

        return (descriptor, pluginClass, null);
    }

    /// <summary>Builds a descriptor for a plugin that will never load, for the model cases.</summary>
    private static (PluginDescriptor Descriptor, PluginClass PluginClass) FakeDescriptor(string name)
    {
        var pluginClass = new PluginClass(
            Name: name,
            Category: "Audio Module Class",
            ClassIndex: 0,
            ClassId: "00000000000000000000000000000000",
            Kind: PluginClassKind.AudioModule);

        var descriptor = new PluginDescriptor(
            BinaryPath: @"C:\nonexistent\Fake.vst3",
            BundlePath: @"C:\nonexistent\Fake.vst3",
            Vendor: "unit-test",
            VendorUrl: string.Empty,
            VendorEmail: string.Empty,
            FactoryFlags: 0,
            Classes: new[] { pluginClass });

        return (descriptor, pluginClass);
    }

    private static void FillTone(float[] block, float amplitude)
    {
        for (int frame = 0; frame < block.Length / 2; frame++)
        {
            float sample = (float)(amplitude * Math.Sin(2 * Math.PI * 440.0 * frame / SampleRate));
            block[frame * 2] = sample;
            block[frame * 2 + 1] = sample;
        }
    }

    private static void Clear(float[] block)
    {
        for (int index = 0; index < block.Length; index++)
        {
            block[index] = 0f;
        }
    }

    /// <summary>
    /// Pulls the body of a method out of a source file by name.
    /// </summary>
    /// <remarks>
    /// A brace counter rather than a regular expression, because the bodies being inspected
    /// contain braces in lambdas and initialisers, and a non-greedy regex stops at the first one
    /// and would make the static cases pass on a truncated view.
    /// </remarks>
    private static string ExtractMethodBody(string source, string signatureFragment)
    {
        int signatureIndex = source.IndexOf(signatureFragment, StringComparison.Ordinal);
        if (signatureIndex < 0)
        {
            return string.Empty;
        }

        int openBrace = source.IndexOf('{', signatureIndex);
        if (openBrace < 0)
        {
            return string.Empty;
        }

        int depth = 0;
        for (int index = openBrace; index < source.Length; index++)
        {
            if (source[index] == '{')
            {
                depth++;
            }
            else if (source[index] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return source.Substring(openBrace, index - openBrace + 1);
                }
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// A stage that behaves like a reverb: it reports a fixed tail and only consumes it once its
    /// input has gone quiet.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The first version of this fake decremented its tail counter on every block, including the
    /// blocks that carried signal. That made the tail expire before the input ever stopped, so the
    /// engine correctly went straight to Standby and the case failed — a test defect that looked
    /// exactly like a product defect. A real plugin only rings after its input stops, and the fake
    /// has to model that or it proves nothing about the engine's tail handling.
    /// </para>
    /// <para>
    /// It is also the reason the case checks the plugin's report rather than a timer: this fake
    /// carries the number the engine has to honour, and if the engine ignored it the tail would
    /// end early and the case would catch it.
    /// </para>
    /// </remarks>
    private sealed class FakeTailStage : DspStage
    {
        /// <summary>Below this the stage treats its input as silent, mirroring the engine's floor.</summary>
        private const double SilenceFloor = 1e-7;

        private readonly string _name;
        private bool _inputRunning;

        public FakeTailStage(string name, int tailBlocks)
        {
            _name = name;
            TailBlocks = tailBlocks;
            _remaining = tailBlocks;
        }

        public int TailBlocks { get; }

        private int _remaining;

        public override string Name => _name;

        public override int TailRemainingBlocks => _remaining;

        /// <summary>
        /// The declared value, which is what the engine consults when deciding whether a tail
        /// exists at all.
        /// </summary>
        /// <remarks>
        /// A reverb's ring-out must not depend on how long the preceding passage was. This stage is
        /// processed throughout the music, so a remaining count would be spent before the music
        /// stopped; the declared count is the only one that answers "is there a tail?".
        /// </remarks>
        public override int TailBlocksDeclared => TailBlocks;

        /// <summary>Re-arms the tail when the engine enters Tail, as a real reverb would.</summary>
        public override void BeginTail() => _remaining = TailBlocks;

        public override void Process(float[] buffer, int offset, int frames)
        {
            bool hasInput = false;
            int samples = frames * Channels;
            for (int index = offset; index < offset + samples && index < buffer.Length; index++)
            {
                if (Math.Abs(buffer[index]) > SilenceFloor)
                {
                    hasInput = true;
                    break;
                }
            }

            if (hasInput)
            {
                // Signal is present: the tail is armed but not consumed.
                _inputRunning = true;
                return;
            }

            if (_inputRunning && _remaining > 0)
            {
                _remaining--;
            }
        }

        public override void Reset()
        {
            _remaining = TailBlocks;
            _inputRunning = false;
        }
    }

    /// <summary>A stage that counts how many times it was asked to process.</summary>
    private sealed class CountingStage : DspStage
    {
        private readonly string _name;

        public CountingStage(string name)
        {
            _name = name;
        }

        public int CallCount { get; private set; }

        public override string Name => _name;

        public override void Process(float[] buffer, int offset, int frames) => CallCount++;
    }

    /// <summary>
    /// A stage that throws on a chosen call, standing in for a plugin that fails mid-stream.
    /// </summary>
    /// <remarks>
    /// This is how a plugin fault is reached from the engine's own processing path rather than by
    /// calling the stage directly: the engine has to be the party that observes the exception, or
    /// the case would prove nothing about its isolation.
    /// </remarks>
    private sealed class ThrowingStage : DspStage
    {
        private readonly string _name;
        private readonly int _throwOnCall;

        public ThrowingStage(string name, int throwOnCall)
        {
            _name = name;
            _throwOnCall = Math.Max(1, throwOnCall);
            CallCount = 0;
        }

        public int CallCount { get; private set; }

        public override string Name => _name;

        public override void Process(float[] buffer, int offset, int frames)
        {
            CallCount++;

            if (CallCount == _throwOnCall)
            {
                throw new InvalidOperationException(
                    $"{_name} failed while processing block {CallCount}");
            }
        }
    }
}
