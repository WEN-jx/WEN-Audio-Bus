using System.Runtime.InteropServices;
using WenAudioBus.Core.Dsp;

namespace WenAudioBus.Core.Plugins;

/// <summary>
/// The status a live plugin instance reports back to the engine between blocks.
/// </summary>
/// <remarks>
/// This is the only channel the native side has to tell the managed engine something at block
/// granularity, so it is a single atomic word rather than several properties read separately.
/// Reading tail and fault as two independent fields would let the engine observe a state that
/// never existed.
/// </remarks>
internal static class PluginInstanceStatus
{
    /// <summary>Nothing unusual: the instance is processing normally.</summary>
    public const int Ok = 0;

    /// <summary>The instance could not be prepared and must not be processed.</summary>
    public const int NotReady = 1;

    /// <summary>The instance reported an error during processing and must be taken out of the chain.</summary>
    public const int Faulted = 2;

    /// <summary>The instance was released and must not be touched again.</summary>
    public const int Released = 3;
}

/// <summary>
/// A VST3 processor presented to the DSP engine as an ordinary stage.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this is a bridge rather than the plugin itself.</b> The engine's contract
/// (<see cref="IDspStage"/>) is in frames, single-precision, in place. A VST3 processor's
/// contract is in blocks of <c>float**</c> channel pointers, out of place, with a latency report
/// in samples and a tail report in samples. Something has to translate between the two, and that
/// translation is where every one of the amendment's plugin-facing requirements is actually met:
/// </para>
/// <list type="bullet">
/// <item><description>§13.2 — <see cref="LatencyIsKnown"/> is false until the plugin has actually
/// been asked, so an unreported latency surfaces as "compensation limited" rather than as a
/// silent zero;</description></item>
/// <item><description>§11.3.7 — <see cref="TailRemainingBlocks"/> is the plugin's own
/// <c>getTailSamples()</c> converted to blocks and counted down as the tail is consumed, never a
/// host timer;</description></item>
/// <item><description>§10.3 — <see cref="Enabled"/> is the host's bypass decision, and it is
/// deliberately <b>not</b> wired to <c>setProcessing</c>: bypassing keeps the instance alive and
/// keeps its reported latency, which is what makes the chain's alignment unchanged across a
/// bypass toggle;</description></item>
/// <item><description>§14.2 — processing does not allocate, does not lock, does not touch a file
/// and does not call into a GUI.</description></item>
/// </list>
/// <para>
/// <b>What this class does not do.</b> It does not load the module, create the instance, or
/// decide when to do either. Those are the manager's job, deliberately: they are the operations
/// that can crash, and keeping them out of the audio path is the whole point of the split.
/// </para>
/// </remarks>
internal sealed class Vst3PluginStage : DspStage, IDisposable, IBypassableStage, IPluginStateStage, IPluginParameterStage
{
    /// <summary>Silence sample flags: bit 0 is the input, bit 1 is the output.</summary>
    private const ulong SilenceInput = 1UL;

    private readonly string _name;
    private readonly string _instanceKey;

    private Vst3ProcessorInstance? _instance;
    private string? _failure;

    private float[] _interleavedIn = Array.Empty<float>();
    private float[] _interleavedOut = Array.Empty<float>();

    private int _latencySamples;
    private bool _latencyKnown;
    private int _tailBlocksRemaining;
    private int _tailBlocksDeclared;
    private DspFormat _format = DspFormat.Default;
    private bool _prepared;
    private volatile bool _bypass;

    /// <param name="name">Display name, normally the plugin's own class name.</param>
    /// <param name="instanceKey">Stable key identifying the instance, used in diagnostics.</param>
    public Vst3PluginStage(string name, string instanceKey)
    {
        _name = string.IsNullOrWhiteSpace(name) ? "plugin" : name;
        _instanceKey = instanceKey ?? string.Empty;
    }

    /// <inheritdoc />
    public override string Name => _name;

    /// <summary>The key that identifies this instance in the host's own bookkeeping.</summary>
    public string InstanceKey => _instanceKey;

    /// <summary>
    /// The host's bypass decision for this plugin.
    /// </summary>
    /// <remarks>
    /// Kept as a flag on the stage rather than by dropping the stage, so that bypassing does not
    /// free the instance (§10.3). The engine consults this before calling
    /// <see cref="Process"/>, and a bypassed stage is skipped without its resources being touched.
    /// </remarks>
    /// <inheritdoc />
    public override bool Enabled => !_bypass;

    /// <inheritdoc />
    /// <remarks>
    /// The same flag <see cref="Enabled"/> is derived from, exposed through the interface the chain
    /// uses to bypass any stage uniformly. For a plugin stage the engine's "not enabled" and the
    /// host's "bypassed" are the same routing decision; what §10.3 requires to stay different is
    /// <i>bypass</i> from <i>disable</i>, and that difference lives in whether the manager destroys
    /// the instance — <see cref="SetBypass"/> never does.
    /// </remarks>
    public bool Bypassed => _bypass;

    /// <inheritdoc />
    /// <remarks>
    /// Reported under the name the base class fixes, so that the host's manual latency correction
    /// in <see cref="DspStage.LatencySamples"/> cannot be stepped around by a plugin stage.
    /// </remarks>
    protected override int ReportedLatencySamples => _latencySamples;

    /// <inheritdoc />
    protected override bool ReportedLatencyIsKnown => _latencyKnown;

    /// <inheritdoc />
    public override int TailRemainingBlocks => _tailBlocksRemaining;

    /// <inheritdoc />
    public override int BufferCount => _interleavedIn.Length > 0 ? 2 : 0;

    /// <summary>Raised when the attached plugin instance reports a parameter or preset change.</summary>
    public Action? StateChanged { get; set; }

    /// <summary>Whether a live native instance is currently attached.</summary>
    public bool HasInstance => _instance is not null;

    /// <summary>The live instance, for the host that opens its editor.</summary>
    /// <remarks>
    /// The instance belongs to the manager; handing it out lets a window host attach an
    /// <c>IPlugView</c> without the stage having to know anything about windows.
    /// </remarks>
    internal Vst3ProcessorInstance? Instance => _instance;

    /// <summary>The class this stage was created for, when it was created from a descriptor.</summary>
    public PluginClass? PluginClass { get; private set; }

    /// <summary>Why the slot is unusable, when instantiation failed.</summary>
    public string? Failure => _failure;

    /// <summary>
    /// Whether <see cref="Process"/> currently does anything at all.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The counterpart of <see cref="Failure"/>, and not the same fact. A stage can be in the chain,
    /// listed in the rack, carrying a plugin whose editor opens, and still be a pass-through: when
    /// the format was refused, or the instance was released, Process returns without reading the
    /// buffer. Nothing downstream can tell that apart from a plugin that simply has a flat setting.
    /// </para>
    /// <para>
    /// Written on whichever thread prepares the chain and read by the diagnostic; a bool load or
    /// store is atomic, so no torn read is possible, and a one-block staleness is harmless for
    /// something a human reads in a tooltip.
    /// </para>
    /// </remarks>
    public bool IsPrepared => _prepared;

    /// <summary>What the slot currently holds.</summary>
    public PluginSlotState SlotState
    {
        get
        {
            if (_failure is not null)
            {
                return PluginSlotState.Failed;
            }

            if (_instance is null)
            {
                return PluginSlotState.Empty;
            }

            return _bypass ? PluginSlotState.Bypassed : PluginSlotState.Active;
        }
    }

    /// <summary>
    /// Records that this slot could not be filled, so the track can report why rather than
    /// behaving as though nothing was ever added.
    /// </summary>
    public void MarkFailed(string reason)
    {
        _failure = string.IsNullOrWhiteSpace(reason) ? "unknown failure" : reason;
        _instance = null;
    }

    /// <summary>Associates the stage with the class it represents.</summary>
    public void SetPluginClass(PluginClass pluginClass) => PluginClass = pluginClass;

    /// <summary>How many tail blocks the plugin declared after the last prepare.</summary>
    /// <remarks>
    /// The declared value, not the remaining one. The engine asks this to decide whether a tail
    /// exists at all; the remaining count cannot answer that, because the stage is processed
    /// throughout the music and would have counted itself down to zero long before the music
    /// stopped.
    /// </remarks>
    public override int TailBlocksDeclared => _tailBlocksDeclared;

    /// <summary>Sets the host's bypass state. Bypass never releases the instance.</summary>
    public void SetBypass(bool bypass) => _bypass = bypass;

    /// <summary>
    /// Attaches the live native instance owned by the manager.
    /// </summary>
    /// <remarks>
    /// The stage does not own the instance and does not create or destroy it. When the manager
    /// detaches the instance the stage stops reporting latency and tail, which puts the engine
    /// back into "cannot compensate" rather than leaving stale numbers behind.
    /// </remarks>
    public void Attach(Vst3ProcessorInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        _instance = instance;
        instance.StateChanged = () => StateChanged?.Invoke();
    }

    /// <summary>Detaches the instance without touching it. Used when the manager takes it back.</summary>
    public void Detach()
    {
        if (_instance is not null)
        {
            _instance.StateChanged = null;
        }

        _instance = null;
        _latencyKnown = false;
        _latencySamples = 0;
        _tailBlocksRemaining = 0;
        _tailBlocksDeclared = 0;
    }

    /// <summary>
    /// Allocates the interleaved scratch buffers and configures the plugin for this format.
    /// </summary>
    /// <remarks>
    /// This is the only method on the stage that allocates, which is what the engine's contract
    /// promises: <see cref="Process"/> is called on the audio thread and must not allocate.
    /// </remarks>
    public override void Prepare(DspFormat format)
    {
        // The base records the format, which is what resolves a manual latency correction from
        // milliseconds into frames at the right rate. Skipping it would leave the correction
        // resolved at the default rate — a silent misalignment on any non-48 kHz device.
        base.Prepare(format);
        _format = format;

        int samples = format.SampleCount(format.MaxBlockFrames);
        if (_interleavedIn.Length < samples)
        {
            _interleavedIn = new float[samples];
            _interleavedOut = new float[samples];
        }

        _prepared = false;
        _latencyKnown = false;
        _latencySamples = 0;
        _tailBlocksRemaining = 0;
        _tailBlocksDeclared = 0;

        var instance = _instance;
        if (instance is null)
        {
            // Said out loud rather than returned from silently: an instance that is gone leaves
            // the stage in the chain and the rack showing the plugin, and Process then does
            // nothing at all. "Loaded" and "processing" are different facts, and this is the only
            // place that can tell them apart.
            _failure = "the plugin instance is no longer available";
            return;
        }

        // The plugin must be told the format before it can report latency or a tail.
        if (!instance.Configure(format))
        {
            // The reason was already written down by the instance and then dropped here, which is
            // what made a refused format look identical to a working plugin: the stage stayed in
            // the chain, Process returned without touching the buffer, and the only symptom was
            // that the sound never changed. Carrying it up is the whole fix.
            _failure = instance.ConfigureFailure ?? "the plugin refused the audio format";
            return;
        }

        _latencySamples = instance.LatencySamples;
        _latencyKnown = instance.LatencyIsKnown;

        _tailBlocksDeclared = instance.TailSamples <= 0
            ? 0
            : (int)Math.Ceiling((double)instance.TailSamples / Math.Max(1, format.MaxBlockFrames));

        // A plugin that declares a tail is, by definition, not done when its input stops. The
        // engine reads this as evidence 3 and will not leave Tail until this reaches zero.
        _tailBlocksRemaining = _tailBlocksDeclared;

        _failure = null;
        _prepared = true;
    }

    /// <summary>
    /// Runs one chunk of interleaved audio through the plugin, in place.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The plugin's own API takes de-interleaved channel pointers, so the block is split on the
    /// way in and merged on the way out. Both buffers are pre-allocated in
    /// <see cref="Prepare"/>, so this method is allocation-free, lock-free and does no I/O.
    /// </para>
    /// <para>
    /// A plugin that is not ready, has been released, or reports a fault causes an exception.
    /// That is not treated as an ordinary condition: it is the signal the engine uses to isolate
    /// this stage and keep the rest of the chain running, which is what §14.2.6 requires.
    /// </para>
    /// </remarks>
    public override void Process(float[] buffer, int offset, int frames)
    {
        var instance = _instance;
        if (instance is null || !_prepared || frames <= 0)
        {
            return;
        }

        int channels = _format.Channels;
        int samples = frames * channels;
        if (_interleavedIn.Length < samples || _interleavedOut.Length < samples)
        {
            throw new InvalidOperationException(
                $"plugin stage '{_name}' was not prepared for {frames} frames");
        }

        // Split the interleaved engine block into the plugin's per-channel layout.
        for (int frame = 0; frame < frames; frame++)
        {
            int sourceIndex = offset + frame * channels;
            for (int channel = 0; channel < channels; channel++)
            {
                _interleavedIn[channel * frames + frame] = buffer[sourceIndex + channel];
            }
        }

        var outcome = instance.Process(_interleavedIn, _interleavedOut, frames, channels);

        switch (outcome.Status)
        {
            case Vst3ProcessStatus.Success:
                break;

            case Vst3ProcessStatus.NotReady:
                throw new InvalidOperationException(
                    $"plugin stage '{_name}' is not ready to process");

            case Vst3ProcessStatus.Faulted:
                throw new InvalidOperationException(
                    $"plugin stage '{_name}' reported a processing fault: {outcome.Detail}");

            default:
                throw new InvalidOperationException(
                    $"plugin stage '{_name}' returned unknown status {outcome.Status}");
        }

        // Merge the plugin's output back into the engine's interleaved block.
        for (int frame = 0; frame < frames; frame++)
        {
            int destinationIndex = offset + frame * channels;
            for (int channel = 0; channel < channels; channel++)
            {
                buffer[destinationIndex + channel] = _interleavedOut[channel * frames + frame];
            }
        }

        // Evidence 3, decremented only after the block has actually been produced. Counting the
        // tail down before the audio is written would end the tail one block early.
        if (_tailBlocksRemaining > 0)
        {
            _tailBlocksRemaining--;
        }
    }

    /// <summary>Frees the scratch buffers, as the Disabled state requires (§10.2).</summary>
    public override void Release()
    {
        _interleavedIn = Array.Empty<float>();
        _interleavedOut = Array.Empty<float>();
        _prepared = false;
        _latencyKnown = false;
        _latencySamples = 0;
        _tailBlocksRemaining = 0;
        _tailBlocksDeclared = 0;
    }

    /// <summary>
    /// Clears the plugin's internal state and restarts its tail accounting, without freeing
    /// buffers and without recreating the instance.
    /// </summary>
    /// <remarks>
    /// This is fault recovery. Recreating the instance would be the other option, but that means
    /// running the crash-prone creation path in response to a fault, which is the opposite of
    /// what a recovery should risk.
    /// </remarks>
    public override void Reset()
    {
        _tailBlocksRemaining = _tailBlocksDeclared;

        var instance = _instance;
        if (instance is not null && _prepared)
        {
            instance.ResetProcessing();
            _latencySamples = instance.LatencySamples;
            _latencyKnown = instance.LatencyIsKnown;
        }
    }

    /// <summary>
    /// Restarts the tail counter so the plugin gets a fresh chance to ring out.
    /// </summary>
    /// <remarks>
    /// Called by the engine at the moment the Tail state is entered. Without it the counter would
    /// already be spent by the time the music stopped, because the stage is processed on every
    /// block while the input is still playing.
    /// </remarks>
    public override void BeginTail() => _tailBlocksRemaining = _tailBlocksDeclared;

    /// <summary>Alias of <see cref="BeginTail"/>, kept for callers that name the intent.</summary>
    public void RearmTail() => BeginTail();

    // ------------------------------------------------------------------
    // Preset state (control plane)
    // ------------------------------------------------------------------

    /// <inheritdoc />
    /// <remarks>
    /// Read from the live instance rather than stored at construction: the manager attaches the
    /// instance after the stage exists, and a stage that cached the path would keep pointing at a
    /// plugin it no longer holds.
    /// </remarks>
    public string? PluginBinaryPath => _instance?.BinaryPath;

    /// <inheritdoc />
    public string? PluginClassId => PluginClass?.ClassId;

    /// <inheritdoc />
    public byte[]? CaptureState() => _instance?.CaptureControllerState();

    /// <inheritdoc />
    public bool RestoreState(byte[] state) => _instance?.RestoreControllerState(state) ?? false;

    // ------------------------------------------------------------------
    // Parameters and the editor (control plane)
    // ------------------------------------------------------------------

    /// <inheritdoc />
    /// <remarks>
    /// An empty list is a normal answer: a plugin with no instance, or one whose controller does not
    /// publish parameters, has nothing to show. The UI renders that as "no parameters" rather than
    /// as an error, because it is not one.
    /// </remarks>
    public IReadOnlyList<PluginParameterInfo> ReadParameters(int limit = 512) =>
        _instance?.ReadParameters(limit) ?? [];

    /// <inheritdoc />
    public double GetParameter(uint id) => _instance?.GetParameter(id) ?? 0.0;

    /// <inheritdoc />
    /// <remarks>
    /// The value goes to the controller and onto the parameter queue the processor reads with the
    /// next block — the ABI's own channel. It used to be copied as a whole serialised state into
    /// the processor, which worked only for plugins that accept <c>setState</c> mid-stream, cost a
    /// full round trip per slider tick, gave up silently above 256 KB, and reset whatever internal
    /// state the plugin kept. The gate is still taken because the controller call comes from the
    /// UI thread while a block may be in flight.
    /// </remarks>
    public bool SetParameter(uint id, double normalized)
    {
        if (_instance is null)
        {
            return false;
        }

        lock (DspProcessGate.Gate)
        {
            return _instance.SetParameter(id, normalized);
        }
    }

    /// <summary>
    /// Creates the plugin's own editor and returns its window handle, for the host to parent.
    /// </summary>
    /// <remarks>
    /// The host owns the parenting: the view is a child window the plugin drew, and putting it
    /// inside WEN's window is a host decision the plugin must not make. Returning a handle rather
    /// than showing the view is what keeps that decision here.
    /// </remarks>
    public bool TryCreateView(string name, out IntPtr view) => _instance?.TryCreateView(name, out view) ?? Fail(out view);

    private static bool Fail(out IntPtr view)
    {
        view = IntPtr.Zero;
        return false;
    }

    /// <summary>
    /// Detaches the instance and frees the scratch buffers. The instance itself is not destroyed
    /// here: its lifetime belongs to the manager that created it.
    /// </summary>
    public override void Dispose()
    {
        if (_instance is not null)
        {
            _instance.StateChanged = null;
        }

        _instance = null;
        Release();
    }
}
