using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Dsp.Stages;
using WenAudioBus.Core.Localization;
using WenAudioBus.Core.Plugins;
using WenAudioBus.Core.Plugins.Bridge;
using WenAudioBus.Core.Settings;
using WenAudioBus.PluginHost;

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
        CategoryKey = PluginCategoryClassifier.Classify(Descriptor, PluginClass);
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

    /// <summary>The name the closed list shows. A WPF ComboBox that is not given a display path falls back
    /// to <c>ToString</c>, and the default for a class is its type name — which is what the rack's
    /// selection box showed until this existed.</summary>
    public override string ToString() => DisplayText;

    /// <summary>
    /// The name with the interface tag behind it, which is what every list of this row shows.
    /// </summary>
    /// <remarks>
    /// "Press the row, get the window" made the tag necessary: a row whose press opens a window and
    /// a row whose press opens a slider list look identical until pressed, and the difference is
    /// exactly what a buyer of the second kind wants to know before pressing. The tag comes from the
    /// scan, which asks the plugin itself in a child process — it is an answer, not a guess, and a
    /// module the scan could not ask shows no tag at all rather than a wrong one.
    /// </remarks>
    public string DisplayText
    {
        get
        {
            var tag = EditorTagText;
            return tag.Length == 0 ? DisplayName : $"{DisplayName}  [{tag}]";
        }
    }

    /// <summary>Canonical Pro Tools-style category key for this plugin.</summary>
    public string CategoryKey { get; }

    /// <summary>Localized category label displayed in the two-step picker.</summary>
    public string CategoryText => PluginCategoryClassifier.LabelFor(CategoryKey);

    /// <summary>The interface tag, or an empty string when the scan does not know.</summary>
    public string EditorTagText => PluginClass.HasView switch
    {
        true => Strings.Current["Rack.HasEditor"],
        false => Strings.Current["Rack.NoEditor"],
        _ => string.Empty,
    };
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

    /// <summary>Reads and writes the track's stereo balance, or null for the master bus.</summary>
    private readonly Func<float>? _readBalance;
    private readonly Action<float>? _writeBalance;

    /// <summary>Reads and writes the track's solo, or null for the master bus.</summary>
    private readonly Func<bool>? _readSolo;
    private readonly Action<bool>? _writeSolo;

    private string _displayName;
    private bool _isLive;
    private float _gain = 1f;
    private float _balance;
    private bool _soloed;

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
        Action<float> writeGain,
        Func<float>? readBalance = null,
        Action<float>? writeBalance = null,
        Func<bool>? readSolo = null,
        Action<bool>? writeSolo = null,
        Action? parameterChanged = null)
    {
        Key = key ?? throw new ArgumentNullException(nameof(key));
        _displayName = ReadableName(Key, displayName);
        IsMaster = isMaster;

        _gain = readGain();
        _writeGain = writeGain;

        _readBalance = readBalance;
        _writeBalance = writeBalance;
        _readSolo = readSolo;
        _writeSolo = writeSolo;
        _balance = readBalance?.Invoke() ?? 0f;
        _soloed = readSolo?.Invoke() ?? false;

        Chain = new PluginChainViewModel(
            _displayName,
            chain,
            engine,
            createStage,
            changed,
            openEditor,
            closeEditor,
            parameterChanged);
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

    /// <summary>
    /// False on the master bus, which has no channels to lean between.
    /// </summary>
    public bool BalanceAvailable => _writeBalance is not null;

    /// <summary>
    /// Stereo balance, -1 (hard left) to 1 (hard right). Both channels untouched at 0.
    /// </summary>
    /// <remarks>
    /// Balance and not pan: the audio here is an application's finished stereo output, so the
    /// honest operation is attenuating one side. Panning would mean summing to mono first and
    /// then placing it, which throws away an image the user did not ask to lose.
    /// </remarks>
    public float Balance
    {
        get => _balance;
        set
        {
            if (!float.IsFinite(value))
            {
                return;
            }

            float clamped = value < -1f ? -1f : value > 1f ? 1f : value;
            if (Math.Abs(_balance - clamped) < 0.0005f)
            {
                return;
            }

            _balance = clamped;
            Raise(nameof(Balance));
            Raise(nameof(BalanceText));
            _writeBalance?.Invoke(clamped);
        }
    }

    /// <summary>The balance as the UI reads it: <c>C</c>, <c>L37</c>, <c>R80</c>.</summary>
    public string BalanceText => Math.Abs(_balance) < 0.005f
        ? "C"
        : (_balance < 0f ? "L" : "R") + Math.Round(Math.Abs(_balance) * 100);

    /// <summary>False on the master bus: soloing the sum would mean nothing.</summary>
    public bool SoloAvailable => _writeSolo is not null;

    /// <summary>
    /// Whether this track is one of the soloed ones.
    /// </summary>
    /// <remarks>
    /// Solo is a property of the whole mix and not of a track — a track cannot know whether
    /// anything else is soloed — so this only records the intention. The mix decides, once per
    /// block, from every track's answer.
    /// </remarks>
    public bool IsSoloed
    {
        get => _soloed;
        set
        {
            if (_soloed == value)
            {
                return;
            }

            _soloed = value;
            Raise(nameof(IsSoloed));
            _writeSolo?.Invoke(value);
        }
    }

    /// <summary>Whether the application behind this row is in the mixer right now.</summary>
    public bool IsLive => _isLive || IsMaster;

    /// <summary>
    /// Whether the user is allowed to take this row out of the source list.
    /// </summary>
    /// <remarks>
    /// Master cannot be, and for a reason worth showing rather than a disabled button with no
    /// explanation: the master bus is where everything arrives, so "remove the master" is not a
    /// request this product can honour.
    /// </remarks>
    public bool CanRemove => !IsMaster;

    /// <summary>How many plugins are on this row's chain, which is what a removal would cost.</summary>
    public int PluginCount => Chain.Slots.Count;

    /// <summary>True when removing this row would throw away plugins that were set up.</summary>
    public bool RemovalCostsWork => CanRemove && Chain.Slots.Count > 0;

    /// <summary>
    /// What the remove button does, said before it is clicked.
    /// </summary>
    public string RemoveTooltip => !CanRemove
        ? "Master 不是音源，不能移除"
        : RemovalCostsWork
            ? $"把「{DisplayName}」从音源列表移除，并删掉它保存的 {PluginCount} 个插件（含参数）"
            : $"把「{DisplayName}」从音源列表移除";

    /// <summary>A short note about why the row is there.</summary>
    public string DetailText => IsMaster
        ? Strings.Current["Rack.MasterDetail"]
        : IsLive ? Strings.Current["Rack.AppLive"] : Strings.Current["Rack.AppIdle"];

    internal void MarkLive(string displayName, bool live)
    {
        displayName = ReadableName(Key, displayName);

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

    /// <summary>
    /// A readable row name, unpacked from the key when nothing friendlier was ever learned.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An application that is not playing has no session, and a session is the only place the product
    /// learns a name from (System Sounds, the session's own name, the file description, the process
    /// name). A chain restored from settings for an application that has not come back yet therefore
    /// arrives with nothing but its key — and a key is an identity, deliberately not a label. Showing
    /// it verbatim put <c>exe:c:\users\...\opencode.exe</c> in the middle of the panel.
    /// </para>
    /// <para>
    /// This <b>unpacks the key rather than inventing anything</b>: it drops the scheme, and for a path
    /// it takes the file's own name. The key itself is never touched — it is what the chain is stored
    /// under, and what the mixer and the engine match on.
    /// </para>
    /// </remarks>
    internal static string ReadableName(string key, string? name)
    {
        if (!string.IsNullOrWhiteSpace(name) && !string.Equals(name, key, StringComparison.Ordinal))
        {
            return name;
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            return name ?? string.Empty;
        }

        if (key.StartsWith("sys:", StringComparison.Ordinal))
        {
            return "System Sounds";
        }

        if (key.StartsWith("exe:", StringComparison.Ordinal))
        {
            string path = key[4..];
            string file = path[(path.LastIndexOf('\\') + 1)..];
            int dot = file.LastIndexOf('.');
            return dot > 0 ? file[..dot] : file;
        }

        if (key.StartsWith("proc:", StringComparison.Ordinal))
        {
            return key[5..];
        }

        if (key.StartsWith("inst:", StringComparison.Ordinal))
        {
            return key[5..];
        }

        return key;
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

    /// <summary>
    /// Sources the user removed from the list during this run.
    /// </summary>
    /// <remarks>
    /// Runtime only, and deliberately so. A source that is still producing sound would otherwise
    /// come straight back the next time the mixer refreshes, which would make the remove button
    /// look broken. Persisting this instead would be the worse answer: a list of things the product
    /// must never show again, with no way to bring one back and no way to see that it is there.
    /// What makes a removal stick across a restart is the other half of
    /// <see cref="RemoveSource"/> — the saved chain is deleted — so an application that is silent
    /// stays gone, and one that is playing returns because it is there, not because it was hidden.
    /// </remarks>
    private readonly HashSet<string> _dismissed = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether chains and their presets are recorded and read back.
    /// </summary>
    /// <remarks>
    /// <b>On again, in V3-4.</b> It was switched off in 39cd344 because a chain that half-loads
    /// used to become a channel that was quietly wrong. That failure mode is what V3-4 fixes —
    /// every part of a restore that cannot be honoured is now named in
    /// <see cref="SnapshotProblems"/> and shown on the rack — so the switch can go back on without
    /// the silence that made it dangerous. The plugin path it was waiting on is the one 39cd344
    /// itself put in place: inserts run in this process.
    /// </remarks>
    private static readonly bool SnapshotsEnabled = true;

    private IsolatedPluginHost? _host;

    /// <summary>
    /// Why the last plugin could not be loaded, or null when it could.
    /// </summary>
    /// <remarks>
    /// Kept here rather than only in <see cref="StatusText"/> because the add path overwrites the
    /// status line with a generic sentence of its own, and a refusal that carries a reason — "this
    /// plugin crashes its own process" — is worth more than "the plugin could not be loaded".
    /// </remarks>
    private string? _loadFailure;
    private Vst3PluginManager? _plugins;
    private readonly Dictionary<string, PluginEditorHost> _editors = new(StringComparer.Ordinal);
    private PluginCatalogRowViewModel? _selectedPlugin;
    private PluginCategoryOptionViewModel? _selectedCategory;
    private string _selectedCategoryKey = PluginCategoryClassifier.All;
    private RackTrackViewModel? _selectedChain;
    private string _statusText = string.Empty;
    private string _scanText = "not scanned yet";
    private string _scanTooltip = "the scan has not run yet";
    private bool _scanInFlight;
    private int _lastScanProbed;
    private int _lastScanFromIndex;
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

    private int _gainCapturePosted;
    private float _outputAmount;
    private HashSet<string> _liveKeys = new(StringComparer.Ordinal);

    /// <summary>How the balance verdict is obtained. Null means metering is not wired up.</summary>
    /// <remarks>
    /// A delegate rather than a service, because the rack must not know what is behind it: session
    /// discovery belongs to the mixer, and the rack is handed only the conclusion. See
    /// <see cref="LevelHintReading"/>.
    /// </remarks>
    private readonly Func<LevelHintReading>? _readLevelHint;

    /// <summary>The last metering verdict, or null before the first reading.</summary>
    private LevelHintReading? _hint;

    /// <param name="settings">The store the chains are saved in.</param>
    /// <param name="mix">The graph to edit, or null to make a default one.</param>
    /// <param name="createStage">
    /// How a plugin becomes a stage. Null uses the in-process path, which is the product path.
    /// </param>
    /// <param name="readLevelHint">
    /// Reads the current output balance verdict. Null means metering is not wired up, in which case
    /// no balance hint is ever offered.
    /// </param>
    public PluginRackViewModel(
        SettingsStore settings,
        MixGraph? mix = null,
        Func<string, int, DspStage?>? createStage = null,
        Func<LevelHintReading>? readLevelHint = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _mix = mix ?? new MixGraph(DspFormat.Default);
        _createStage = createStage ?? LoadInProcess;
        _readLevelHint = readLevelHint;

        _master = new RackTrackViewModel(
            MasterKey,
            Strings.Current["Rack.MasterBus"],
            isMaster: true,
            _mix.MasterChain,
            _mix.MasterEngine,
            _createStage,
            OnChainEdited,
            OpenEditorFor(MasterKey),
            CloseEditorFor(MasterKey),
            () => _mix.MasterGain,
            SetMasterGain,
            parameterChanged: CaptureSoon);

        Chains = new ObservableCollection<RackTrackViewModel>();
        VisibleChains = new ObservableCollection<RackTrackViewModel>();
        Available = new ObservableCollection<PluginCatalogRowViewModel>();
        Categories = new ObservableCollection<PluginCategoryOptionViewModel>();
        FilteredAvailable = new System.Windows.Data.ListCollectionView(Available)
        {
            Filter = MatchesSelectedCategory,
        };
        RebuildCategories();
        Strings.Current.PropertyChanged += OnRackLanguageChanged;

        // One preset library for the whole rack, next to the settings like the index. It is built
        // here rather than on first use so a window opened from any surface sees the same shelf.
        Presets = new PluginPresetLibraryViewModel(
            this,
            PluginPresetStore.Load(_settings.DataDirectory));

        // The master bus is always the last row: it is the one chain that exists whether or not any
        // application is playing, so it is also the one a first-time user can add a plugin to.
        Chains.Add(_master);
        VisibleChains.Add(_master);
        _selectedChain = _master;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Raised when the rack changed something that can alter which applications the audio path has
    /// to carry: a plugin joining or leaving a chain, or one being switched on or off.
    /// </summary>
    /// <remarks>
    /// <b>Why the mixer cannot discover this on its own.</b> Whether an application needs carrying
    /// depends on whether its chain holds a plugin, and the rack is the only object that knows when
    /// that changed. The mixer's own refresh runs when Windows says a session changed; a plugin
    /// being added changes nothing Windows can see, so without this notice the graph sits there with
    /// a plugin in it and not one sample to process. That is exactly what was measured on the
    /// development machine: a real plugin added in 32 ms, and the engine never created.
    /// </remarks>
    internal event Action? CarryingChanged;

    /// <summary>
    /// Raised once per isolated pre-flight probe. Deliberately a plain event over a
    /// value type: this file must not know that the Platform exists (the boundary
    /// check in WenBusVerify asserts that), so the composition root subscribes.
    /// </summary>
    internal event Action<PluginProbeObservation>? PluginProbed;

    /// <summary>
    /// The parts of the last restore that could not be honoured, each with its reason.
    /// </summary>
    /// <remarks>
    /// A snapshot that half-loads is the failure mode that made snapshots dangerous enough to
    /// switch off: the rack looked fine while a channel was quietly wrong. Every refusal is
    /// therefore named here and drawn on the rack, so a chain that comes back incomplete says
    /// which plugin and why instead of pretending.
    /// </remarks>
    public ObservableCollection<string> SnapshotProblems { get; } = [];

    /// <summary>True when the last restore left something unloaded.</summary>
    public bool HasSnapshotProblems => SnapshotProblems.Count > 0;

    /// <summary>The problems as one line, for a status strip.</summary>
    public string SnapshotProblemsText => string.Join("；", SnapshotProblems);

    /// <summary>Every editable chain in memory (including quiet restored tracks), then the master bus.</summary>
    public ObservableCollection<RackTrackViewModel> Chains { get; }

    /// <summary>
    /// The chains shown in the rack's source list: strictly applications outputting audio right now,
    /// followed by the master bus. Quiet and previously-seen tracks remain loaded in <see cref="Chains"/>
    /// so their plugins and parameters are never discarded.
    /// </summary>
    public ObservableCollection<RackTrackViewModel> VisibleChains { get; }

    /// <summary>Every audio module the last scan found.</summary>
    public ObservableCollection<PluginCatalogRowViewModel> Available { get; }

    /// <summary>Categories for the rack's two-step plugin dropdown.</summary>
    public ObservableCollection<PluginCategoryOptionViewModel> Categories { get; }

    /// <summary>Filtered view over <see cref="Available"/> matching <see cref="SelectedCategory"/>.</summary>
    public ICollectionView FilteredAvailable { get; }

    /// <summary>The selected category in the rack's quick-add bar.</summary>
    public PluginCategoryOptionViewModel? SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (value is null || ReferenceEquals(_selectedCategory, value))
            {
                return;
            }

            _selectedCategory = value;
            _selectedCategoryKey = value.Key;
            Raise();
            FilteredAvailable.Refresh();
            if (_selectedPlugin is not null && !MatchesSelectedCategory(_selectedPlugin))
            {
                SelectedPlugin = null;
            }
        }
    }

    /// <summary>
    /// Whether plugin chains and their parameters stay saved automatically across restarts and
    /// Windows reboots until manually turned off or removed.
    /// </summary>
    public bool AutoPersistPlugins
    {
        get => _settings.Settings.AutoPersistPlugins;
        set
        {
            if (_settings.Settings.AutoPersistPlugins == value)
            {
                return;
            }

            _settings.Settings.AutoPersistPlugins = value;

            if (value)
            {
                // Re-enabling immediately saves the current live rack state so nothing is lost on reboot.
                if (SnapshotsEnabled && !_disposed && !_updating && _readyToCapture)
                {
                    _updating = true;
                    try
                    {
                        _snapshots.Capture(_mix, _settings);
                    }
                    finally
                    {
                        _updating = false;
                    }
                }
            }

            _settings.NoteChanged();
            _settings.Flush();
            Raise();
            Raise(nameof(AutoPersistHint));
        }
    }

    /// <summary>Compact status text shown next to the auto-persist toggle.</summary>
    public string AutoPersistHint => AutoPersistPlugins
        ? Strings.Current["Rack.AutoPersistOn"]
        : Strings.Current["Rack.AutoPersistOffShort"];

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
            Raise(nameof(IsMasterSelected));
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
                // have moved on while the panel was closed and nothing polls it. The balance hint is
                // read at the same moment, so opening the rack always shows a current verdict.
                RefreshChains();
                UpdateLevelHint();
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

    /// <summary>
    /// Where the last scan looked, and what it could not read.
    /// </summary>
    /// <remarks>
    /// "Not everything was found" is a question about folders and failures, so the answer belongs
    /// next to the count rather than in a log the user will never open: hovering the summary names
    /// every folder searched and every module that refused, with the reason it gave.
    /// </remarks>
    public string ScanTooltip
    {
        get => _scanTooltip;
        private set
        {
            if (string.Equals(_scanTooltip, value, StringComparison.Ordinal))
            {
                return;
            }

            _scanTooltip = value;
            Raise();
        }
    }

    /// <summary>How many plugins are loaded in their own child process right now.</summary>
    public int LivePluginCount => _host?.PluginCount ?? 0;

    /// <summary>How many children are still answering.</summary>
    public int LiveProcessCount => _host?.ProcessCount ?? 0;

    /// <summary>The alignment the graph is currently using, in words.</summary>
    public string AlignmentText => _mix.AlignmentIsExact
        ? string.Format(
            Strings.Current["Rack.Aligned"],
            _mix.AlignmentTargetFrames,
            _mix.Format.FramesToMilliseconds(_mix.AlignmentTargetFrames))
        : _mix.AlignmentLimitationReason ?? Strings.Current["Rack.AlignmentLimited"];

    /// <summary>What the graph is configured for, so a mismatch with the device is visible.</summary>
    public string GraphText => string.Format(
        Strings.Current["Rack.GraphSummary"],
        _mix.Format.SampleRate,
        _mix.Format.Channels,
        _mix.TrackCount,
        _mix.MasterChain.Count);

    /// <summary>How many chains the rack is holding.</summary>
    public int ChainCount => Chains.Count;

    /// <summary>
    /// The mix graph itself, for the audio engine.
    /// </summary>
    /// <remarks>
    /// The rack owns the graph because it owns the chains and the latency plan. The engine borrows
    /// it to run blocks; it never mutates a chain, and the only object the two share is the graph's
    /// stage list, which the process gate protects.
    /// </remarks>
    internal MixGraph Mix => _mix;

    // ------------------------------------------------------------------
    // The output compressor
    // ------------------------------------------------------------------

    /// <summary>True when the master bus chain is the one being edited.</summary>
    /// <remarks>
    /// The output compressor belongs to the output, not to a track, so its controls are shown only
    /// when the master row is selected. Binding the panel's visibility to this is what lets the same
    /// panel serve both "one track's chain" and "the output".
    /// </remarks>
    public bool IsMasterSelected => _selectedChain?.IsMaster == true;

    /// <summary>Which compressor is looking after the output.</summary>
    public OutputCompressorMode OutputMode
    {
        get => _mix.OutputMode;
        set
        {
            if (_mix.OutputMode == value)
            {
                return;
            }

            _mix.OutputMode = value;

            // The knob is not stored, so it is re-derived from whichever parameters are in force.
            _outputAmount = AmountFromThreshold(_mix.OutputCompressor.ThresholdDb);

            Raise(nameof(OutputMode));
            Raise(nameof(IsOutputOff));
            Raise(nameof(IsOutputNative));
            Raise(nameof(IsOutputPlugin));
            Raise(nameof(OutputModeText));
            Raise(nameof(OutputAmount));
            Raise(nameof(ShowOutputPluginWarning));

            // Choosing a mode answers the balance hint, so the strip goes away the moment it is
            // clicked rather than waiting for the next measurement to agree.
            Raise(nameof(HasLevelHint));
            CaptureSoon();
        }
    }

    public bool IsOutputOff => _mix.OutputMode == OutputCompressorMode.Off;

    public bool IsOutputNative => _mix.OutputMode == OutputCompressorMode.Native;

    public bool IsOutputPlugin => _mix.OutputMode == OutputCompressorMode.Plugin;

    /// <summary>One line saying what is currently compressing the output.</summary>
    public string OutputModeText => _mix.OutputMode switch
    {
        OutputCompressorMode.Native => "内置压缩器：只用 WEN 自己，开销最小。",
        OutputCompressorMode.Plugin => "插件压缩器：把压缩器插件加到本链（内置已让位，两者不会同时工作）。",
        _ => "输出未压缩。",
    };

    /// <summary>
    /// The built-in compressor's one-knob strength, 0..1.
    /// </summary>
    /// <remarks>
    /// A preset, not stored state: it writes the four shaping parameters, and moving one of those by
    /// hand afterwards does not move this back. Held here rather than on the stage for that reason —
    /// the stage has no opinion about where a preset came from.
    /// </remarks>
    public float OutputAmount
    {
        get => _outputAmount;
        set
        {
            float clamped = float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;
            if (Math.Abs(_outputAmount - clamped) < 0.0005f)
            {
                return;
            }

            _outputAmount = clamped;
            _mix.OutputCompressor.SetAmount(clamped);
            Raise(nameof(OutputAmount));
            RaiseCompressorParameters();
            CaptureSoon();
        }
    }

    public float ThresholdDb
    {
        get => _mix.OutputCompressor.ThresholdDb;
        set => SetCompressorParameter(() => _mix.OutputCompressor.ThresholdDb = value, nameof(ThresholdDb));
    }

    public float Ratio
    {
        get => _mix.OutputCompressor.Ratio;
        set => SetCompressorParameter(() => _mix.OutputCompressor.Ratio = value, nameof(Ratio));
    }

    public float AttackMs
    {
        get => _mix.OutputCompressor.AttackMs;
        set => SetCompressorParameter(() => _mix.OutputCompressor.AttackMs = value, nameof(AttackMs));
    }

    public float ReleaseMs
    {
        get => _mix.OutputCompressor.ReleaseMs;
        set => SetCompressorParameter(() => _mix.OutputCompressor.ReleaseMs = value, nameof(ReleaseMs));
    }

    public float MakeupDb
    {
        get => _mix.OutputCompressor.MakeupDb;
        set => SetCompressorParameter(() => _mix.OutputCompressor.MakeupDb = value, nameof(MakeupDb));
    }

    /// <summary>How hard the built-in compressor worked on the most recent block, in dB.</summary>
    public float ReductionDb => _mix.OutputCompressor.GainReductionDb;

    /// <summary>The reduction as a sentence, for the readout beside the strength slider.</summary>
    public string ReductionText => ReductionDb < 0.05f
        ? "此刻未在压缩"
        : $"此刻正在压缩 {ReductionDb:0.0} dB";

    /// <summary>The first scanned compressor the "use a plugin" path can offer, or null.</summary>
    /// <remarks>
    /// Matched on the VST3 category and on the display name, because a plugin that is a compressor is
    /// not obliged to say so in a standard way; a false negative only means the user picks it from
    /// the list by hand.
    /// </remarks>
    public PluginCatalogRowViewModel? SuggestedCompressor
    {
        get
        {
            foreach (var row in Available)
            {
                if (IsCompressor(row))
                {
                    return row;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Whether a scanned class is a dynamics processor, which is what "a compressor" means here.
    /// </summary>
    /// <remarks>
    /// Matched on the VST3 category and, failing that, on the display name, because a plugin that is a
    /// compressor is not obliged to say so in a standard way. A false negative only means the user
    /// picks it out of the list by hand; it never means anything runs twice, because the mode is what
    /// prevents that and the warning below catches the rest.
    /// </remarks>
    private static bool IsCompressor(PluginCatalogRowViewModel row) =>
        row.PluginClass.Category.Contains("Dynamics", StringComparison.OrdinalIgnoreCase)
        || row.DisplayName.Contains("compress", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the scan found a compressor to offer.</summary>
    public bool HasSuggestedCompressor => SuggestedCompressor is not null;

    /// <summary>
    /// True when the built-in compressor is on while the master chain also holds plugins.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The mode value makes "two compressors at once" unrepresentable through the mode buttons, and
    /// adding a dynamics processor to the master bus switches the mode by itself. What this catches is
    /// the leftover arrangement: a plugin already sitting on the bus — restored from a snapshot, or
    /// added while the built-in compressor was off — with the built-in compressor chosen afterwards.
    /// </para>
    /// <para>
    /// WEN does not silently rewrite the user's chain to resolve it. It says what it sees and leaves
    /// the choice where it belongs.
    /// </para>
    /// </remarks>
    public bool ShowOutputPluginWarning =>
        _mix.OutputMode == OutputCompressorMode.Native && _master.Chain.HasPlugins;

    /// <summary>
    /// Puts a compressor the scan found onto the master chain and hands the output over to it.
    /// </summary>
    /// <remarks>
    /// Adding the plugin and switching the mode are two steps on purpose: if the plugin fails to
    /// load, the mode is never switched, so a failure leaves the output exactly as it was rather than
    /// pointing at a compressor that is not there.
    /// </remarks>
    public bool AddSuggestedCompressor()
    {
        var suggested = SuggestedCompressor;
        if (suggested is null)
        {
            StatusText = "没有找到压缩器插件：先“扫描 VST3”，或者直接用内置压缩器。";
            return false;
        }

        SelectedChain = _master;
        SelectedPlugin = suggested;

        if (!AddSelected())
        {
            return false;
        }

        OutputMode = OutputCompressorMode.Plugin;
        return true;
    }

    private void SetCompressorParameter(Action apply, string name)
    {
        apply();
        Raise(name);
        CaptureSoon();
    }

    private void RaiseCompressorParameters()
    {
        Raise(nameof(ThresholdDb));
        Raise(nameof(Ratio));
        Raise(nameof(AttackMs));
        Raise(nameof(ReleaseMs));
        Raise(nameof(MakeupDb));
    }

    /// <summary>
    /// The strength a set of parameters most likely came from, so the one-knob control lands
    /// somewhere sensible when a snapshot is restored.
    /// </summary>
    /// <remarks>
    /// The exact inverse of the preset is not recoverable — the parameters are the stored truth and
    /// the strength is not — so this reads the threshold, which the preset moves first and furthest.
    /// A user who only ever turned individual parameters therefore sees the knob land near where
    /// those parameters imply, rather than snapping to zero.
    /// </remarks>
    private static float AmountFromThreshold(float thresholdDb)
    {
        float span = CompressorStage.MaxThresholdDb - CompressorStage.PresetTopThresholdDb;
        float amount = (CompressorStage.MaxThresholdDb - thresholdDb) / span;
        return float.IsFinite(amount) ? Math.Clamp(amount, 0f, 1f) : 0f;
    }

    // ------------------------------------------------------------------
    // The balance hint
    // ------------------------------------------------------------------

    /// <summary>
    /// True when the applications playing right now are uneven enough to be worth compressing.
    /// </summary>
    /// <remarks>
    /// A <b>suggestion</b>, not a warning: it is true only when the measured gap is large, and the
    /// rest of the time the panel says nothing at all. See <see cref="LevelBalanceAdvisor"/> for the
    /// thresholds and why they are set where they are, and <see cref="LevelHintPolicy"/> for why it
    /// also goes quiet as soon as a compressor mode has been chosen.
    /// </remarks>
    public bool HasLevelHint => LevelHintPolicy.ShouldOffer(_hint?.Suggest == true, OutputMode);

    /// <summary>The hint's sentence, or empty when there is nothing worth saying.</summary>
    public string LevelHintText => _hint?.Reason ?? string.Empty;

    /// <summary>
    /// Turns on the built-in compressor at a moderate strength, which is what the hint is offering.
    /// </summary>
    /// <remarks>
    /// It turns on the <i>built-in</i> compressor rather than reaching for a plugin, because that is
    /// the low-overhead option and the one that works without the user owning anything. The strength
    /// lands in the middle of the range: a gap worth mentioning is handled comfortably there, and the
    /// knob is right there to move.
    /// </remarks>
    public void ApplyLevelHint()
    {
        OutputMode = OutputCompressorMode.Native;
        OutputAmount = 0.6f;
        StatusText = "已打开内置压缩器来平衡音量；可以用“强度”再微调。";
    }

    /// <summary>Compares the applications' peaks and updates the hint if the verdict changed.</summary>
    /// <remarks>
    /// <b>There is no timer here.</b> The hint is refreshed on the mixer's existing session refresh,
    /// which already fires on every session event and on the low-frequency reconcile — the same tick
    /// that keeps the rack's engine state current. That is enough for a suggestion: the moment an
    /// application starts playing it raises a session event, and the verdict for it follows. Polling
    /// peaks twenty times a second would buy a smoother number and cost the product a fourth timer
    /// for no decision the user actually makes.
    /// </remarks>
    private void UpdateLevelHint()
    {
        if (_readLevelHint is null || _disposed)
        {
            return;
        }

        LevelHintReading reading;
        try
        {
            reading = _readLevelHint();
        }
        catch (Exception ex)
        {
            // Metering is a hint; it must never be able to take the panel with it. The verdict is
            // cleared so the panel offers nothing rather than something stale, and the failure is
            // said rather than swallowed.
            _hint = null;
            Raise(nameof(HasLevelHint));
            Raise(nameof(LevelHintText));
            StatusText = $"读取各软件音量失败：{ex.GetType().Name}";
            return;
        }

        if (_hint == reading)
        {
            return;
        }

        _hint = reading;
        Raise(nameof(HasLevelHint));
        Raise(nameof(LevelHintText));
    }

    /// <summary>
    /// Brings the rack's track rows in line with the applications the mixer is showing.
    /// </summary>
    /// <remarks>
    /// Rows are added, never removed. An application that stops playing keeps its chain, which is
    /// the difference between "this track is idle" and "this track was deleted".
    /// </remarks>
    public void SyncTracks(IEnumerable<(string Key, string Name)> live)
    {
        var previouslyLive = _liveKeys;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        bool refused = false;

        foreach (var (key, name) in live)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            seen.Add(key);

            if (!string.IsNullOrWhiteSpace(name))
            {
                names[key] = name;
            }

            refused |= !EnsureTrack(key, name);
        }

        _liveKeys = seen;

        foreach (var track in _tracks.Values)
        {
            // The fresh name is passed through, not the row's own: a row has to follow an application
            // that has been renamed (or whose description Windows only learns once it plays) rather
            // than freeze the name it was created with. When the application is not live there is no
            // fresh name, and the row keeps the last one it knew.
            string name = names.TryGetValue(track.Key, out var live_)
                ? live_
                : track.DisplayName;

            track.MarkLive(name, seen.Contains(track.Key));
        }

        SyncVisibleChains(seen);

        if (_selectedChain is { IsMaster: false } selected
            && previouslyLive.Contains(selected.Key)
            && !seen.Contains(selected.Key))
        {
            SelectedChain = _master;
        }

        if (refused)
        {
            StatusText = $"the mix is limited to {_mix.MaxTracks} tracks";
        }

        Raise(nameof(GraphText));
    }

    private void SyncVisibleChains(HashSet<string> liveKeys)
    {
        bool changed = false;

        for (int i = VisibleChains.Count - 1; i >= 0; i--)
        {
            var row = VisibleChains[i];
            if (!row.IsMaster && !liveKeys.Contains(row.Key))
            {
                VisibleChains.RemoveAt(i);
                changed = true;
            }
        }

        foreach (var row in Chains)
        {
            if (row.IsMaster || !liveKeys.Contains(row.Key) || VisibleChains.Contains(row))
            {
                continue;
            }

            int masterIndex = VisibleChains.IndexOf(_master);
            VisibleChains.Insert(masterIndex < 0 ? VisibleChains.Count : masterIndex, row);
            changed = true;
        }

        if (!VisibleChains.Contains(_master))
        {
            VisibleChains.Add(_master);
            changed = true;
        }

        if (changed)
        {
            Raise(nameof(SourceCount));
        }
    }

    /// <summary>
    /// Scans the standard VST3 folders and fills the picker.
    /// </summary>
    /// <remarks>
    /// <b>This blocks until every module has answered.</b> The UI calls <see cref="BeginScan"/>
    /// instead; the synchronous form exists for tests and for callers already on a worker. Each
    /// module is read in a child process, because reading a module means running its code — ten
    /// of the modules installed on the development machine crash the reader outright.
    /// </remarks>
    public bool ScanPlugins() => ScanPlugins(false);

    /// <param name="force">Read every module again even when the index already remembers it.</param>
    public bool ScanPlugins(bool force)
    {
        try
        {
            var roots = PluginScanner.DefaultRoots();
            var entries = NewScanner(force).Scan(roots);
            ApplyCatalog(entries, roots);
            return Available.Count > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ScanText = "the scan could not run";
            StatusText = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Runs the scan on a worker and applies the result on the dispatcher.
    /// </summary>
    /// <remarks>
    /// A scan of a real machine takes tens of seconds (one child process per module), so doing it
    /// on the UI thread would freeze the window for the whole time. Progress is reported per
    /// module, which also shows that a broken module costs one entry rather than the session.
    /// </remarks>
    public void BeginScan() => BeginScan(false);

    /// <summary>
    /// Runs the scan on a worker and applies the result on the dispatcher.
    /// </summary>
    /// <param name="force">
    /// True to read every module again. A module whose file is unchanged is answered from the
    /// index otherwise, which is what makes a second launch quick.
    /// </param>
    public void BeginScan(bool force)
    {
        if (_scanInFlight)
        {
            return;
        }

        _scanInFlight = true;
        ScanText = Strings.Current["Rack.Scanning"];
        StatusText = string.Empty;

        var roots = PluginScanner.DefaultRoots();

        Task.Run(() =>
        {
            IReadOnlyList<PluginScanEntry>? entries = null;
            string? failure = null;
            int probed = 0;
            int reused = 0;

            try
            {
                var scanner = NewScanner(force);
                scanner.Progress = text => _dispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    new Action(() => ScanText = string.Format(Strings.Current["Rack.ScanningFolder"], text)));

                entries = scanner.Scan(roots);
                probed = scanner.LastScanProbed;
                reused = scanner.LastScanFromIndex;
            }
            catch (Exception ex)
            {
                failure = $"{ex.GetType().Name}: {ex.Message}";
            }

            _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                _scanInFlight = false;
                _lastScanProbed = probed;
                _lastScanFromIndex = reused;

                if (entries is null)
                {
                    ScanText = "the scan could not run";
                    StatusText = failure ?? "the scan could not run";
                    return;
                }

                ApplyCatalog(entries, roots);
            }));
        });
    }

    /// <summary>
    /// One scanner, carrying the remembered results of the last scan.
    /// </summary>
    /// <remarks>
    /// The index lives next to the settings, so a second launch answers unchanged modules from
    /// disk instead of starting a child process per module — the scan of a real machine is
    /// measured in tens of seconds, and it used to be paid in full every time.
    /// </remarks>
    private IsolatedPluginScanner NewScanner(bool force) => new()
    {
        Index = new PluginIndexStore(_settings.DataDirectory),
        ForceRescan = force,
    };

    /// <summary>
    /// The plugin preset library: one plugin's own settings, kept and called back on purpose.
    /// </summary>
    /// <remarks>
    /// The third layer of memory, after the settings' crash record and the named mixer snapshots.
    /// It is the only one that travels: a preset can be exported and handed to somebody else, and
    /// an import puts it beside what is already here rather than over it.
    /// </remarks>
    public PluginPresetLibraryViewModel Presets { get; }

    /// <summary>Fills the picker from a finished scan.</summary>
    private void ApplyCatalog(IReadOnlyList<PluginScanEntry> entries, IReadOnlyList<string> roots)
    {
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
            + (unreadable > 0 ? $", {unreadable} unreadable" : string.Empty)
            + (_lastScanFromIndex > 0 ? $" · {_lastScanFromIndex} 个沿用上次结果" : string.Empty);

        var failures = catalog.Failures.ToList();

        var lines = new List<string>
        {
            failures.Count == 0
                ? "every module in these folders was readable:"
                : "not readable (these are skipped, the rest are fine):",
        };

        foreach (var entry in failures)
        {
            lines.Add($"{Path.GetFileName(entry.Path)} — {entry.Failure}");
        }

        lines.Add(string.Empty);
        lines.Add("folders searched:");
        lines.AddRange(roots);

        ScanTooltip = string.Join(Environment.NewLine, lines);

        StatusText = Available.Count == 0
            ? "no VST3 plugin was found in the standard folders"
            : string.Empty;

        RebuildCategories();
        FilteredAvailable.Refresh();
        if (_selectedPlugin is not null && !MatchesSelectedCategory(_selectedPlugin))
        {
            SelectedPlugin = null;
        }

        Raise(nameof(CanAdd));
        Raise(nameof(HasSuggestedCompressor));
    }

    private void RebuildCategories()
    {
        var counts = Available
            .GroupBy(r => r.CategoryKey, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        Categories.Clear();
        Categories.Add(new PluginCategoryOptionViewModel(
            PluginCategoryClassifier.All,
            PluginCategoryClassifier.LabelFor(PluginCategoryClassifier.All),
            Available.Count));

        foreach (var key in PluginCategoryClassifier.OrderedKeys)
        {
            if (counts.TryGetValue(key, out int count) && count > 0)
            {
                Categories.Add(new PluginCategoryOptionViewModel(
                    key,
                    PluginCategoryClassifier.LabelFor(key),
                    count));
            }
        }

        var next = Categories.FirstOrDefault(c => string.Equals(c.Key, _selectedCategoryKey, StringComparison.Ordinal))
            ?? Categories.FirstOrDefault();
        _selectedCategory = next;
        _selectedCategoryKey = next?.Key ?? PluginCategoryClassifier.All;
        Raise(nameof(SelectedCategory));
    }

    private bool MatchesSelectedCategory(object item)
    {
        if (item is not PluginCatalogRowViewModel row)
        {
            return false;
        }

        return string.Equals(_selectedCategoryKey, PluginCategoryClassifier.All, StringComparison.Ordinal)
            || string.Equals(row.CategoryKey, _selectedCategoryKey, StringComparison.Ordinal);
    }

    private void OnRackLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        RebuildCategories();
        FilteredAvailable.Refresh();
        Raise(nameof(AutoPersistHint));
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

        return AddTo(_selectedChain, _selectedPlugin);
    }

    /// <summary>
    /// Adds a scanned plugin to one track's chain, chosen by key.
    /// </summary>
    /// <remarks>
    /// This is the console's quick-add path: a strip knows which channel it belongs to, and a user
    /// who clicks 插插件 on that strip should not have to find the same row in the rack first. The
    /// rack stays the place where the chain is inspected in detail.
    /// </remarks>
    public bool AddPluginToChain(string key, PluginCatalogRowViewModel plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);

        var track = FindRow(key);

        if (track is null)
        {
            StatusText = $"no chain exists for {key}";
            return false;
        }

        return AddTo(track, plugin);
    }

    /// <summary>The one place a plugin joins a chain, whichever screen asked for it.</summary>
    private bool AddTo(RackTrackViewModel track, PluginCatalogRowViewModel plugin)
    {
        _loadFailure = null;
        bool added = track.Chain.AddPlugin(plugin.BundlePath, plugin.ClassIndex);
        StatusText = added
            ? string.Empty
            : _loadFailure ?? _host?.LastFailure ?? "the plugin could not be loaded";

        if (added)
        {
            // A new plugin changes the chain's latency, so every track's compensation is stale
            // until the graph is replanned. Doing it here is what stops the mix drifting.
            _mix.Replan();
            Raise(nameof(AlignmentText));

            // The console's insert line reads this to redraw "N 个插件" immediately instead of
            // waiting for the next refresh tick.
            Raise(nameof(GraphText));

            // Putting a dynamics processor on the master bus is a request to compress the output, so
            // the built-in compressor steps aside. This is the one path where "two compressors in
            // series" could otherwise be set up by hand, and it is why the check lives here rather
            // than only on the mode buttons.
            if (track.IsMaster
                && IsCompressor(plugin)
                && OutputMode != OutputCompressorMode.Plugin)
            {
                OutputMode = OutputCompressorMode.Plugin;
                StatusText = "主链上有了压缩器插件：内置压缩器已让位（两者不会同时工作）。";
            }

            Raise(nameof(ShowOutputPluginWarning));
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

        // One gate for the whole gesture: the chain drops the slot, the engine stops seeing it in
        // the next block, and only then is the bridge child released.
        lock (DspProcessGate.Gate)
        {
            var stage = _selectedChain.Chain.FindSlot(instanceKey)?.Stage;
            bool removed = _selectedChain.Chain.Remove(instanceKey);

            if (removed && stage is RemoteVst3PluginStage remote)
            {
                // The child is ended here rather than by the chain: the chain is control-plane data,
                // and a plugin that has left a chain must not leave a process behind.
                _host?.Release(remote);
            }

            if (removed)
            {
                Raise(nameof(ShowOutputPluginWarning));

                // The chain got shorter, so an application that was carried only for this plugin
                // has to be released. Remove does not go through the chain's own reload, so the
                // notice is raised here.
                CarryingChanged?.Invoke();
            }

            return removed;
        }
    }

    /// <summary>Re-reads every chain and re-raises the figures the panel shows.</summary>
    public void RefreshChains()
    {
        foreach (var chain in _tracks.Values)
        {
            chain.Chain.Reload();
        }

        _master.Chain.Reload();

        Raise(nameof(AlignmentText));
        Raise(nameof(GraphText));
        Raise(nameof(LivePluginCount));
        Raise(nameof(LiveProcessCount));
        Raise(nameof(OutputMode));
        Raise(nameof(IsOutputOff));
        Raise(nameof(IsOutputNative));
        Raise(nameof(IsOutputPlugin));
        Raise(nameof(OutputModeText));
        Raise(nameof(OutputAmount));
        Raise(nameof(ShowOutputPluginWarning));
        RaiseCompressorParameters();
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

        Raise(nameof(ReductionDb));
        Raise(nameof(ReductionText));

        // The balance hint is read on the same tick: session events already drive this refresh, so
        // the moment an application starts or stops is exactly when the verdict is worth re-reading.
        UpdateLevelHint();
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

        if (!SnapshotsEnabled)
        {
            _readyToCapture = true;
            StatusText = "快照功能已关闭：本次不读取、也不写入已保存的插件链";
            return true;
        }

        if (!AutoPersistPlugins)
        {
            _readyToCapture = true;
            StatusText = Strings.Current["Rack.AutoPersistOff"];
            return true;
        }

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
        => RestoreChains(_settings.Settings.Chains, _settings.Settings.Output, _settings.Settings);

    /// <summary>
    /// The plugin half of a named mixer snapshot: rebuilds the chains, then hands them to the
    /// snapshot service to have their presets put back.
    /// </summary>
    /// <remarks>
    /// Same work as the settings restore, with the source swapped. The two are kept as one code path
    /// because the interesting part is not where the chains came from — it is what happens when a
    /// plugin cannot be rebuilt, and that has to behave identically either way.
    /// </remarks>
    internal bool ApplyMixerSnapshot(IReadOnlyList<PluginChainSnapshot> chains, OutputSnapshot output)
        => RestoreChains(chains, output, blob: null);

    /// <summary>
    /// Announces that a plugin's own state changed from outside the chain's own edits.
    /// </summary>
    /// <remarks>
    /// Putting a preset back changes what a plugin sounds like without changing the chain's
    /// structure, so nothing else would notice: no stage was added or moved, and no latency moved
    /// with it. Without this the settings would still hold the old parameters, and the rack would
    /// carry on showing a plugin whose sound no longer matches what would be restored.
    /// </remarks>
    internal void NoteChainEdited() => OnChainEdited();

    /// <summary>Reads the chains and their real parameters right now, for a named snapshot.</summary>
    internal List<PluginChainSnapshot> CaptureChainsNow() => _snapshots.CaptureChains(_mix);

    /// <summary>Reads the output compressor right now, for a named snapshot.</summary>
    internal OutputSnapshot CaptureOutputNow() => _snapshots.CaptureOutputSnapshot(_mix);

    private bool RestoreChains(
        IReadOnlyList<PluginChainSnapshot> saved,
        OutputSnapshot output,
        WenSettings? blob = null)
    {
        if (saved.Count == 0)
        {
            SnapshotProblems.Clear();
            Raise(nameof(HasSnapshotProblems));
            Raise(nameof(SnapshotProblemsText));
            return true;
        }

        SnapshotProblems.Clear();

        int loaded = 0;
        int missing = 0;

        foreach (var chain in saved)
        {
            var name = chain.Name ?? chain.TrackKey;

            if (string.Equals(chain.TrackKey, MasterKey, StringComparison.Ordinal))
            {
                _master.MarkLive(Strings.Current["Rack.MasterBus"], true);
            }
            else if (!EnsureTrack(chain.TrackKey, name))
            {
                // The track is gone — the application has not been heard since, or the graph
                // refused another one. Naming it is the difference between "a plugin is missing"
                // and "this channel is not the one you saved".
                SnapshotProblems.Add($"{name}：无法为该应用建立音轨");
                missing += chain.Plugins.Count;
                continue;
            }

            var row = FindRow(chain.TrackKey);
            if (row is null)
            {
                SnapshotProblems.Add($"{name}：音轨不在机架中");
                missing += chain.Plugins.Count;
                continue;
            }

            foreach (var slot in chain.Plugins)
            {
                if (string.IsNullOrWhiteSpace(slot.BinaryPath))
                {
                    SnapshotProblems.Add($"{name}：插件 {DescribeSlot(slot)} 没有文件路径，可能已被卸载");
                    missing++;
                    continue;
                }

                var stage = _createStage(slot.BinaryPath, ClassIndexOf(slot.BinaryPath, slot.ClassId));
                if (stage is null)
                {
                    SnapshotProblems.Add($"{name}：插件 {DescribeSlot(slot)} 无法加载（文件缺失或版本不匹配）");
                    missing++;
                    continue;
                }

                // The saved instance key is reused verbatim: the preset service matches on it, so
                // a freshly generated key would leave every preset unclaimed.
                row.Chain.InsertRaw(slot.InstanceKey, stage);
                loaded++;
            }
        }

        _snapshots.ApplySnapshot(_mix, saved, output, blob);
        _mix.Replan();
        SyncVisibleChains(_liveKeys);

        // The strength knob is not stored, so it is re-derived from the restored parameters.
        _outputAmount = AmountFromThreshold(_mix.OutputCompressor.ThresholdDb);

        RefreshChains();

        Raise(nameof(HasSnapshotProblems));
        Raise(nameof(SnapshotProblemsText));

        StatusText = missing == 0
            ? $"restored {loaded} plugin(s) in {_snapshots.RestoredChains} chain(s)"
            : $"restored {loaded} plugin(s); {missing} could not be loaded"
              + (SnapshotProblems.Count > 0 ? "：" + SnapshotProblemsText : string.Empty);

        return missing == 0;
    }

    /// <summary>Names a saved slot the way the user would recognise it.</summary>
    private static string DescribeSlot(PluginSlotSnapshot slot)
        => string.IsNullOrWhiteSpace(slot.DisplayName) ? "(未命名插件)" : slot.DisplayName!;

    /// <summary>Records the chains and their presets in the settings.</summary>
    public void CaptureChains()
    {
        if (!SnapshotsEnabled || !AutoPersistPlugins || _disposed || _updating || !_readyToCapture)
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

    /// <summary>
    /// The fader the graph currently holds for a track, or null when the track does not exist.
    /// </summary>
    /// <remarks>
    /// The mixer's row and the track's gain are two views of one control, but a restored chain
    /// writes only the graph's copy. Handing the figure back is what lets the row show what the
    /// audio is actually doing, instead of a remembered 100% that the next touch would write over it.
    /// </remarks>
    /// <summary>A track's stereo balance, or null when the rack has no row for it.</summary>
    internal float? TrackBalance(string trackKey)
    {
        if (string.Equals(trackKey, MasterKey, StringComparison.Ordinal))
        {
            return null;
        }

        return _tracks.TryGetValue(trackKey, out var row) ? row.Balance : null;
    }

    /// <summary>A track's solo, or null when the rack has no row for it.</summary>
    internal bool? TrackSolo(string trackKey)
    {
        if (string.Equals(trackKey, MasterKey, StringComparison.Ordinal))
        {
            return null;
        }

        return _tracks.TryGetValue(trackKey, out var row) ? row.IsSoloed : null;
    }

    internal float? TrackGain(string trackKey)
    {
        if (string.Equals(trackKey, MasterKey, StringComparison.Ordinal))
        {
            return _mix.MasterGain;
        }

        return _mix.FindTrack(trackKey)?.Gain;
    }

    /// <summary>
    /// Makes sure a channel has a track and gives it the handle's fader.
    /// </summary>
    /// <remarks>
    /// A channel boosted past unity before it ever had a plugin still needs a track: the boost is
    /// the graph's gain, and a gain with no track has nowhere to live — the handle would move to
    /// 200% while the sound stayed at 100%. The fader is written at the same time because the graph
    /// would otherwise default the new track to unity, and the next pass would pull the handle back
    /// down to match.
    /// </remarks>
    internal void EnsureTrackFor(string key, string displayName, float gain)
    {
        if (!EnsureTrack(key, displayName))
        {
            return;
        }

        if (_mix.FindTrack(key) is { } track)
        {
            SetTrackGain(track, gain);
        }
    }

    /// <summary>
    /// Takes a source out of the list, and forgets what was saved for it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why this exists.</b> The list is every application the product has ever carried, because a
    /// chain is kept after its application goes quiet — throwing it away would throw away the work.
    /// The cost of that is a list that only grows, and after a few weeks it is a wall of names the
    /// user has to read to find the one they want. Being able to delete is what makes "keep
    /// everything" affordable.
    /// </para>
    /// <para>
    /// <b>What deletion means, said plainly.</b> The row goes, its track leaves the graph, and its
    /// saved chain — plugins and the parameters they were left on — is removed from the settings.
    /// It is not a filter and not a hide: the settings file no longer holds it, and there is no
    /// undo. That is why the caller asks first when there is something to lose.
    /// </para>
    /// <para>
    /// <b>An application that is playing comes back.</b> Nothing here can stop a running program
    /// from producing sound, and a source that is there is a source the list is about. What the
    /// dismissal buys is that it does not come back <i>while this run lasts</i> — without it the
    /// remove button would appear to do nothing at all.
    /// </para>
    /// </remarks>
    internal bool RemoveSource(RackTrackViewModel row, out string? reason)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (row.IsMaster)
        {
            reason = "Master 不是一个音源，它是所有音源混完之后的那一路，不能移除。";
            return false;
        }

        _dismissed.Add(row.Key);
        _liveKeys.Remove(row.Key);
        _tracks.Remove(row.Key);
        Chains.Remove(row);
        VisibleChains.Remove(row);
        _mix.RemoveTrack(row.Key);

        var saved = _settings.Settings.Chains;
        for (int i = saved.Count - 1; i >= 0; i--)
        {
            if (string.Equals(saved[i].TrackKey, row.Key, StringComparison.Ordinal))
            {
                saved.RemoveAt(i);
            }
        }

        _settings.NoteChanged();
        _settings.Flush();

        if (ReferenceEquals(_selectedChain, row) || _selectedChain is null)
        {
            SelectedChain = _master;
        }

        Raise(nameof(ChainCount));
        Raise(nameof(GraphText));
        Raise(nameof(SourceCount));

        reason = null;
        return true;
    }

    /// <summary>How many active sources the visible list is showing, Master excluded.</summary>
    public int SourceCount => VisibleChains.Count - (VisibleChains.Contains(_master) ? 1 : 0);

    /// <summary>
    /// The width the user has dragged the source list to, in pixels.
    /// </summary>
    /// <remarks>
    /// Saved because a panel the user has to re-adjust every time they open it is a panel that was
    /// never really adjusted. It is a look-and-feel number and nothing else: no part of the audio
    /// path reads it.
    /// </remarks>
    public double SourceListWidth
    {
        get => _settings.Settings.RackSourceListWidth;
        set
        {
            double clamped = WenSettings.ClampPaneWidth(value);
            if (Math.Abs(_settings.Settings.RackSourceListWidth - clamped) < 0.5)
            {
                return;
            }

            _settings.Settings.RackSourceListWidth = clamped;
            _settings.NoteChanged();
            Raise(nameof(SourceListWidth));
        }
    }

    /// <summary>
    /// Whether a newly opened editor takes the place of the one already on screen.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>One place, three surfaces.</b> The rack's embedded pane, the insert cells in the mixer and
    /// the parameter list's own button all end up in <see cref="OpenPluginWindow"/>, so the rule is
    /// read there rather than in each of them. That is also why the switch lives on the view model:
    /// the pane draws it, but it is the open path that has to obey it.
    /// </para>
    /// <para>
    /// <b>What "keep them all" has to mean.</b> There is one pane, so a second editor cannot also
    /// live in it. When this is off, the previous editor is floated into its own window before the
    /// new one takes the pane — an editor that was displaced rather than closed, which is what the
    /// person who turned the switch off asked for. The pane's own behaviour is in
    /// <c>PluginRackPanel.TryOpenEmbedded</c>, which is the only code that knows an editor was in
    /// the pane at all.
    /// </para>
    /// </remarks>
    public bool SingleEditorTarget
    {
        get => _settings.Settings.SingleEditorTarget;
        set
        {
            if (_settings.Settings.SingleEditorTarget == value)
            {
                return;
            }

            _settings.Settings.SingleEditorTarget = value;
            _settings.NoteChanged();
            Raise(nameof(SingleEditorTarget));
        }
    }

    /// <summary>
    /// Closes every editor except one, for the replace mode.
    /// </summary>
    /// <remarks>
    /// Both kinds are covered because the panel owns both: the out-of-process editors live in the
    /// child that holds their plugin, and the in-process ones are windows this class created. A
    /// close that only knew about one of them would leave the other stacked, which is exactly the
    /// thing the switch is about.
    /// </remarks>
    internal void CloseOtherEditors(string keepInstanceKey)
    {
        if (_editors.Count > 0)
        {
            foreach (var key in _editors.Keys.Where(k => !string.Equals(k, keepInstanceKey, StringComparison.Ordinal)).ToList())
            {
                if (_editors.Remove(key, out var host))
                {
                    host.Dispose();
                }
            }
        }

        foreach (var row in _tracks.Values)
        {
            foreach (var slot in row.Chain.Slots)
            {
                if (string.Equals(slot.InstanceKey, keepInstanceKey, StringComparison.Ordinal))
                {
                    continue;
                }

                slot.RemoteStage?.CloseRemoteEditor();
            }
        }
    }

    /// <summary>The number of editors the panel currently believes are on screen.</summary>
    /// <remarks>
    /// Only used to answer the panel's "is anything else open" question without the panel having to
    /// keep its own book, which would drift the first time an editor was closed by its own window.
    /// </remarks>
    public bool HasOpenEditorBesides(string instanceKey) =>
        _editors.Keys.Any(k => !string.Equals(k, instanceKey, StringComparison.Ordinal));

    private bool EnsureTrack(string key, string displayName)
    {
        if (_dismissed.Contains(key))
        {
            return false;
        }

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
            gain => SetTrackGain(track, gain),
            () => track.Balance,
            value => track.Balance = value,
            () => track.IsSoloed,
            value => track.IsSoloed = value,
            parameterChanged: CaptureSoon);

        bool isLive = _liveKeys.Contains(key);
        row.MarkLive(displayName, isLive);
        _tracks[key] = row;

        int masterIndex = Chains.IndexOf(_master);
        Chains.Insert(masterIndex < 0 ? Chains.Count : masterIndex, row);

        if (isLive)
        {
            int visibleMasterIndex = VisibleChains.IndexOf(_master);
            VisibleChains.Insert(visibleMasterIndex < 0 ? VisibleChains.Count : visibleMasterIndex, row);
            Raise(nameof(SourceCount));
        }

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

    /// <summary>
    /// The product path: plugins run in this process, next to the audio thread.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The isolated bridge was the previous default, and it cost the audio path everything the
    /// isolation was supposed to save: a block had to make a round trip to another process and back
    /// on the audio thread, with a 500 ms wait allowed for the answer. Any moment the plugin's own
    /// window was busy — dragging a knob, opening the editor, the plugin redrawing — that round trip
    /// missed the render deadline, and the mix crackled. A child that stopped answering did not
    /// just silence its own plugin: the audio thread sat in the wait while holding the graph gate,
    /// the UI thread waited for the gate, and Windows declared the product hung.
    /// </para>
    /// <para>
    /// So processing happens here. The trade is real and is written down rather than hidden: a
    /// plugin that corrupts memory now takes the product with it instead of a child process. What
    /// makes that survivable is the crash record — every carried application's session level is on
    /// disk before the pin is written, so the next start puts those applications back.
    /// </para>
    /// </remarks>
    private DspStage? LoadInProcess(string binaryPath, int classIndex)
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

        // The plugin is about to be created in this process, and a plugin that faults on create
        // takes the process with it — measured on this machine: TDR Nova, 0xC0000005, product gone.
        // So the same create is run once in a child that is allowed to die, and a plugin that kills
        // it is refused here, with the reason, instead of being loaded.
        var probe = PluginCreateProbe.Run(Environment.ProcessPath ?? string.Empty, binaryPath, classIndex);

        // Report before the early return below: a plugin that crashes the probe is
        // exactly the outcome worth recording in the catalog.
        var probedClass = descriptor.Classes[classIndex];
        PluginProbed?.Invoke(new PluginProbeObservation(
            probedClass.ClassId,
            probedClass.Name,
            probe.Usable,
            probe.Crashed,
            probe.Text));

        if (!probe.Usable)
        {
            // The module's own name, because a refusal that does not say which plugin it is leaves
            // the user to guess — and a vendor's modules share a prefix, so "one of Accentize's"
            // reads as "all of Accentize's" when it is one file.
            string module = Path.GetFileNameWithoutExtension(binaryPath);

            _loadFailure = probe.Crashed
                ? $"插件在独立进程中崩溃，已拒绝加载：{module} · {probe.Text}"
                : $"插件未能通过试加载，已拒绝加载：{module} · {probe.Text}";
            StatusText = _loadFailure;
            Raise(nameof(LivePluginCount));
            return null;
        }

        _plugins ??= new Vst3PluginManager();

        var stage = _plugins.Load(descriptor, descriptor.Classes[classIndex]);
        stage.StateChanged = CaptureSoon;
        if (!stage.HasInstance)
        {
            _loadFailure = stage.Failure ?? "the plugin could not be loaded";
            StatusText = _loadFailure;
        }

        Raise(nameof(LivePluginCount));
        return stage;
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
        CaptureSoon();
    }

    /// <summary>Applies a track's fader and records it.</summary>
    private void SetTrackGain(DspTrack track, float gain)
    {
        track.Gain = gain;
        CaptureSoon();
    }

    /// <summary>
    /// Records a mixing change — a fader, or a compressor control.
    /// </summary>
    /// <remarks>
    /// The mix already has the new value: none of these controls has any latency, so there is nothing
    /// to re-plan. Only the <i>capture</i> is deferred and coalesced, because a drag raises this once
    /// per frame and capturing a preset on every frame would spend the whole gesture reading plugin
    /// state.
    /// </remarks>
    internal void CaptureSoon()
    {
        if (!SnapshotsEnabled
            || !AutoPersistPlugins
            || _disposed || _updating || !_readyToCapture
            || _dispatcher.HasShutdownStarted)
        {
            return;
        }

        if (Interlocked.Exchange(ref _gainCapturePosted, 1) != 0)
        {
            return;
        }

        _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            Volatile.Write(ref _gainCapturePosted, 0);

            if (!AutoPersistPlugins || _disposed || _updating || !_readyToCapture)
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
        if (SnapshotsEnabled && AutoPersistPlugins && !_updating && _readyToCapture)
        {
            _updating = true;
            try
            {
                _snapshots.Capture(_mix, _settings);
                _settings.Flush();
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

        // The chain's shape changed, so the set of applications the audio path has to carry may
        // have changed with it.
        CarryingChanged?.Invoke();
    }

    /// <summary>
    /// Opens one plugin's own window directly — the product's window, not a pane inside a panel.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What a filled insert cell asks for, and what a row in the rack panel falls back to. The
    /// decision is one place because the two entrances must not disagree about what a click on a
    /// plugin means.
    /// </para>
    /// <para>
    /// Returns false when there is no window to open — the plugin left the chain, or it has no
    /// view — so the caller can fall back to the chain window, whose parameter list is the only
    /// surface a viewless plugin has.
    /// </para>
    /// </remarks>
    internal bool OpenPluginWindow(string trackKey, string instanceKey)
    {
        var stage = FindRow(trackKey)?.Chain.FindSlot(instanceKey)?.Stage;

        // Replace mode: the editor about to open is the only one allowed on screen. Done before the
        // open, not after, so the old window is gone by the time the new one appears — closing it
        // afterwards would show the user the two together for as long as the new editor takes to
        // build, which is the one moment the switch is meant to prevent.
        if (SingleEditorTarget)
        {
            CloseOtherEditors(instanceKey);
        }

        switch (stage)
        {
            case RemoteVst3PluginStage remote:
                if (remote.OpenRemoteEditor(out var remoteFailure))
                {
                    return true;
                }

                StatusText = string.IsNullOrWhiteSpace(remoteFailure)
                    ? "this plugin has no window to open"
                    : remoteFailure;
                return false;

            case Vst3PluginStage { Instance: { } instance }:
                if (_editors.TryGetValue(instanceKey, out var existing))
                {
                    existing.SetVisible(true);
                    return true;
                }

                var host = new PluginEditorHost();
                if (host.TryOpen(instance))
                {
                    _editors[instanceKey] = host;
                    return true;
                }

                StatusText = host.UnavailableReason ?? "this plugin has no window to open";
                host.Dispose();
                return false;

            default:
                return false;
        }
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
        // The same decision a filled insert cell makes, through the same code.
        OpenPluginWindow(chainKey, instanceKey);
    };

    private Action<string> CloseEditorFor(string chainKey) => instanceKey =>
    {
        if (FindRow(chainKey)?.Chain.FindSlot(instanceKey)?.Stage is RemoteVst3PluginStage remote)
        {
            remote.CloseRemoteEditor();
        }

        if (_editors.Remove(instanceKey, out var host))
        {
            CaptureSoon();
            host.Dispose();
        }
    };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Strings.Current.PropertyChanged -= OnRackLanguageChanged;

        // Editor windows hold a view into an instance; closing them before the chains let go is
        // what keeps a plugin's window alive after its module has been released.
        foreach (var editor in _editors.Values)
        {
            editor.Dispose();
        }

        _editors.Clear();

        // Presets are recorded by the application before the settings are flushed; this method
        // only ends the children. Doing it the other way round would either write to a store that
        // is already closed or release an instance before its state could be read.
        _host?.Dispose();
        _host = null;

        // The graph owns the chains and the track engines, so it releases them; releasing a chain
        // here as well would dispose the same object twice.
        _mix.Dispose();

        // In-process instances are the manager's, and a module must not be unloaded while an
        // instance still points into it. The chains have let go above, so this is the point where
        // the modules can go.
        _plugins?.Dispose();
        _plugins = null;
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One isolated plugin probe observation, carried out of the rack as data.</summary>
internal sealed record PluginProbeObservation(
    string? ClassId,
    string Name,
    bool Usable,
    bool Crashed,
    string Notes);
