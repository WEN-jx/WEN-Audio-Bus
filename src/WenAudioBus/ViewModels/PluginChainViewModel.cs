using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Localization;
using WenAudioBus.Core.Plugins;
using WenAudioBus.Core.Plugins.Bridge;

namespace WenAudioBus.ViewModels;

/// <summary>
/// One plugin in the chain, as the panel shows it.
/// </summary>
/// <remarks>
/// <para>
/// Every figure on this row comes from the plugin: the latency is what the plugin reported (or the
/// host's correction, labelled as such), the parameters are what it published, and the state is the
/// engine's. Nothing here is a placeholder, because a row that shows a plausible number nobody
/// measured is worse than a row that shows nothing.
/// </para>
/// <para>
/// The row is replaced whenever the chain is rebuilt, but kept while the user is editing it — the
/// same rule the V1 mixer rows follow, so a slider is never swapped out from under the pointer.
/// </para>
/// </remarks>
internal sealed class PluginSlotViewModel : INotifyPropertyChanged
{
    private readonly PluginChainViewModel _owner;
    private bool _bypassed;
    private bool _isEditorOpen;
    private bool _showParameters;
    private string _statusText = string.Empty;

    public PluginSlotViewModel(PluginChainViewModel owner, PluginChainSlot slot)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        InstanceKey = slot.InstanceKey;
        Name = slot.Name;
        _bypassed = slot.IsBypassed;

        Parameters = new ObservableCollection<PluginParameterViewModel>();
        Reload(slot);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string InstanceKey { get; }

    public string Name { get; }

    /// <summary>
    /// The stage behind this row.
    /// </summary>
    /// <remarks>
    /// Read-only and resolved through the chain rather than cached, so a row can never hold a stage
    /// the chain has already dropped — the same one-copy-of-the-truth rule the rest of the panel
    /// follows.
    /// </remarks>
    internal DspStage? Stage => _owner.FindSlot(InstanceKey)?.Stage;

    /// <summary>
    /// The out-of-process stage, when this plugin runs in the bridge child.
    /// </summary>
    /// <remarks>
    /// Only this stage can put its editor inside a window the product owns; exposing it here is
    /// what lets the panel embed an editor without teaching the view model what a window is.
    /// </remarks>
    internal RemoteVst3PluginStage? RemoteStage => Stage as RemoteVst3PluginStage;

    /// <summary>
    /// The binary this plugin was loaded from, or empty when it does not say.
    /// </summary>
    /// <remarks>
    /// What identifies a plugin well enough to find it again, which is also what a preset has to
    /// record: without the binary and the class inside it, a saved payload is unaddressable.
    /// </remarks>
    public string BinaryPath => (Stage as IPluginStateStage)?.PluginBinaryPath ?? string.Empty;

    /// <summary>The class inside that binary, as the factory addresses it.</summary>
    public string? ClassId => (Stage as IPluginStateStage)?.PluginClassId;

    /// <summary>False when the plugin cannot serialise, so there is no preset to keep.</summary>
    public bool CanPreset => Stage is IPluginStateStage;

    public ObservableCollection<PluginParameterViewModel> Parameters { get; }

    /// <summary>Whether the plugin publishes any parameter at all.</summary>
    public bool HasParameters => Parameters.Count > 0;

    /// <summary>Shown instead of the parameter list when the plugin publishes none.</summary>
    public string NoParametersText => "this plugin publishes no parameters";

    /// <summary>The plugin's own latency, in frames, as the host currently understands it.</summary>
    public int LatencyFrames { get; private set; }

    /// <summary>The same figure in milliseconds at the current rate.</summary>
    public double LatencyMs { get; private set; }

    /// <summary>Where the figure came from: the plugin, the host's correction, or neither.</summary>
    public string LatencySourceText { get; private set; } = "unknown";

    /// <summary>True when the figure is the host's own correction rather than the plugin's report.</summary>
    public bool LatencyIsCorrected { get; private set; }

    /// <summary>True when neither the plugin nor the host can say what the latency is (§13.2).</summary>
    public bool LatencyIsUnknown { get; private set; }

    /// <summary>A one-line latency summary for the row.</summary>
    public string LatencyText => LatencyIsUnknown
        ? "latency unknown"
        : $"{LatencyFrames} frame(s) / {LatencyMs:0.##} ms"
            + (LatencyIsCorrected ? " (corrected)" : string.Empty);

    /// <summary>The host's correction in milliseconds, or null when there is none.</summary>
    public double? LatencyOverrideMs
    {
        get => _owner.GetOverride(InstanceKey);
        set
        {
            if (value is { } ms && (!double.IsFinite(ms) || ms <= 0.0))
            {
                value = null;
            }

            _owner.SetOverride(InstanceKey, value);
            Reload(_owner.FindSlot(InstanceKey));
            RaiseAll();
        }
    }

    /// <summary>Whether the host can open this plugin's own window.</summary>
    public bool CanOpenEditor => _owner.CanOpenEditor(InstanceKey);

    public bool IsEditorOpen
    {
        get => _isEditorOpen;
        private set
        {
            if (_isEditorOpen == value)
            {
                return;
            }

            _isEditorOpen = value;
            Raise();
        }
    }

    /// <summary>Whether the engine currently visits this plugin (§10.3: bypass keeps the instance).</summary>
    public bool Bypassed
    {
        get => _bypassed;
        set
        {
            if (_bypassed == value)
            {
                return;
            }

            _bypassed = value;
            _owner.SetBypass(InstanceKey, value);
            Raise();
            Raise(nameof(StateText));
        }
    }

    /// <summary>Free-text status the owner sets, for example a load or a rejection.</summary>
    public string StatusText
    {
        get => _statusText;
        set
        {
            if (_statusText == value)
            {
                return;
            }

            _statusText = value;
            Raise();
            Raise(nameof(HasStatus));
        }
    }

    /// <summary>Whether there is a status worth showing on the row.</summary>
    public bool HasStatus => _statusText.Length > 0;

    /// <summary>Whether the parameter list is expanded for this plugin.</summary>
    public bool ShowParameters
    {
        get => _showParameters;
        set
        {
            if (_showParameters == value)
            {
                return;
            }

            _showParameters = value;
            Raise();

            if (value)
            {
                // Opening the list is the moment to re-read it: a plugin may have published a new
                // parameter set since the row was built, and a stale list would be editable garbage.
                Reload(_owner.FindSlot(InstanceKey));
            }
        }
    }

    /// <summary>The host's correction as the text box shows it.</summary>
    /// <remarks>
    /// A string rather than a nullable number because an empty box is a meaningful state — "no
    /// correction" — and a binding that turns "" into 0.0 would silently claim a zero-millisecond
    /// correction, which §13.2 says is a different thing from "not corrected".
    /// </remarks>
    public string LatencyOverrideText
    {
        get
        {
            var value = _owner.GetOverride(InstanceKey);
            return value is { } ms ? ms.ToString("0.###") : string.Empty;
        }

        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                LatencyOverrideMs = null;
                Raise();
                return;
            }

            if (double.TryParse(
                    value.Trim(),
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.CurrentCulture,
                    out var ms) && ms > 0.0)
            {
                LatencyOverrideMs = ms;
            }

            Raise();
        }
    }

    /// <summary>What the engine is doing with this plugin, in the ratified five-state vocabulary.</summary>
    public string StateText
    {
        get
        {
            if (Bypassed)
            {
                return "bypassed";
            }

            var state = _owner.EngineState;
            return state switch
            {
                DspState.Active => "running",
                DspState.Tail => "tail",
                DspState.Ready => "ready",
                DspState.Standby => "sleeping",
                DspState.Disabled => "idle",
                _ => "unknown",
            };
        }
    }

    /// <summary>Asks the host to open the plugin's own window.</summary>
    public bool OpenEditor()
    {
        var opened = _owner.OpenEditor(InstanceKey);
        IsEditorOpen = opened;
        StatusText = opened ? string.Empty : "this plugin has no window to open";
        return opened;
    }

    /// <summary>Asks the host to close the plugin's own window.</summary>
    public void CloseEditor()
    {
        _owner.CloseEditor(InstanceKey);
        IsEditorOpen = false;
    }

    /// <summary>Moves this plugin earlier in the chain.</summary>
    public bool MoveUp() => _owner.Move(InstanceKey, -1);

    /// <summary>Moves this plugin later in the chain.</summary>
    public bool MoveDown() => _owner.Move(InstanceKey, +1);

    /// <summary>Removes this plugin from the chain.</summary>
    public bool Remove() => _owner.Remove(InstanceKey);

    /// <summary>Re-raises the state words only, for the panel's periodic refresh.</summary>
    internal void RefreshState()
    {
        Raise(nameof(StateText));
        Raise(nameof(Bypassed));
    }

    /// <summary>Re-reads everything the plugin will tell us.</summary>
    internal void Reload(PluginChainSlot? slot)
    {
        if (slot is null)
        {
            return;
        }

        LatencyFrames = slot.LatencyFrames;
        LatencyMs = _owner.FramesToMilliseconds(slot.LatencyFrames);
        LatencyIsCorrected = slot.LatencySource == LatencySource.ManualOverride;
        LatencyIsUnknown = slot.LatencySource == LatencySource.Unknown;
        LatencySourceText = slot.LatencySource switch
        {
            LatencySource.Reported => "reported by the plugin",
            LatencySource.ManualOverride => "corrected by the host",
            _ => "unknown",
        };

        _bypassed = slot.IsBypassed;

        var parameters = _owner.ReadParameters(slot);
        if (parameters.Count != Parameters.Count)
        {
            Parameters.Clear();
            foreach (var info in parameters)
            {
                Parameters.Add(new PluginParameterViewModel(
                    info,
                    _owner.ReadParameterValue(slot, info.Id),
                    (id, value) => _owner.WriteParameter(slot, id, value)));
            }
        }
        else
        {
            for (int i = 0; i < parameters.Count; i++)
            {
                Parameters[i].RefreshValue(_owner.ReadParameterValue(slot, parameters[i].Id));
            }
        }

        RaiseAll();
    }

    private void RaiseAll()
    {
        Raise(nameof(LatencyFrames));
        Raise(nameof(LatencyMs));
        Raise(nameof(LatencyText));
        Raise(nameof(LatencySourceText));
        Raise(nameof(LatencyIsCorrected));
        Raise(nameof(LatencyIsUnknown));
        Raise(nameof(LatencyOverrideMs));
        Raise(nameof(Bypassed));
        Raise(nameof(HasParameters));
        Raise(nameof(CanOpenEditor));
        Raise(nameof(StateText));
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One editable parameter of one plugin.</summary>
/// <remarks>
/// The slider is normalised because that is the only value the VST3 contract lets a host set
/// reliably; the displayed text carries the plugin's own unit, so the user still reads decibels
/// where the plugin means decibels.
/// </remarks>
internal sealed class PluginParameterViewModel : INotifyPropertyChanged
{
    private readonly Action<uint, double> _write;
    private double _value;
    private bool _applying;

    public PluginParameterViewModel(PluginParameterInfo info, double value, Action<uint, double> write)
    {
        Info = info;
        _value = value;
        _write = write;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public PluginParameterInfo Info { get; }

    public uint Id => Info.Id;

    public string Title => Info.DisplayTitle;

    public string Units => Info.Units;

    public bool IsDiscrete => Info.IsDiscrete;

    /// <summary>Normalised value in [0, 1].</summary>
    public double Value
    {
        get => _value;
        set
        {
            var clamped = double.IsFinite(value) ? Math.Clamp(value, 0.0, 1.0) : 0.0;
            if (Math.Abs(_value - clamped) < 1e-9)
            {
                return;
            }

            _value = clamped;
            Raise();
            Raise(nameof(DisplayValue));

            if (!_applying)
            {
                _write(Info.Id, clamped);
            }
        }
    }

    /// <summary>The value as the row shows it: three decimals, with the plugin's unit when it has one.</summary>
    public string DisplayValue => string.IsNullOrWhiteSpace(Info.Units)
        ? _value.ToString("0.000")
        : $"{_value:0.000} {Info.Units}";

    /// <summary>Pushes a value the plugin reported, without writing it back.</summary>
    internal void RefreshValue(double value)
    {
        if (!double.IsFinite(value) || Math.Abs(_value - value) < 1e-9)
        {
            return;
        }

        _applying = true;
        try
        {
            Value = value;
        }
        finally
        {
            _applying = false;
        }
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// One chain, as the panel edits it.
/// </summary>
/// <remarks>
/// <para>
/// <b>What this type is not.</b> It is not a second copy of the chain. Every edit goes straight into
/// the <see cref="PluginChain"/> the engine is holding, and the rows are rebuilt from it — so there
/// is no state that can drift between what the user sees and what the engine processes. That
/// drift is the defect V2-4 found in the refresh path, and the cheapest way not to repeat it is to
/// keep exactly one copy of the truth.
/// </para>
/// <para>
/// <b>Why the factory is injected.</b> Loading a plugin is the operation that can crash, and it
/// belongs to whoever owns the plugin manager and the process isolation. This type only says "put
/// this stage in the chain", which keeps the panel testable without a real plugin and keeps the
/// crash-prone call in one place.
/// </para>
/// </remarks>
internal sealed class PluginChainViewModel : INotifyPropertyChanged
{
    private readonly PluginChain _chain;
    private readonly DspEngine? _engine;
    private readonly Func<string, int, DspStage?> _createStage;
    private readonly Action? _changed;
    private readonly Action? _parameterChanged;
    private readonly Action<string>? _openEditor;
    private readonly Action<string>? _closeEditor;

    private int _nextKey = 1;
    private string _statusText = string.Empty;

    public PluginChainViewModel(
        string title,
        PluginChain chain,
        DspEngine? engine,
        Func<string, int, DspStage?> createStage,
        Action? changed = null,
        Action<string>? openEditor = null,
        Action<string>? closeEditor = null,
        Action? parameterChanged = null)
    {
        Title = title;
        _chain = chain ?? throw new ArgumentNullException(nameof(chain));
        _engine = engine;
        _createStage = createStage ?? throw new ArgumentNullException(nameof(createStage));
        _changed = changed;
        _parameterChanged = parameterChanged;
        _openEditor = openEditor;
        _closeEditor = closeEditor;

        Slots = new ObservableCollection<PluginSlotViewModel>();
        Reload();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title { get; }

    public ObservableCollection<PluginSlotViewModel> Slots { get; }

    /// <summary>True when the chain holds at least one plugin.</summary>
    public bool HasPlugins => Slots.Count > 0;

    /// <summary>Shown instead of the list when the chain is empty.</summary>
    public string EmptyText => Strings.Current["Rack.EmptyChain"];

    /// <summary>The chain's own latency: the sum of its plugins, in frames.</summary>
    public int TotalLatencyFrames => _chain.PluginLatencyFrames;

    /// <summary>The same figure in milliseconds.</summary>
    public double TotalLatencyMs => FramesToMilliseconds(TotalLatencyFrames);

    /// <summary>A one-line summary of the chain's latency.</summary>
    public string TotalLatencyText =>
        $"{TotalLatencyFrames} frame(s) / {TotalLatencyMs:0.##} ms";

    /// <summary>True when every plugin on the chain reported a real figure (§13.2).</summary>
    public bool AllLatencyKnown => _chain.AllPluginLatencyKnown;

    /// <summary>The engine's state, or Disabled when there is no engine.</summary>
    public DspState EngineState => _engine?.State ?? DspState.Disabled;

    /// <summary>The engine's state in words, in the ratified five-state vocabulary.</summary>
    public string EngineStateText => EngineState switch
    {
        DspState.Active => "running",
        DspState.Tail => "tail",
        DspState.Ready => "ready",
        DspState.Standby => "sleeping",
        DspState.Disabled => "idle",
        _ => "unknown",
    };

    /// <summary>How many times the engine has contained a plugin fault.</summary>
    public int FaultCount => _engine?.FaultCount ?? 0;

    /// <summary>Whether a plugin is out of this chain right now because it threw.</summary>
    public bool HasFault => _engine is { FaultedStageCount: > 0 };

    /// <summary>
    /// The line the rack shows when a plugin has been taken out of the path, and which one.
    /// </summary>
    /// <remarks>
    /// The count used to be kept and never shown, which left "the plugin stopped doing anything"
    /// looking exactly like "the plugin is subtle". The number of faults is not the interesting
    /// part; the fact that something is out of the audio is.
    /// </remarks>
    public string FaultText
    {
        get
        {
            if (_engine is not { FaultedStageCount: > 0 } engine)
            {
                return string.Empty;
            }

            string line = string.Format(Strings.Current["Rack.FaultLine"], engine.FaultedStageCount);
            return engine.LastFaultedStage is { Length: > 0 } name
                ? line + "（" + name + "）"
                : line;
        }
    }

    /// <summary>A status line for load failures and refusals.</summary>
    public string StatusText
    {
        get => _statusText;
        set
        {
            if (_statusText == value)
            {
                return;
            }

            _statusText = value;
            Raise();
        }
    }

    /// <summary>
    /// Adds a plugin to the end of the chain. Returns false with a status when it could not be loaded.
    /// </summary>
    public bool AddPlugin(string binaryPath, int classIndex)
    {
        var stage = _createStage(binaryPath, classIndex);
        if (stage is null)
        {
            StatusText = "the plugin could not be loaded";
            return false;
        }

        var key = NextFreeKey();

        // Loading happened above, outside the gate; only the swap is serialised against a block.
        lock (DspProcessGate.Gate)
        {
            _chain.Append(key, stage);
            StatusText = string.Empty;
            Reload();
        }

        return true;
    }

    /// <summary>
    /// Appends a stage under a key the caller already owns.
    /// </summary>
    /// <remarks>
    /// Restoring a session has to reuse the key the preset was saved under, because the preset
    /// service matches on it. Generating a fresh key would leave every restored preset unclaimed
    /// while looking like a successful restore.
    /// </remarks>
    internal void InsertRaw(string instanceKey, DspStage stage)
    {
        if (string.IsNullOrWhiteSpace(instanceKey) || stage is null)
        {
            return;
        }

        _chain.Append(instanceKey, stage);
        Reload();    }

    /// <summary>Re-raises the engine state words without touching a plugin.</summary>
    internal void RefreshEngineState()
    {
        Raise(nameof(EngineState));
        Raise(nameof(EngineStateText));
        Raise(nameof(FaultCount));
        Raise(nameof(HasFault));
        Raise(nameof(FaultText));
        Raise(nameof(TotalLatencyFrames));
        Raise(nameof(TotalLatencyText));
        Raise(nameof(AllLatencyKnown));

        foreach (var slot in Slots)
        {
            slot.RefreshState();
        }
    }

    /// <summary>
    /// A key no slot is using, so a restored chain and a freshly added plugin cannot collide.
    /// </summary>
    private string NextFreeKey()
    {
        while (true)
        {
            var key = "p" + _nextKey++;
            if (_chain.Find(key) is null)
            {
                return key;
            }
        }
    }

    /// <summary>Removes the plugin with the given key.</summary>
    public bool Remove(string instanceKey)
    {
        // The chain disposes the stage, so the swap and the disposal happen while no block is
        // inside it. Re-entrant: the rack takes the same gate around its own release.
        lock (DspProcessGate.Gate)
        {
            var removed = _chain.Remove(instanceKey);
            if (removed)
            {
                Reload();
            }

            return removed;
        }
    }

    /// <summary>Moves a plugin by one position.</summary>
    public bool Move(string instanceKey, int delta)
    {
        int from = _chain.IndexOf(instanceKey);
        if (from < 0)
        {
            return false;
        }

        int to = from + delta;
        if (to < 0 || to >= _chain.Count)
        {
            return false;
        }

        var moved = _chain.Move(from, to);
        if (moved)
        {
            lock (DspProcessGate.Gate)
            {
                Reload();
            }
        }

        return moved;
    }

    /// <summary>Sets the host's bypass decision for one plugin (§10.3: the instance is kept).</summary>
    public void SetBypass(string instanceKey, bool bypass)
    {
        if (_chain.SetBypass(instanceKey, bypass))
        {
            Reload();
        }
    }

    /// <summary>Sets a manual latency correction, in milliseconds.</summary>
    public void SetOverride(string instanceKey, double? milliseconds)
    {
        if (_chain.SetLatencyOverrideMs(instanceKey, milliseconds))
        {
            Reload();
        }
    }

    /// <summary>Re-reads the whole chain from the engine's point of view.</summary>
    public void Reload()
    {
        var slots = _chain.Slots;

        if (slots.Count != Slots.Count)
        {
            RebuildRows(slots);
        }
        else
        {
            for (int i = 0; i < slots.Count; i++)
            {
                if (!string.Equals(Slots[i].InstanceKey, slots[i].InstanceKey, StringComparison.Ordinal))
                {
                    RebuildRows(slots);
                    break;
                }
            }

            if (Slots.Count == slots.Count)
            {
                for (int i = 0; i < slots.Count; i++)
                {
                    Slots[i].Reload(slots[i]);
                }
            }
        }

        RaiseAll();
    }

    /// <summary>Pushes the chain's current shape into the engine the panel is showing.</summary>
    public void ApplyToEngine()
    {
        if (_engine is not null)
        {
            _chain.RefreshEngine(_engine);
        }
    }

    internal PluginChainSlot? FindSlot(string instanceKey) => _chain.Find(instanceKey);

    internal double? GetOverride(string instanceKey) =>
        _chain.Find(instanceKey)?.LatencyOverrideMs;

    internal double FramesToMilliseconds(int frames) =>
        _chain.Format.SampleRate > 0 ? frames * 1000.0 / _chain.Format.SampleRate : 0.0;

    internal bool CanOpenEditor(string instanceKey) =>
        _chain.Find(instanceKey)?.Stage is Vst3PluginStage or RemoteVst3PluginStage;

    internal bool OpenEditor(string instanceKey)
    {
        if (_openEditor is not null)
        {
            _openEditor(instanceKey);
            return true;
        }

        return false;
    }

    internal void CloseEditor(string instanceKey) => _closeEditor?.Invoke(instanceKey);

    internal IReadOnlyList<PluginParameterInfo> ReadParameters(PluginChainSlot slot) =>
        slot.Stage is IPluginParameterStage parameters ? parameters.ReadParameters() : [];

    internal double ReadParameterValue(PluginChainSlot slot, uint id) =>
        slot.Stage is IPluginParameterStage parameters ? parameters.GetParameter(id) : 0.0;

    internal void WriteParameter(PluginChainSlot slot, uint id, double value)
    {
        if (slot.Stage is IPluginParameterStage parameters && parameters.SetParameter(id, value))
        {
            // The plugin is the authority on the value it ended up with: a plugin may quantise or
            // reject, and showing the number the user asked for would then be a lie.
            var actual = parameters.GetParameter(id);
            var row = Slots.FirstOrDefault(s => s.InstanceKey == slot.InstanceKey);
            row?.Parameters.FirstOrDefault(p => p.Id == id)?.RefreshValue(actual);
            Raise(nameof(TotalLatencyFrames));
            _parameterChanged?.Invoke();
        }
    }

    private void RebuildRows(IReadOnlyList<PluginChainSlot> slots)
    {
        Slots.Clear();
        foreach (var slot in slots)
        {
            Slots.Add(new PluginSlotViewModel(this, slot));
        }
    }

    private void RaiseAll()
    {
        Raise(nameof(HasPlugins));
        Raise(nameof(TotalLatencyFrames));
        Raise(nameof(TotalLatencyMs));
        Raise(nameof(TotalLatencyText));
        Raise(nameof(AllLatencyKnown));
        Raise(nameof(EngineState));
        Raise(nameof(EngineStateText));
        Raise(nameof(FaultCount));
        Raise(nameof(HasFault));
        Raise(nameof(FaultText));
        _changed?.Invoke();
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
