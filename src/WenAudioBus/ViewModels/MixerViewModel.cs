using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Threading;
using WenAudioBus.Core;
using WenAudioBus.Core.Apps;
using WenAudioBus.Core.Audio;
using WenAudioBus.Core.Settings;

namespace WenAudioBus.ViewModels;

/// <summary>
/// The mixer view model. One instance is shared by the compact panel and the
/// full mixer, so both are always looking at the same applications, the same
/// rows and the same control objects.
/// </summary>
/// <remarks>
/// <para>
/// Scope is the Control Plane: per-application volume and mute through Windows
/// Core Audio, plus the system master volume of the current default output
/// device (M7). No output routing, no device selection, no meter, no capture and
/// no audio processing.
/// </para>
/// <para>
/// Rows are updated <b>in place</b> and keyed by application identity. A row is
/// only created when a new identity appears and only removed when the identity
/// is gone from the model. This keeps the object the user is currently dragging
/// alive, and avoids rebuilding the whole collection on every model change.
/// </para>
/// <para>
/// The view model never touches Core Audio. Volume and mute writes are handed to
/// <see cref="AudioSessionDiscovery"/>, which owns the COM control objects.
/// </para>
/// </remarks>
internal sealed class MixerViewModel : INotifyPropertyChanged, IDisposable
{
    /// <summary>
    /// How many channels the compact panel shows before it stops growing.
    /// </summary>
    /// <remarks>
    /// A compact mixer keeps a fixed size no matter how many applications are
    /// around; anything beyond this is reached from the full mixer.
    /// </remarks>
    public const int CompactChannelLimit = 6;

    private readonly Dispatcher _dispatcher;
    private readonly AudioSessionDiscovery _discovery;
    private readonly AudioAppRegistry _registry;
    private readonly SettingsStore _settings;
    private readonly SnapshotRestore _restore;

    /// <summary>Endpoint (system master) volume. Created in <see cref="Start"/>.</summary>
    private MasterVolumeController? _master;

    /// <summary>The master volume row, or null before <see cref="Start"/>.</summary>
    private MasterVolumeViewModel? _masterRow;

    private bool _disposed;

    /// <summary>
    /// True while the user is holding a channel slider.
    /// </summary>
    /// <remarks>
    /// Re-ordering a channel re-generates its container, and a re-generated
    /// container means a brand new Slider — the one under the pointer is thrown
    /// away mid-gesture and the drag is cut short. So while a gesture is in
    /// flight the channel order is left exactly as it is; rows are still updated
    /// in place, only the order waits. This is the entire "user interaction
    /// priority" mechanism: one flag, no state machine.
    /// </remarks>
    private bool _userInteracting;

    /// <summary>Live rows keyed by application identity, so updates are in place.</summary>
    private readonly Dictionary<string, AudioAppViewModel> _rows = new(StringComparer.Ordinal);

    /// <summary>
    /// Latest slider value per session, waiting to be written to Windows.
    /// </summary>
    /// <remarks>
    /// A fast drag produces a burst of slider changes. Writing every one of them
    /// floods Core Audio and — worse — floods the dispatcher with self-echo
    /// callbacks, so the UI thread spends its time re-writing and re-refreshing
    /// instead of following the pointer. The value the user sees is already
    /// correct (the row updates itself immediately); only the write to Windows
    /// can be deferred, so the burst is coalesced to one write per frame carrying
    /// the latest value. This is what makes the fader follow the pointer instantly.
    /// </remarks>
    private readonly Dictionary<string, float> _pendingVolume = new(StringComparer.Ordinal);

    private bool _volumeFlushPosted;
    private bool _refreshPosted;

    private string _startupStatus = "unknown";

    public MixerViewModel(Dispatcher dispatcher, SettingsStore settings)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));

        _discovery = new AudioSessionDiscovery(dispatcher);
        _registry = new AudioAppRegistry(_discovery);
        _registry.Changed += ScheduleRefresh;

        // The restore coordinator sees the same model the UI does. It is
        // subscribed after Refresh so the rows are already up to date when it
        // decides whether an application still needs its saved value applied.
        _restore = new SnapshotRestore(_registry, settings, TrySetVolume, TrySetMute);
        _registry.Changed += _restore.OnModelChanged;

        // V2: the plugin rack edits the mix graph, one chain per channel plus the master bus. It
        // is built here rather than in Start because the windows are bound to it from the first
        // frame; nothing is loaded and no child process is started until a plugin is added.
        Plugins = new PluginRackViewModel(settings, readLevelHint: ReadLevelHint);

        // The console strips show each chain's gain and plugin count, so the mixer follows the rack's
        // own change notice. Same objects, same thread: nothing is copied and no clock is added.
        Plugins.PropertyChanged += OnPluginsChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string ProductName => ProductInfo.Name;

    public string VersionText => $"Version {ProductInfo.Version}";

    public string StageText => ProductInfo.Stage;

    public string BoundaryText =>
        "A resident mixer over the Windows volume mixer. WEN shows the applications that are " +
        "actually using Windows Audio and controls each one's volume and mute through Core Audio, " +
        "and it controls the system master volume of the current default output device. It never " +
        "changes which device is the default and never routes one application to a different " +
        "device. Plugins you add to a chain run only inside WEN's own mix graph, on audio you put " +
        "there deliberately; nothing is taken from another application's audio stream.";

    /// <summary>Applications with current audio activity, most active first. Unbounded.</summary>
    public ObservableCollection<AudioAppViewModel> MixerChannels { get; } = [];

    /// <summary>The leading slice of <see cref="MixerChannels"/> the compact panel shows.</summary>
    public ObservableCollection<AudioAppViewModel> CompactChannels { get; } = [];

    /// <summary>Known identities deliberately kept out of the mixer right now.</summary>
    public ObservableCollection<AudioAppViewModel> OtherApps { get; } = [];

    /// <summary>
    /// The plugin rack: one chain per channel plus the master bus, and the settings that carry
    /// them between runs.
    /// </summary>
    public PluginRackViewModel Plugins { get; }

    /// <summary>
    /// The system master volume row (the default output device), or null before
    /// <see cref="Start"/> has run. Kept as its own row so the endpoint volume is
    /// never presented as if it were one of the application channels.
    /// </summary>
    public MasterVolumeViewModel? MasterRow => _masterRow;

    public bool HasMixerChannels => MixerChannels.Count > 0;

    public bool HasCompactChannels => CompactChannels.Count > 0;

    public bool HasOtherApps => OtherApps.Count > 0;

    /// <summary>True when more applications are active than the compact panel shows.</summary>
    public bool CompactIsTruncated => MixerChannels.Count > CompactChannels.Count;

    public string CompactEmptyText => "当前没有 App 正在输出声音";

    public string DiagnosticsText
    {
        get
        {
            var lastEvent = _discovery.LastSessionEventUtc is { } utc
                ? utc.ToLocalTime().ToString("HH:mm:ss")
                : "none";

            var load = _settings.Settings;

            return $"render devices {_discovery.TrackedDeviceCount}   ·   live sessions {_discovery.TrackedSessionCount}   ·   known apps {_registry.KnownAppCount}   ·   mixer channels {_registry.EligibleAppCount}   ·   suppressed {_registry.SuppressedAppCount}   ·   multi-session apps {_registry.MultiSessionAppCount}"
                 + Environment.NewLine
                 + $"reconcile {_discovery.ReconcileCount} @ {AudioSessionDiscovery.ReconcileInterval.TotalSeconds:0}s   ·   sessions added by event {_discovery.SessionsDiscoveredByEvent} / by reconcile {_discovery.SessionsDiscoveredByReconcile}   ·   last session event {lastEvent}"
                 + Environment.NewLine
                 + $"volume changes  self {_discovery.SelfOriginatedVolumeChanges} / external {_discovery.ExternalVolumeChanges}   ·   enumeration passes {_discovery.EnumerationPassCount}"
                 + Environment.NewLine
                 + $"master volume  {MasterStateText}   ·   notifications self {_master?.SelfOriginatedChanges ?? 0} / external {_master?.ExternalChanges ?? 0}"
                 + Environment.NewLine
                 + $"master device  {MasterDeviceText}"
                 + Environment.NewLine
                 + $"settings {load.LoadState}   ·   stored apps {_settings.RecordedAppCount}   ·   writes {_settings.SaveCount} (failed {_settings.SaveFailureCount}, last {_settings.LastSaveMilliseconds:0.0} ms)   ·   startup {StartupStatus}"
                 + Environment.NewLine
                 + $"restored sessions {_restore.RestoredSessionCount}   ·   restore failures {_restore.RestoreFailureCount}   ·   waiting for app {_restore.WaitingCount}   ·   multi-session skipped {_restore.MultiSessionSkipCount}   ·   last ui mode {load.LastUiMode}";
        }
    }

    /// <summary>One-line state of the endpoint (master) volume, for diagnostics.</summary>
    private string MasterStateText => _master is null
        ? "not started"
        : _master.IsAvailable
            ? "available"
            : "unavailable (" + (_master.LastError ?? "unknown") + ")";

    /// <summary>
    /// Which output device the master volume control is following, and how often
    /// it has had to re-resolve it. Diagnostics only: this is what shows that the
    /// M9 follow-the-default-device behaviour actually ran.
    /// </summary>
    private string MasterDeviceText => _master is null
        ? "not started"
        : $"follows {(_master.DeviceName is { Length: > 0 } name ? name : "unnamed")}   ·   {(_master.DeviceId is { Length: > 0 } id ? id : "none")}   ·   device notifications {(_master.NotificationsSubscribed ? "subscribed" : "not subscribed")}   ·   resolves {_master.ResolveCount}   ·   device changes {_master.DefaultDeviceChanges}";

    /// <summary>
    /// Startup-registration state, owned by the composition root (which is the
    /// only place that touches the Startup folder). Surfaced here so the mixer
    /// and the acceptance harness can read it.
    /// </summary>
    public string StartupStatus
    {
        get => _startupStatus;
        set
        {
            if (string.Equals(_startupStatus, value, StringComparison.Ordinal))
            {
                return;
            }

            _startupStatus = value;
            Raise(nameof(DiagnosticsText));
        }
    }

    public void Start()
    {
        _registry.Start();

        // The endpoint controller borrows the enumerator discovery has just
        // opened, so it is created here rather than in the constructor. Wiring it
        // before the windows are built means the master row is bound from the
        // first frame.
        _master = new MasterVolumeController(_dispatcher, _discovery.Enumerator);
        _master.Changed += OnMasterChanged;
        _master.Start();
        _masterRow = new MasterVolumeViewModel(_master);

        Refresh();

        // Saved chains come back after the channels are known, so a restored track lands on the
        // application it was saved for instead of creating a duplicate row.
        Plugins.RestoreChains();
    }

    /// <summary>
    /// The endpoint reported a change — WEN's own write echoed back, or one made
    /// in Windows or by another program. Both end up here.
    /// </summary>
    private void OnMasterChanged()
    {
        _masterRow?.Apply();
        Raise(nameof(DiagnosticsText));
    }

    /// <summary>
    /// Writes a session volume. Called by a row when the user moves its slider.
    /// The instance id is the row's own bound session, never a freshly scanned one.
    /// </summary>
    /// <remarks>
    /// Returns whether the write reached Windows. The rows ignore the result —
    /// they are just driving a slider — but the snapshot restore needs it, so
    /// that a failed restore is retried instead of being recorded as done.
    /// </remarks>
    public bool TrySetVolume(string? instanceId, float level)
    {
        if (string.IsNullOrEmpty(instanceId))
        {
            return false;
        }

        return _discovery.TrySetSessionVolume(instanceId, level);
    }

    /// <summary>Writes a session mute state. Called by a row's mute toggle.</summary>
    public bool TrySetMute(string? instanceId, bool mute)
    {
        if (string.IsNullOrEmpty(instanceId))
        {
            return false;
        }

        return _discovery.TrySetSessionMute(instanceId, mute);
    }

    /// <summary>
    /// Records the latest slider value for a session and posts one write per
    /// frame. Called by a row on every slider change, so a fast drag stays a
    /// single burst of input instead of a burst of Core Audio writes and echo
    /// callbacks fighting the pointer.
    /// </summary>
    private void QueueVolume(string? instanceId, float level)
    {
        if (string.IsNullOrEmpty(instanceId))
        {
            return;
        }

        _pendingVolume[instanceId] = level;

        if (_volumeFlushPosted || _dispatcher.HasShutdownStarted)
        {
            return;
        }

        _volumeFlushPosted = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(FlushPendingVolume));
    }

    /// <summary>Writes the coalesced values, one write per session.</summary>
    private void FlushPendingVolume()
    {
        _volumeFlushPosted = false;

        if (_pendingVolume.Count == 0)
        {
            return;
        }

        // Copy then clear before writing: a write can echo back synchronously on
        // this thread, and the echo must not be able to mutate the dictionary
        // while it is being drained.
        var pending = new KeyValuePair<string, float>[_pendingVolume.Count];
        int i = 0;
        foreach (var pair in _pendingVolume)
        {
            pending[i++] = pair;
        }

        _pendingVolume.Clear();

        foreach (var pair in pending)
        {
            _discovery.TrySetSessionVolume(pair.Key, pair.Value);
        }
    }

    /// <summary>
    /// Posts a single <see cref="Refresh"/> per frame.
    /// </summary>
    /// <remarks>
    /// Model updates arrive in bursts — most visibly, the echo of the user's own
    /// volume write. Refreshing once per change spends the whole drag rebuilding
    /// collections that only the pointer is changing. Collapsing the burst to one
    /// pass per frame keeps the pointer authoritative.
    /// </remarks>
    private void ScheduleRefresh()
    {
        if (_refreshPosted || _dispatcher.HasShutdownStarted)
        {
            return;
        }

        _refreshPosted = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _refreshPosted = false;
            Refresh();
        }));
    }

    /// <summary>
    /// Called by a row when a slider gesture starts or ends.
    /// </summary>
    /// <remarks>
    /// The lock is held for the whole gesture. When it is released, one pass puts
    /// the channels back into model order — the model never stopped being
    /// maintained, only its presentation waited.
    /// </remarks>
    private void OnRowDragStateChanged(bool dragging)
    {
        if (_userInteracting == dragging)
        {
            return;
        }

        _userInteracting = dragging;

        if (!dragging)
        {
            // Make sure the last value the user chose reaches Windows, then let
            // the model catch up on its own: the write's echo will schedule the
            // refresh, so the row is not snapped back to a value the model has
            // not heard yet.
            FlushPendingVolume();
            ScheduleRefresh();
        }
    }

    /// <summary>
    /// Applies the current model to the collections.
    /// </summary>
    /// <remarks>
    /// In-place by design: existing rows are updated, new identities are appended
    /// and vanished identities are removed. Nothing is cleared wholesale, so a
    /// slider the user is dragging is never destroyed mid-gesture.
    /// </remarks>
    private void Refresh()
    {
        var apps = _registry.Snapshot();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var mixer = new List<AudioAppViewModel>();
        var other = new List<AudioAppViewModel>();

        foreach (var app in apps)
        {
            seen.Add(app.Key);

            if (_rows.TryGetValue(app.Key, out var row))
            {
                row.Apply(app);
            }
            else
            {
                // The row only drives a slider, so it does not care whether the
                // write reached Windows; the restore coordinator is the one that
                // needs the result, and it calls these directly.
                row = new AudioAppViewModel(
                    app,
                    QueueVolume,
                    (id, mute) => TrySetMute(id, mute),
                    OnRowDragStateChanged,
                    SetChannelGain);
                _rows[app.Key] = row;
            }

            if (app.IsMixerEligible)
            {
                mixer.Add(row);
            }
            else
            {
                other.Add(row);
            }
        }

        // Identities that disappeared from the model are removed. In practice this
        // only happens if the registry itself drops an identity.
        foreach (var key in _rows.Keys.ToList())
        {
            if (seen.Contains(key))
            {
                continue;
            }

            var dead = _rows[key];
            _rows.Remove(key);
            MixerChannels.Remove(dead);
            CompactChannels.Remove(dead);
            OtherApps.Remove(dead);
        }

        SyncCollection(OtherApps, other);

        // The channel order is only touched when no gesture is in flight. Moving a
        // channel rebuilds its container, which would destroy the slider the user
        // is holding; the rows themselves have already been updated above, so
        // values stay live and only the order waits for the gesture to finish.
        if (!_userInteracting)
        {
            SyncCollection(MixerChannels, mixer);

            // The compact panel is the leading slice of the same rows: same objects,
            // so an adjustment in either window is immediately visible in the other.
            SyncCollection(CompactChannels, mixer.Take(CompactChannelLimit).ToList());
        }

        Raise(nameof(HasMixerChannels));
        Raise(nameof(HasCompactChannels));
        Raise(nameof(HasOtherApps));
        Raise(nameof(CompactIsTruncated));
        Raise(nameof(DiagnosticsText));

        // The rack's rows follow the same channels, so a track exists for exactly the applications
        // the mixer is showing. Rows are added but never removed: an application going quiet is not
        // a reason to throw away a chain the user built. The state words are re-raised on the same
        // tick, which is why the rack needs no timer of its own.
        Plugins.SyncTracks(mixer.Select(row => (row.Key, row.DisplayName)));
        Plugins.RefreshEngineStates();
        RefreshChainSummaries();
    }

    /// <summary>
    /// Reads the output balance verdict and hands the rack the conclusion.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The measurement lives here because session discovery does. The rack is told what was concluded
    /// and never what was measured — it has no peak, no session and no handle — which is what keeps
    /// its view model free of Core Audio (V2-7-STA-004) while still letting it offer the hint.
    /// </para>
    /// <para>
    /// Read-only and cheap: one <c>GetPeakValue</c> per active session, on the dispatcher thread,
    /// with no stream opened and nothing stored. It is called on the rack's existing refresh, so the
    /// product gains no timer for it.
    /// </para>
    /// </remarks>
    private LevelHintReading ReadLevelHint()
    {
        var advice = LevelBalanceAdvisor.Assess(_discovery.ReadSessionPeaks());
        return new LevelHintReading(advice.Suggest, advice.Reason);
    }

    /// <summary>
    /// Keeps every strip's insert line and gain fader in step with the rack.
    /// </summary>
    /// <remarks>
    /// Both values belong to the chain row — the chain is the rack's object and the gain is the mix
    /// graph's fader. The mixer only reads them across, on the tick it already runs. The rack's own
    /// change notice is followed as well, so a plugin added while the rack is open is already on the
    /// strip when the console comes back; that is a notification, not a clock.
    /// </remarks>
    private void RefreshChainSummaries()
    {
        foreach (var row in MixerChannels)
        {
            SyncChain(row);
        }

        foreach (var row in OtherApps)
        {
            SyncChain(row);
        }
    }

    private void SyncChain(AudioAppViewModel row)
    {
        var track = Plugins.FindRow(row.Key);
        row.ApplyGain(track is not null, track?.Gain ?? 1f);
        row.ApplyChain(track?.Chain.Slots.Count ?? 0);
    }

    private void OnPluginsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PluginRackViewModel.GraphText))
        {
            RefreshChainSummaries();
        }
    }

    /// <summary>Writes a channel strip's gain through to its chain row.</summary>
    private void SetChannelGain(string key, float gain)
    {
        if (Plugins.FindRow(key) is { } track)
        {
            track.Gain = gain;
        }
    }

    /// <summary>
    /// Opens the rack on one channel's chain — what a strip's insert line is for.
    /// </summary>
    public void OpenChain(string key)
    {
        if (Plugins.FindRow(key) is { } track)
        {
            Plugins.SelectedChain = track;
            Plugins.IsVisible = true;
        }
    }

    /// <summary>
    /// Reorders a collection to match the model order without recreating rows.
    /// <see cref="ObservableCollection{T}.Move"/> keeps the same item instances,
    /// so any in-progress slider gesture survives.
    /// </summary>
    private static void SyncCollection(ObservableCollection<AudioAppViewModel> target, List<AudioAppViewModel> desired)
    {
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!desired.Contains(target[i]))
            {
                target.RemoveAt(i);
            }
        }

        for (var i = 0; i < desired.Count; i++)
        {
            var row = desired[i];
            var current = target.IndexOf(row);

            if (current < 0)
            {
                target.Insert(i, row);
            }
            else if (current != i)
            {
                target.Move(current, i);
            }
        }
    }

    private void Raise(string propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // The endpoint controller borrows discovery's enumerator, so it has to be
        // torn down first; discovery releases the enumerator itself.
        if (_master is not null)
        {
            _master.Changed -= OnMasterChanged;
            _master.Dispose();
            _master = null;
        }

        _masterRow = null;

        _registry.Changed -= Refresh;
        _registry.Changed -= _restore.OnModelChanged;
        _registry.Dispose();
        _rows.Clear();

        Plugins.PropertyChanged -= OnPluginsChanged;
        Plugins.Dispose();
    }
}
