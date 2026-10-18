using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Dsp.Stages;
using WenAudioBus.Core.Plugins;
using WenAudioBus.Core.Plugins.Bridge;
using WenAudioBus.Core.Settings;

namespace WenAudioBus.ViewModels;

/// <summary>One plugin the scanner found, as the picker shows it.</summary>
/// <remarks>
/// The row is built from the scan result, never from a live instance: a picker that instantiated a
/// module to describe it would crash the product once for every plugin the user scrolls past.
/// </remarks>
internal sealed class PluginCatalogRowViewModel
{
    public PluginCatalogRowViewModel(PluginDescriptor descriptor, PluginClass pluginClass)
    {
        Descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        PluginClass = pluginClass ?? throw new ArgumentNullException(nameof(pluginClass));
    }

    /// <summary>The module the row came from.</summary>
    public PluginDescriptor Descriptor { get; }

    /// <summary>The audio module inside it that would be added.</summary>
    public PluginClass PluginClass { get; }

    /// <summary>The plugin's own name for itself.</summary>
    public string DisplayName => PluginClass.Name;

    /// <summary>Who makes it, or a dash when the module does not say.</summary>
    public string VendorText => string.IsNullOrWhiteSpace(Descriptor.Vendor) ? "unknown vendor" : Descriptor.Vendor;

    /// <summary>The bundle path and vendor on one line.</summary>
    public string DetailText => $"{Descriptor.FileName}  ·  {VendorText}";

    /// <summary>The path the chain records, which is the bundle rather than the inner binary.</summary>
    public string BundlePath => Descriptor.BundlePath;

    /// <summary>The class index the child uses to instantiate this module.</summary>
    public int ClassIndex => PluginClass.ClassIndex;
}

/// <summary>
/// One chain in the rack: either an application's track or the master bus.
/// </summary>
/// <remarks>
/// A row survives its application going quiet. Removing it would take the user's chain with it, and
/// an application that stops playing for a moment is not a reason to delete work.
/// </remarks>
internal sealed class RackTrackViewModel : INotifyPropertyChanged
{
    private readonly Action<float> _writeGain;

    private string _displayName;
    private bool _isLive;
    private float _gain = 1f;

    public RackTrackViewModel(
        string key,
        string displayName,
        bool isMaster,
        PluginChain chain,
        DspEngine engine,
        Func<string, int, DspStage?> createStage,
        Action changed,
        Action<string> openEditor,
        Action<string> closeEditor,
        Func<float> readGain,
        Action<float> writeGain)
    {
        Key = key ?? throw new ArgumentNullException(nameof(key));
        _displayName = string.IsNullOrWhiteSpace(displayName) ? key : displayName;
        IsMaster = isMaster;

        _gain = readGain();
        _writeGain = writeGain;

        Chain = new PluginChainViewModel(
            _displayName,
            chain,
            engine,
            createStage,
            changed,
            openEditor,
            closeEditor);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The application key, or <c>master</c> for the master bus.</summary>
    public string Key { get; }

    /// <summary>True for the master bus row, which is not an application.</summary>
    public bool IsMaster { get; }

    /// <summary>The chain editor for this row.</summary>
    public PluginChainViewModel Chain { get; }

    /// <summary>The name shown on the row.</summary>
    public string DisplayName => _displayName;

    /// <summary>
    /// This row's fader, 0–200%, default 100%.
    /// </summary>
    /// <remarks>
    /// <b>WEN's own gain, not the Windows volume.</b> For a track it trims that track inside the
    /// mix; for the master bus it trims the finished output. Pushing a channel past 100% here is
    /// how the product boosts beyond what Windows permits — and it only takes effect on audio that
    /// is actually flowing through WEN.
    /// </remarks>
    public float Gain
    {
        get => _gain;
        set
        {
            if (!float.IsFinite(value))
            {
                return;
            }

            float clamped = value <= 0f ? 0f : value >= GainStage.MaxGain ? GainStage.MaxGain : value;
            if (Math.Abs(_gain - clamped) < 0.0005f)
            {
                return;
            }

            _gain = clamped;
            Raise(nameof(Gain));
            Raise(nameof(GainText));
            Raise(nameof(GainIsBoost));
            _writeGain(clamped);
        }
    }

    /// <summary>The fader as a percentage, the same vocabulary the channel rows use.</summary>
    public string GainText => $"{Math.Round(_gain * 100)}%";

    /// <summary>True when the fader boosts above 100%, so the UI can mark it as a boost.</summary>
    public bool GainIsBoost => _gain > 1.0005f;

    /// <summary>Whether the application behind this row is in the mixer right now.</summary>
    public bool IsLive => _isLive || IsMaster;

    /// <summary>A short note about why the row is there.</summary>
    public string DetailText => IsMaster
        ? "everything that is summed, after the sum"
        : IsLive ? "application" : "not playing now";

    internal void MarkLive(string displayName, bool live)
    {
        if (!string.IsNullOrWhiteSpace(displayName) && !string.Equals(_displayName, displayName, StringComparison.Ordinal))
        {
            _displayName = displayName;
            Raise(nameof(DisplayName));
        }

        if (_isLive != live)
        {
            _isLive = live;
            Raise(nameof(IsLive));
            Raise(nameof(DetailText));
        }
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// The plugin rack: one chain per application track plus the master bus, a scanner, and the
/// settings that carry the chains between runs.
/// </summary>
/// <remarks>
/// <para>
/// <b>What this type is.</b> The seam between the engine the DSP stages live in and the panel the
/// user edits. It owns the <see cref="MixGraph"/>, keeps a chain row for every application the
/// mixer knows about, and turns the user's edits into the three calls the engine needs: replan the
/// alignment, push the chain into the engine, and record the presets.
/// </para>
/// <para>
/// <b>Why the plugin loader is injected.</b> Loading a module starts a child process and can fail
/// in ways no unit test can provoke on demand. Injecting the factory keeps every UI rule testable
/// with a stand-in stage, while the real path stays exactly one call wide.
/// </para>
/// <para>
/// <b>Why there is no timer here.</b> The V1 panel already spends the product's whole timer budget
/// (three), and §14.2.5 keeps polling off the audio path. State changes are therefore pushed by the
/// mixer's existing discovery refresh, which is already running for the channels.
/// </para>
/// </remarks>
internal sealed class PluginRackViewModel : INotifyPropertyChanged, IDisposable
{
    /// <summary>The chain key the master bus is saved under.</summary>
    public const string MasterKey = PluginSnapshotService.MasterTrackKey;

    private readonly SettingsStore _settings;
    private readonly MixGraph _mix;
    private readonly PluginScanner _scanner = new();
    private readonly PluginSnapshotService _snapshots = new();
    private readonly Func<string, int, DspStage?> _createStage;
    private readonly Dictionary<string, RackTrackViewModel> _tracks = new(StringComparer.Ordinal);
    private readonly RackTrackViewModel _master;

    private IsolatedPluginHost? _host;
    private PluginCatalogRowViewModel? _selectedPlugin;
    private RackTrackViewModel? _selectedChain;
    private string _statusText = string.Empty;
    private string _scanText = "not scanned yet";
    private bool _visible;
    private bool _updating;
    private bool _restored;

    /// <summary>
    /// Whether the saved chains have been read back, so capturing is allowed.
    /// </summary>
    /// <remarks>
    /// <b>This flag is the difference between "started" and "lost everything".</b> Building the
    /// master row raises a change, and a change captures the chains — so without this guard the
    /// very first thing a new session does is write an empty chain list over the one it was about
    /// to restore. The guard makes the order explicit: restore first, then record.
    /// </remarks>
    private bool _readyToCapture;
    private bool _disposed;
    private int _nextKey = 1;

    /// <summary>
    /// The dispatcher the rack was built on, used only to defer a settings capture while a fader
    /// is being dragged.
    /// </summary>
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

    private bool _gainCapturePosted;

    /// <param name="settings">The store the chains are saved in.</param>
    /// <param name="mix">The graph to edit, or null to make a default one.</param>
    /// <param name="createStage">
    /// How a plugin becomes a stage. Null uses the isolated host, which is the product path.
    /// </param>
    public PluginRackViewModel(
        SettingsStore settings,
        MixGraph? mix = null,
        Func<string, int, DspStage?>? createStage = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _mix = mix ?? new MixGraph(DspFormat.Default);
        _createStage = createStage ?? LoadIsolated;

        _master = new RackTrackViewModel(
            MasterKey,
            "Master bus",
            isMaster: true,
            _mix.MasterChain,
            _mix.MasterEngine,
            _createStage,
            OnChainEdited,
            OpenEditorFor(MasterKey),
            CloseEditorFor(MasterKey),
            () => _mix.MasterGain,
            SetMasterGain);

        Chains = new ObservableCollection<RackTrackViewModel>();
        Available = new ObservableCollection<PluginCatalogRowViewModel>();

        // The master bus is always the last row: it is the one chain that exists whether or not any
        // application is playing, so it is also the one a first-time user can add a plugin to.
        Chains.Add(_master);
        _selectedChain = _master;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Every editable chain: the application tracks, then the master bus.</summary>
    public ObservableCollection<RackTrackViewModel> Chains { get; }

    /// <summary>Every audio module the last scan found.</summary>
    public ObservableCollection<PluginCatalogRowViewModel> Available { get; }

    /// <summary>The master bus chain, which is always present.</summary>
    public RackTrackViewModel Master => _master;

    /// <summary>The chain the panel is editing.</summary>
    public RackTrackViewModel? SelectedChain
    {
        get => _selectedChain;
        set
        {
            if (ReferenceEquals(_selectedChain, value))
            {
                return;
            }

            _selectedChain = value;
            Raise();
            Raise(nameof(SelectedChainTitle));
            Raise(nameof(HasSelection));
        }
    }

    /// <summary>The plugin the picker has selected.</summary>
    public PluginCatalogRowViewModel? SelectedPlugin
    {
        get => _selectedPlugin;
        set
        {
            if (ReferenceEquals(_selectedPlugin, value))
            {
                return;
            }

            _selectedPlugin = value;
            Raise();
            Raise(nameof(CanAdd));
        }
    }

    /// <summary>True when a chain is selected, so the add button means something.</summary>
    public bool HasSelection => _selectedChain is not null;

    /// <summary>True when both a chain and a plugin are selected.</summary>
    public bool CanAdd => _selectedChain is not null && _selectedPlugin is not null;

    /// <summary>The title of the chain being edited.</summary>
    public string SelectedChainTitle => _selectedChain?.DisplayName ?? "no chain selected";

    /// <summary>Whether the rack is shown in the window. Hidden by default (V2-7 rollback plan).</summary>
    public bool IsVisible
    {
        get => _visible;
        set
        {
            if (_visible == value)
            {
                return;
            }

            _visible = value;
            Raise();

            if (value)
            {
                // Opening the panel is the moment to re-read the plugins: the engine's state may
                // have moved on while the panel was closed and nothing polls it.
                RefreshChains();
            }
        }
    }

    /// <summary>A status line for loads, refusals and scans.</summary>
    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (string.Equals(_statusText, value, StringComparison.Ordinal))
            {
                return;
            }

            _statusText = value;
            Raise();
            Raise(nameof(HasStatus));
        }
    }

    /// <summary>Whether there is a status worth showing.</summary>
    public bool HasStatus => _statusText.Length > 0;

    /// <summary>What the last scan found.</summary>
    public string ScanText
    {
        get => _scanText;
        private set
        {
            if (string.Equals(_scanText, value, StringComparison.Ordinal))
            {
                return;
            }

            _scanText = value;
            Raise();
        }
    }

    /// <summary>How many plugins are loaded in their own child process right now.</summary>
    public int LivePluginCount => _host?.PluginCount ?? 0;

    /// <summary>How many children are still answering.</summary>
    public int LiveProcessCount => _host?.ProcessCount ?? 0;

    /// <summary>The alignment the graph is currently using, in words.</summary>
    public string AlignmentText => _mix.AlignmentIsExact
        ? $"aligned at {_mix.AlignmentTargetFrames} frame(s) "
            + $"({_mix.Format.FramesToMilliseconds(_mix.AlignmentTargetFrames):0.##} ms)"
        : _mix.AlignmentLimitationReason ?? "alignment is limited";

    /// <summary>What the graph is configured for, so a mismatch with the device is visible.</summary>
    public string GraphText =>
        $"{_mix.Format.SampleRate} Hz · {_mix.Format.Channels} ch · {_mix.TrackCount} track(s) "
        + $"· master {_mix.MasterChain.Count} plugin(s)";

    /// <summary>How many chains the rack is holding.</summary>
    public int ChainCount => Chains.Count;

    /// <summary>
    /// Brings the rack's track rows in line with the applications the mixer is showing.
    /// </summary>
    /// <remarks>
    /// Rows are added, never removed. An application that stops playing keeps its chain, which is
    /// the difference between "this track is idle" and "this track was deleted".
    /// </remarks>
    public void SyncTracks(IEnumerable<(string Key, string Name)> live)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool refused = false;

        foreach (var (key, name) in live)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            seen.Add(key);
            refused |= !EnsureTrack(key, name);
        }

        foreach (var track in _tracks.Values)
        {
            track.MarkLive(track.DisplayName, seen.Contains(track.Key));
        }

        if (refused)
        {
            StatusText = $"the mix is limited to {_mix.MaxTracks} tracks";
        }

        Raise(nameof(GraphText));
    }

    /// <summary>
    /// Scans the standard VST3 folders and fills the picker.
    /// </summary>
    /// <remarks>
    /// Discovery only: no module is instantiated, so a plugin that crashes on load cannot affect
    /// this step. That separation is what makes it safe to run on the UI thread.
    /// </remarks>
    public bool ScanPlugins()
    {
        try
        {
            var roots = PluginScanner.DefaultRoots();
            var entries = _scanner.Scan(roots);
            var catalog = PluginCatalog.From(entries, roots);

            Available.Clear();
            foreach (var module in catalog.UsableModules)
            {
                foreach (var pluginClass in module.AudioModules)
                {
                    Available.Add(new PluginCatalogRowViewModel(module, pluginClass));
                }
            }

            int unreadable = catalog.Failures.Count();
            ScanText = $"{Available.Count} plugin(s) in {catalog.Modules.Count()} module(s)"
                + (unreadable > 0 ? $", {unreadable} unreadable" : string.Empty);

            StatusText = Available.Count == 0
                ? "no VST3 plugin was found in the standard folders"
                : string.Empty;

            Raise(nameof(CanAdd));
            return Available.Count > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ScanText = "the scan could not run";
            StatusText = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    /// <summary>Adds the selected plugin to the selected chain.</summary>
    public bool AddSelected()
    {
        if (_selectedChain is null)
        {
            StatusText = "select a chain first";
            return false;
        }

        if (_selectedPlugin is null)
        {
            StatusText = "scan for plugins, then select one";
            return false;
        }

        bool added = _selectedChain.Chain.AddPlugin(_selectedPlugin.BundlePath, _selectedPlugin.ClassIndex);
        StatusText = added
            ? string.Empty
            : _host?.LastFailure ?? "the plugin could not be loaded";

        if (added)
        {
            // A new plugin changes the chain's latency, so every track's compensation is stale
            // until the graph is replanned. Doing it here is what stops the mix drifting.
            _mix.Replan();
            Raise(nameof(AlignmentText));
        }

        return added;
    }

    /// <summary>Removes a plugin from the selected chain and ends its child process.</summary>
    public bool Remove(string instanceKey)
    {
        if (_selectedChain is null)
        {
            return false;
        }

        var stage = _selectedChain.Chain.FindSlot(instanceKey)?.Stage;
        bool removed = _selectedChain.Chain.Remove(instanceKey);

        if (removed && stage is RemoteVst3PluginStage remote)
        {
            // The child is ended here rather than by the chain: the chain is control-plane data,
            // and a plugin that has left a chain must not leave a process behind.
            _host?.Release(remote);
        }

        return removed;
    }

    /// <summary>Re-reads every chain and re-raises the figures the panel shows.</summary>
    public void RefreshChains()
    {
        foreach (var chain in Chains)
        {
            chain.Chain.Reload();
        }

        Raise(nameof(AlignmentText));
        Raise(nameof(GraphText));
        Raise(nameof(LivePluginCount));
        Raise(nameof(LiveProcessCount));
    }

    /// <summary>
    /// Re-raises the engine state of every chain without touching a plugin.
    /// </summary>
    /// <remarks>
    /// Cheap by design: it is called from the mixer's existing discovery refresh, and reading a
    /// parameter list or a preset from every plugin on that cadence would be neither cheap nor
    /// necessary. Only the state words and the fault count can change on their own.
    /// </remarks>
    public void RefreshEngineStates()
    {
        foreach (var chain in Chains)
        {
            chain.Chain.RefreshEngineState();
        }
    }

    /// <summary>
    /// Rebuilds the chains a previous run saved, then pushes their presets back in.
    /// </summary>
    /// <remarks>
    /// Two steps rather than one, because the two halves live in different places: the chain's
    /// shape is settings data, while a preset can only be restored into an instance that already
    /// exists. Loading the plugin first and then applying the preset is also what makes a plugin
    /// that has been uninstalled show up as "missing" rather than as silence.
    /// </remarks>
    public bool RestoreChains()
    {
        if (_restored)
        {
            return true;
        }

        _restored = true;

        try
        {
            return RestoreChainsCore();
        }
        finally
        {
            // From here on the graph is the truth and may be recorded over the saved chains.
            _readyToCapture = true;
        }
    }

    private bool RestoreChainsCore()
    {
        var saved = _settings.Settings.Chains;
        if (saved.Count == 0)
        {
            return true;
        }

        int loaded = 0;
        int missing = 0;

        foreach (var chain in saved)
        {
            if (string.Equals(chain.TrackKey, MasterKey, StringComparison.Ordinal))
            {
                _master.MarkLive("Master bus", true);
            }
            else if (!EnsureTrack(chain.TrackKey, chain.Name ?? chain.TrackKey))
            {
                missing += chain.Plugins.Count;
                continue;
            }

            var row = FindRow(chain.TrackKey);
            if (row is null)
            {
                missing += chain.Plugins.Count;
                continue;
            }

            foreach (var slot in chain.Plugins)
            {
                if (string.IsNullOrWhiteSpace(slot.BinaryPath))
                {
                    missing++;
                    continue;
                }

                var stage = _createStage(slot.BinaryPath, ClassIndexOf(slot.BinaryPath, slot.ClassId));
                if (stage is null)
                {
                    missing++;
                    continue;
                }

                // The saved instance key is reused verbatim: the preset service matches on it, so
                // a freshly generated key would leave every preset unclaimed.
                row.Chain.InsertRaw(slot.InstanceKey, stage);
                loaded++;
            }
        }

        _snapshots.Apply(_mix, _settings);
        _mix.Replan();
        RefreshChains();

        StatusText = missing == 0
            ? $"restored {loaded} plugin(s) in {_snapshots.RestoredChains} chain(s)"
            : $"restored {loaded} plugin(s); {missing} could not be loaded";

        return missing == 0;
    }

    /// <summary>Records the chains and their presets in the settings.</summary>
    public void CaptureChains()
    {
        if (_disposed || _updating || !_readyToCapture)
        {
            return;
        }

        _snapshots.Capture(_mix, _settings);
        _settings.NoteChanged();
    }

    /// <summary>The row for a chain key, or null when no such chain exists.</summary>
    internal RackTrackViewModel? FindRow(string trackKey) =>
        string.Equals(trackKey, MasterKey, StringComparison.Ordinal)
            ? _master
            : _tracks.TryGetValue(trackKey, out var row) ? row : null;

    private bool EnsureTrack(string key, string displayName)
    {
        if (_tracks.TryGetValue(key, out var existing))
        {
            existing.MarkLive(displayName, true);
            return true;
        }

        var track = _mix.FindTrack(key);
        if (track is null && !_mix.TryAddTrack(key, out track, out var reason))
        {
            if (!string.IsNullOrWhiteSpace(reason))
            {
                StatusText = reason;
            }

            return false;
        }

        var row = new RackTrackViewModel(
            key,
            displayName,
            isMaster: false,
            track!.Chain,
            track.Engine,
            _createStage,
            OnChainEdited,
            OpenEditorFor(key),
            CloseEditorFor(key),
            () => track.Gain,
            gain => SetTrackGain(track, gain));

        row.MarkLive(displayName, true);
        _tracks[key] = row;

        int masterIndex = Chains.IndexOf(_master);
        Chains.Insert(masterIndex < 0 ? Chains.Count : masterIndex, row);

        Raise(nameof(ChainCount));
        Raise(nameof(GraphText));

        if (_selectedChain is null)
        {
            SelectedChain = row;
        }

        return true;
    }

    /// <summary>Finds the audio-module class index for a saved binary and class id.</summary>
    private int ClassIndexOf(string binaryPath, string? classId)
    {
        var entry = _scanner.Inspect(binaryPath);
        if (entry.Descriptor is not { } descriptor)
        {
            return -1;
        }

        var match = PluginCatalog.FindClass(descriptor, classId ?? string.Empty)
            ?? descriptor.AudioModules.FirstOrDefault();

        return match?.ClassIndex ?? -1;
    }

    /// <summary>The product path: one child process per plugin.</summary>
    private DspStage? LoadIsolated(string binaryPath, int classIndex)
    {
        if (string.IsNullOrWhiteSpace(binaryPath) || classIndex < 0)
        {
            StatusText = "the saved plugin is not usable any more";
            return null;
        }

        var entry = _scanner.Inspect(binaryPath);
        if (entry.Descriptor is not { } descriptor)
        {
            StatusText = entry.Failure ?? "the module could not be read";
            return null;
        }

        if (classIndex >= descriptor.Classes.Count)
        {
            StatusText = $"class index {classIndex} is out of range for '{descriptor.FileName}'";
            return null;
        }

        _host ??= new IsolatedPluginHost(Environment.ProcessPath ?? string.Empty);

        var stage = _host.Load(descriptor, descriptor.Classes[classIndex], NextInstanceKey());
        if (stage is null)
        {
            StatusText = _host.LastFailure ?? "the plugin could not be loaded";
        }

        Raise(nameof(LivePluginCount));
        Raise(nameof(LiveProcessCount));
        return stage;
    }

    private string NextInstanceKey() => "p" + _nextKey++;

    /// <summary>Applies the master bus fader and records it.</summary>
    private void SetMasterGain(float gain)
    {
        _mix.MasterGain = gain;
        OnGainEdited();
    }

    /// <summary>Applies a track's fader and records it.</summary>
    private void SetTrackGain(DspTrack track, float gain)
    {
        track.Gain = gain;
        OnGainEdited();
    }

    /// <summary>
    /// Records a fader change.
    /// </summary>
    /// <remarks>
    /// The mix already has the new value: a fader is a plain multiply with no latency, so there is
    /// nothing to re-plan. Only the <i>capture</i> is deferred and coalesced, because a drag raises
    /// this once per frame and capturing a preset on every frame would spend the whole gesture
    /// reading plugin state.
    /// </remarks>
    private void OnGainEdited()
    {
        if (_disposed || _updating || !_readyToCapture || _gainCapturePosted || _dispatcher.HasShutdownStarted)
        {
            return;
        }

        _gainCapturePosted = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _gainCapturePosted = false;

            if (_disposed || _updating || !_readyToCapture)
            {
                return;
            }

            _updating = true;
            try
            {
                _snapshots.Capture(_mix, _settings);
                _settings.NoteChanged();
            }
            finally
            {
                _updating = false;
            }
        }));
    }

    private void OnChainEdited()
    {
        if (_disposed)
        {
            return;
        }

        // The graph always follows the edit. This half is never conditional: a chain the engine has
        // not been told about is the defect V2-4 and V2-5 each shipped once.
        _mix.Replan();

        // Recording is the half that has to wait, because a capture taken before the saved chains
        // have been read back would write an empty list over them.
        if (!_updating && _readyToCapture)
        {
            _updating = true;
            try
            {
                _snapshots.Capture(_mix, _settings);
                _settings.NoteChanged();
            }
            finally
            {
                _updating = false;
            }
        }

        Raise(nameof(AlignmentText));
        Raise(nameof(GraphText));
        Raise(nameof(LivePluginCount));
        Raise(nameof(LiveProcessCount));
    }

    /// <summary>The editor opener for one chain.</summary>
    /// <remarks>
    /// The product loads plugins in a child process, so the plugin's own window belongs to that
    /// process and cannot be parented into this one. Asking the child to show it is therefore not a
    /// fallback but the correct mechanism; a plugin without a view answers false, and the panel
    /// keeps showing the parameter list instead.
    /// </remarks>
    private Action<string> OpenEditorFor(string chainKey) => instanceKey =>
    {
        var stage = FindRow(chainKey)?.Chain.FindSlot(instanceKey)?.Stage;

        switch (stage)
        {
            case RemoteVst3PluginStage remote:
                if (!remote.OpenRemoteEditor())
                {
                    StatusText = "this plugin has no window to open";
                }

                break;

            case Vst3PluginStage local:
                if (!local.TryCreateView("editor", out _))
                {
                    StatusText = "this plugin has no window to open";
                }

                break;

            default:
                StatusText = "this plugin has no window to open";
                break;
        }
    };

    private Action<string> CloseEditorFor(string chainKey) => instanceKey =>
    {
        if (FindRow(chainKey)?.Chain.FindSlot(instanceKey)?.Stage is RemoteVst3PluginStage remote)
        {
            remote.CloseRemoteEditor();
        }
    };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Presets are recorded by the application before the settings are flushed; this method
        // only ends the children. Doing it the other way round would either write to a store that
        // is already closed or release an instance before its state could be read.
        _host?.Dispose();
        _host = null;

        // The graph owns the chains and the track engines, so it releases them; releasing a chain
        // here as well would dispose the same object twice.
        _mix.Dispose();
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
