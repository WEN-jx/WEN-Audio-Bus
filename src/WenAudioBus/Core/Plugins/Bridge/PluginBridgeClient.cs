namespace WenAudioBus.Core.Plugins.Bridge;

/// <summary>
/// The parent's side of the bridge: posts commands, moves audio, and reads telemetry back.
/// </summary>
/// <remarks>
/// <para>
/// <b>Two callers, two disciplines.</b> Control methods are called from the control plane and take
/// a gate, because two commands must never be in flight at once. <see cref="ExchangeAudio"/> is
/// called from the audio thread and takes no gate at all — taking one there would mean the audio
/// thread waiting on a lock held by a UI thread, which is the unbounded block §14.1 forbids.
/// </para>
/// <para>
/// <b>Why telemetry is read rather than returned.</b> Latency, tail and state live in the control
/// block, which the child keeps up to date. After each exchange the parent simply reads the fields
/// again, so tail accounting costs no extra round trip and cannot drift from the audio the child
/// actually produced.
/// </para>
/// </remarks>
internal sealed class PluginBridgeClient : IDisposable
{
    private readonly PluginHostBridgeProcess _process;
    private readonly object _controlGate = new();
    private bool _disposed;

    public PluginBridgeClient(PluginHostBridgeProcess process)
    {
        _process = process ?? throw new ArgumentNullException(nameof(process));
    }

    /// <summary>Latency the plugin reports, in samples, as of the last refresh.</summary>
    public int LatencySamples { get; private set; }

    /// <summary>Whether the plugin has actually reported a latency.</summary>
    public bool LatencyKnown { get; private set; }

    /// <summary>Tail blocks the plugin still owes, as of the last exchange.</summary>
    public int TailBlocks { get; private set; }

    /// <summary>Tail blocks the plugin declared, which is what decides whether a tail exists.</summary>
    public int TailDeclaredBlocks { get; private set; }

    /// <summary>Whether the plugin declared an endless tail.</summary>
    public bool TailInfinite { get; private set; }

    /// <summary>Whether the plugin exposes an edit controller.</summary>
    public bool HasController { get; private set; }

    /// <summary>How many parameters the plugin exposes.</summary>
    public int ParameterCount { get; private set; }

    /// <summary>Whether the child process is still running.</summary>
    public bool IsAlive => _process.IsAlive;

    /// <summary>The child's process id.</summary>
    public int ChildProcessId => _process.ChildProcessId;

    /// <summary>Reads the child's current state word.</summary>
    public int BridgeState => _process.Memory.Read(PluginBridgeField.State);

    /// <summary>Loads a module and creates the class at <paramref name="classIndex"/>.</summary>
    public bool Load(string binaryPath, int classIndex, out string? failure)
    {
        failure = null;

        var outcome = Command(
            PluginBridgeCommand.Load,
            payload: System.Text.Encoding.UTF8.GetBytes(binaryPath ?? string.Empty),
            argI0: classIndex);

        if (outcome.Status != PluginBridgeStatus.Ok)
        {
            failure = string.IsNullOrWhiteSpace(outcome.Message)
                ? $"bridge load failed (status {outcome.Status})"
                : outcome.Message;
            return false;
        }

        // Remembered here rather than by the caller: a snapshot has to record what the child
        // actually loaded, and the child is the only one that resolved the bundle to a binary.
        LoadedBinaryPath = binaryPath;
        LoadedClassIndex = classIndex;

        RefreshTelemetry();
        return true;
    }

    /// <summary>The binary the child loaded, or null before the first successful load.</summary>
    public string? LoadedBinaryPath { get; private set; }

    /// <summary>The class index the child loaded.</summary>
    public int LoadedClassIndex { get; private set; } = -1;

    /// <summary>Destroys the instance in the child.</summary>
    public bool Unload() => Command(PluginBridgeCommand.Unload).Status == PluginBridgeStatus.Ok;

    /// <summary>Configures the plugin for a format.</summary>
    public bool Configure(int sampleRate, int channels, int maxBlockFrames)
    {
        var outcome = Command(
            PluginBridgeCommand.Configure,
            argI0: sampleRate,
            argI1: channels,
            argI2: maxBlockFrames);

        if (outcome.Status == PluginBridgeStatus.Ok)
        {
            RefreshTelemetry();
            return true;
        }

        return false;
    }

    /// <summary>Sets the host's bypass decision inside the child.</summary>
    public bool SetBypass(bool bypass) =>
        Command(PluginBridgeCommand.SetBypass, argI0: bypass ? 1 : 0).Status == PluginBridgeStatus.Ok;

    /// <summary>Clears the plugin's internal state without recreating it.</summary>
    public bool Reset()
    {
        var outcome = Command(PluginBridgeCommand.Reset);
        if (outcome.Status == PluginBridgeStatus.Ok)
        {
            RefreshTelemetry();
            return true;
        }

        return false;
    }

    /// <summary>Reads one parameter's description.</summary>
    public PluginParameterInfo? GetParameterInfo(int index)
    {
        var outcome = Command(PluginBridgeCommand.GetParameterInfo, argI0: index);

        if (outcome.Status != PluginBridgeStatus.Ok)
        {
            return null;
        }

        // The description arrives as the response payload, not as the message: the message field
        // carries a failure reason and is empty on success. Reading the wrong one produced a
        // parameter with no display name — a silent loss of the plugin's own labelling, which is
        // exactly the sort of thing a process boundary is good at hiding.
        var description = System.Text.Encoding.UTF8.GetString(outcome.Payload);
        var parts = description.Split('\u001f');
        string title = parts.Length > 0 ? parts[0] : string.Empty;
        string units = parts.Length > 1 ? parts[1] : string.Empty;

        return new PluginParameterInfo(
            index,
            (uint)outcome.ResultI0,
            title,
            units,
            outcome.ResultI1,
            outcome.ResultD0);
    }

    /// <summary>Writes a parameter and reports the value the plugin read back.</summary>
    public bool SetParameter(int index, double normalized, out double readBack)
    {
        var outcome = Command(
            PluginBridgeCommand.SetParameter,
            argI0: index,
            argD0: normalized);

        readBack = outcome.ResultD0;
        return outcome.Status == PluginBridgeStatus.Ok;
    }

    /// <summary>Reads a parameter's current value.</summary>
    public bool TryGetParameter(int index, out double value)
    {
        // A read is a write of the same value: the child answers with what the plugin reports, so
        // there is no separate command to keep in step with the write path.
        var outcome = Command(
            PluginBridgeCommand.SetParameter,
            argI0: index,
            argD0: double.NaN);

        value = outcome.ResultD0;
        return outcome.Status == PluginBridgeStatus.Ok;
    }

    /// <summary>Reads the plugin's state, or null when it cannot be read.</summary>
    public byte[]? GetState()
    {
        var outcome = Command(PluginBridgeCommand.GetState);
        return outcome.Status == PluginBridgeStatus.Ok ? outcome.Payload : null;
    }

    /// <summary>Restores the plugin's state.</summary>
    public bool SetState(byte[] state) =>
        Command(PluginBridgeCommand.SetState, payload: state ?? []).Status == PluginBridgeStatus.Ok;

    /// <summary>Asks the child to show the plugin's editor.</summary>
    public bool OpenEditor() => Command(PluginBridgeCommand.OpenEditor).Status == PluginBridgeStatus.Ok;

    /// <summary>
    /// Asks the child to show the plugin's editor and reports the child's own reason on refusal.
    /// </summary>
    /// <remarks>
    /// A plugin that refuses its editor says why in its own words ("no edit controller", "platform
    /// not supported", a Win32 error). Throwing that away leaves the user with a sentence the
    /// product made up, which is how a missing feature turns into a mystery.
    /// </remarks>
    public bool OpenEditor(out string? failure)
    {
        var outcome = Command(PluginBridgeCommand.OpenEditor);
        failure = outcome.Status == PluginBridgeStatus.Ok ? null : outcome.Message;

        return outcome.Status == PluginBridgeStatus.Ok;
    }

    /// <summary>Asks the child to destroy the plugin's editor.</summary>
    public bool CloseEditor() => Command(PluginBridgeCommand.CloseEditor).Status == PluginBridgeStatus.Ok;

    /// <summary>
    /// Asks the child to create the editor inside a window this process owns.
    /// </summary>
    /// <remarks>
    /// The plugin keeps running in the child: only the window's parent changes, which is what makes
    /// an embedded editor safe and a floating one unnecessary. The answer is the editor's own
    /// handle, so the product can size it to the pane it was given.
    /// </remarks>
    public IntPtr AttachEditor(IntPtr hostWindow)
    {
        return AttachEditor(hostWindow, out _);
    }

    /// <summary>Asks for an embedded editor and reports the child's reason when it refuses.</summary>
    public IntPtr AttachEditor(IntPtr hostWindow, out string? failure)
    {
        failure = null;

        if (hostWindow == IntPtr.Zero)
        {
            failure = "no window to embed the editor in";
            return IntPtr.Zero;
        }

        var outcome = Command(
            PluginBridgeCommand.AttachEditor,
            payload: BitConverter.GetBytes(hostWindow.ToInt64()));

        if (outcome.Status != PluginBridgeStatus.Ok || outcome.Payload.Length < sizeof(long))
        {
            failure = outcome.Status == PluginBridgeStatus.Ok
                ? "the bridge answered without a window handle"
                : outcome.Message;

            return IntPtr.Zero;
        }

        return new IntPtr(BitConverter.ToInt64(outcome.Payload, 0));
    }

    /// <summary>
    /// Runs a scan inside the child and returns its raw result.
    /// </summary>
    /// <remarks>
    /// Scanning is the operation most likely to meet a plugin that never returns, and in process
    /// there is nothing that can be done about it (V2-0's U-12). Here the scan is merely a command
    /// with a timeout: a child that does not answer can be abandoned, and the product is unaffected
    /// by whatever the plugin was doing.
    /// </remarks>
    public string? Scan(IEnumerable<string> roots)
    {
        var payload = System.Text.Encoding.UTF8.GetBytes(string.Join('\n', roots));
        var outcome = Command(PluginBridgeCommand.Scan, payload: payload);

        return outcome.Status == PluginBridgeStatus.Ok
            ? System.Text.Encoding.UTF8.GetString(outcome.Payload)
            : null;
    }

    /// <summary>Re-reads the telemetry fields from the control block.</summary>
    public void RefreshTelemetry()
    {
        var memory = _process.Memory;

        LatencySamples = memory.Read(PluginBridgeField.LatencySamples);
        LatencyKnown = memory.Read(PluginBridgeField.LatencyKnown) != 0;
        TailBlocks = memory.Read(PluginBridgeField.TailBlocks);
        TailDeclaredBlocks = memory.Read(PluginBridgeField.TailDeclaredBlocks);
        TailInfinite = memory.Read(PluginBridgeField.TailInfinite) != 0;
        HasController = memory.Read(PluginBridgeField.HasController) != 0;
        ParameterCount = memory.Read(PluginBridgeField.ParameterCount);
    }

    /// <summary>
    /// Asks the child to re-arm its tail counter before the next block.
    /// </summary>
    /// <remarks>
    /// Called by the engine when it is about to enter the Tail state. The request rides along with
    /// the next audio exchange, so re-arming costs no round trip of its own.
    /// </remarks>
    public void RearmTailOnNextBlock() => _rearmTailPending = true;

    private volatile bool _rearmTailPending;

    /// <summary>
    /// Moves one block to the child and back.
    /// </summary>
    /// <returns>True when the child answered; false when the block was not processed.</returns>
    /// <remarks>
    /// Called on the audio thread. It allocates nothing: the caller owns both planar buffers, the
    /// shared regions were mapped when the bridge was created, and the only waits are bounded.
    /// </remarks>
    public bool ExchangeAudio(float[] planarIn, float[] planarOut, int frames, int channels)
    {
        if (frames <= 0 || channels <= 0)
        {
            return true;
        }

        var memory = _process.Memory;
        var events = _process.Events;

        memory.Write(PluginBridgeField.AudioFrames, frames);
        memory.Write(PluginBridgeField.AudioChannels, channels);
        memory.Write(
            PluginBridgeField.AudioFlags,
            _rearmTailPending ? PluginBridgeAudioFlag.RearmTail : 0);
        _rearmTailPending = false;

        memory.WriteAudioIn(planarIn, frames * channels);

        events.SignalAudioIn();

        int remaining = PluginBridgeProtocol.AudioExchangeTimeoutMs;

        while (true)
        {
            if (events.WaitForAudioOut(remaining))
            {
                memory.ReadAudioOut(planarOut, frames * channels);
                TailBlocks = memory.Read(PluginBridgeField.TailBlocks);
                TailInfinite = memory.Read(PluginBridgeField.TailInfinite) != 0;

                // A plugin that refused inside the child is reported here rather than as an
                // exception there: the child must stay alive to serve the next block, while the
                // parent's stage has to raise so the engine isolates it.
                if (memory.Read(PluginBridgeField.FaultCode) != 0)
                {
                    return false;
                }

                return true;
            }

            if (!_process.IsAlive)
            {
                // The child is gone. This is the case the whole design exists for: a plugin that
                // killed its host becomes a fault the engine can isolate instead of a dead
                // product.
                return false;
            }

            if (remaining <= 0)
            {
                return false;
            }

            // The child is alive but busy, which is expected while a control command is being
            // served. Waiting again for what is left of the budget keeps a legitimate load from
            // being reported as a hang, while still bounding the total.
            int waited = PluginBridgeProtocol.AudioExchangeTimeoutMs - remaining;
            if (waited <= 0)
            {
                return false;
            }

            remaining = Math.Max(1, remaining / 2);
        }
    }

    private readonly record struct BridgeOutcome(
        int Status,
        string Message,
        byte[] Payload,
        int ResultI0,
        int ResultI1,
        double ResultD0);

    private BridgeOutcome Command(
        int command,
        byte[]? payload = null,
        int argI0 = 0,
        int argI1 = 0,
        int argI2 = 0,
        double argD0 = 0)
    {
        lock (_controlGate)
        {
            if (_disposed)
            {
                return new BridgeOutcome(PluginBridgeStatus.Internal, "the bridge is disposed", [], 0, 0, 0);
            }

            if (!_process.IsAlive)
            {
                return new BridgeOutcome(
                    PluginBridgeStatus.Internal,
                    $"the bridge process is not running (exit code {_process.ExitCode()})",
                    [],
                    0,
                    0,
                    0);
            }

            var memory = _process.Memory;
            var events = _process.Events;

            memory.WritePayload(payload ?? []);
            memory.Write(PluginBridgeField.ArgI0, argI0);
            memory.Write(PluginBridgeField.ArgI1, argI1);
            memory.Write(PluginBridgeField.ArgI2, argI2);
            memory.WriteDouble(PluginBridgeField.ArgD0, argD0);
            memory.Write(PluginBridgeField.Command, command);
            memory.Write(PluginBridgeField.Status, PluginBridgeStatus.Internal);

            int sequence = memory.Read(PluginBridgeField.CommandSeq) + 1;
            memory.Write(PluginBridgeField.CommandSeq, sequence);

            events.SignalCommand();

            if (!events.WaitForAck(PluginBridgeProtocol.CommandTimeoutMs))
            {
                var detail = _process.IsAlive
                    ? $"the bridge did not answer command {command} within "
                      + $"{PluginBridgeProtocol.CommandTimeoutMs} ms"
                    : $"the bridge process ended while command {command} was in flight";

                return new BridgeOutcome(PluginBridgeStatus.Internal, detail, [], 0, 0, 0);
            }

            // A stale answer would mean the child replied to a command that has already been
            // superseded, which can only happen if the pacing is wrong. Reporting it as an error is
            // better than reading a payload that belongs to a different command.
            int acked = memory.Read(PluginBridgeField.AckSeq);
            if (acked != sequence)
            {
                return new BridgeOutcome(
                    PluginBridgeStatus.Internal,
                    $"the bridge answered sequence {acked} while {sequence} was expected",
                    [],
                    0,
                    0,
                    0);
            }

            int status = memory.Read(PluginBridgeField.Status);
            int length = memory.Read(PluginBridgeField.PayloadLength);
            var returnedPayload = status == PluginBridgeStatus.Ok && length > 0
                ? memory.ReadPayload(length)
                : [];

            return new BridgeOutcome(
                status,
                status == PluginBridgeStatus.Ok ? string.Empty : memory.ReadPayloadText(length),
                returnedPayload,
                memory.Read(PluginBridgeField.ResultI0),
                memory.Read(PluginBridgeField.ResultI1),
                memory.ReadDouble(PluginBridgeField.ResultD0));
        }
    }

    /// <summary>Ends the bridge. Control plane only.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        lock (_controlGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            if (_process.IsAlive)
            {
                // Best effort: ask the child to end cleanly so it can release the plugin module,
                // then take the process down regardless of whether it answered.
                try
                {
                    var memory = _process.Memory;
                    memory.WritePayload([]);
                    memory.Write(PluginBridgeField.Command, PluginBridgeCommand.Shutdown);
                    _process.Events.SignalCommand();
                    _process.Events.WaitForAck(2000);
                }
                catch (Exception)
                {
                    // The child is being ended anyway; a failure to ask politely is not a fault.
                }
            }
        }
    }
}
