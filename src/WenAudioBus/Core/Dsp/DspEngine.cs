using System.Threading;

namespace WenAudioBus.Core.Dsp;

/// <summary>
/// The V2 DSP engine: an ordered chain of stages with the constitution's five-state
/// lifecycle, plugin-report-driven tail handling, per-stage fault isolation and
/// allocation-free processing.
/// </summary>
/// <remarks>
/// <para>
/// <b>Lifecycle.</b> The states are exactly the five the amendment fixes in §11.1 —
/// <see cref="DspState.Disabled"/>, <see cref="DspState.Ready"/>, <see cref="DspState.Active"/>,
/// <see cref="DspState.Tail"/>, <see cref="DspState.Standby"/> — and the transitions follow
/// §11.3. They are implemented in one place, <see cref="ProcessInto"/>, so the whole machine can
/// be read and verified without chasing call sites.
/// </para>
/// <para>
/// <b>Ready versus Standby.</b> §11.3 allows either after the input stops. The engine chooses
/// <see cref="DspState.Standby"/>, because §11.2 defines Standby as the state that keeps plugin
/// state and rebuilds on demand — which is the "automatic start and sleep on demand" that §15.1
/// requires. <see cref="DspState.Ready"/> is the state a freshly configured chain waits in.
/// </para>
/// <para>
/// <b>How "input stopped" is decided.</b> §11.3.2 forbids deciding it from a fixed delay alone and
/// §11.3.3 forbids deciding it from a single level threshold alone, so the engine requires
/// independent evidence to agree:
/// </para>
/// <list type="number">
/// <item><description>a <b>windowed</b> level detector with hysteresis — quiet has to be sustained,
/// and any signal resets it immediately, so this is a confirmation window on an event rather than a
/// timer that fires;</description></item>
/// <item><description>the <b>host's transport signal</b> (<see cref="SetSourceActive"/>): while the
/// host reports the source as active, the engine refuses to call the input stopped no matter how
/// quiet the samples are;</description></item>
/// <item><description>the <b>plugins' tail reports</b> — the engine will not leave
/// <see cref="DspState.Tail"/> until every enabled stage reports that it has finished ringing.</description></item>
/// </list>
/// <para>
/// No one of these can stop processing on its own, which is exactly what the amendment demands.
/// </para>
/// <para>
/// <b>Bypass is not disable.</b> <see cref="SetBypass"/> keeps the instance, its state and its
/// resources — audio simply does not pass through. Disabling a stage (or ending up with no enabled
/// stage) releases runtime resources, as §10.3 requires. The two have opposite answers to "may the
/// resources be freed?" and are implemented as opposite things.
/// </para>
/// <para>
/// <b>Faults are a chain condition, not a state.</b> §11.1 fixes five states, so a fault does not
/// get a sixth. When a stage throws, that stage is taken out of the chain, the one block is emitted
/// as silence, and the fault is counted and named. The remaining stages keep working, so a
/// misbehaving plugin degrades the chain instead of taking audio down. <see cref="ResetChain"/>
/// puts the faulted stage back.
/// </para>
/// <para>
/// <b>Threading.</b> The control thread calls everything except <see cref="ProcessInto"/>; those
/// calls are serialised by an internal gate and are expected to be rare. The audio thread calls
/// <see cref="ProcessInto"/> only: that path takes no lock, allocates nothing and never blocks.
/// </para>
/// </remarks>
internal sealed class DspEngine : IDisposable
{
    /// <summary>
    /// How long the level detector must see continuous quiet before it confirms it. This is a
    /// confirmation window on an event, not the sleep decision itself: the host transport signal
    /// and the plugins' tail reports are equally required. §11.3.2 forbids making a fixed delay the
    /// sole basis for stopping.
    /// </summary>
    public const double DefaultQuietConfirmMs = 200.0;

    /// <summary>
    /// Below this magnitude a sample counts as silence. Chosen to sit far under the noise floor of
    /// 16-bit audio (about 3.05e-5) while staying clear of denormals.
    /// </summary>
    public const double SilenceFloor = 1e-7;

    private readonly object _controlGate = new();
    private readonly double _quietConfirmMs;

    /// <summary>
    /// The chain and its fault flags. The two arrays are read by the audio thread without a lock,
    /// so they are a pair that must never be observed out of step: the invariant is that
    /// <c>_faultDisabled.Length &gt;= _stages.Length</c> at every instant, and both writers publish
    /// in the order that keeps it true (see <see cref="AttachCore"/> and <see cref="UnloadCore"/>).
    /// </summary>
    private IDspStage[] _stages = Array.Empty<IDspStage>();
    private bool[] _faultDisabled = Array.Empty<bool>();
    private DspFormat _format = DspFormat.Default;

    /// <summary>
    /// Whether the engine owns the attached stages, and may therefore dispose them. Set by
    /// <see cref="Configure"/> and <see cref="Borrow"/>, which are the only two ways in.
    /// </summary>
    private bool _ownsStages;

    private int _stateRaw = (int)DspState.Disabled;
    private volatile bool _bypass;
    private volatile bool _disposed;

    /// <summary>-1 = the host has not said, 0 = host reports the source stopped, 1 = host reports it active.</summary>
    private int _sourceActive = -1;

    private long _quietFrames;
    private int _quietConfirmFrames = 1;

    private int _enabledStageCount;
    private int _faultCount;
    private int _faultedStageCount;
    private string? _lastFaultedStage;

    private long _blocksProcessed;
    private long _tailTransitions;
    private long _standbyTransitions;

    /// <summary>Raised after every state change, with the reason. May fire on either thread.</summary>
    public event Action<DspState, DspState, string>? OnTransition;

    public DspEngine(double quietConfirmMs = DefaultQuietConfirmMs)
    {
        _quietConfirmMs = quietConfirmMs > 0 ? quietConfirmMs : DefaultQuietConfirmMs;
    }

    /// <summary>Current lifecycle state.</summary>
    public DspState State => (DspState)Volatile.Read(ref _stateRaw);

    /// <summary>True while the chain is bypassed. Bypass retains every resource.</summary>
    public bool IsBypassed => _bypass;

    /// <summary>The confirmation window the level detector uses, in milliseconds.</summary>
    public double QuietConfirmMs => _quietConfirmMs;

    /// <summary>How many faults have been isolated since the last reset.</summary>
    public int FaultCount => Volatile.Read(ref _faultCount);

    /// <summary>How many stages are currently out of the chain because they faulted.</summary>
    public int FaultedStageCount => Volatile.Read(ref _faultedStageCount);

    /// <summary>The name of the most recently isolated stage, or null.</summary>
    public string? LastFaultedStage => _lastFaultedStage;

    /// <summary>Frames emitted by the most recent <see cref="ProcessInto"/> call.</summary>
    public int LastOutputFrames { get; private set; }

    /// <summary>Buffers currently held by the engine and its active stages. Zero when Disabled.</summary>
    public int LiveBufferCount { get; private set; }

    /// <summary>How long the input has been continuously quiet, in milliseconds.</summary>
    public double QuietMs => _format.FramesToMilliseconds((int)Math.Min(_quietFrames, int.MaxValue));

    /// <summary>Blocks processed since construction. Diagnostics only.</summary>
    public long BlocksProcessed => Volatile.Read(ref _blocksProcessed);

    /// <summary>How many times the engine has entered the tail state.</summary>
    public long TailTransitions => Volatile.Read(ref _tailTransitions);

    /// <summary>How many times the engine has gone to standby.</summary>
    public long StandbyTransitions => Volatile.Read(ref _standbyTransitions);

    /// <summary>Stages in the configured chain, enabled or not.</summary>
    public int StageCount => Volatile.Read(ref _stages).Length;

    /// <summary>Stages that actually take part in processing: enabled by the host and not faulted.</summary>
    public int ActiveStageCount
    {
        get
        {
            var (stages, faulted, count) = ReadChain();
            int active = 0;
            for (int i = 0; i < count; i++)
            {
                if (stages[i].Enabled && !faulted[i])
                {
                    active++;
                }
            }

            return active;
        }
    }

    /// <summary>Stages the host has enabled, whether or not the engine has taken one out after a fault.</summary>
    public int EnabledStageCount => _enabledStageCount;

    /// <summary>The format the chain was configured with.</summary>
    public DspFormat Format => _format;

    /// <summary>
    /// The chain's total latency in frames: the sum of every active stage's own contribution.
    /// V2-4 consumes this for delay compensation; a serial chain's total is the sum of its parts.
    /// </summary>
    public int TotalLatencyFrames
    {
        get
        {
            var (stages, faulted, count) = ReadChain();
            int total = 0;
            for (int i = 0; i < count; i++)
            {
                if (stages[i].Enabled && !faulted[i])
                {
                    total += stages[i].LatencySamples;
                }
            }

            return total;
        }
    }

    /// <summary>
    /// Whether every active stage reported a real latency. When false the UI must say
    /// "compensation is limited" rather than claim the chain is aligned (§13.2).
    /// </summary>
    public bool AllLatencyKnown
    {
        get
        {
            var (stages, faulted, count) = ReadChain();
            for (int i = 0; i < count; i++)
            {
                if (stages[i].Enabled && !faulted[i] && !stages[i].LatencyIsKnown)
                {
                    return false;
                }
            }

            return true;
        }
    }

    // ------------------------------------------------------------------
    // Control surface (control thread)
    // ------------------------------------------------------------------

    /// <summary>
    /// Attaches a chain and takes ownership of it. This is the only call that may allocate. Any
    /// previously attached chain the engine owned is disposed first, so configuring twice never
    /// leaks.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A chain with no enabled stage is legal and puts the engine straight into
    /// <see cref="DspState.Disabled"/>: §10.2 requires that state to hold no buffers and no
    /// processing loop, so nothing is allocated.
    /// </para>
    /// <para>
    /// Ownership matters here and is the one thing <see cref="Borrow"/> changes. A host that keeps
    /// plugin instances across chain edits must not hand them to something that disposes the
    /// previous set — that would destroy exactly what the edit was for — so it uses
    /// <see cref="Borrow"/> and stays responsible for the stages' lifetime.
    /// </para>
    /// </remarks>
    public void Configure(IEnumerable<IDspStage> stages, DspFormat format) =>
        AttachCore(stages, format, ownsStages: true);

    /// <summary>
    /// Attaches a chain the caller owns.
    /// </summary>
    /// <remarks>
    /// Identical to <see cref="Configure"/> except that neither the stages attached now nor the ones
    /// attached before are disposed by the engine. Re-attaching the same stages after a chain edit is
    /// therefore safe, which is what a plugin chain needs: editing a chain must not end the plugin
    /// instances the edit was meant to preserve.
    /// </remarks>
    public void Borrow(IEnumerable<IDspStage> stages, DspFormat format) =>
        AttachCore(stages, format, ownsStages: false);

    private void AttachCore(IEnumerable<IDspStage> stages, DspFormat format, bool ownsStages)
    {
        ArgumentNullException.ThrowIfNull(stages);
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_controlGate)
        {
            // The previous set is disposed only if the engine owned it. A borrowed set belongs to
            // whoever lent it.
            UnloadCore(disposeStages: _ownsStages);
            _ownsStages = ownsStages;

            var accepted = new List<IDspStage>();
            foreach (var stage in stages)
            {
                if (stage is not null)
                {
                    accepted.Add(stage);
                }
            }

            var chain = accepted.ToArray();
            var faults = new bool[chain.Length];

            // Published deliberately in this order. A reader takes the stages first and the flags
            // second, so a new, longer stage array made visible while the flags are still the old,
            // shorter one would leave the first block after an insert indexing past the end of the
            // flags. Publishing the flags first makes that combination unreachable. The failure it
            // used to cause is exactly why a chain could seem to need a bypass toggle or a restart
            // before it started working.
            Volatile.Write(ref _faultDisabled, faults);
            Volatile.Write(ref _stages, chain);

            _format = format;
            _quietConfirmFrames = Math.Max(
                1,
                (int)Math.Round(format.SampleRate * _quietConfirmMs / 1000.0));

            BuildOrDisable(ownsStages ? "configured" : "borrowed");
        }
    }

    /// <summary>
    /// Re-reads the stages' enabled flags after the host has enabled or disabled a plugin, and
    /// re-evaluates the lifecycle. The host never has to rebuild the chain to toggle one plugin.
    /// </summary>
    public void RefreshChain()
    {
        lock (_controlGate)
        {
            BuildOrDisable("chain refreshed");
        }
    }

    /// <summary>
    /// Tells the engine what the host knows about the source. Pass <c>null</c> when the host has no
    /// opinion, <c>false</c> when it knows the source has stopped, and <c>true</c> while it knows
    /// audio is still arriving.
    /// </summary>
    /// <remarks>
    /// While this reports <c>true</c> the engine will not treat quiet samples as "input stopped",
    /// which is what keeps §11.3.3 satisfied: the level detector is never the only voice.
    /// </remarks>
    public void SetSourceActive(bool? active)
    {
        lock (_controlGate)
        {
            _sourceActive = active switch { true => 1, false => 0, null => -1 };
        }
    }

    /// <summary>
    /// Bypasses or releases the chain. Bypassing never frees anything: it is a routing decision,
    /// not a lifecycle one, and it is deliberately not the same thing as disabling a stage.
    /// </summary>
    public void SetBypass(bool on)
    {
        lock (_controlGate)
        {
            _bypass = on;
        }
    }

    /// <summary>
    /// Recovers from a fault: clears the fault counters, resets every stage's internal state and
    /// puts the stages a fault had taken out back into the chain.
    /// </summary>
    public void ResetChain()
    {
        lock (_controlGate)
        {
            Interlocked.Exchange(ref _faultCount, 0);
            Interlocked.Exchange(ref _faultedStageCount, 0);
            _lastFaultedStage = null;

            for (int i = 0; i < _faultDisabled.Length; i++)
            {
                _faultDisabled[i] = false;
            }

            foreach (var stage in _stages)
            {
                try
                {
                    stage.Reset();
                }
                catch (Exception)
                {
                    // A stage that cannot reset must not stop the others from being reset.
                }
            }

            _quietFrames = 0;
            BuildOrDisable("chain reset");
        }
    }

    /// <summary>Drops the chain and every buffer, returning to <see cref="DspState.Disabled"/>.</summary>
    /// <remarks>
    /// Stages the engine owns are disposed; stages it borrowed are only released, and their lifetime
    /// stays with the caller.
    /// </remarks>
    public void Unload()
    {
        lock (_controlGate)
        {
            UnloadCore(disposeStages: _ownsStages);
            _ownsStages = false;
            Transition(DspState.Disabled, "chain unloaded");
        }
    }

    /// <summary>Equivalent to <see cref="Unload"/>. Safe to call more than once.</summary>
    public void Dispose()
    {
        lock (_controlGate)
        {
            if (_disposed)
            {
                return;
            }

            UnloadCore(disposeStages: _ownsStages);
            Transition(DspState.Disabled, "engine disposed");
            _disposed = true;
        }
    }

    // ------------------------------------------------------------------
    // Audio path (audio thread)
    // ------------------------------------------------------------------

    /// <summary>Processes a block in place. The block <b>is</b> the output.</summary>
    public void ProcessInto(float[] block, int frames)
    {
        ArgumentNullException.ThrowIfNull(block);

        var format = _format;
        int channels = format.Channels;

        // Never read or write past the end of the caller's buffer.
        int usableFrames = format.FramesIn(block.Length);
        if (frames > usableFrames)
        {
            frames = usableFrames;
        }

        if (frames <= 0)
        {
            LastOutputFrames = 0;
            return;
        }

        LastOutputFrames = frames;

        var state = State;

        // Disabled means nothing is built; audio passes through untouched. A mixer must never mute
        // the user by accident, so every non-processing path is transparent.
        if (state == DspState.Disabled)
        {
            return;
        }

        // Bypass: no stage is visited, so the output is bit-identical to the input.
        if (_bypass)
        {
            return;
        }

        int sampleCount = frames * channels;
        bool hasSignal = HasSignal(block, sampleCount);

        // --- evidence 1: the windowed level detector -------------------
        if (hasSignal)
        {
            _quietFrames = 0;
        }
        else
        {
            _quietFrames += frames;
        }

        // --- evidence 2: the host's transport signal -------------------
        // The level detector may only call the input stopped when the host is not asserting that it
        // is still live. Neither signal can stop processing by itself.
        bool inputStopped = _quietFrames >= _quietConfirmFrames && Volatile.Read(ref _sourceActive) != 1;

        switch (state)
        {
            case DspState.Ready:
            case DspState.Standby:
                if (!hasSignal)
                {
                    // Waiting for valid input: no work, and the block passes through untouched.
                    return;
                }

                Transition(DspState.Active, "valid input");
                break;

            case DspState.Active:
                if (inputStopped)
                {
                    // --- evidence 3: the plugins' own tail reports ---
                    //
                    // The decision uses the *declared* tail, not the remaining count. A stage is
                    // processed on every block while its input is still playing, so a remaining
                    // count that is decremented per block reaches zero during the music; asking
                    // "is anything left?" here would then answer no and stand the chain down
                    // without ever letting a reverb ring out. "Is a tail declared?" is the
                    // question that survives a long passage, and it is the one §11.3.7 means.
                    if (AnyTailDeclared())
                    {
                        // The tail starts now, so each stage re-arms its counter from its own
                        // declared value rather than from whatever the passage left.
                        ArmTails();
                        Transition(DspState.Tail, "input stopped, plugins still ringing");
                    }
                    else
                    {
                        Transition(DspState.Standby, "input stopped, no tail to finish");
                        return;
                    }
                }

                break;

            case DspState.Tail:
                if (hasSignal)
                {
                    Transition(DspState.Active, "signal returned");
                }
                else if (!AnyTailRemaining())
                {
                    // The plugins themselves said they are done; no timer decides this.
                    Transition(DspState.Standby, "tail finished");
                    return;
                }

                break;
        }

        Volatile.Write(ref _blocksProcessed, Volatile.Read(ref _blocksProcessed) + 1);

        var (stages, faulted, stageCount) = ReadChain();
        int maxBlockFrames = format.MaxBlockFrames;

        // Blocks larger than the agreed maximum are processed in chunks, in place. Chunking keeps
        // the engine correct for any block size without allocating.
        int offset = 0;
        int remaining = frames;
        while (remaining > 0)
        {
            int chunk = remaining < maxBlockFrames ? remaining : maxBlockFrames;

            for (int i = 0; i < stageCount; i++)
            {
                var stage = stages[i];
                if (!stage.Enabled || faulted[i])
                {
                    continue;
                }

                try
                {
                    stage.Process(block, offset, chunk);
                }
                catch (Exception)
                {
                    // One bad stage costs one block. It is taken out of the chain so it cannot
                    // fault again, the block is emitted as silence, and the rest of the chain
                    // keeps working: a plugin failure degrades the chain, it does not take audio
                    // down and it never touches the Control Plane (§10.1.8, §14.2.6).
                    IsolateFault(i, stage, faulted, block, sampleCount);
                    return;
                }
            }

            offset += chunk * channels;
            remaining -= chunk;
        }
    }

    // ------------------------------------------------------------------
    // Internals
    // ------------------------------------------------------------------

    /// <summary>
    /// The chain and its fault flags, taken as one reading on the audio thread, which holds no
    /// lock by design (§14.1).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A reader that takes both references through <c>Volatile.Read</c> cannot be moved before
    /// either of them, and the writers publish in an order that keeps the flags at
    /// least as long as the stages, so the pair is already consistent. The count is still the
    /// shorter of the two: indexing a block loop off the stage array alone is the one mistake in
    /// this file that costs silence rather than an exception.
    /// </para>
    /// </remarks>
    private (IDspStage[] Stages, bool[] Faulted, int Count) ReadChain()
    {
        var stages = Volatile.Read(ref _stages);
        var faulted = Volatile.Read(ref _faultDisabled);
        return (stages, faulted, Math.Min(stages.Length, faulted.Length));
    }

    /// <summary>
    /// Takes a faulting stage out of the chain, silences the block and records the fault. The
    /// lifecycle state is deliberately untouched: §11.1 fixes the state set at five, so a fault is
    /// a condition of the chain rather than a sixth state.
    /// </summary>
    private void IsolateFault(int index, IDspStage stage, bool[] faulted, float[]? block, int sampleCount)
    {
        // The flags handed in belong to the same reading as the stage, so the mark lands on the
        // array the chain is actually running with rather than on one swapped in behind it.
        if ((uint)index < (uint)faulted.Length)
        {
            faulted[index] = true;
        }

        _lastFaultedStage = stage.Name;
        Interlocked.Increment(ref _faultCount);
        Interlocked.Increment(ref _faultedStageCount);

        // A fault raised outside the processing loop has no block to silence, so the clear is
        // conditional rather than assumed.
        if (block is not null && sampleCount > 0)
        {
            Array.Clear(block, 0, sampleCount);
        }
    }

    /// <summary>
    /// Whether any live stage declared a tail, which is what decides if the Tail state is entered.
    /// </summary>
    /// <remarks>
    /// Uses the declared count rather than the remaining one on purpose — see the Active branch.
    /// A faulted stage is excluded: a stage that has been taken out of the chain must not be able
    /// to hold the engine in Tail.
    /// </remarks>
    private bool AnyTailDeclared()
    {
        var (stages, faulted, count) = ReadChain();
        for (int i = 0; i < count; i++)
        {
            if (stages[i].Enabled && !faulted[i] && stages[i].TailBlocksDeclared != 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Tells every live stage that its tail is starting, so each re-arms from its declared value.
    /// </summary>
    /// <remarks>
    /// A stage whose <see cref="IDspStage.BeginTail"/> throws is treated exactly like a faulting
    /// stage: it is isolated and the rest of the chain is unaffected. That keeps the rule that a
    /// plugin failure is a chain condition and never a reason to abandon the block.
    /// </remarks>
    private void ArmTails()
    {
        var (stages, faulted, count) = ReadChain();
        for (int i = 0; i < count; i++)
        {
            if (!stages[i].Enabled || faulted[i])
            {
                continue;
            }

            try
            {
                stages[i].BeginTail();
            }
            catch (Exception)
            {
                IsolateFault(i, stages[i], faulted, null, 0);
            }
        }
    }

    private bool AnyTailRemaining()
    {
        var (stages, faulted, count) = ReadChain();
        for (int i = 0; i < count; i++)
        {
            if (stages[i].Enabled && !faulted[i] && stages[i].TailRemainingBlocks != 0)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasSignal(float[] block, int sampleCount)
    {
        for (int i = 0; i < sampleCount; i++)
        {
            if (Math.Abs(block[i]) > SilenceFloor)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Recomputes the enabled set. With no enabled stage the engine goes to
    /// <see cref="DspState.Disabled"/> and releases everything (§10.2); otherwise it builds the
    /// chain and goes to <see cref="DspState.Ready"/>.
    /// </summary>
    private void BuildOrDisable(string reason)
    {
        int enabled = 0;
        foreach (var stage in _stages)
        {
            if (stage.Enabled)
            {
                enabled++;
            }
        }

        _enabledStageCount = enabled;

        if (enabled == 0)
        {
            foreach (var stage in _stages)
            {
                TryRelease(stage);
            }

            LiveBufferCount = 0;
            _quietFrames = 0;
            Transition(DspState.Disabled, $"{reason}: no enabled stage");
            return;
        }

        int buffers = 0;
        foreach (var stage in _stages)
        {
            if (!stage.Enabled)
            {
                continue;
            }

            try
            {
                stage.Prepare(_format);
                buffers += stage.BufferCount;
            }
            catch (Exception)
            {
                // A stage that cannot even prepare is left out rather than allowed to be fatal.
                stage.Release();
            }
        }

        LiveBufferCount = buffers;
        _quietFrames = 0;
        Transition(DspState.Ready, $"{reason}: {enabled} enabled stage(s)");
    }

    private void UnloadCore(bool disposeStages)
    {
        foreach (var stage in _stages)
        {
            TryRelease(stage);

            if (disposeStages)
            {
                try
                {
                    stage.Dispose();
                }
                catch (Exception)
                {
                    // Cleanup must never throw; the chain is going away regardless.
                }
            }
        }

        // The reverse of AttachCore's order, for the same invariant: the flags may be longer than
        // the stages, never shorter, so the stage array shrinks first. A reader caught between the
        // two sees no stages and a full-length flag array, which is a no-op loop rather than an
        // index past the end.
        Volatile.Write(ref _stages, Array.Empty<IDspStage>());
        Volatile.Write(ref _faultDisabled, Array.Empty<bool>());
        _enabledStageCount = 0;
        LiveBufferCount = 0;
        _quietFrames = 0;
        _bypass = false;
        _lastFaultedStage = null;
    }

    private static void TryRelease(IDspStage stage)
    {
        try
        {
            stage.Release();
        }
        catch (Exception)
        {
            // As above.
        }
    }

    private void Transition(DspState to, string reason)
    {
        var from = (DspState)Volatile.Read(ref _stateRaw);
        if (from == to)
        {
            return;
        }

        Volatile.Write(ref _stateRaw, (int)to);

        if (to == DspState.Tail)
        {
            Interlocked.Increment(ref _tailTransitions);
        }
        else if (to == DspState.Standby)
        {
            Interlocked.Increment(ref _standbyTransitions);
        }

        OnTransition?.Invoke(from, to, reason);
    }
}
