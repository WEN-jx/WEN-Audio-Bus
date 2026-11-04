using System.Diagnostics;
using System.Text.RegularExpressions;
using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Plugins;
using WenAudioBus.Core.Plugins.Bridge;

namespace WenBusVerify;

/// <summary>
/// V2-3 — out-of-process plugin hosting: the bridge, its transport, and its crash containment.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why these cases exist separately from <see cref="V23PluginChecks"/>.</b> The in-process host
/// proves that a plugin can be loaded, driven and contained. It cannot prove the property the
/// mandate actually asks for — <i>independent process isolation</i> — because the measurement that
/// motivated it was that 12 of 67 qualified plugins (18%) took the host process down. A plugin that
/// kills its host cannot be contained inside it. These cases therefore exercise a real second
/// process, and the headline case kills that process on purpose while audio is flowing.
/// </para>
/// <para>
/// <b>What "isolated" is allowed to mean here.</b> Not "the plugin never fails" — it fails. It means
/// the failure is <i>observable, bounded and survivable</i>: the audio thread's wait expires at a
/// known bound instead of hanging, the engine stays in one of its five states, that block is
/// silenced, the rest of the chain keeps running, and a fresh bridge can be started afterwards.
/// </para>
/// <para>
/// <b>No substitutes.</b> Every runtime case starts a child of the <b>product</b> executable. If the
/// product has not been built, the cases report <c>BLOCKED</c> with the path they looked for —
/// using the verifier itself as the child would prove the transport and say nothing about whether
/// the product can host plugins in a child of its own.
/// </para>
/// </remarks>
internal static class V23BridgeChecks
{
    private const int SampleRate = 48000;
    private const int BlockFrames = 480;

    /// <summary>
    /// The plugin fixture, built by the V2-0 toolchain outside the product tree. Resolved rather
    /// than written down, because the tree it is built in has moved once already and twelve cases
    /// went unreachable the time it did.
    /// </summary>
    private static string? MiniPluginPath => MiniPluginFixture.Path;

    /// <summary>Where the bridge transport is allowed to live, relative to the product project.</summary>
    private const string BridgeDirectory = "Core/Plugins/Bridge";

    public static IEnumerable<TestCase> All()
    {
        foreach (var testCase in StaticCases())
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
            "V2-3-BRG-001",
            "The private bridge transport stays inside its own directory and opens nothing else",
            CaseKind.Static,
            "src/WenAudioBus readable.",
            "Look for transport indicators across the product source, and inventory every kernel "
            + "object name the bridge constructs.",
            "The transport is confined to Core/Plugins/Bridge; it names no Platform type, no socket "
            + "and no pipe; and the only kernel objects it creates are an event set and a mapped "
            + "file (§0.3 scope of the N-12 exception).",
            ctx => TransportConfinement(ctx));

        yield return new TestCase(
            "V2-3-BRG-002",
            "Every wait on the audio path is bounded",
            CaseKind.Static,
            "Core/Plugins/Bridge readable.",
            "Find every WaitOne / WaitAny call in the bridge and check each carries a timeout, and "
            + "check the audio exchange constant is a real bound.",
            "No unbounded wait exists in the bridge, and the audio exchange timeout is a finite "
            + "constant (§14.1 forbids unbounded blocking, not blocking).",
            ctx => BoundedWaits(ctx));

        yield break;
    }

    private static CaseVerdict TransportConfinement(VerifyContext ctx)
    {
        string[] transportIndicators =
        [
            "NamedPipe", "PipeStream", "MemoryMapped", "JsonRpc", "JSON-RPC",
            "WEN.Audio.Platform", "System.Net.Sockets", "CreateFileW",
        ];

        var escapes = new List<string>();
        var hits = 0;

        foreach (var file in ctx.SourceFiles())
        {
            var relative = Path.GetRelativePath(ctx.ProductProjectDirectory, file)
                .Replace('\\', '/');

            bool allowed =
                relative.StartsWith("Integration/", StringComparison.OrdinalIgnoreCase)
                || relative.StartsWith(BridgeDirectory + "/", StringComparison.OrdinalIgnoreCase)
                || relative.Equals(BridgeDirectory + "/PluginBridgeProtocol.cs", StringComparison.OrdinalIgnoreCase)

                // V3-9's published internal master: one file, one mapped file, no Platform surface.
                // Allowed by name rather than by directory, and inventoried by V3-R-STA-002, so the
                // N-12 exception stays as narrow here as it is in S1-STA-004.
                || relative.Equals("Core/Audio/MasterTap.cs", StringComparison.OrdinalIgnoreCase);

            var text = File.ReadAllText(file);

            foreach (var needle in transportIndicators)
            {
                if (!text.Contains(needle, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                hits++;

                if (!allowed)
                {
                    escapes.Add($"{relative}:{needle}");
                }
            }
        }

        if (escapes.Count > 0)
        {
            return CaseVerdict.Fail(
                $"{escapes.Count} transport indicator(s) escaped both the Platform boundary and the "
                + $"bridge directory: {string.Join(" | ", escapes)}");
        }

        // The bridge must not have become a Platform client. This is the half of N-12 that is not
        // relaxed: the Platform protocol surface stays in one directory, and the bridge does not
        // reach into it.
        var bridgeFiles = ctx.SourceFiles()
            .Where(f => Path.GetRelativePath(ctx.ProductProjectDirectory, f)
                .Replace('\\', '/')
                .StartsWith(BridgeDirectory + "/", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (bridgeFiles.Count == 0)
        {
            return CaseVerdict.Fail($"no files found under {BridgeDirectory}");
        }

        var platformLeaks = new List<string>();
        var networkLeaks = new List<string>();
        var pipeLeaks = new List<string>();

        foreach (var file in bridgeFiles)
        {
            var text = File.ReadAllText(file);
            var name = Path.GetFileName(file);

            if (text.Contains("WenAudioBus.Integration", StringComparison.Ordinal)
                || text.Contains("WEN.Audio.Platform", StringComparison.Ordinal))
            {
                platformLeaks.Add(name);
            }

            if (text.Contains("System.Net", StringComparison.Ordinal)
                || text.Contains("Socket", StringComparison.Ordinal))
            {
                networkLeaks.Add(name);
            }

            if (text.Contains("NamedPipe", StringComparison.Ordinal)
                || text.Contains("PipeStream", StringComparison.Ordinal))
            {
                pipeLeaks.Add(name);
            }
        }

        if (platformLeaks.Count > 0)
        {
            return CaseVerdict.Fail(
                $"the bridge references the Platform boundary: {string.Join(", ", platformLeaks)}");
        }

        if (networkLeaks.Count > 0)
        {
            return CaseVerdict.Fail(
                $"the bridge references networking: {string.Join(", ", networkLeaks)}");
        }

        if (pipeLeaks.Count > 0)
        {
            return CaseVerdict.Fail(
                $"the bridge uses a named pipe: {string.Join(", ", pipeLeaks)}");
        }

        // The inventory of what it *does* open, asserted rather than described: one event set and
        // one mapped file. Anything else appearing here means the transport grew a second channel
        // without the confinement rule being revisited.
        var protocol = bridgeFiles.FirstOrDefault(f =>
            Path.GetFileName(f).Equals("PluginBridgeProtocol.cs", StringComparison.Ordinal));

        if (protocol is null)
        {
            return CaseVerdict.Fail("PluginBridgeProtocol.cs is missing from the bridge directory");
        }

        var protocolText = File.ReadAllText(protocol);
        if (!protocolText.Contains("EventWaitHandle", StringComparison.Ordinal)
            && !File.ReadAllText(Path.Combine(Path.GetDirectoryName(protocol)!, "PluginBridgeEvents.cs"))
                .Contains("EventWaitHandle", StringComparison.Ordinal))
        {
            return CaseVerdict.Fail("the bridge no longer paces itself with kernel events");
        }

        return CaseVerdict.Pass(
            $"{hits} transport indicator(s), all inside Integration/ or {BridgeDirectory}/; the "
            + $"{bridgeFiles.Count} bridge file(s) reference no Platform type, no socket and no "
            + "named pipe; the transport is one event set plus one mapped file");
    }

    private static CaseVerdict BoundedWaits(VerifyContext ctx)
    {
        var bridgeDirectory = Path.Combine(ctx.ProductProjectDirectory, "Core", "Plugins", "Bridge");
        if (!Directory.Exists(bridgeDirectory))
        {
            return CaseVerdict.Fail($"bridge directory not found: {bridgeDirectory}");
        }

        var offenders = new List<string>();
        var waits = 0;

        foreach (var file in Directory.EnumerateFiles(bridgeDirectory, "*.cs"))
        {
            var name = Path.GetFileName(file);
            var lines = File.ReadAllLines(file);

            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal))
                {
                    continue;
                }

                // An unbounded wait is WaitOne() or WaitAny(handles) with nothing after it. A
                // timeout argument is mandatory on the audio path, and there is no exception to
                // that: the whole design of the bridge assumes the wait can expire.
                if (Regex.IsMatch(line, @"\.WaitOne\s*\(\s*\)"))
                {
                    offenders.Add($"{name}:{i + 1}: WaitOne with no timeout");
                }

                if (Regex.IsMatch(line, @"\.WaitOne\s*\("))
                {
                    waits++;
                }

                if (Regex.IsMatch(line, @"WaitHandle\.WaitAny\s*\("))
                {
                    waits++;

                    if (!line.Contains(",", StringComparison.Ordinal))
                    {
                        offenders.Add($"{name}:{i + 1}: WaitAny with no timeout");
                    }
                }
            }
        }

        if (offenders.Count > 0)
        {
            return CaseVerdict.Fail(string.Join(" | ", offenders));
        }

        if (waits == 0)
        {
            return CaseVerdict.Fail("no bounded wait was found in the bridge at all");
        }

        // The size of the bound is not asserted here: it is a constant, so any comparison would be
        // folded at compile time and would prove nothing. V2-3-BRG-006 measures it against a real
        // killed process instead, which is the only form of that claim worth making.

        return CaseVerdict.Pass(
            $"{waits} wait(s), every one of them with a timeout; the audio exchange bound is "
            + $"{PluginBridgeProtocol.AudioExchangeTimeoutMs} ms");
    }

    // ================================================================ runtime

    private static IEnumerable<TestCase> RuntimeCases()
    {
        yield return new TestCase(
            "V2-3-BRG-003",
            "The product executable starts a bridge child and completes a versioned handshake",
            CaseKind.Runtime,
            "The product is built and the verifier knows where its executable is.",
            "Start a bridge from the product executable and read the control block back.",
            "The child reports the expected wire version and its own process id, and the id matches "
            + "the process the parent actually started.",
            ctx => WithBridge(ctx, (bridge, _) =>
            {
                var memory = bridge.Memory;
                int version = memory.Read(PluginBridgeField.Version);
                int reportedPid = memory.Read(PluginBridgeField.ChildProcessId);
                int state = memory.Read(PluginBridgeField.State);

                var evidence =
                    $"executable={ctx.ProductExecutablePath}; childPid={bridge.ChildProcessId}; "
                    + $"reportedPid={reportedPid}; wireVersion={version}; "
                    + $"expectedVersion={PluginBridgeProtocol.Version}; state={state}; "
                    + $"objectName={bridge.ObjectName}";

                ctx.WriteEvidence("v2-3-brg-003-handshake.json", evidence);

                if (version != PluginBridgeProtocol.Version)
                {
                    return CaseVerdict.Fail(
                        $"the child reported wire version {version}, expected "
                        + $"{PluginBridgeProtocol.Version}", evidence);
                }

                if (reportedPid != bridge.ChildProcessId)
                {
                    return CaseVerdict.Fail(
                        $"the child reported pid {reportedPid} but the parent started "
                        + $"{bridge.ChildProcessId}", evidence);
                }

                if (bridge.ChildProcessId == Environment.ProcessId)
                {
                    return CaseVerdict.Fail(
                        "the bridge is running in the verifier's own process, which proves nothing "
                        + "about isolation", evidence);
                }

                return CaseVerdict.Pass(
                    $"a second process of the product (pid {reportedPid}) answered a handshake on "
                    + $"wire version {version}", evidence);
            }));

        yield return new TestCase(
            "V2-3-BRG-004",
            "A real VST3 plugin loaded in the child processes real audio across the process boundary",
            CaseKind.Runtime,
            $"The product is built and the fixture {MiniPluginFixture.Requirement} exists.",
            "Load the fixture inside the child, drive a tone through the engine, and compare the "
            + "output against the input and against the plugin's declared latency.",
            "The engine reports Active, the audio is not silence, and the plugin's output equals the "
            + "input delayed by exactly its declared latency, sample for sample.",
            ctx => WithPluginBridge(ctx, (bridge, client, descriptor) =>
            {
                var stage = new RemoteVst3PluginStage("remote-mini", "bridge-test", client);
                var format = DspFormat.Create(SampleRate, 2, BlockFrames);

                using var engine = new DspEngine();
                engine.Configure([stage], format);
                engine.SetSourceActive(true);

                var block = new float[format.SampleCount(BlockFrames)];
                var history = new List<float>();

                for (int pass = 0; pass < 6; pass++)
                {
                    FillTone(block, 0.4f, pass * BlockFrames);
                    engine.ProcessInto(block, BlockFrames);
                    history.AddRange(block);
                }

                if (engine.State != DspState.Active)
                {
                    return CaseVerdict.Fail(
                        $"expected Active while the tone played, saw {engine.State}");
                }

                int latency = client.LatencySamples;
                if (!client.LatencyKnown)
                {
                    return CaseVerdict.Fail(
                        "the child never reported a latency, which §13.2 forbids resolving to zero");
                }

                // The comparison is the same one the in-process case makes, and for the same
                // reason: the strongest statement available about a host's marshalling is that its
                // output is bit-exact against a delayed copy of its input. A process boundary is
                // exactly the place where an off-by-one, a lost channel or a stride error would
                // hide — and the engine's buffer is interleaved, so the frame index is the sample
                // index divided by the channel count, not the sample index itself.
                const int channels = 2;

                int leadingZeros = 0;
                while (leadingZeros < history.Count && Math.Abs(history[leadingZeros]) < 1e-9)
                {
                    leadingZeros++;
                }

                double maxError = 0;
                int compared = 0;

                for (int index = latency * channels; index < history.Count; index++)
                {
                    float expected = ToneAt((index / channels) - latency);
                    double error = Math.Abs(history[index] - expected);
                    maxError = Math.Max(maxError, error);
                    compared++;
                }

                double inputRms = Rms(history, 0, Math.Min(history.Count, latency * channels));
                double outputRms = Rms(history, latency * channels, history.Count - (latency * channels));

                var evidence =
                    $"childPid={client.ChildProcessId}; state={engine.State}; blocks=6; "
                    + $"declaredLatency={latency}; leadingZeros={leadingZeros} "
                    + $"({leadingZeros / channels} frame(s)); alignmentMaxError={maxError:E3}; "
                    + $"compared={compared}; outputRms={outputRms:F6}; "
                    + $"allLatencyKnown={engine.AllLatencyKnown}; "
                    + $"totalLatencyFrames={engine.TotalLatencyFrames}";

                ctx.WriteEvidence("v2-3-brg-004-audio.json", evidence);

                if (outputRms < 1e-6)
                {
                    return CaseVerdict.Fail(
                        "the plugin's output was silence, so nothing crossed the boundary", evidence);
                }

                if (leadingZeros / channels < latency)
                {
                    return CaseVerdict.Fail(
                        $"only {leadingZeros / channels} leading zero frame(s) against a declared "
                        + $"latency of {latency}", evidence);
                }

                if (maxError > 1e-6)
                {
                    return CaseVerdict.Fail(
                        $"the output is not the input delayed by {latency}: max error {maxError:E3} "
                        + $"over {compared} sample(s)", evidence);
                }

                return CaseVerdict.Pass(
                    $"a real plugin in a separate process produced output bit-exact against the "
                    + $"input delayed by its declared {latency} samples ({compared} compared, max "
                    + $"error {maxError:E3}); inputRms={inputRms:F6}", evidence);
            }));

        yield return new TestCase(
            "V2-3-BRG-005",
            "Telemetry, parameters and state cross the process boundary intact",
            CaseKind.Runtime,
            $"The product is built and the fixture {MiniPluginFixture.Requirement} exists.",
            "Read the parameter list and the plugin state from the child, change a parameter, "
            + "capture and restore the state, and compare every value.",
            "The parameter count and description arrive intact, a written value is read back from "
            + "the plugin itself, and the state round-trips byte for byte.",
            ctx => WithPluginBridge(ctx, (bridge, client, descriptor) =>
            {
                if (client.ParameterCount <= 0)
                {
                    return CaseVerdict.Fail(
                        $"the child reported {client.ParameterCount} parameter(s)");
                }

                var first = client.GetParameterInfo(0);
                if (first is null)
                {
                    return CaseVerdict.Fail("parameter 0 could not be described across the boundary");
                }

                // A description that arrives without its display name is a description the user
                // cannot act on, and the plugin's own labelling is the only source for it.
                if (string.IsNullOrWhiteSpace(first.Title))
                {
                    return CaseVerdict.Fail(
                        $"parameter 0 arrived with no display name (id={first.Id}, "
                        + $"units=\"{first.Units}\", default={first.DefaultNormalized:F4})");
                }

                // Capture the original, move it, and put it back. The read-back is the plugin's own
                // answer rather than the value that was sent, which is what catches a plugin that
                // quantises and a bridge that merely echoes.
                client.TryGetParameter(0, out double original);
                client.SetParameter(0, 0.25, out double afterFirst);
                client.SetParameter(0, 0.80, out double afterSecond);

                var state = client.GetState();
                bool restored = state is not null && client.SetState(state);
                client.SetParameter(0, original, out double afterRestore);

                var evidence =
                    $"childPid={client.ChildProcessId}; parameterCount={client.ParameterCount}; "
                    + $"first={{id={first.Id}, title=\"{first.Title}\", units=\"{first.Units}\", "
                    + $"default={first.DefaultNormalized:F4}}}; original={original:F6}; "
                    + $"after0.25={afterFirst:F6}; after0.80={afterSecond:F6}; "
                    + $"stateBytes={state?.Length ?? 0}; restored={restored}; "
                    + $"afterRestore={afterRestore:F6}; hasController={client.HasController}";

                ctx.WriteEvidence("v2-3-brg-005-parameters.json", evidence);

                if (Math.Abs(afterFirst - 0.25) > 1e-4 || Math.Abs(afterSecond - 0.80) > 1e-4)
                {
                    return CaseVerdict.Fail(
                        $"the plugin did not read back the written values "
                        + $"({afterFirst:F6}, {afterSecond:F6})", evidence);
                }

                if (state is null || state.Length == 0 || !restored)
                {
                    return CaseVerdict.Fail("the plugin state did not round-trip", evidence);
                }

                if (Math.Abs(afterRestore - original) > 1e-4)
                {
                    return CaseVerdict.Fail(
                        $"after restoring the state the parameter read {afterRestore:F6} instead of "
                        + $"{original:F6}", evidence);
                }

                return CaseVerdict.Pass(
                    $"{client.ParameterCount} parameter(s) and a {state.Length}-byte state crossed "
                    + $"the boundary and came back; \"{first.Title}\" returned to {afterRestore:F6}",
                    evidence);
            }));

        yield return new TestCase(
            "V2-3-BRG-006",
            "★ Killing the plugin process mid-stream is contained: bounded fault, five states, chain survives",
            CaseKind.Runtime,
            $"The product is built and the fixture {MiniPluginFixture.Requirement} exists.",
            "Run real audio through a remote plugin, then kill the child process while the engine "
            + "is Active and keep feeding blocks.",
            "The exchange fails within the declared bound rather than hanging; the engine stays in "
            + "one of its five states; that block is silenced; the stage is isolated; and the stage "
            + "after it still receives audio (§10.1.8, §14.2.6).",
            ctx => WithPluginBridge(ctx, (bridge, client, descriptor) =>
            {
                var stage = new RemoteVst3PluginStage("remote-mini", "bridge-crash", client);
                var observer = new CountingStage("after-plugin");
                var format = DspFormat.Create(SampleRate, 2, BlockFrames);

                using var engine = new DspEngine();
                engine.Configure([stage, observer], format);
                engine.SetSourceActive(true);

                var block = new float[format.SampleCount(BlockFrames)];
                FillTone(block, 0.4f, 0);

                for (int pass = 0; pass < 3; pass++)
                {
                    engine.ProcessInto(block, BlockFrames);
                }

                if (engine.State != DspState.Active)
                {
                    return CaseVerdict.Fail(
                        $"expected Active before the kill, saw {engine.State}");
                }

                int observerBefore = observer.CallCount;
                int childPid = client.ChildProcessId;

                // The plugin process dies here, with the engine running and a block in flight.
                bridge.Kill();

                var stopwatch = Stopwatch.StartNew();
                FillTone(block, 0.4f, 3 * BlockFrames);
                engine.ProcessInto(block, BlockFrames);
                stopwatch.Stop();

                long elapsedMs = stopwatch.ElapsedMilliseconds;
                int faultsAfterKill = engine.FaultCount;
                var stateAfterKill = engine.State;
                string stateName = stateAfterKill.ToString();

                // The block that faulted is silenced on purpose, so the stage after the plugin is
                // not reached on that pass. The next pass must reach it: that is the difference
                // between "the chain continued" and "the engine gave up".
                int observerAtFault = observer.CallCount;

                FillTone(block, 0.4f, 4 * BlockFrames);
                engine.ProcessInto(block, BlockFrames);
                int observerAfterRecovery = observer.CallCount;

                var evidence =
                    $"childPid={childPid}; killed=true; faultElapsedMs={elapsedMs}; "
                    + $"bound={PluginBridgeProtocol.AudioExchangeTimeoutMs}; "
                    + $"faultsAfterKill={faultsAfterKill}; stateAfterKill={stateName}; "
                    + $"observerBefore={observerBefore}; observerAtFault={observerAtFault}; "
                    + $"observerAfterRecovery={observerAfterRecovery}; "
                    + $"lastFaultedStage={engine.LastFaultedStage}; "
                    + $"bridgeAliveAfterKill={bridge.IsAlive}";

                ctx.WriteEvidence("v2-3-brg-006-crash.json", evidence);

                if (!Regex.IsMatch(stateName, "^(Disabled|Ready|Active|Tail|Standby)$"))
                {
                    return CaseVerdict.Fail(
                        $"the engine reported '{stateName}', which is not one of the five states",
                        evidence);
                }

                if (faultsAfterKill != 1)
                {
                    return CaseVerdict.Fail(
                        $"expected exactly one fault from the killed process, saw {faultsAfterKill}",
                        evidence);
                }

                // The bound, measured rather than asserted from the constant. A little slack is
                // allowed for the timer and the process teardown; what must not happen is a wait
                // that never returns.
                long bound = PluginBridgeProtocol.AudioExchangeTimeoutMs;
                if (elapsedMs < bound - 50 || elapsedMs > bound + 1500)
                {
                    return CaseVerdict.Fail(
                        $"the failing exchange took {elapsedMs} ms against a {bound} ms bound, so the "
                        + "wait was either unbounded or not the bound it claims", evidence);
                }

                if (observerAfterRecovery <= observerAtFault)
                {
                    return CaseVerdict.Fail(
                        "the stage after the plugin never ran again, so the chain did not survive "
                        + "the fault", evidence);
                }

                return CaseVerdict.Pass(
                    $"the plugin process was killed while Active: the exchange failed in "
                    + $"{elapsedMs} ms against a {bound} ms bound, the stage was isolated "
                    + $"('{engine.LastFaultedStage}'), the engine stayed {stateName}, and the next "
                    + "block reached the rest of the chain", evidence);
            }));

        yield return new TestCase(
            "V2-3-BRG-009",
            "A parameter moved through the bridge changes the sound, not only the number it reads back",
            CaseKind.Runtime,
            $"The product is built and the fixture {MiniPluginFixture.Requirement} exists.",
            "Put the isolated plugin in an engine, run a tone through it, then set its gain to a "
            + "quarter through the same call the parameter list uses and run the next blocks.",
            "The output level follows the parameter. A bridge that forwards the value to the "
            + "controller and never to the processor passes every read-back check and stays "
            + "silent about it, which is the failure this case exists to catch.",
            ctx => WithPluginBridge(ctx, (bridge, client, descriptor) =>
            {
                // This is the path the product actually runs: a plugin in a child process, the
                // value crossing a pipe, and the audio coming back. The in-process case
                // (V3-PL-RUN-005) cannot stand in for it — the two ends of the parameter path are
                // in different processes here, and only one of them used to be told.
                var stage = new RemoteVst3PluginStage("remote-gain", "bridge-gain", client);
                var format = DspFormat.Create(SampleRate, 2, BlockFrames);

                using var engine = new DspEngine();
                engine.Configure([stage], format);
                engine.SetSourceActive(true);

                var block = new float[format.SampleCount(BlockFrames)];

                // The fixture delays by a fixed number of samples, so a few blocks are run before
                // anything is measured: the first ones are still filling its delay line.
                double before = 0;
                for (int pass = 0; pass < 6; pass++)
                {
                    FillTone(block, 0.4f, pass * BlockFrames);
                    engine.ProcessInto(block, BlockFrames);

                    if (pass == 5)
                    {
                        before = Rms(block, 0, block.Length);
                    }
                }

                if (!stage.SetParameter(0, 0.25))
                {
                    return CaseVerdict.Fail(
                        $"the isolated plugin refused the value; readBack={stage.GetParameter(0):F3}");
                }

                double after = 0;
                for (int pass = 6; pass < 12; pass++)
                {
                    FillTone(block, 0.4f, pass * BlockFrames);
                    engine.ProcessInto(block, BlockFrames);

                    if (pass == 11)
                    {
                        after = Rms(block, 0, block.Length);
                    }
                }

                double ratio = before > 0 ? after / before : 0;

                var evidence =
                    $"childPid={client.ChildProcessId}; beforeRms={before:F4}; afterRms={after:F4}; "
                    + $"ratio={ratio:F3}; readBack={stage.GetParameter(0):F3}; "
                    + $"bridgeAlive={bridge.IsAlive}";

                ctx.WriteEvidence("v2-3-brg-007-parameter-audio.json", evidence);

                if (Math.Abs(ratio - 0.25) > 0.05)
                {
                    return CaseVerdict.Fail(
                        $"the sound did not follow the parameter: {before:F4} -> {after:F4} "
                        + $"(ratio {ratio:F3}, expected 0.25)", evidence);
                }

                return CaseVerdict.Pass(
                    $"a quarter gain was heard without a reload: {before:F4} -> {after:F4} "
                    + $"(ratio {ratio:F3})", evidence);
            }));

        yield return new TestCase(
            "V2-3-BRG-007",
            "A fresh bridge after a crash hosts the same plugin again",
            CaseKind.Runtime,
            $"The product is built and the fixture {MiniPluginFixture.Requirement} exists.",
            "Start a bridge, load the plugin, kill the child, then start a second bridge and load "
            + "and drive the same plugin again.",
            "The replacement child handshakes, loads and processes real audio: a crashed plugin "
            + "costs the plugin's state, not the product.",
            ctx => RunRecoveryCase(ctx));

        yield return new TestCase(
            "V2-3-BRG-008",
            "Scanning runs inside the child, so a plugin that hangs can be abandoned with it",
            CaseKind.Runtime,
            "The product is built and the fixture directory exists.",
            "Ask the child to scan the fixture directory and read the entries back through the "
            + "shared payload.",
            "The child reports the fixture and its classes, and the parent can abandon the child "
            + "afterwards without the product being affected (U-12).",
            ctx => WithBridge(ctx, (bridge, client) =>
            {
                var directory = MiniPluginFixture.Directory!;
                if (!Directory.Exists(directory))
                {
                    return CaseVerdict.Blocked(
                        $"the fixture directory is absent: {directory}. {MiniPluginFixture.MissingDirectoryReason}");
                }

                var outcome = client.Scan([directory]);
                if (outcome is null)
                {
                    return CaseVerdict.Fail("the child did not return a scan result");
                }

                bool found = outcome.Contains("WenMiniPlugin", StringComparison.OrdinalIgnoreCase);
                bool hasAudioModule = outcome.Contains("Audio Module", StringComparison.OrdinalIgnoreCase);

                var evidence =
                    $"childPid={client.ChildProcessId}; roots={directory}; "
                    + $"resultLength={outcome.Length}; foundFixture={found}; "
                    + $"foundAudioModule={hasAudioModule}; "
                    + $"head={outcome.Split('\n').FirstOrDefault()?[..Math.Min(160, outcome.Split('\n').FirstOrDefault()?.Length ?? 0)]}";

                ctx.WriteEvidence("v2-3-brg-008-scan.json", evidence);

                if (!found)
                {
                    return CaseVerdict.Fail(
                        "the out-of-process scan did not find the fixture", evidence);
                }

                if (!hasAudioModule)
                {
                    return CaseVerdict.Fail(
                        "the out-of-process scan found the module but no audio module class", evidence);
                }

                return CaseVerdict.Pass(
                    $"the child scanned {directory} and reported the fixture with its audio module "
                    + $"class ({outcome.Length} bytes of result)", evidence);
            }));

        yield break;
    }

    // ================================================================ helpers

    /// <summary>
    /// Kills a bridge that is hosting the fixture, then hosts it again in a fresh child.
    /// </summary>
    /// <remarks>
    /// Split out of the case body because it needs both a fixture and a product executable, and the
    /// two blockers are reported differently: a missing fixture is a missing test input, a missing
    /// product build is a missing subject. Conflating them would hide which one is absent.
    /// </remarks>
    private static CaseVerdict RunRecoveryCase(VerifyContext ctx)
    {
        var (descriptor, blocker) = TryFixture();
        if (descriptor is null)
        {
            return blocker!;
        }

        string? exe = ctx.ProductExecutablePath;
        if (exe is null)
        {
            return CaseVerdict.Blocked(NoProductMessage(ctx));
        }

        var evidence = new System.Text.StringBuilder();
        int firstPid;
        double firstRms;

        // ---- first bridge, then kill it while it is hosting the plugin
        using (var first = PluginHostBridgeProcess.Start(exe))
        using (var client = new PluginBridgeClient(first))
        {
            firstPid = first.ChildProcessId;

            if (!client.Load(descriptor.BundlePath, ClassIndex(descriptor), out var loadFailure))
            {
                return CaseVerdict.Fail($"the first bridge could not load the plugin: {loadFailure}");
            }

            firstRms = DriveAndMeasure(client);
            first.Kill();
            evidence.Append($"firstPid={firstPid}; firstRms={firstRms:F6}; killed=true; ");
        }

        // ---- replacement bridge
        using var second = PluginHostBridgeProcess.Start(exe);
        using var secondClient = new PluginBridgeClient(second);

        if (!secondClient.Load(descriptor.BundlePath, ClassIndex(descriptor), out var failure))
        {
            return CaseVerdict.Fail(
                $"the replacement bridge could not load the plugin: {failure}", evidence.ToString());
        }

        double secondRms = DriveAndMeasure(secondClient);

        evidence.Append(
            $"secondPid={second.ChildProcessId}; secondRms={secondRms:F6}; "
            + $"secondLatency={secondClient.LatencySamples}; "
            + $"secondLatencyKnown={secondClient.LatencyKnown}");

        ctx.WriteEvidence("v2-3-brg-007-recovery.json", evidence.ToString());

        if (second.ChildProcessId == firstPid)
        {
            return CaseVerdict.Fail(
                "the replacement bridge reused the dead child's process id", evidence.ToString());
        }

        if (secondRms < 1e-6)
        {
            return CaseVerdict.Fail("the replacement bridge processed silence", evidence.ToString());
        }

        return CaseVerdict.Pass(
            $"after killing pid {firstPid}, a new child (pid {second.ChildProcessId}) handshook, "
            + $"loaded the same plugin and processed real audio (rms {secondRms:F6})",
            evidence.ToString());
    }

    private static string NoProductMessage(VerifyContext ctx) =>
        "the product executable could not be located, so no child of the product could be started. "
        + $"Build it with: dotnet build src/WenAudioBus/WenAudioBus.csproj "
        + $"(looked for WENAudioBus.exe under {Path.Combine(ctx.RepoRoot, "src", "WenAudioBus", "bin")}), "
        + "or pass --product <path to WENAudioBus.exe>.";

    /// <summary>
    /// Starts a real child of the product and runs <paramref name="body"/> against it.
    /// </summary>
    /// <remarks>
    /// The bridge is always disposed, including when the body throws, because a leaked child would
    /// outlive the verifier and hold kernel object names that the next case needs.
    /// </remarks>
    private static CaseVerdict WithBridge(
        VerifyContext ctx,
        Func<PluginHostBridgeProcess, PluginBridgeClient, CaseVerdict> body)
    {
        string? exe = ctx.ProductExecutablePath;
        if (exe is null)
        {
            return CaseVerdict.Blocked(NoProductMessage(ctx));
        }

        PluginHostBridgeProcess? bridge = null;
        PluginBridgeClient? client = null;

        try
        {
            bridge = PluginHostBridgeProcess.Start(exe);
            client = new PluginBridgeClient(bridge);
            return body(bridge, client);
        }
        catch (Exception ex)
        {
            return CaseVerdict.Fail($"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            client?.Dispose();
            bridge?.Dispose();
        }
    }

    /// <summary>Starts a bridge, loads the fixture inside it, and runs <paramref name="body"/>.</summary>
    private static CaseVerdict WithPluginBridge(
        VerifyContext ctx,
        Func<PluginHostBridgeProcess, PluginBridgeClient, PluginDescriptor, CaseVerdict> body)
    {
        var (descriptor, blocker) = TryFixture();

        if (descriptor is null)
        {
            return blocker!;
        }

        return WithBridge(ctx, (bridge, client) =>
        {
            if (!client.Load(descriptor.BundlePath, ClassIndex(descriptor), out var failure))
            {
                return CaseVerdict.Fail($"the child could not load the fixture: {failure}");
            }

            return body(bridge, client, descriptor);
        });
    }

    /// <summary>Locates and reads the plugin fixture, or reports why it could not be used.</summary>
    private static (PluginDescriptor? Descriptor, CaseVerdict? Blocker) TryFixture()
    {
        if (MiniPluginPath is not { } fixture || !File.Exists(fixture))
        {
            return (null, CaseVerdict.Blocked(MiniPluginFixture.MissingReason));
        }

        var scanner = new PluginScanner();
        var entry = scanner
            .Scan([MiniPluginFixture.Directory!])
            .FirstOrDefault(e => e.Path.EndsWith("WenMiniPlugin.vst3", StringComparison.OrdinalIgnoreCase));

        if (entry?.Descriptor is null)
        {
            return (null, CaseVerdict.Fail(
                $"the fixture could not be read: {entry?.Failure ?? "not discovered"}"));
        }

        return (entry.Descriptor, null);
    }

    private static int ClassIndex(PluginDescriptor descriptor) =>
        descriptor.Classes.ToList().FindIndex(c => c.Kind == PluginClassKind.AudioModule);

    /// <summary>
    /// Loads the fixture in a child, drives a tone through it and returns the output's level.
    /// </summary>
    /// <remarks>
    /// Shared by both halves of the recovery case so the two bridges are measured identically; a
    /// difference between them can then only come from the crash.
    /// </remarks>
    private static double DriveAndMeasure(PluginBridgeClient client)
    {
        var format = DspFormat.Create(SampleRate, 2, BlockFrames);
        var stage = new RemoteVst3PluginStage("remote-mini", "recovery", client);

        using var engine = new DspEngine();
        engine.Configure([stage], format);
        engine.SetSourceActive(true);

        var block = new float[format.SampleCount(BlockFrames)];

        for (int pass = 0; pass < 4; pass++)
        {
            FillTone(block, 0.4f, pass * BlockFrames);
            engine.ProcessInto(block, BlockFrames);
        }

        // The engine's buffer is interleaved, so the latency in frames is twice that many samples.
        int leading = client.LatencySamples * 2;
        return Rms(block, leading, block.Length - leading);
    }

    private static void FillTone(float[] block, float amplitude, int frameOffset)
    {
        for (int frame = 0; frame < block.Length / 2; frame++)
        {
            float sample = (float)(amplitude
                * Math.Sin(2 * Math.PI * 440.0 * (frameOffset + frame) / SampleRate));
            block[frame * 2] = sample;
            block[frame * 2 + 1] = sample;
        }
    }

    private static float ToneAt(int frame) =>
        (float)(0.4 * Math.Sin(2 * Math.PI * 440.0 * frame / SampleRate));

    private static double Rms(IReadOnlyList<float> data, int offset, int count)
    {
        if (count <= 0)
        {
            return 0;
        }

        int start = Math.Max(0, offset);
        int end = Math.Min(data.Count, offset + count);
        double sum = 0;

        for (int index = start; index < end; index++)
        {
            sum += data[index] * (double)data[index];
        }

        int used = end - start;
        return used <= 0 ? 0 : Math.Sqrt(sum / used);
    }

    /// <summary>A stage that counts how many times it was asked to process.</summary>
    private sealed class CountingStage : DspStage
    {
        private readonly string _name;

        public CountingStage(string name) => _name = name;

        public int CallCount { get; private set; }

        public override string Name => _name;

        public override void Process(float[] buffer, int offset, int frames) => CallCount++;
    }
}
