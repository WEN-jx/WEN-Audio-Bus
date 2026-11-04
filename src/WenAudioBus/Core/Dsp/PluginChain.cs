namespace WenAudioBus.Core.Dsp;

/// <summary>
/// One position in a chain: the stage occupying it, and the host's decisions about it.
/// </summary>
/// <remarks>
/// The slot exists so the chain can be addressed by a stable key rather than by index. A reorder
/// moves slots, and an index-based host would then be talking about a different plugin than it
/// meant to; the key is the plugin's identity and does not move.
/// </remarks>
internal sealed class PluginChainSlot
{
    internal PluginChainSlot(string instanceKey, DspStage stage)
    {
        InstanceKey = instanceKey;
        Stage = stage;
    }

    /// <summary>Stable key for this position, chosen by the host. Never empty, never reused.</summary>
    public string InstanceKey { get; }

    /// <summary>The stage itself. The chain owns it and disposes it when the slot is removed.</summary>
    public DspStage Stage { get; }

    /// <summary>The stage's display name, normally the plugin's own class name.</summary>
    public string Name => Stage.Name;

    /// <summary>Position in the chain, counted from zero. Maintained by the chain.</summary>
    public int Order { get; internal set; }

    /// <summary>Whether the stage takes part in processing.</summary>
    public bool IsEnabled => Stage.Enabled;

    /// <summary>Whether the stage can be bypassed at all.</summary>
    public bool SupportsBypass => Stage is IBypassableStage;

    /// <summary>
    /// Whether the host has bypassed the stage. False for a stage that cannot be bypassed, which is
    /// the honest answer: a gain stage has nothing to keep alive, so it has no bypass.
    /// </summary>
    public bool IsBypassed => Stage is IBypassableStage bypassable && bypassable.Bypassed;

    /// <summary>This stage's contribution to the chain's latency, in frames.</summary>
    public int LatencyFrames => Stage.LatencySamples;

    /// <summary>Whether that contribution is a real figure rather than a placeholder (§13.2).</summary>
    public bool LatencyIsKnown => Stage.LatencyIsKnown;

    /// <summary>Where that figure came from: the plugin, the user, or nobody.</summary>
    public LatencySource LatencySource => Stage.LatencySource;

    /// <summary>The user's correction in milliseconds, when there is one.</summary>
    public double? LatencyOverrideMs => Stage.LatencyOverrideMs;
}

/// <summary>
/// The ordered chain of stages that makes up one track's plugin path.
/// </summary>
/// <remarks>
/// <para>
/// <b>What it is for.</b> §13.1.5 requires the host to re-evaluate latency whenever the chain
/// changes in any of seven named ways. That requirement is easy to state and easy to break: each of
/// those edits happens somewhere different in the host, and any one of them could forget to look at
/// the latency again. So the edits are not scattered — every one of them is a method here, and every
/// one of them ends by re-evaluating and announcing the change. There is no other way to alter the
/// chain.
/// </para>
/// <para>
/// <b>Ownership.</b> The chain owns its stages; the engine borrows them. That is the opposite of
/// <see cref="DspEngine.Configure"/>, which disposes whatever it is given, and it has to be: a host
/// that edits a chain is trying to <i>keep</i> its plugin instances, so handing them to something
/// that disposes the previous set would destroy exactly what the edit was for. The engine's
/// borrowing entry point is <see cref="DspEngine.Borrow"/>.
/// </para>
/// <para>
/// <b>What it deliberately does not do.</b> It does not create instances, load modules or touch a
/// plugin's state — those belong to the plugin manager, and they are the operations that can crash.
/// A slot is handed a stage that already exists.
/// </para>
/// <para>
/// <b>Threading.</b> Control plane. Every mutation is serialised on an internal gate and raises
/// <see cref="Changed"/>; nothing here runs on the audio thread, and <see cref="BuildStages"/> is
/// the only member the audio path could ever be handed.
/// </para>
/// </remarks>
internal sealed class PluginChain : IDisposable
{
    private readonly object _gate = new();
    private readonly List<PluginChainSlot> _slots = new();
    private readonly Dictionary<string, PluginChainSlot> _byKey = new(StringComparer.Ordinal);

    private DspFormat _format = DspFormat.Default;
    private DspStage? _postStage;
    private int _trackBufferFrames;
    private bool _trackBufferKnown;
    private long _revision;
    private long _structuralRevision;
    private long _appliedStructuralRevision = -1;
    private long _appliedRevision = -1;
    private bool _disposed;

    /// <summary>
    /// Raised after every change that could move the chain's latency, with the reason and the new
    /// revision. §13.1.5's "re-evaluate latency" is the handler's job; the chain's job is to say
    /// that it happened, once, in one place.
    /// </summary>
    public event Action<PluginChainChange, long>? Changed;

    /// <summary>The slots in processing order.</summary>
    public IReadOnlyList<PluginChainSlot> Slots => _slots;

    /// <summary>The format the chain is currently prepared for.</summary>
    public DspFormat Format => _format;

    /// <summary>How many slots there are, enabled or not.</summary>
    public int Count => _slots.Count;

    /// <summary>
    /// Increments once per change. A host that has already applied a revision can tell whether it
    /// still has the current one, which is what makes "re-evaluate on change" checkable rather than
    /// merely intended.
    /// </summary>
    public long Revision => _revision;

    /// <summary>
    /// Whether the engine this chain was last handed to holds the chain as it is now.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Both revisions, not just the structural one: a new plugin needs a re-attach, a bypassed one
    /// only needs re-preparing, and a chain that is behind on either is a chain whose latest edit
    /// is not in the audio. That is the state a user describes as "the plugin does nothing", and
    /// until this existed there was no way to ask the question from outside.
    /// </para>
    /// <para>
    /// Read-only and control-plane: it takes the chain's own gate but changes nothing, so a
    /// diagnostic can ask as often as it likes.
    /// </para>
    /// </remarks>
    public bool IsAttached
    {
        get
        {
            lock (_gate)
            {
                return _appliedStructuralRevision == _structuralRevision
                    && _appliedRevision == _revision;
            }
        }
    }

    /// <summary>The chain's own latency in frames: the sum over the stages that take part.</summary>
    /// <remarks>
    /// Matches the engine's rule exactly for a chain with no faulted stage. A faulted stage is taken
    /// out by the engine alone, so after a fault the engine's total is the smaller, correct one;
    /// this figure is the chain's view before that happens.
    /// </remarks>
    public int PluginLatencyFrames
    {
        get
        {
            int total = 0;
            foreach (var slot in _slots)
            {
                if (slot.IsEnabled)
                {
                    total += slot.LatencyFrames;
                }
            }

            return total;
        }
    }

    /// <summary>Whether every enabled stage reported a real latency (§13.2).</summary>
    public bool AllPluginLatencyKnown
    {
        get
        {
            foreach (var slot in _slots)
            {
                if (slot.IsEnabled && !slot.LatencyIsKnown)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// The track buffer's contribution in frames, if the host has accounted for it.
    /// </summary>
    public int TrackBufferFrames => _trackBufferFrames;

    /// <summary>Whether the track buffer's contribution is known.</summary>
    public bool TrackBufferIsKnown => _trackBufferKnown;

    /// <summary>
    /// A stage appended after every plugin stage, owned by whoever set it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is where a track's delay compensation belongs. It is not a plugin, it contributes
    /// nothing to the chain's latency, and a user editing the chain must not be able to reorder or
    /// remove it — so it is not in the chain's own slot list. Keeping it here is what lets
    /// <see cref="ApplyTo"/> and <see cref="RefreshEngine"/> stay the only two ways an engine is
    /// configured from a chain: a track composes its engine the same way a bare chain does, and the
    /// structural-change logic applies to the whole composition rather than to half of it.
    /// </para>
    /// <para>
    /// Setting it counts as a structural change, because the engine's array changes.
    /// </para>
    /// </remarks>
    public DspStage? PostStage
    {
        get => _postStage;
        set
        {
            lock (_gate)
            {
                if (ReferenceEquals(_postStage, value))
                {
                    return;
                }

                _postStage = value;
                ReevaluateCore(PluginChainChange.BufferChanged);
            }
        }
    }

    /// <summary>
    /// How many stages the engine will visit: the enabled ones. A bypassed plugin stage reports
    /// itself as not enabled, so a bypass is already counted out here.
    /// </summary>
    public int EnabledStageCount
    {
        get
        {
            int count = 0;
            foreach (var slot in _slots)
            {
                if (slot.IsEnabled)
                {
                    count++;
                }
            }

            return count;
        }
    }

    // ------------------------------------------------------------------
    // Edits. Every one of them re-evaluates and announces (§13.1.5).
    // ------------------------------------------------------------------

    /// <summary>
    /// Inserts a stage at <paramref name="index"/>. The chain takes ownership of it.
    /// </summary>
    public PluginChainSlot Insert(int index, string instanceKey, DspStage stage)
    {
        ArgumentNullException.ThrowIfNull(stage);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (string.IsNullOrWhiteSpace(instanceKey))
        {
            throw new ArgumentException("a chain slot needs a non-empty key", nameof(instanceKey));
        }

        lock (_gate)
        {
            if (_byKey.ContainsKey(instanceKey))
            {
                throw new ArgumentException(
                    $"the chain already has a slot keyed '{instanceKey}'", nameof(instanceKey));
            }

            var slot = new PluginChainSlot(instanceKey, stage);
            int at = Math.Clamp(index, 0, _slots.Count);
            _slots.Insert(at, slot);
            _byKey[instanceKey] = slot;
            Renumber();
            ReevaluateCore(PluginChainChange.Inserted);
            return slot;
        }
    }

    /// <summary>Appends a stage. The chain takes ownership of it.</summary>
    public PluginChainSlot Append(string instanceKey, DspStage stage) =>
        Insert(Count, instanceKey, stage);

    /// <summary>
    /// Removes a slot and disposes its stage.
    /// </summary>
    /// <remarks>
    /// Disposing is the chain's right as the owner, and it is also what §10.2 requires once a stage
    /// is no longer in any chain: nothing may keep a buffer alive. For a plugin stage the dispose
    /// detaches the instance without destroying it — the instance belongs to the manager, which is
    /// the only thing that may end a plugin's life.
    /// </remarks>
    public bool Remove(string instanceKey)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_gate)
        {
            if (!_byKey.Remove(instanceKey, out var slot))
            {
                return false;
            }

            _slots.Remove(slot);
            Renumber();
            DisposeStage(slot.Stage);
            ReevaluateCore(PluginChainChange.Removed);
            return true;
        }
    }

    /// <summary>Moves a slot to another position, keeping its key, its stage and its state.</summary>
    public bool Move(int fromIndex, int toIndex)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_gate)
        {
            if (fromIndex < 0 || fromIndex >= _slots.Count
                || toIndex < 0 || toIndex >= _slots.Count
                || fromIndex == toIndex)
            {
                return false;
            }

            var slot = _slots[fromIndex];
            _slots.RemoveAt(fromIndex);
            _slots.Insert(toIndex, slot);
            Renumber();
            ReevaluateCore(PluginChainChange.Reordered);
            return true;
        }
    }

    /// <summary>Moves the slot with the given key to another position.</summary>
    public bool Move(string instanceKey, int toIndex)
    {
        lock (_gate)
        {
            // The lock is re-entrant, so the keyed lookup and the positional move are one atomic
            // edit rather than two that another thread could interleave.
            int from = IndexOfCore(instanceKey);
            return from >= 0 && Move(from, toIndex);
        }
    }

    /// <summary>
    /// Bypasses or un-bypasses a slot (§13.1.5 "Bypass").
    /// </summary>
    /// <remarks>
    /// Returns false when the stage cannot be bypassed at all, rather than silently doing nothing.
    /// A caller that believes it bypassed something must not be told otherwise by omission.
    /// </remarks>
    public bool SetBypass(string instanceKey, bool bypass)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_gate)
        {
            if (!_byKey.TryGetValue(instanceKey, out var slot) || slot.Stage is not IBypassableStage bypassable)
            {
                return false;
            }

            bypassable.SetBypass(bypass);
            ReevaluateCore(PluginChainChange.BypassChanged);
            return true;
        }
    }

    /// <summary>
    /// Records the user's correction of a stage's latency, in milliseconds (F-5).
    /// </summary>
    /// <remarks>
    /// This is the answer to a plugin that reports zero when it does not delay by zero. Passing null
    /// removes the correction and puts the plugin's own report back in charge.
    /// </remarks>
    public bool SetLatencyOverrideMs(string instanceKey, double? milliseconds)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_gate)
        {
            if (!_byKey.TryGetValue(instanceKey, out var slot))
            {
                return false;
            }

            slot.Stage.LatencyOverrideMs = milliseconds;
            ReevaluateCore(PluginChainChange.OverrideChanged);
            return true;
        }
    }

    /// <summary>
    /// Notes that the host enabled or disabled a stage outside this class (§13.1.5 "启用、禁用").
    /// </summary>
    /// <remarks>
    /// Enabling and disabling are the manager's decisions, because they can destroy an instance and
    /// the manager is what owns instances. The chain cannot perform them, but it must still be the
    /// thing that notices, or the latency would be re-evaluated by nobody.
    /// </remarks>
    public void NoteEnabledChanged() => Reevaluate(PluginChainChange.EnabledChanged);

    /// <summary>Records the track buffer's contribution, which is latency class 2.</summary>
    public void SetTrackBuffer(int frames, bool known = true)
    {
        lock (_gate)
        {
            _trackBufferFrames = Math.Max(0, frames);
            _trackBufferKnown = known;
            ReevaluateCore(PluginChainChange.BufferChanged);
        }
    }

    /// <summary>
    /// Sets the format, which is what a buffer or sample-rate change looks like from here.
    /// </summary>
    /// <remarks>
    /// Re-evaluating matters most here: a plugin reports in frames at the rate it is configured for,
    /// so a rate change is answered by asking the plugin again — which happens when the engine
    /// re-prepares it — and by resolving any millisecond correction at the new rate.
    /// </remarks>
    public void SetFormat(DspFormat format)
    {
        lock (_gate)
        {
            if (format == _format)
            {
                return;
            }

            var previous = _format;
            _format = format;
            ReevaluateCore(previous.SampleRate != format.SampleRate
                ? PluginChainChange.FormatChanged
                : PluginChainChange.BufferChanged);
        }
    }

    /// <summary>Removes every slot, disposing each stage.</summary>
    public void Clear()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_gate)
        {
            foreach (var slot in _slots)
            {
                DisposeStage(slot.Stage);
            }

            _slots.Clear();
            _byKey.Clear();
            ReevaluateCore(PluginChainChange.Cleared);
        }
    }

    /// <summary>
    /// Announces a change the host made elsewhere. Bumps the revision and raises
    /// <see cref="Changed"/>, which is the hook §13.1.5's re-evaluation hangs off.
    /// </summary>
    public void Reevaluate(PluginChainChange reason)
    {
        lock (_gate)
        {
            ReevaluateCore(reason);
        }
    }

    // ------------------------------------------------------------------
    // Reading
    // ------------------------------------------------------------------

    /// <summary>The slot with the given key, or null.</summary>
    public PluginChainSlot? Find(string instanceKey)
    {
        lock (_gate)
        {
            return _byKey.TryGetValue(instanceKey, out var slot) ? slot : null;
        }
    }

    /// <summary>The slot's position, or -1.</summary>
    public int IndexOf(string instanceKey)
    {
        lock (_gate)
        {
            return IndexOfCore(instanceKey);
        }
    }

    /// <summary>
    /// The stages in processing order, for the engine to borrow.
    /// </summary>
    /// <remarks>
    /// Disabled and bypassed stages are included: the engine decides what to visit from each stage's
    /// own <see cref="IDspStage.Enabled"/>, and dropping them here would make the chain's order and
    /// the engine's order two different things.
    /// </remarks>
    public IDspStage[] BuildStages()
    {
        lock (_gate)
        {
            return BuildStagesCore();
        }
    }

    /// <summary>
    /// Fills in the classes this chain is responsible for: 1, the plugins, and 2, the track buffer.
    /// </summary>
    /// <remarks>
    /// The other four belong to the system rather than to a track, so they are left untouched —
    /// either as the caller set them or, by default, unknown. Leaving them unknown is the honest
    /// outcome: this object has no way to know them, and §13.1.9 is answered by whether the two
    /// per-track classes are known, not by the other four.
    /// </remarks>
    public LatencyBudget BuildBudget(LatencyBudget? into = null)
    {
        lock (_gate)
        {
            var budget = into ?? new LatencyBudget();
            budget.Set(LatencyClass.PluginProcessing, PluginLatencyFrames, PluginLatencySourceCore());
            budget.Set(
                LatencyClass.TrackBuffer,
                _trackBufferFrames,
                _trackBufferKnown ? LatencySource.Reported : LatencySource.Unknown);
            return budget;
        }
    }

    /// <summary>Hands the chain to an engine. The engine borrows the stages; the chain keeps them.</summary>
    /// <remarks>
    /// This is the attach that must happen after a structural change — see <see cref="RefreshEngine"/>
    /// for why the chain draws that line rather than leaving it to the caller.
    /// </remarks>
    public void ApplyTo(DspEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        lock (_gate)
        {
            engine.Borrow(BuildStagesCore(), _format);
            _appliedStructuralRevision = _structuralRevision;
            _appliedRevision = _revision;
        }
    }

    /// <summary>
    /// Makes the engine re-read the chain after a change, doing whichever of the two things the
    /// change actually requires.
    /// </summary>
    /// <remarks>
    /// <para>
    /// There are two kinds of change and they need different handling, and the chain is the only
    /// object that knows which one just happened. A <b>structural</b> change — an insert, a removal,
    /// a reorder, or a new buffer or format — leaves the engine holding an array or a format that is
    /// no longer the chain's, so the chain is re-attached. A change to a <b>flag</b> — enabled,
    /// bypass, a latency correction — leaves the engine's array correct, so re-preparing in place is
    /// enough. A change that has already been applied is <b>no change at all</b>, and doing nothing
    /// is the right answer: re-preparing flushes every delay line, and a host that re-plans on a
    /// timer would otherwise stutter the mix for no reason.
    /// </para>
    /// <para>
    /// Deciding here rather than leaving it to the caller is deliberate. A host that refreshed when
    /// it should have re-attached would get an engine quietly processing the previous chain, and
    /// nothing in the audio would say so: the plugin the user just added would simply never be
    /// heard. This was a real defect, found by V2-4-LAT-011 rather than by listening.
    /// </para>
    /// </remarks>
    public void RefreshEngine(DspEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        lock (_gate)
        {
            if (_appliedStructuralRevision != _structuralRevision)
            {
                engine.Borrow(BuildStagesCore(), _format);
                _appliedStructuralRevision = _structuralRevision;
                _appliedRevision = _revision;
                return;
            }

            // A flag changed: the array the engine holds is still the chain's, so re-preparing in
            // place is enough. When nothing at all has changed this is a no-op — which is what lets
            // the mix call it for every track on every plan without flushing every delay line.
            if (_appliedRevision != _revision)
            {
                engine.RefreshChain();
                _appliedRevision = _revision;
            }
        }
    }

    /// <summary>
    /// The chain's latency budget with the classes the whole system owns filled in by the caller.
    /// </summary>
    /// <remarks>
    /// A convenience so a host reports one figure rather than assembling it from two places. The
    /// per-track classes come from the chain; the system ones are the caller's to supply.
    /// </remarks>
    public LatencyBudget BuildSystemBudget(
        int sampleRateConversionFrames = 0,
        int appCaptureFrames = 0,
        int masterBusFrames = 0,
        int outputDeviceFrames = 0,
        bool systemClassesKnown = true)
    {
        var budget = BuildBudget();
        var source = systemClassesKnown ? LatencySource.Reported : LatencySource.Unknown;
        budget.Set(LatencyClass.SampleRateConversion, sampleRateConversionFrames, source);
        budget.Set(LatencyClass.AppCapture, appCaptureFrames, source);
        budget.Set(LatencyClass.MasterBusBuffer, masterBusFrames, source);
        budget.Set(LatencyClass.OutputDevice, outputDeviceFrames, source);
        return budget;
    }

    /// <summary>A compact rendering of the chain in processing order, for the log and the UI.</summary>
    public string Describe()
    {
        lock (_gate)
        {
            if (_slots.Count == 0 && _postStage is null)
            {
                return "chain: empty";
            }

            var parts = new List<string>(_slots.Count + 1);
            foreach (var slot in _slots)
            {
                string state = !slot.IsEnabled ? "off" : slot.IsBypassed ? "bypass" : "on";
                string latency = slot.LatencyIsKnown
                    ? $"{slot.LatencyFrames}"
                    : "?";
                parts.Add($"{slot.Name}[{state},{latency}]");
            }

            if (_postStage is not null)
            {
                parts.Add($"{_postStage.Name}[post]");
            }

            return $"chain: {string.Join(" -> ", parts)}";
        }
    }

    /// <summary>Disposes every stage the chain owns, then empties it.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            foreach (var slot in _slots)
            {
                DisposeStage(slot.Stage);
            }

            _slots.Clear();
            _byKey.Clear();
            _disposed = true;
        }
    }

    // ------------------------------------------------------------------
    // Internals
    // ------------------------------------------------------------------

    private void ReevaluateCore(PluginChainChange reason)
    {
        _revision++;
        if (IsStructural(reason))
        {
            _structuralRevision++;
        }

        Changed?.Invoke(reason, _revision);
    }

    /// <summary>
    /// Whether a change alters what the engine was handed — the stage array, its order, or the
    /// format — as opposed to only a flag the engine reads for itself.
    /// </summary>
    /// <remarks>
    /// Buffer and format changes count as structural because the format is what the engine
    /// re-prepares every stage with; changing it without re-attaching would leave the stages
    /// configured for the previous one, and a plugin reports its latency in frames <i>at the rate it
    /// was configured for</i>, so the figure would be silently wrong rather than merely stale.
    /// </remarks>
    private static bool IsStructural(PluginChainChange reason) => reason is
        PluginChainChange.Inserted
        or PluginChainChange.Removed
        or PluginChainChange.Reordered
        or PluginChainChange.Cleared
        or PluginChainChange.BufferChanged
        or PluginChainChange.FormatChanged;

    private IDspStage[] BuildStagesCore()
    {
        int count = _slots.Count + (_postStage is null ? 0 : 1);
        var stages = new IDspStage[count];
        for (int i = 0; i < _slots.Count; i++)
        {
            stages[i] = _slots[i].Stage;
        }

        if (_postStage is not null)
        {
            stages[^1] = _postStage;
        }

        return stages;
    }

    private int IndexOfCore(string instanceKey) =>
        _byKey.TryGetValue(instanceKey, out var slot) ? _slots.IndexOf(slot) : -1;

    private void Renumber()
    {
        for (int i = 0; i < _slots.Count; i++)
        {
            _slots[i].Order = i;
        }
    }

    /// <summary>
    /// The worst case among the enabled stages: one unknown makes the class unknown, and a
    /// correction anywhere is recorded as a correction rather than averaged into "reported".
    /// </summary>
    public LatencySource PluginLatencySource
    {
        get
        {
            lock (_gate)
            {
                return PluginLatencySourceCore();
            }
        }
    }

    /// <summary>
    /// The worst case among the enabled stages: one unknown makes the class unknown, and a
    /// correction anywhere is recorded as a correction rather than averaged into "reported".
    /// </summary>
    private LatencySource PluginLatencySourceCore()
    {
        bool anyOverride = false;
        foreach (var slot in _slots)
        {
            if (!slot.IsEnabled)
            {
                continue;
            }

            switch (slot.Stage.LatencySource)
            {
                case LatencySource.Unknown:
                    return LatencySource.Unknown;
                case LatencySource.ManualOverride:
                    anyOverride = true;
                    break;
            }
        }

        return anyOverride ? LatencySource.ManualOverride : LatencySource.Reported;
    }

    private static void DisposeStage(IDspStage stage)
    {
        try
        {
            stage.Dispose();
        }
        catch (Exception)
        {
            // Removing a slot must succeed even if the stage's own cleanup does not. The slot is
            // going away regardless, and a throw here would leave the chain half-edited.
        }
    }
}
