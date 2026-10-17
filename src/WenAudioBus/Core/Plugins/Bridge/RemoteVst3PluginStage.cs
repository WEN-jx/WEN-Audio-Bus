using WenAudioBus.Core.Dsp;

namespace WenAudioBus.Core.Plugins.Bridge;

/// <summary>
/// A plugin running in another process, presented to the DSP engine as an ordinary stage.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the engine does not know.</b> This class implements the same contract as the in-process
/// <see cref="Vst3PluginStage"/>: in-place, interleaved, in frames. The engine's chain, its state
/// machine, its latency sum and its fault containment all work on it unchanged, which is what
/// makes out-of-process hosting a deployment decision rather than a second architecture.
/// </para>
/// <para>
/// <b>What the process boundary changes.</b> Three things, and all three are improvements:
/// </para>
/// <list type="bullet">
/// <item><description>a plugin that corrupts memory or aborts now kills the child, and the engine
/// sees an unanswered exchange — a fault it can isolate, rather than a dead product;</description></item>
/// <item><description>a plugin that hangs can be abandoned along with its process, which is the
/// scan timeout V2-0 could not implement in process;</description></item>
/// <item><description>the plugin's latency and tail reports cross the boundary as data, so §13.2
/// and §11.3.7 hold identically on both sides.</description></item>
/// </list>
/// <para>
/// <b>What it costs.</b> One bounded wait per block on the audio thread. The wait is a synchronised
/// round trip, so it adds wall-clock latency and no sample latency: the block that goes out is the
/// block that comes back. Amendment §14.1 forbids <i>unbounded</i> blocking, which is why the
/// timeout exists and why exceeding it is a fault rather than a longer wait.
/// </para>
/// </remarks>
internal sealed class RemoteVst3PluginStage : DspStage, IBypassableStage, IPluginStateStage
{
    private readonly string _name;
    private readonly string _instanceKey;
    private readonly PluginBridgeClient _client;

    private float[] _planarIn = [];
    private float[] _planarOut = [];

    private int _latencySamples;
    private bool _latencyKnown;
    private int _tailBlocksDeclared;
    private DspFormat _format = DspFormat.Default;
    private bool _prepared;
    private volatile bool _bypass;
    private string? _failure;

    public RemoteVst3PluginStage(string name, string instanceKey, PluginBridgeClient client)
    {
        _name = string.IsNullOrWhiteSpace(name) ? "plugin" : name;
        _instanceKey = instanceKey ?? string.Empty;
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    /// <inheritdoc />
    public override string Name => _name;

    /// <summary>The key that identifies this instance in the host's own bookkeeping.</summary>
    public string InstanceKey => _instanceKey;

    /// <inheritdoc />
    /// <remarks>
    /// Bypass is a flag here exactly as it is in process: the child is not told to unload, so the
    /// instance and its state survive (§10.3).
    /// </remarks>
    public override bool Enabled => !_bypass;

    /// <inheritdoc />
    /// <remarks>
    /// The same flag <see cref="Enabled"/> derives from, exposed through the interface the chain
    /// uses to bypass any stage uniformly. The child is told as well, so its own bookkeeping agrees,
    /// but nothing is unloaded: §10.3 keeps the instance across a bypass.
    /// </remarks>
    public bool Bypassed => _bypass;

    /// <inheritdoc />
    /// <remarks>
    /// Reported under the name the base class fixes, so the host's manual latency correction in
    /// <see cref="DspStage.LatencySamples"/> cannot be stepped around here either. The figure itself
    /// crosses the process boundary as data, which is what keeps §13.2 and §11.3.7 identical on both
    /// sides of the boundary.
    /// </remarks>
    protected override int ReportedLatencySamples => _latencySamples;

    /// <inheritdoc />
    protected override bool ReportedLatencyIsKnown => _latencyKnown;

    /// <inheritdoc />
    /// <remarks>
    /// Read straight from the shared control block, which the child keeps current. No round trip is
    /// needed and none is taken: this is read on the audio thread.
    /// </remarks>
    public override int TailRemainingBlocks => _client.TailBlocks;

    /// <inheritdoc />
    public override int TailBlocksDeclared => _tailBlocksDeclared;

    /// <inheritdoc />
    public override int BufferCount => _planarIn.Length > 0 ? 2 : 0;

    /// <summary>The class this stage was created for.</summary>
    public PluginClass? PluginClass { get; private set; }

    /// <summary>Why the stage is unusable, when it could not be started.</summary>
    public string? Failure => _failure;

    /// <summary>Whether the child process is still running.</summary>
    public bool IsBridgeAlive => _client.IsAlive;

    /// <summary>The child's process id, for diagnostics.</summary>
    public int ChildProcessId => _client.ChildProcessId;

    /// <summary>Associates the stage with the class it represents.</summary>
    public void SetPluginClass(PluginClass pluginClass) => PluginClass = pluginClass;

    /// <summary>Records that this stage could not be started.</summary>
    public void MarkFailed(string reason)
    {
        _failure = string.IsNullOrWhiteSpace(reason) ? "unknown failure" : reason;
    }

    /// <summary>Sets the host's bypass decision, and tells the child so it can keep its state.</summary>
    public void SetBypass(bool bypass)
    {
        _bypass = bypass;
        _client.SetBypass(bypass);
    }

    /// <summary>
    /// Allocates the planar scratch buffers and asks the child to configure the plugin.
    /// </summary>
    /// <remarks>
    /// The only method here that allocates, matching the engine's contract. The format is what the
    /// plugin needs before it can report a latency or a tail, so both are read back afterwards.
    /// </remarks>
    public override void Prepare(DspFormat format)
    {
        // The base records the format, which is what resolves a manual latency correction from
        // milliseconds into frames at the right rate. Skipping it would leave the correction
        // resolved at the default rate.
        base.Prepare(format);
        _format = format;

        int samples = format.SampleCount(format.MaxBlockFrames);
        if (_planarIn.Length < samples)
        {
            _planarIn = new float[samples];
            _planarOut = new float[samples];
        }

        _prepared = false;
        _latencyKnown = false;
        _latencySamples = 0;
        _tailBlocksDeclared = 0;

        if (!_client.Configure(format.SampleRate, format.Channels, format.MaxBlockFrames))
        {
            _failure = "the bridge could not configure the plugin";
            return;
        }

        _latencySamples = _client.LatencySamples;
        _latencyKnown = _client.LatencyKnown;
        _tailBlocksDeclared = _client.TailBlocks;
        _failure = null;
        _prepared = true;
    }

    /// <summary>
    /// Sends one block across the process boundary and brings the result back, in place.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The engine's layout is interleaved; a VST3 processor's is one buffer per channel. The block
    /// is split on the way out and merged on the way back, which is the same translation the
    /// in-process stage performs — the boundary is invisible to the engine.
    /// </para>
    /// <para>
    /// A child that does not answer raises, and that is deliberate: the engine's fault containment
    /// is driven by an exception escaping a stage. A dead or hung child therefore behaves exactly
    /// like a plugin that faulted in process — the stage leaves the chain, that block is silenced,
    /// the rest of the chain keeps running, and the engine stays in one of its five states.
    /// </para>
    /// </remarks>
    public override void Process(float[] buffer, int offset, int frames)
    {
        if (!_prepared || frames <= 0)
        {
            return;
        }

        int channels = _format.Channels;
        int samples = frames * channels;

        if (_planarIn.Length < samples || _planarOut.Length < samples)
        {
            throw new InvalidOperationException(
                $"remote plugin stage '{_name}' was not prepared for {frames} frames");
        }

        for (int frame = 0; frame < frames; frame++)
        {
            int sourceIndex = offset + frame * channels;
            for (int channel = 0; channel < channels; channel++)
            {
                _planarIn[channel * frames + frame] = buffer[sourceIndex + channel];
            }
        }

        if (!_client.ExchangeAudio(_planarIn, _planarOut, frames, channels))
        {
            throw new PluginBridgeException(
                $"plugin stage '{_name}' did not answer within "
                + $"{PluginBridgeProtocol.AudioExchangeTimeoutMs} ms "
                + $"({(_client.IsAlive ? "the bridge is still running" : "the bridge process ended")})");
        }

        for (int frame = 0; frame < frames; frame++)
        {
            int destinationIndex = offset + frame * channels;
            for (int channel = 0; channel < channels; channel++)
            {
                buffer[destinationIndex + channel] = _planarOut[channel * frames + frame];
            }
        }
    }

    /// <summary>Frees the scratch buffers, as the Disabled state requires (§10.2).</summary>
    public override void Release()
    {
        _planarIn = [];
        _planarOut = [];
        _prepared = false;
        _latencyKnown = false;
        _latencySamples = 0;
        _tailBlocksDeclared = 0;
    }

    /// <summary>
    /// Tells the child its input has stopped, so its tail counter starts from a full count.
    /// </summary>
    /// <remarks>
    /// The request travels with the next audio exchange, so re-arming costs no round trip. Without
    /// it a reverb's ring-out would be cut off the moment the music stopped, because the counter
    /// would have been spent during the music.
    /// </remarks>
    public override void BeginTail() => _client.RearmTailOnNextBlock();

    /// <summary>
    /// Clears the plugin's internal state in the child without recreating it.
    /// </summary>
    /// <remarks>
    /// Fault recovery. Recreating the instance would mean running the crash-prone creation path in
    /// response to a fault, which is the opposite of what a recovery should risk.
    /// </remarks>
    public override void Reset()
    {
        if (_client.Reset())
        {
            _latencySamples = _client.LatencySamples;
            _latencyKnown = _client.LatencyKnown;
            _tailBlocksDeclared = _client.TailBlocks;
        }
    }

    // ------------------------------------------------------------------
    // Preset state (control plane)
    // ------------------------------------------------------------------

    /// <inheritdoc />
    /// <remarks>
    /// Both the binary and the class live in the child, so both are read from the client: the
    /// stage's own name is a display string, not an identity a snapshot could reload.
    /// </remarks>
    public string? PluginBinaryPath => _client.LoadedBinaryPath;

    /// <inheritdoc />
    public string? PluginClassId => PluginClass?.ClassId;

    /// <inheritdoc />
    public byte[]? CaptureState() => _client.GetState();

    /// <inheritdoc />
    public bool RestoreState(byte[] state) => _client.SetState(state);

    /// <summary>
    /// Frees the scratch buffers. The child process belongs to whoever started it, so it is not
    /// ended here.
    /// </summary>
    public override void Dispose() => Release();
}
