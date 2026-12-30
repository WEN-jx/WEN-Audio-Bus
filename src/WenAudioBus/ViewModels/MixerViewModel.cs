using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Threading;
using WenAudioBus.Core;
using WenAudioBus.Core.Apps;
using WenAudioBus.Core.Audio;
using WenAudioBus.Core.Audio.Wasapi;
using WenAudioBus.Core.Diagnostics;
using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Localization;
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
    /// Hardware input channels, keyed by <c>input:</c> device id.
    /// </summary>
    /// <remarks>
    /// Kept apart from <see cref="_rows"/> rather than added to it: an input is not an application,
    /// has no session, and must never be reachable through an application's key.
    /// </remarks>
    private readonly Dictionary<string, InputChannelViewModel> _inputs = new(StringComparer.Ordinal);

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

    /// <summary>
    /// The audio path, created the first time an application actually needs carrying.
    /// </summary>
    /// <remarks>
    /// Lazy on purpose: a user who never adds a plugin and never pushes a fader past 100% never
    /// opens a stream, so the resident product stays the control surface it was.
    /// </remarks>
    private AudioEngine? _audio;

    /// <summary>Sessions WEN lowered per carried application, with the values to put back.</summary>
    private readonly Dictionary<string, List<PinnedSession>> _pinned = new(StringComparer.Ordinal);

    /// <summary>
    /// Which carried application owns a session, keyed by the session's instance id.
    /// </summary>
    /// <remarks>
    /// The session event that reports a volume change carries only the instance id, and it arrives
    /// on a thread that must not touch <see cref="_pinned"/>. This is the index that turns one into
    /// the other without a lock: both sides are writes of a short string, and a reader that misses
    /// a just-added entry simply keeps the divisor it already had for one more block.
    /// </remarks>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _carrierOf =
        new(StringComparer.Ordinal);

    /// <summary>Applications whose audio WEN is carrying right now.</summary>
    private readonly HashSet<string> _carried = new(StringComparer.Ordinal);

    /// <summary>Applications whose capture was refused, with the process id that was refused.</summary>
    private readonly Dictionary<string, uint> _refused = new(StringComparer.Ordinal);

    /// <summary>
    /// The session volume each carried application was actually sitting at, 0..1.
    /// </summary>
    /// <remarks>
    /// This is the divisor the engine needs, and it is recorded here rather than read from the
    /// snapshot inside the engine because only this pass knows the order of events: the snapshot is
    /// taken before the pin writes, so a session the application just moved reads as the
    /// application's number and a pinned one reads as the pin. Recording it at the moment the write
    /// happens keeps that distinction instead of collapsing it into "whatever the snapshot said".
    /// </remarks>
    private readonly Dictionary<string, float> _divisor = new(StringComparer.Ordinal);

    private string _audioNote = string.Empty;

    /// <summary>Guards <see cref="SyncAudio"/> against re-entry from a row it is updating.</summary>
    private bool _syncing;

    /// <summary>
    /// What each carried strip's plugins were last seen doing, and whether a remedy was tried.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Kept between passes rather than recomputed on demand for two reasons: the strip's note is
    /// written by the same pass that discovers the state, and a fault that the host has already
    /// tried to fix three times has to be remembered as such, or the retry becomes a loop that
    /// flushes every delay line once a second.
    /// </para>
    /// <para>
    /// Touch only from the dispatcher: the timer, the note pass and the remedy all run there.
    /// </para>
    /// </remarks>
    private readonly Dictionary<string, LivenessReport> _liveness = new(StringComparer.Ordinal);

    /// <summary>How many times a strip's fault has been remedied, and when it last happened.</summary>
    private readonly Dictionary<string, (DateTime At, int Count)> _remedied = new(StringComparer.Ordinal);

    /// <summary>What was wrong before the host repaired it, kept briefly so the repair is visible.</summary>
    private readonly Dictionary<string, (DateTime At, string Text)> _mended = new(StringComparer.Ordinal);

    /// <summary>After this many failures in a row the host stops retrying and keeps saying why.</summary>
    private const int RemedyAttemptLimit = 3;

    private string _startupStatus = "unknown";

    public MixerViewModel(Dispatcher dispatcher, SettingsStore settings)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));

        _discovery = new AudioSessionDiscovery(dispatcher);
        _registry = new AudioAppRegistry(_discovery);
        _registry.Changed += ScheduleRefresh;

        // A carried application's session volume is the divisor the audio path divides its capture
        // by. This subscription is deliberately the raw one rather than a refresh: the divisor has
        // to be current for the very next block, and a refresh pass is several dispatcher hops and
        // a lot of work away from that.
        _discovery.SessionVolumeObserved += OnSessionVolumeObserved;

        // Armed by the first gesture of a drag and disarmed by the last settle pass: an
        // application that never touches its volume never wakes it.
        _settleTimer = new System.Threading.Timer(
            SettleGesturePins, null, System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);

        // Armed by the first pin and disarmed by the last release: a user who never asks WEN to
        // carry anything never starts this clock.
        _pinWatch = new System.Threading.Timer(
            WatchPins, null, System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);

        // The restore coordinator sees the same model the UI does. It is
        // subscribed after Refresh so the rows are already up to date when it
        // decides whether an application still needs its saved value applied.
        _restore = new SnapshotRestore(_registry, settings, TrySetVolume, TrySetMute, CarriedGain);
        _registry.Changed += _restore.OnModelChanged;

        // V2: the plugin rack edits the mix graph, one chain per channel plus the master bus. It
        // is built here rather than in Start because the windows are bound to it from the first
        // frame; nothing is loaded and no child process is started until a plugin is added.
        Plugins = new PluginRackViewModel(settings, readLevelHint: ReadLevelHint);

        // The console strips show each chain's gain and plugin count, so the mixer follows the rack's
        // own change notice. Same objects, same thread: nothing is copied and no clock is added.
        Plugins.PropertyChanged += OnPluginsChanged;

        // A chain edit is invisible to Windows: no session appears or disappears, so nothing would
        // otherwise tell the audio path that an application now needs carrying. This is the notice
        // that makes inserting a plugin take effect at once instead of whenever the next session
        // event happens to arrive.
        Plugins.CarryingChanged += SyncAudio;

        // The named snapshot library reads this same view model, so it never sees a second copy of
        // the mixer. One store for both surfaces: the compact panel and the full mixer address the
        // same rows and therefore the same snapshot.
        Snapshots = new MixerSnapshotLibraryViewModel(
            this,
            MixerSnapshotStore.Load(_settings.DataDirectory));

        // The plugin self-check. A strip whose chain never reached the engine, or whose plugin
        // faulted out, looks exactly like a working one. It deliberately has no timer of its own:
        // the product's budget of four is a promise about what runs while the app is idle, and a
        // fifth one-second tick would spend it on a check that only changes when something else
        // changes. So it rides the passes that already exist - a chain edit, a fault, and the
        // session reconcile - which is also why it can never be the reason the app wakes up.
        _discovery.ReconcilePassed += OnReconcilePassed;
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
        "device. An application is only carried through WEN's own output when its channel has a " +
        "plugin or its fader is pushed past 100%: while that lasts, WEN holds the application's " +
        "Windows volume near zero, restores the level inside its own graph, and plays the result on " +
        "the same default device. Every other application is untouched.";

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
    /// The playback devices that can actually play right now, the default one first.
    /// </summary>
    /// <remarks>
    /// Windows keeps remembering devices nobody can hear: unplugged headphones, a disabled HDMI
    /// output, ghost endpoints left behind by a driver that was removed. None of them is an answer
    /// to "what can I listen on", and WEN cannot switch to any of them anyway, so listing them is
    /// noise the user cannot act on. The full list is still read — that is how the machine's state
    /// is known, and how a remembered device can still be named — but only the ones that can play
    /// are shown. A default device is kept whatever its state, because it is the one the product
    /// writes into.
    /// </remarks>
    public ObservableCollection<OutputDevice> OutputDevices { get; } = [];

    /// <summary>Every playback device Windows reports, shown or not. For naming, not for drawing.</summary>
    private IReadOnlyList<OutputDevice> _allDevices = [];

    /// <summary>True when there is more than one usable device, i.e. a list worth opening.</summary>
    public bool HasOtherOutputDevices => OutputDevices.Count > 1;

    /// <summary>
    /// The named mixer snapshots.
    /// </summary>
    /// <remarks>
    /// Distinct from the chain the settings carry between runs: that one is a crash record, this one
    /// is a shelf the user fills on purpose.
    /// </remarks>
    public MixerSnapshotLibraryViewModel Snapshots { get; }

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

    public string CompactEmptyText => Core.Localization.Strings.Current["Compact.Empty"];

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
                 + $"restored sessions {_restore.RestoredSessionCount}   ·   restore failures {_restore.RestoreFailureCount}   ·   waiting for app {_restore.WaitingCount}   ·   multi-session skipped {_restore.MultiSessionSkipCount}   ·   last ui mode {load.LastUiMode}"
                 + Environment.NewLine
                 + $"audio path  {(_audio is null ? "未启动" : _audio.Status)}   ·   carried {_carried.Count}"
                 + (_carried.Count > 0 ? $" [{string.Join(", ", _carried.Select(key => _rows.TryGetValue(key, out var carriedRow) ? carriedRow.DisplayName : key))}]" : string.Empty)
                 + $"   ·   pinned {_pinned.Count}"
                 + (_pinned.Count > 0
                     ? "（被接管的应用在 Windows 混音器里显示为 0，那是接管而不是静音：WEN 在它自己的图里把电平给回来，松开或退出时写回）"
                     : string.Empty)
                 + $"   ·   refused {_refused.Count}   ·   blocks {_audio?.Blocks ?? 0}"
                 + $"   ·   stalls {_audio?.Stalls ?? 0} (max {_audio?.MaxStallMs ?? 0:0} ms)"
                 + $"   ·   opening {_audio?.PendingOpens ?? 0}"
                 + (_audio is null
                     ? string.Empty
                     : $"   ·   captured {_audio.CapturedFrames} frames   ·   signal {_audio.TracksWithSignal}/{_carried.Count}"
                       + $"   ·   捕获峰值 {_audio.InputPeak:0.000000} ×{_audio.RestoreGain:0.0} → 总线 {_audio.BusPeak:0.0000}")
                 + (_audioNote.Length > 0 ? Environment.NewLine + _audioNote : string.Empty);
        }
    }

    /// <summary>
    /// Whether the internal master is being published to shared memory right now.
    /// </summary>
    public bool MasterTapPublished => _audio?.MasterTapPublished ?? false;

    /// <summary>
    /// One line saying whether the internal master is published, where, and how much has gone out.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The master is the one signal that is ours rather than captured, so it is the one thing worth
    /// offering to another program. Saying "not published, and here is why" is the honest half: a
    /// line that claimed to be live when the writer had gone away would be worse than no line.
    /// </para>
    /// <para>
    /// The region's name is in the text because it is the only thing a consumer needs in order to
    /// find the buffer, and a user should be able to read it off the screen rather than out of a
    /// source file.
    /// </para>
    /// </remarks>
    public string MasterTapText
    {
        get
        {
            var engine = _audio;
            if (engine is null)
            {
                return $"内部 Master 未发布：音频通路还没启动（{MasterTapProtocol.Name()}）";
            }

            if (engine.MasterTapPublished)
            {
                string published = $"内部 Master 已发布 · {engine.MasterTapRegion} · {engine.MasterTapFrames} 帧";
                return engine.MasterTapTruncated == 0
                    ? published
                    : published + $" · 有 {engine.MasterTapTruncated} 个块被截断";
            }

            return $"内部 Master 未发布 · {engine.MasterTapRegion} · {engine.MasterTapFailure ?? "未知原因"}";
        }
    }

    /// <summary>
    /// The running audio engine, or null before anything needed carrying.
    /// </summary>
    /// <remarks>
    /// Diagnostics and the acceptance harness read this to count blocks, captured frames and the
    /// master bus peak. The product's own view of the path is <see cref="DiagnosticsText"/>, which
    /// is what the UI shows; this is the same object that line is written from.
    /// </remarks>
    internal AudioEngine? AudioPath => _audio;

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
            Raise(nameof(MasterTapText));
        }
    }

    public void Start()
    {
        _registry.Start();

        // Anything a previous run lowered comes back before the first refresh, so the mixer's
        // first reading of an application is that application's own level.
        RestorePinnedSessions();

        // And anything an older build mis-filed as a fader is put back to what it meant, before a
        // single chain is restored: the restore is what turns a saved number into a reason to take
        // an application over.
        RepairCompensationGains();

        // The endpoint controller borrows the enumerator discovery has just
        // opened, so it is created here rather than in the constructor. Wiring it
        // before the windows are built means the master row is bound from the
        // first frame.
        _master = new MasterVolumeController(_dispatcher, _discovery.Enumerator);
        _master.Changed += OnMasterChanged;
        _master.Start();
        _masterRow = new MasterVolumeViewModel(_master);
        RefreshOutputDevices();
        RefreshInputDevices();

        // The first device this machine was ever seen on becomes the remembered one. Not a setting
        // the user made, so it is not presented as a preference they chose — but it is what makes
        // "you were on headphones, Windows moved you to speakers" sayable later, which is the whole
        // value of remembering.
        if (_settings.Settings.PreferredOutputDeviceId is null && _master.DeviceId is { } first)
        {
            SetPreferredOutputDevice(first);
        }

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
        _audio?.InvalidateDevice();
        RefreshOutputDevices();

        // The same notification covers capture devices, so one unplugged microphone is seen here
        // rather than by a second subscription.
        RefreshInputDevices();
        Raise(nameof(DiagnosticsText));
        Raise(nameof(MasterTapText));
    }

    // -----------------------------------------------------------------
    // V3-3 · output devices (route A: follow Windows, remember the choice)
    // -----------------------------------------------------------------

    /// <summary>
    /// Re-reads the playback devices Windows knows about.
    /// </summary>
    /// <remarks>
    /// Called when the device the master volume belongs to changes, which is also when a device is
    /// added, removed or unplugged — Core Audio reports all of them through the same notification.
    /// It owns no clock: nothing polls the device list.
    /// </remarks>
    public void RefreshOutputDevices()
    {
        var devices = OutputDeviceList.Enumerate(_discovery.Enumerator, _master?.DeviceId);

        _allDevices = devices;

        OutputDevices.Clear();
        foreach (var device in OutputDeviceList.Audible(devices))
        {
            OutputDevices.Add(device);
        }

        Raise(nameof(HasOtherOutputDevices));
        Raise(nameof(PreferredDeviceText));
        Raise(nameof(HasPreferredDevice));
        Raise(nameof(PreferredIsElsewhere));
    }

    /// <summary>
    /// Remembers a device as the one the user wants, or forgets it with null.
    /// </summary>
    /// <remarks>
    /// Nothing is switched here, and that is the point. WEN cannot move playback to another device
    /// without a private Windows interface, so what this does is record the choice and make it
    /// visible: the panel then says "you wanted X, Windows is on Y" and opens the page where the
    /// choice is actually made. A product that pretended to switch and did not would be worse than
    /// one that says where the switch lives.
    /// </remarks>
    public void SetPreferredOutputDevice(string? id)
    {
        var sanitized = WenSettings.SanitizeDeviceId(id);
        if (string.Equals(_settings.Settings.PreferredOutputDeviceId, sanitized, StringComparison.Ordinal))
        {
            return;
        }

        _settings.Settings.PreferredOutputDeviceId = sanitized;
        _settings.NoteChanged();

        Raise(nameof(PreferredDeviceText));
        Raise(nameof(HasPreferredDevice));
        Raise(nameof(PreferredIsElsewhere));
    }

    /// <summary>
    /// Opens the Windows page where the default output device is chosen.
    /// </summary>
    /// <remarks>
    /// The honest end of route A: the switch is Windows', so the most useful thing WEN can do is
    /// put the user on the exact page, rather than offer a control that cannot work.
    /// </remarks>
    public static void OpenWindowsSoundSettings()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "ms-settings:sound",
                UseShellExecute = true,
            });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // No Settings app to open. Nothing is shown either: a button that silently does nothing
            // is bad, but a dialog telling the user Windows would not start is worse.
        }
    }

    /// <summary>The device the user asked for, by name, or null when there is no preference.</summary>
    public string? PreferredDeviceText
    {
        get
        {
            var id = _settings.Settings.PreferredOutputDeviceId;
            if (id is null)
            {
                return null;
            }

            foreach (var device in _allDevices)
            {
                if (string.Equals(device.Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    return device.Name;
                }
            }

            return "(已拔下或不再存在)";
        }
    }

    public bool HasPreferredDevice => _settings.Settings.PreferredOutputDeviceId is not null;

    /// <summary>True when the preferred device is known and Windows is on a different one.</summary>
    public bool PreferredIsElsewhere
    {
        get
        {
            var id = _settings.Settings.PreferredOutputDeviceId;
            if (id is null)
            {
                return false;
            }

            return !string.Equals(_master?.DeviceId, id, StringComparison.OrdinalIgnoreCase);
        }
    }

    // -----------------------------------------------------------------
    // V3-8 · hardware inputs
    // -----------------------------------------------------------------

    /// <summary>
    /// The capture devices Windows knows about, as channels.
    /// </summary>
    public ObservableCollection<InputChannelViewModel> Inputs { get; } = [];

    public bool HasInputs => Inputs.Count > 0;

    /// <summary>
    /// Re-reads the capture devices, keeping the channels that are still there.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A device that has gone away keeps its row. Deleting the channel would take the user's plugin
    /// chain and their routing with it, and a microphone that is unplugged for a minute is not a
    /// reason to lose either. The row says it is gone and the audio stops; everything else waits.
    /// </para>
    /// <para>
    /// No clock of its own, like the output list: this runs when the device set changes, which is
    /// also when a device is unplugged.
    /// </para>
    /// </remarks>
    public void RefreshInputDevices()
    {
        var devices = InputDeviceList.Enumerate(_discovery.Enumerator, InputDeviceList.DefaultId(_discovery.Enumerator));

        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var device in devices)
        {
            seen.Add(device.Id);

            if (_inputs.TryGetValue(device.Key, out var existing))
            {
                existing.Refresh(device);

                // A device that came back after being unplugged needs a new stream, and one that
                // was not there when the row was built never got one at all.
                AttachMeter(existing);

                continue;
            }

            // A capture device Windows still remembers but cannot open is not a channel yet. A
            // panel of dead microphones is noise - nobody can listen to a socket with nothing in
            // it - and a strip only earns its place by carrying something. The exception is a
            // device that already carries a chain: that is the user's work, and it stays even
            // while the hardware is away.
            if (device.State != DeviceState.Active && !CarriesChain(device.Key))
            {
                continue;
            }

            var channel = new InputChannelViewModel(device);
            channel.PropertyChanged += OnInputChannelChanged;
            _inputs[device.Key] = channel;
            Inputs.Add(channel);
            AttachMeter(channel);
        }

        foreach (var channel in Inputs.ToList())
        {
            if (!seen.Contains(channel.DeviceId))
            {
                channel.MarkGone();
            }

            // Gone and carrying nothing: there is no value left in the row, so it goes. A device
            // that carries a chain is the opposite case and stays, marked as away.
            if (!channel.IsPresent && !CarriesChain(channel.Key))
            {
                channel.PropertyChanged -= OnInputChannelChanged;
                channel.ReleaseMeter();
                _inputs.Remove(channel.Key);
                Inputs.Remove(channel);
            }
        }

        SyncInputInserts();

        Raise(nameof(HasInputs));
        Raise(nameof(DiagnosticsText));
        Raise(nameof(MasterTapText));
    }

    /// <summary>
    /// Whether an input's waveform is being drawn right now, i.e. whether a mixer window is open.
    /// </summary>
    /// <remarks>
    /// A waveform is the one thing on an input that has to be produced rather than read: Windows
    /// only meters a capture endpoint while something is capturing it, so the picture opens a
    /// shared-mode stream of its own. That stream costs a thread and a client per input, which is
    /// worth paying while the mixer is on screen and not worth paying while it is hidden — hence a
    /// switch the window owns, rather than a stream that is always open.
    /// </remarks>
    private bool _inputMetering;

    /// <summary>Turns the input waveforms on or off. Called by the mixer window as it shows and hides.</summary>
    public void SetInputMetering(bool on)
    {
        if (_inputMetering == on)
        {
            return;
        }

        _inputMetering = on;

        foreach (var channel in Inputs)
        {
            AttachMeter(channel);
        }
    }

    /// <summary>
    /// Gives an input its metering stream if one is wanted and possible, and takes it away if not.
    /// </summary>
    private void AttachMeter(InputChannelViewModel channel)
    {
        if (!_inputMetering || !channel.IsPresent)
        {
            channel.Meter = null;
            return;
        }

        if (channel.Meter is not null)
        {
            return;
        }

        channel.Meter = MeterStream.Open(channel.DeviceId, out _);
    }

    /// <summary>
    /// True when this track already carries a plugin chain.
    /// </summary>
    /// <remarks>
    /// A chain outlives the hardware it was built for, which is why it is the one reason a device
    /// that is not there still gets a row: the user's work is in that row, not the socket.
    /// </remarks>
    private bool CarriesChain(string key) => Plugins.FindRow(key)?.Chain.HasPlugins ?? false;

    /// <summary>Marks whether each input channel carries a chain, which is what makes it worth carrying.</summary>
    private void SyncInputInserts()    {
        foreach (var channel in Inputs)
        {
            var row = Plugins.FindRow(channel.Key);
            channel.HasInserts = row?.Chain.HasPlugins ?? false;
        }
    }

    /// <summary>
    /// An input channel's control moved, so WEN may now need to carry it.
    /// </summary>
    /// <remarks>
    /// A hardware input is only carried when there is a reason — a chain, a solo, a balance or a
    /// fader above unity — exactly as an application is. Everything else about it is handled by the
    /// device itself, and capturing it for nothing would cost a stream and a thread's work per block.
    /// </remarks>
    private void OnInputChannelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not InputChannelViewModel channel)
        {
            return;
        }

        var track = Plugins.FindRow(channel.Key);
        if (track is null)
        {
            if (!channel.WantsWen)
            {
                return;
            }

            // The channel is asking for something only the audio path can do, so it gets a track.
            Plugins.EnsureTrackFor(channel.Key, channel.Name, channel.Volume);
            track = Plugins.FindRow(channel.Key);
        }

        if (track is not null)
        {
            track.Gain = channel.Volume;
            track.Balance = channel.Balance;
            track.IsSoloed = channel.Solo;
        }

        SyncInputInserts();
        SyncAudio();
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
    /// Writes one volume to every session of an application. This is what the
    /// application track's fader means when the application has more than one.
    /// </summary>
    public void SetAppVolume(string appKey, float level)
    {
        _registry.SetAppVolume(appKey, level);
    }

    /// <summary>Writes one mute state to every session of an application.</summary>
    public void SetAppMute(string appKey, bool mute)
    {
        _registry.SetAppMute(appKey, mute);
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
                    SetChannelGain,
                    OnRowAudioChanged,
                    SetAppVolume,
                    SetAppMute,
                    SetChannelBalance,
                    SetChannelSolo);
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

        // The rack's rows follow the same channels, so a track exists for exactly the applications
        // the mixer is showing. Rows are added but never removed: an application going quiet is not
        // a reason to throw away a chain the user built. The state words are re-raised on the same
        // tick, which is why the rack needs no timer of its own.
        Plugins.SyncTracks(mixer.Select(row => (row.Key, row.DisplayName)));
        Plugins.RefreshEngineStates();
        RefreshChainSummaries();

        // The audio path follows the same pass: which applications need carrying, and whether the
        // one that were being carried still do. Called here rather than on a clock because every
        // input it depends on — chains, gains, sessions, process ids — is refreshed right above.
        SyncAudio();

        // After the audio path, so the line reports the state this pass produced rather than the one
        // before it. Raised before, the diagnostics lagged every change by a full pass — which reads
        // as an engine that never started while it was already running.
        Raise(nameof(DiagnosticsText));
        Raise(nameof(MasterTapText));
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

        // Balance and solo are the graph's, not Windows', so they are read back from the track the
        // same way the gain is: the row shows what the mix holds and never writes it again.
        row.ApplyBalance(track?.Balance ?? 0f, track?.IsSoloed ?? false);

        // The strip's insert cells are the chain, so they are handed the chain's own rows rather
        // than a count: the cells need the plugin's identity to be able to open it.
        row.ApplyChain(track?.Chain.Slots);
    }

    /// <summary>Writes a channel strip's balance through to its track, carrying it if needed.</summary>
    /// <remarks>
    /// The balance only exists inside the mix, so the first nudge on an application that is not
    /// being carried has to create the track and then reconcile — otherwise the control would move
    /// and nothing would lean. Every later nudge is read by the graph block by block, so it does
    /// not need a reconcile at all.
    /// </remarks>
    private void SetChannelBalance(string key, float balance)
    {
        bool created = false;

        if (Plugins.FindRow(key) is null && Math.Abs(balance) > 0.0005f)
        {
            if (_rows.TryGetValue(key, out var row))
            {
                Plugins.EnsureTrackFor(key, row.DisplayName, row.Gain);
                created = Plugins.FindRow(key) is not null;
            }
        }

        if (Plugins.FindRow(key) is { } track)
        {
            track.Balance = balance;
        }

        if (created)
        {
            SyncAudio();
        }

        // A balance the user set is part of the session, so it is written down as soon as it is
        // set rather than at some later moment that might never come.
        Plugins.NoteChainEdited();
    }

    /// <summary>Writes a channel strip's solo through to its track, carrying it if needed.</summary>
    /// <remarks>
    /// Solo is an operation on the sum, so it can only mean anything for the applications WEN
    /// carries; asking for it is therefore itself a reason to carry this one. Turning a solo back
    /// off never carries anything, and it does not release the application either: it may still
    /// have a plugin, and dropping it from the mix because a solo ended would take its chain with
    /// it.
    /// </remarks>
    private void SetChannelSolo(string key, bool solo)
    {
        bool created = false;

        if (solo && Plugins.FindRow(key) is null && _rows.TryGetValue(key, out var row))
        {
            Plugins.EnsureTrackFor(key, row.DisplayName, row.Gain);
            created = Plugins.FindRow(key) is not null;
        }

        if (Plugins.FindRow(key) is { } track)
        {
            track.IsSoloed = solo;
        }

        if (created)
        {
            SyncAudio();
        }

        // Solo is a property of the whole mix, not of this track, which is exactly why it has to be
        // written down here: nothing else in the product would ever look at it again.
        Plugins.NoteChainEdited();
    }

    private void OnPluginsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PluginRackViewModel.GraphText))
        {
            RefreshChainSummaries();

            // The chain just changed shape, which is one of the two moments a plugin can leave the
            // audio path without anything else noticing.
            CheckPlugins();
        }
    }

    /// <summary>
    /// The self-check's slow net: the reconcile pass already walks every session every ten
    /// seconds, so a chain that broke on its own is noticed within that window without a clock of
    /// its own.
    /// </summary>
    private void OnReconcilePassed()
    {
        if (_dispatcher.CheckAccess())
        {
            CheckPlugins();
            return;
        }

        _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(CheckPlugins));
    }

    /// <summary>Writes a channel strip's gain through to its chain row.</summary>
    private void SetChannelGain(string key, float gain)
    {
        if (Plugins.FindRow(key) is { } track)
        {
            track.Gain = gain;
        }

        // A gain change only matters to the audio path when it changes whether the application is
        // carried at all: a carried application's gain is read by the graph block by block, so
        // moving the fader does not need a reconcile.
        bool carried = _carried.Contains(key);
        if (carried || gain > 1.0005f)
        {
            SyncAudio();
        }
    }

    /// <summary>
    /// A row changed something the audio path has to know about (mute, or the fader crossing
    /// unity). Cheap when nothing changed: the sync compares sets before it touches anything.
    /// </summary>
    private void OnRowAudioChanged() => SyncAudio();

    /// <summary>
    /// Brings the audio path in line with what the mixer is showing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two decisions live here, and they are the same decision seen from two sides: which
    /// applications need carrying (a chain, or a fader past unity) and which of those can actually
    /// be carried (a live process whose sessions WEN can take).
    /// </para>
    /// <para>
    /// The order matters. An application's sessions are lowered <b>before</b> the engine is told to
    /// carry it, because a capture that opens first would let the original and its copy overlap; if
    /// the engine then refuses the capture, the refusal handler puts the sessions back. An
    /// application that cannot be pinned is never handed to the engine at all.
    /// </para>
    /// <para>
    /// Called from the standard refresh pass and from the few row events that can change the
    /// answer. It owns no clock.
    /// </para>
    /// </remarks>
    private void SyncAudio()
    {
        if (_disposed || _syncing)
        {
            return;
        }

        _syncing = true;
        try
        {
            var sessions = _discovery.Snapshot();

            // A candidate is "this application needs carrying", before the pin decides whether it
            // can be. The divisor the engine needs is only known after the pin pass — it is the
            // volume the session actually held, which this pass is about to overwrite — so the
            // request objects are built at the end rather than here.
            var candidates = new List<(string Key, uint ProcessId, bool Mute, float Volume)>();
            foreach (var row in _rows.Values)
            {
                if (row.ProcessId == 0)
                {
                    continue;
                }

                // The host itself is never a track. The registry already hides it, and this second
                // check is here because carrying WEN would mean capturing the very render that is
                // being produced — the audio thread would wait for its own output.
                if (row.ProcessId == (uint)Environment.ProcessId)
                {
                    continue;
                }

                // The graph may already hold this track's fader — a restored chain writes it there
                // and nowhere else. Taking it over first means the membership test below judges the
                // number the audio uses, and the handle shows that number instead of a stale 100%.
                if (Plugins.FindRow(row.Key) is not null)
                {
                    if (Plugins.TrackGain(row.Key) is { } authored)
                    {
                        row.AdoptGain(authored);
                    }
                }
                else if (row.Gain > 1.0005f)
                {
                    // A boost on a channel that has no chain yet: give it a track so the handle
                    // means something. Without this the sound would stay at 100% while the fader
                    // says 200% — a control that does nothing is worse than no control.
                    Plugins.EnsureTrackFor(row.Key, row.DisplayName, row.Gain);
                }

                // A chain is what makes an application worth carrying; a fader past unity is the
                // other reason, because Windows cannot go past 100% and WEN's gain only exists in
                // the graph. V3-2 adds the two that have no Windows equivalent at all: a stereo
                // balance and a solo, both of which live in the sum.
                if (!row.WantsWen)
                {
                    continue;
                }

                if (Plugins.FindRow(row.Key) is null)
                {
                    continue;
                }

                candidates.Add((row.Key, row.ProcessId, row.Mute, row.Volume));
            }

            var wanted = new HashSet<string>(candidates.Select(c => c.Key), StringComparer.Ordinal);

            foreach (var key in _carried.ToList())
            {
                if (!wanted.Contains(key))
                {
                    Unpin(key);
                }
            }

            foreach (var candidate in candidates)
            {
                if (_carried.Contains(candidate.Key))
                {
                    // The pin is re-asserted on every pass: the snapshot restore and the Windows
                    // mixer can both write a session volume, and a pin that silently stopped
                    // holding would bring the original back alongside the processed copy.
                    Repin(candidate.Key, candidate.ProcessId, sessions);
                    continue;
                }

                if (_refused.TryGetValue(candidate.Key, out uint refused) && refused == candidate.ProcessId)
                {
                    continue;
                }

                if (Pin(candidate.Key, candidate.ProcessId, sessions))
                {
                    _carried.Add(candidate.Key);
                }
            }

            // The engine is told the divisor as well as the level. It divides the captured block by
            // the volume the session actually held, so the restore is exact on the one block an
            // application's own volume slider produces — the block a constant 1e4 multiplier used
            // to turn into a burst.
            var active = candidates
                .Where(candidate => _carried.Contains(candidate.Key))
                .Select(candidate => new AudioTrackRequest(
                    candidate.Key,
                    candidate.ProcessId,
                    candidate.Mute,
                    0,
                    LevelFor(candidate.Key, candidate.Volume),
                    DivisorFor(candidate.Key)))
                .ToList();

            // Hardware inputs ride along in the same set. They are the only requests that carry a
            // device id, which is what makes the engine open an endpoint capture instead of a
            // process loopback.
            foreach (var input in Inputs)
            {
                bool carry = input.IsPresent && input.WantsWen;
                input.IsCarried = carry;

                if (!carry)
                {
                    continue;
                }

                // No session is pinned for an input, so there is nothing to divide back out: the
                // divisor is one and the level the fader shows is the level that is applied.
                active.Add(new AudioTrackRequest(
                    input.Key, 0, input.Mute, 0, input.Volume, 1f, input.DeviceId));
            }

            foreach (var row in _rows.Values)
            {
                bool carried = _carried.Contains(row.Key);
                row.CaptureActive = carried;

                // A chain that was asked for and not delivered is the one thing the user cannot
                // hear the difference of: the rack is full, the sound is untouched. The strip says
                // so instead of leaving them to guess. The same line carries the self-check's
                // verdict for a strip that is carried but whose plugins are not in the path.
                row.ChainNote = NoteFor(row.Key, carried, wanted.Contains(row.Key));
            }

            if (active.Count == 0)
            {
                _audio?.Configure([]);
            }
            else
            {
                (_audio ??= CreateAudio()).Configure(active);
            }

            Raise(nameof(DiagnosticsText));
            Raise(nameof(MasterTapText));

            // The set of carried strips has just been decided, so the verdict can be written in the
            // same pass: an application picked up with a chain already broken says so at once
            // instead of at the next reconcile.
            CheckPlugins();
        }
        finally
        {
            _syncing = false;
        }
    }

    /// <summary>
    /// Handles a session volume write the instant the session reports it.
    /// </summary>
    /// <remarks>
    /// Called on the thread the session callback arrived on, so it touches nothing but a
    /// concurrent index and assignments on the engine.
    /// </remarks>
    private void OnSessionVolumeObserved(string instanceId, float volume, bool external)
    {
        var engine = Volatile.Read(ref _audio);
        if (engine is null)
        {
            return;
        }

        if (!_carrierOf.TryGetValue(instanceId, out var key))
        {
            return;
        }

        bool onPin = volume <= AudioEngine.SessionCeiling * 4f;

        // The divisor the engine divides the capture by: the pin while the pin holds, the
        // application's own number on the write the application won. Either way it is the factor
        // the capture already carries.
        engine.SetSessionVolume(key, volume);

        if (external && !onPin)
        {
            // The application took its level back — its own slider, the Windows volume mixer.
            //
            // The application's copy carries the drag. For as long as the slider is moving, the
            // session stays where the application put it and the processed copy stands down: each
            // step of the drag is then the application's own small step, carried end to end by the
            // one path that has no seam in it. Writing the pin back here instead — the old
            // behaviour — cut the application's copy off at every step, milliseconds after it
            // started, and gave the moment to a processed copy whose capture still held frames at
            // the old level; that handoff, once per step, is the crackle a drag used to make.
            //
            // The pin is written once the slider has been still for a moment, by the settle pass
            // below, and the write is a ramp rather than a cut — the pop a wheel step ended with
            // was the application's own copy being severed at full level in one write. The
            // stand-down's expiry is the backstop for a settle that never comes.
            engine.SetExternalLevel(key, volume);
            engine.SuppressForRepin(key, HandoffGuardMilliseconds * 2);
            _gesturePins[instanceId] = new GesturePin(Environment.TickCount64, volume);
            _settleTimer.Change(SettleTickMilliseconds, SettleTickMilliseconds);
        }
        else if (onPin)
        {
            // The pin holds again — WEN's own echo, or nothing ever left it. The processed copy
            // comes back through the engine's drain: the frames the capture still holds from the
            // application's level are waited out before the track's gain is allowed back up, which
            // is what keeps the resume from dividing a stale frame by the pin.
            engine.ResumeAfterRepin(key);
        }
    }

    /// <summary>How long a slider must be still before its session is put back on the pin.</summary>
    private const int SettleMilliseconds = 250;

    /// <summary>How often the settle pass looks for sliders that have gone quiet.</summary>
    private const int SettleTickMilliseconds = 100;

    /// <summary>How long after a gesture the reconcile pass leaves the session alone.</summary>
    private const int HandoffGuardMilliseconds = 600;

    /// <summary>
    /// How long the whole walk from the application's level down onto the pin lasts, in
    /// milliseconds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Short on purpose, and the number that matters most. The walk is a cross-fade: for as long
    /// as it lasts, two copies of the same audio are audible at once — the application's own, and
    /// the processed copy, which carries the capture's delay. A few milliseconds of that is a
    /// seam no one hears. A quarter of a second of it, which is what a one-decibel-per-step walk
    /// takes from a real level down to the pin, is an echo: the track seems to repeat itself, and
    /// the listener hears a delay effect that nothing in the product ever asked for.
    /// </para>
    /// <para>
    /// Long enough to cover the other thing the walk is for: the application's own copy has to be
    /// gone before the processed copy is the only one left, and the session takes a moment to
    /// travel through the mixer. Thirty milliseconds is that moment plus a margin.
    /// </para>
    /// </remarks>
    private const int HandoffMilliseconds = 30;

    /// <summary>
    /// How many writes the walk is cut into.
    /// </summary>
    /// <remarks>
    /// The step size is what decides whether the walk is heard as a fade or as a ladder: each step
    /// is a level jump on the application's own copy, and a jump of more than a couple of
    /// decibels is a tick. About a decibel and a quarter per step over thirty milliseconds puts
    /// every jump below what a fade is heard to do, and still leaves the fade short enough that
    /// the two copies never overlap long enough to be an echo.
    /// </remarks>
    private const int HandoffSteps = 24;

    /// <summary>The moment a slider was last seen moving, and the level it left behind.</summary>
    /// <remarks>
    /// Written on the session callback thread, read by the settle pass and the reconcile pass;
    /// the tick count is the only clock all three share without a hop. The level travels with
    /// the moment because the settle pass has to ramp from where the slider stopped, and the
    /// only other way to learn it is a read that can race the very write it is measuring.
    /// </remarks>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, GesturePin> _gesturePins = new();

    private readonly record struct GesturePin(long At, float From);

    /// <summary>
    /// Puts sessions whose sliders have gone quiet back on the pin, one ramped handoff per drag.
    /// </summary>
    /// <remarks>
    /// A lazily armed low-frequency timer, so an application that never touches its volume never
    /// wakes it. The writes carry the same event context as the reconcile pass's, so their echoes
    /// arrive as WEN's own; the last one is the pin itself, and the engine drains the resume
    /// behind it.
    /// </remarks>
    private readonly System.Threading.Timer _settleTimer;

    /// <summary>How long a pin may stand before the audio path has to be carrying it.</summary>
    /// <remarks>
    /// Generous on purpose. A process loopback takes a few tens of milliseconds to open, and the
    /// engine opens the output device before it opens any capture, so a first carry is normally
    /// audible within a tenth of a second. Three seconds is long enough that only a path which is
    /// not going to start at all trips this, and short enough that a user does not sit in front of
    /// a silent application wondering why.
    /// </remarks>
    internal const int PinGraceMilliseconds = 3000;

    /// <summary>When each pin was first seen standing without its capture.</summary>
    private readonly Dictionary<string, long> _pinStanding = new(StringComparer.Ordinal);

    private int _pinWatchArmed;

    /// <summary>
    /// Watches the one thing a pin must never do: outlive the audio path that justifies it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A pin lowers another application's Windows volume to −80 dB. That is only honest while WEN
    /// is actually carrying that application, because the processed copy is what the user hears
    /// instead. If the output device cannot be opened, or the capture never starts, there is no
    /// processed copy — and the application is then simply silent, with its volume slider at the
    /// bottom and nothing on screen connecting the two. On a machine where the audio path cannot
    /// start at all, that is what "WEN turned my player down" looks like.
    /// </para>
    /// <para>
    /// The audit releases such a pin and refuses that application for the rest of the run, which is
    /// the same end state a refused capture produces: its own audio, at its own level, and a note
    /// saying why. It is armed only while something is pinned, so a session that never carries
    /// anything never runs a timer.
    /// </para>
    /// </remarks>
    private readonly System.Threading.Timer _pinWatch;

    private void SettleGesturePins(object? state)
    {
        long now = Environment.TickCount64;

        foreach (var pair in _gesturePins)
        {
            if (now - pair.Value.At < SettleMilliseconds)
            {
                continue;
            }

            // The remove races a fresh gesture only in the window where the gesture is rewriting
            // the entry anyway; losing the race means the next gesture re-arms the timer.
            if (!_gesturePins.TryRemove(pair.Key, out _))
            {
                continue;
            }

            RampSessionToPin(pair.Key, pair.Value.From);
        }

        if (_gesturePins.IsEmpty)
        {
            _settleTimer.Change(System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
        }
    }

    // ------------------------------------------------------------------
    // The pin audit
    // ------------------------------------------------------------------

    /// <summary>Wakes the audit while anything is pinned, and does nothing when nothing is.</summary>
    private void ArmPinWatch()
    {
        if (Interlocked.Exchange(ref _pinWatchArmed, 1) == 0)
        {
            _pinWatch.Change(1000, 1000);
        }
    }

    private void DisarmPinWatch()
    {
        if (Interlocked.Exchange(ref _pinWatchArmed, 0) == 1)
        {
            _pinWatch.Change(System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
        }
    }

    /// <summary>The timer's half: the audit itself runs on the dispatcher with everything else.</summary>
    private void WatchPins(object? state)
    {
        if (_disposed || _dispatcher.HasShutdownStarted)
        {
            return;
        }

        _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(AuditPins));
    }

    /// <summary>
    /// Releases any pin that the audio path has not picked up, and says so.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The question is not "is there sound" — an application is allowed to be quiet — but "is the
    /// path carrying this application at all". <see cref="AudioEngine.IsCarrying"/> answers exactly
    /// that: the capture is open and its frames are being summed. A pin outlives a working path
    /// only by a few dozen milliseconds, so a pin that has stood for the whole grace period is a
    /// pin that will never be justified.
    /// </para>
    /// <para>
    /// The application is refused for the rest of the run after that, like a capture failure: WEN
    /// has just proven it cannot carry it, and pinning again every few seconds would turn a silent
    /// application into one that fades out repeatedly, which is worse than either.
    /// </para>
    /// </remarks>
    private void AuditPins()
    {
        if (_disposed)
        {
            return;
        }

        if (_pinned.Count == 0)
        {
            _pinStanding.Clear();
            DisarmPinWatch();
            return;
        }

        long now = Environment.TickCount64;
        List<string>? release = null;

        foreach (var key in _pinned.Keys.ToList())
        {
            if (_audio is not null && _audio.IsCarrying(key))
            {
                // Carried: the pin is doing its job, and the clock restarts for the next time it
                // is not.
                _pinStanding.Remove(key);
                continue;
            }

            if (!_pinStanding.TryGetValue(key, out long since))
            {
                _pinStanding[key] = now;
                continue;
            }

            if (now - since < PinGraceMilliseconds)
            {
                continue;
            }

            (release ??= []).Add(key);
        }

        if (release is null)
        {
            return;
        }

        var names = new List<string>(release.Count);

        foreach (var key in release)
        {
            _pinStanding.Remove(key);

            if (_rows.TryGetValue(key, out var row))
            {
                names.Add(row.DisplayName);
                _refused[key] = row.ProcessId;
            }
            else
            {
                _refused[key] = 0;
            }

            // The pin goes back before the refusal is reported: an application left silent while
            // the note is being written is still silent.
            Unpin(key);
        }

        string why = _audio is null
            ? "音频通路没有启动"
            : _audio.Status;

        _audioNote = $"无法接管 {string.Join("、", names)}，已把音量放回：{why}";
        SyncAudio();
    }

    /// <summary>
    /// Walks one session from the level its slider left down onto the pin, and brings the
    /// processed copy up through the same window.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why a ramp and not one write.</b> The session volume is the application's own copy's
    /// fader. One write from a real level to the pin severs whatever the application is playing
    /// at that instant — a full-level signal cut to silence is a pop, and a wheel step used to
    /// end with exactly that pop. Stepping down about 3 dB every few milliseconds turns the
    /// severance into a fade, which the ear reads as the volume settling rather than as an event.
    /// </para>
    /// <para>
    /// <b>Why the processed copy rises with the first step.</b> Resuming it after the last write —
    /// what this used to do — leaves the moment between the application's copy reaching the pin
    /// and the processed copy arriving with nothing playing at all: twenty-five milliseconds of
    /// silence in the middle of a track, heard as a stutter. The two copies are the same audio, so
    /// the handoff is a cross-fade: the climb starts here, and its length is the rate the session
    /// is stepped down at (see <see cref="HandoffFadeInMilliseconds"/>), which makes the sum of
    /// the two hold where it was.
    /// </para>
    /// <para>
    /// A fresh gesture aborts the ramp: the slider has spoken again, and the session belongs to it
    /// until the next quiet spell.
    /// </para>
    /// </remarks>
    private void RampSessionToPin(string instanceId, float from)
    {
        var engine = Volatile.Read(ref _audio);
        string? key = _carrierOf.TryGetValue(instanceId, out var carried) ? carried : null;

        if (engine is not null && key is not null)
        {
            // The climb starts now, not after the last write. Its shape is the complement of the
            // session walking down — that is what the level given here is for — so the two copies
            // sum to the level the track carried in, with no hole and no bump.
            engine.ResumeForHandoff(key, from);
        }

        float start = MathF.Max(from, AudioEngine.SessionCeiling);
        float step = MathF.Pow(AudioEngine.SessionCeiling / start, 1f / HandoffSteps);

        // The clock, not Thread.Sleep. The default timer resolution is 15.6 ms, and twenty-four
        // sleeps of it would stretch this thirty-millisecond fade into half a second — which is
        // exactly the echo the constant exists to prevent. The spin runs on the settle timer's
        // own thread for a few milliseconds a step, and the audio thread outranks it.
        long frequency = System.Diagnostics.Stopwatch.Frequency;
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        long stepTicks = Math.Max(1L, frequency * HandoffMilliseconds / (1000L * HandoffSteps));

        for (int i = 1; i < HandoffSteps; i++)
        {
            if (_gesturePins.ContainsKey(instanceId))
            {
                // A fresh gesture aborts the walk: the slider has spoken again, and the session
                // belongs to it until the next quiet spell.
                return;
            }

            from = MathF.Max(start * MathF.Pow(step, i), AudioEngine.SessionCeiling);
            _discovery.TrySetSessionVolume(instanceId, from);

            // The engine's idea of the level has to move with the write, not with the echo of it.
            // The mixer reports a session's volume a few milliseconds after the write lands, and
            // inside a thirty-millisecond fade a few milliseconds is a dozen decibels of stale
            // divisor — enough for the processed copy to be asked for a gain far below the one it
            // needs, which is the track falling away and then catching itself.
            if (engine is not null && key is not null)
            {
                engine.SetSessionVolume(key, from);
            }

            long due = began + (stepTicks * i);
            while (System.Diagnostics.Stopwatch.GetTimestamp() < due)
            {
                System.Threading.Thread.SpinWait(400);
            }
        }

        // The last write is always the pin itself, so its echo — not an intermediate value — is
        // what tells the engine the capture is about to settle.
        _discovery.TrySetSessionVolume(instanceId, AudioEngine.SessionCeiling);
    }

    /// <summary>
    /// The volume the session holds, as far as the audio path is concerned, for one application.
    /// </summary>
    /// <remarks>
    /// The pin when the pin is holding, and the application's own number on the pass where the
    /// application won the write. Either way it is the factor the capture already carries, so the
    /// engine can divide it back out exactly.
    /// </remarks>
    private float DivisorFor(string key) =>
        _divisor.TryGetValue(key, out float divisor) ? divisor : AudioEngine.SessionCeiling;

    /// <summary>
    /// The level an application's track asks the engine to restore, for one application.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Unity, not the number the session reports.</b> A carried application's session is sitting
    /// on WEN's pin, so the level the discovery reads back from it is the pin itself — 1e-4. Asking
    /// the engine for that level cancels the restore exactly: it divides the captured block by the
    /// pin and then multiplies it by the same pin, and the application reaches the output 80 dB
    /// down, which is another way of saying silent. Measured on a 440 Hz tone at 0.08, the master
    /// bus peaked at 1.66e-5 instead of the 0.16 it should have been.
    /// </para>
    /// <para>
    /// The level a user chose is not lost when the pin goes on: <see cref="AudioAppViewModel.Fader"/>
    /// becomes WEN's gain from that moment, seeded from the level the application had, and the
    /// graph's track applies it. Unity is therefore the honest request here — put back what the pin
    /// removed, and let the fader say how loud the result is.
    /// </para>
    /// <para>
    /// An application that is not carried keeps reporting its own level, which is also what its
    /// session holds, so the two are the same number and nothing changes for it.
    /// </para>
    /// </remarks>
    private float LevelFor(string key, float observed) => _carried.Contains(key) ? 1f : observed;

    /// <summary>Lowers every live session of an application and remembers what to put back.</summary>
    private bool Pin(string key, uint processId, IReadOnlyList<AudioSessionSnapshot> sessions)
    {
        var live = sessions
            .Where(session => session.ProcessId == processId && session.VolumeAvailable)
            .ToList();

        if (live.Count == 0)
        {
            return false;
        }

        var record = new List<PinnedSession>(live.Count);
        foreach (var session in live)
        {
            // A level sitting on the pin is the pin, not the user's choice. It is what the session
            // still holds when a previous run was killed while WEN was carrying this application, so
            // reading it as the pre-pin level would write that run's accident into the crash record
            // and restore the application at −80 dB forever after. Unity is the honest fallback.
            float recorded = session.Volume;
            if (recorded <= AudioEngine.SessionCeiling * 4f)
            {
                recorded = 1f;
            }

            record.Add(new PinnedSession
            {
                InstanceId = session.InstanceId,
                Volume = recorded,
                Mute = session.Mute,
            });
        }

        // The record is persisted before the level changes: if the process dies between the two
        // lines, the next start still knows what to restore.
        _pinned[key] = record;
        PersistPinnedSessions();

        // The engine is told which application each of these sessions belongs to, so a volume
        // change reported against a session id can reach the right track without the rack.
        foreach (var pinned in record)
        {
            _carrierOf[pinned.InstanceId] = key;
        }

        foreach (var session in live)
        {
            _discovery.TrySetSessionMute(session.InstanceId, false);
            _discovery.TrySetSessionVolume(session.InstanceId, AudioEngine.SessionCeiling);
        }

        // The pin is what the capture will see from the next block on.
        _divisor[key] = AudioEngine.SessionCeiling;

        // The fader becomes WEN's gain, so it starts at the level the application had a moment ago:
        // adding a plugin must not change how loud the application is. A multi-session application
        // seeds from its loudest session, which is the one the user hears.
        //
        // A level sitting on WEN's own pin is the one case that has to be read differently: a
        // remembered volume can survive from a run that was killed while the pin was holding, and
        // seeding it would make the application 80 dB too quiet instead of carrying it at the level
        // it used to have. No user sets a fader to -80 dB and expects it to be the level a plugin
        // chain starts from, so the seed falls back to unity.
        if (_rows.TryGetValue(key, out var row) && !row.CaptureActive)
        {
            float seed = live.Max(session => session.Volume);
            if (seed <= AudioEngine.SessionCeiling * 4f)
            {
                seed = 1f;
            }

            row.SeedGainForCapture(seed);
        }

        // From here on this application's Windows volume is WEN's, so the audit has something to
        // watch: if the audio path never carries it, the pin has to come back.
        ArmPinWatch();

        return true;
    }

    /// <summary>Re-asserts the pin of an application that is already carried.</summary>
    private void Repin(string key, uint processId, IReadOnlyList<AudioSessionSnapshot> sessions)
    {
        if (!_pinned.TryGetValue(key, out var record))
        {
            // Carried without a record: the session is at its own level while the graph is already
            // summing it as well. A pin is taken now, which both silences the direct copy and puts
            // the level back where the graph expects it.
            if (Pin(key, processId, sessions))
            {
                _carried.Add(key);
            }

            return;
        }

        var live = sessions
            .Where(session => session.ProcessId == processId && session.VolumeAvailable)
            .ToList();

        if (live.Count == 0)
        {
            // The application is gone while WEN still thinks it is carrying it. Nothing is left to
            // capture, so the carry is released; leaving it would keep a track in the graph and keep
            // a crash record on disk for a process that no longer exists.
            Unpin(key);
            return;
        }

        // A restarted application has new sessions: the old record describes ids that no longer
        // exist, so it is replaced rather than repaired.
        if (!live.Any(session => record.Any(pinned => pinned.InstanceId == session.InstanceId)))
        {
            Unpin(key);
            if (Pin(key, processId, sessions))
            {
                _carried.Add(key);
            }

            return;
        }

        // What the session held when this pass looked, before anything is written back. A value
        // above the pin means the application (or the Windows mixer) won the write since the last
        // pass, and the block arriving now still carries that factor — so it is the divisor the
        // engine has to divide by, not the pin it is about to re-assert.
        float observed = AudioEngine.SessionCeiling;
        foreach (var session in live)
        {
            if (session.Volume > observed)
            {
                observed = session.Volume;
            }
        }

        _divisor[key] = observed;

        // A session this pass has never recorded is still lowered below, so it has to be written
        // into the record first. Windows hands out a new session id whenever an application's audio
        // goes idle for long enough or it moves to another device, and a session that was lowered
        // without a record is one no release will ever raise: the application would stay at the pin
        // long after WEN let go of it, with its Windows volume sitting at the bottom of the slider
        // and nothing on screen saying why.
        bool recorded = false;

        foreach (var session in live)
        {
            if (record.Any(pinned => pinned.InstanceId == session.InstanceId))
            {
                continue;
            }

            record.Add(new PinnedSession
            {
                InstanceId = session.InstanceId,
                Volume = PrePinLevelFor(session, record),
                Mute = session.Mute,
            });

            recorded = true;
        }

        if (recorded)
        {
            PersistPinnedSessions();

            foreach (var added in record)
            {
                _carrierOf[added.InstanceId] = key;
            }
        }

        foreach (var session in live)
        {
            if (session.Mute)
            {
                _discovery.TrySetSessionMute(session.InstanceId, false);
            }

            // A slider that moved a moment ago is still being carried by its own application's
            // copy; writing the pin here would hand the moment back mid-drag, with the capture
            // still holding frames at the application's level — the same crackle the settle pass
            // exists to avoid, only from the other direction. The settle pass owns the handoff.
            bool gestureRecent = _gesturePins.TryGetValue(session.InstanceId, out var gesture)
                && Environment.TickCount64 - gesture.At < HandoffGuardMilliseconds;

            if (!gestureRecent && session.Volume > AudioEngine.SessionCeiling * 4f)
            {
                // A real level appears while WEN is carrying this application: its own volume
                // slider, the Windows mixer, or a snapshot restore. It is put back on the pin and
                // nothing else happens. The level itself is not adopted as the user's wish on this
                // pass: the graph divides the captured block by the session's *live* volume, so a
                // gesture in the application's own control is already carried through the audio
                // and arrives at the output without a burst. Letting the mixer also rewrite the
                // row's level here made the row's own binding write the number back to Windows on
                // the next tick, and the pin then lost every race.
                _discovery.TrySetSessionVolume(session.InstanceId, AudioEngine.SessionCeiling);
            }
        }
    }

    /// <summary>Puts an application's sessions back and stops remembering them.</summary>
    private void Unpin(string key)
    {
        _divisor.Remove(key);

        if (!_pinned.Remove(key, out var record))
        {
            // The two sets can only disagree if a previous pass was interrupted between them.
            // Forgetting the carry anyway keeps the next pass honest: a key that is carried without
            // a record would otherwise never be released and would keep a silent track in the graph.
            _carried.Remove(key);
            return;
        }

        // No longer carried, so no longer anyone's divisor.
        foreach (var pinned in record)
        {
            _carrierOf.TryRemove(pinned.InstanceId, out _);
        }

        _carried.Remove(key);

        // The session comes back at the level the user asked for, not at WEN's fader: the row's
        // session value is what the application's own volume control (or its first capture) left
        // there, while the fader is WEN's gain and the pin is WEN's silence. Writing the fader back
        // would clamp a boost to 100%, and writing the pin back would mute the application.
        float? level = _rows.TryGetValue(key, out var row) ? row.Volume : null;

        float? written = null;
        foreach (var pinned in record)
        {
            var target = level ?? pinned.Volume;
            _discovery.TrySetSessionVolume(pinned.InstanceId, target);
            _discovery.TrySetSessionMute(pinned.InstanceId, pinned.Mute);
            written = target;
        }

        // The record is not the whole story. Windows retires a session when an application goes
        // quiet for long enough and hands out a new id when it plays again, so an application can
        // be sitting on the pin in a session this record has never heard of. Anything left on the
        // exact level WEN writes and nothing else does is WEN's, so it is raised too — otherwise
        // the release would leave the application at −80 dB for the rest of the machine's uptime,
        // which is the one failure this whole design must never have.
        written ??= SweepPinnedSessions(row, record, level);

        // The row's own copy of the session volume is the pin until this point, so it is replaced
        // with the level that was just written back. Without this the pin would be saved as the
        // application's volume and as its chain's fader, which is how one run left a chain at 0.01%.
        if (row is not null && written is not null)
        {
            row.AfterRelease(written.Value);
        }

        PersistPinnedSessions();

        _pinStanding.Remove(key);

        if (_pinned.Count == 0 && _pinWatchArmed != 0)
        {
            DisarmPinWatch();
        }
    }

    /// <summary>
    /// Raises every session of one application that is still sitting on WEN's pin.
    /// </summary>
    /// <remarks>
    /// Runs when a carry is released, after the recorded sessions have been written back. A session
    /// created while WEN was carrying was pinned by the reconcile pass but may predate this build's
    /// habit of recording it, and a session can also outlive its record by being recreated under a
    /// new id. Both end the same way without this pass: the application comes back silent at the
    /// bottom of the Windows slider, with nothing left running that would ever raise it.
    /// </remarks>
    private float? SweepPinnedSessions(AudioAppViewModel? row, List<PinnedSession> record, float? level)
    {
        if (row is null || row.ProcessId == 0)
        {
            return null;
        }

        float target = level ?? 1f;
        float? written = null;

        foreach (var session in _discovery.Snapshot())
        {
            if (session.ProcessId != row.ProcessId || !session.VolumeAvailable)
            {
                continue;
            }

            // Recorded sessions were written above; their mute state is the record's to restore and
            // a second write here would only risk clobbering it.
            if (record.Any(pinned => pinned.InstanceId == session.InstanceId))
            {
                continue;
            }

            if (MatchesPin(session.Volume) && _discovery.TrySetSessionVolume(session.InstanceId, target))
            {
                written = target;
            }
        }

        return written;
    }

    /// <summary>
    /// True when a session volume is WEN's own pin rather than a level anyone chose.
    /// </summary>
    /// <remarks>
    /// The pin is 0.01% and exactly that: Windows reads the value back unmodified, and no slider a
    /// person drags lands there — the bottom of the slider is 0, not 0.0001. The band is widened to
    /// four times the pin so a level that has been through a float round trip is still recognised,
    /// and zero itself is deliberately outside it: an application the user silenced is their
    /// decision, not a pin to undo.
    /// </remarks>
    internal static bool MatchesPin(float volume)
        => volume > 0f && volume <= AudioEngine.SessionCeiling * 4f;

    /// <summary>
    /// The level to remember for a session that was not in the record when it was pinned.
    /// </summary>
    /// <remarks>
    /// If it is already on the pin, nothing in this run knows what it was before — the loudest
    /// level the record still holds for the same application is the best available answer, and
    /// unity is the fallback because a release that lands at −80 dB is worse than one that lands
    /// too loud.
    /// </remarks>
    internal static float PrePinLevelFor(AudioSessionSnapshot session, List<PinnedSession> record)
    {
        if (!MatchesPin(session.Volume))
        {
            return session.Volume;
        }

        float best = 0f;
        foreach (var pinned in record)
        {
            if (!MatchesPin(pinned.Volume) && pinned.Volume > best)
            {
                best = pinned.Volume;
            }
        }

        return best > 0.001f ? best : 1f;
    }

    /// <summary>Writes the crash record from what is pinned right now.</summary>
    private void PersistPinnedSessions()
    {
        var record = _settings.Settings.PinnedSessions;
        record.Clear();

        foreach (var list in _pinned.Values)
        {
            record.AddRange(list);
        }

        _settings.NoteChanged();
    }

    /// <summary>
    /// Puts back anything a previous run lowered and could not restore.
    /// </summary>
    /// <remarks>
    /// Runs before the first refresh, so the applications are already at their own volume when the
    /// mixer first reads them. A session that no longer exists simply fails to match, which is the
    /// common case: the crash record outlives the applications it names.
    /// </remarks>
    private void RestorePinnedSessions()
    {
        var record = _settings.Settings.PinnedSessions;
        bool named = record.Count > 0;

        int restored = 0;
        foreach (var pinned in record)
        {
            // A record can only hold a pin-like level if an older build wrote its own pin where the
            // pre-pin level belonged. Restoring such a figure would keep the application silent, so
            // the same fallback the pin applies applies here: anything on the pin's footprint comes
            // back at unity.
            float target = pinned.Volume <= AudioEngine.SessionCeiling * 4f ? 1f : pinned.Volume;

            bool volume = _discovery.TrySetSessionVolume(pinned.InstanceId, target);
            bool mute = _discovery.TrySetSessionMute(pinned.InstanceId, pinned.Mute);

            if (volume || mute)
            {
                restored++;
            }
        }

        if (named)
        {
            record.Clear();
            _settings.NoteChanged();
        }

        // Whatever the record could not name is still worth looking for — and the search does not
        // depend on the record having named anything at all. A session that Windows recreated
        // (the application restarted, or it went quiet long enough for the session to be retired)
        // carries the same level but a new id, and a run that was killed between lowering a session
        // and writing the record leaves a pin no record mentions. The pin is an exact number
        // nothing else writes, so any session sitting on it at startup is a leftover of ours,
        // whatever its id; it is raised to unity here and the restore coordinator applies the
        // application's saved level over the next pass.
        int rescued = 0;

        foreach (var session in _discovery.Snapshot())
        {
            if (!session.VolumeAvailable || !MatchesPin(session.Volume))
            {
                continue;
            }

            if (_discovery.TrySetSessionVolume(session.InstanceId, 1f))
            {
                rescued++;
            }
        }

        _audioNote = (named, restored, rescued) switch
        {
            (false, _, 0) => string.Empty,
            (false, _, _) => $"上次没有正常退出：已把 {rescued} 个停在静音点上的会话恢复",
            (true, 0, 0) => "上次没有正常退出：崩溃记录里的会话已经不在了，无需恢复",
            (true, 0, _) => $"上次没有正常退出：已把 {rescued} 个停在静音点上的会话恢复",
            (true, _, 0) => $"上次没有正常退出：已把 {restored} 个被接管的会话恢复到原来的音量",
            _ => $"上次没有正常退出：已恢复 {restored} 个被接管的会话，另有 {rescued} 个停在静音点上的会话一并恢复",
        };
    }

    /// <summary>
    /// The highest saved fader that can still be a leftover of the old compensation write.
    /// </summary>
    /// <remarks>
    /// +1.6 dB. A reciprocal of an application's own Windows level lands just above unity — 1/0.92
    /// is 1.085, 1/0.857 is 1.168 — and no one mixes at +1 dB on a chain that has nothing in it.
    /// The band stops well short of the fader's ceiling on purpose: 200% is unmistakably somebody's
    /// answer, so it is never touched, while a number nobody would choose is not honoured as a
    /// choice.
    /// </remarks>
    internal const float CompensationGainCeiling = 1.2f;

    /// <summary>
    /// True when a saved fader sits in the band the old compensation write left numbers in.
    /// </summary>
    /// <remarks>
    /// Internal and static so the verifier can drive it with the numbers actually found in the
    /// field — 1.044, 1.085, 1.094, 1.168 — instead of asserting on a source string and hoping.
    /// </remarks>
    internal static bool IsCompensationGain(float? gain)
        => gain is { } value && value > 1.0005f && value <= CompensationGainCeiling;

    /// <summary>
    /// Puts back faders an older build wrote as a compensation ratio instead of a level.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>What went wrong.</b> An older build folded the application's own Windows level into the
    /// saved fader: carrying an application whose session sat at 92% left a chain fader of
    /// 1/0.92 = 1.085, whose only meaning was "multiply back what the session removed". The current
    /// build keeps that number inside the engine and never authors it, so a saved fader in that
    /// shape is arithmetic from a build that no longer exists.
    /// </para>
    /// <para>
    /// <b>Why it must not be left alone.</b> A fader past unity is one of the product's three
    /// reasons to carry an application. A leftover ratio therefore claims that application on every
    /// launch, and claiming it means holding its Windows volume at −80 dB so the original is not
    /// heard twice. The user opens the Windows volume mixer, finds a slider at the bottom for an
    /// application they never asked WEN to touch, and has no way to tell where it went.
    /// </para>
    /// <para>
    /// <b>What is left alone.</b> Anything with a plugin, a solo, or a balance the strip would draw
    /// as a pan is somebody's chain and keeps its number. Anything at or below unity is not a
    /// reason to carry in the first place. Anything above the band is above the band. The repair
    /// runs once — <see cref="WenSettings.CompensationGainsRepaired"/> is what makes it once — so a
    /// boost set afterwards is never revisited.
    /// </para>
    /// </remarks>
    private void RepairCompensationGains()
    {
        var settings = _settings.Settings;
        if (settings.CompensationGainsRepaired)
        {
            return;
        }

        settings.CompensationGainsRepaired = true;

        int repaired = 0;

        foreach (var chain in settings.Chains)
        {
            if (string.Equals(chain.TrackKey, PluginRackViewModel.MasterKey, StringComparison.Ordinal))
            {
                continue;
            }

            if (chain.Plugins is { Count: > 0 } || chain.Solo == true)
            {
                continue;
            }

            if (chain.Balance is { } balance && Math.Abs(balance) >= AudioAppViewModel.BalanceClaimBand)
            {
                continue;
            }

            if (!IsCompensationGain(chain.Gain))
            {
                continue;
            }

            // Null is how the file spells "at unity" — the same thing a chain that never had a
            // fader writes — so the repair leaves no trace of the number it removed.
            chain.Gain = null;
            repaired++;
        }

        if (repaired == 0)
        {
            return;
        }

        _settings.NoteChanged();

        // Said out loud rather than done quietly. The product just changed a number the user did
        // not set, and the reason it had to is the same reason they would notice: a channel that
        // stops being taken over without explanation is one more mystery in the volume mixer.
        Note($"有 {repaired} 条通道的推子存的是旧版本补回来的比例而不是电平，已经放回 100%：它们不会再被默默接管");
    }

    /// <summary>Adds a line to the mixer's own note, keeping whatever is already there.</summary>
    private void Note(string text)
        => _audioNote = _audioNote.Length == 0 ? text : _audioNote + Environment.NewLine + text;

    /// <summary>WEN's own gain for an application it is carrying, or null when it is not.</summary>
    /// <remarks>
    /// The settings store remembers a volume per application so a later run can put it back. While
    /// an application is carried, its session volume is WEN's pin and not the user's level, so the
    /// value worth remembering is the fader — otherwise the pin would be remembered as the setting.
    /// </remarks>
    private float? CarriedGain(string key)
        => _rows.TryGetValue(key, out var row) && row.CaptureActive ? row.Gain : null;

    /// <summary>Creates and starts the audio thread on first use.</summary>
    private AudioEngine CreateAudio()
    {
        var engine = new AudioEngine(Plugins.Mix);
        engine.TrackRefused += OnTrackRefused;
        engine.TrackFaulted += OnTrackFaulted;
        engine.Start();
        return engine;
    }

    /// <summary>
    /// One track's own processing threw and the engine took that track out of the mix.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The track stays pinned. Unpinning would put the application's audio back under Windows and
    /// make it audible again, which sounds kinder than silence, but it would also throw away the
    /// state the user is about to fix — they would have to find the application, pin it again and
    /// rebuild the chain to recover from a problem that one plugin swap solves.
    /// </para>
    /// <para>
    /// A null reason means the track has been let back in after its chain changed, so the note is
    /// cleared rather than replaced. Only faults that name this run's current track are worth a
    /// sentence, which is why the message carries the key.
    /// </para>
    /// </remarks>
    private void OnTrackFaulted(string key, string? reason)
    {
        _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (_disposed)
            {
                return;
            }

            _audioNote = reason is null
                ? $"{key} 已恢复处理"
                : $"{key} 的插件处理出错，已单独跳过这条轨（其余轨道不受影响）：{reason}";

            // The note is composed into the diagnostics text on read, so the read has to be
            // invalidated; without this the reason would be recorded and never shown.
            Raise(nameof(DiagnosticsText));

            // A fault is the one moment the self-check is known to have something to find, so it
            // runs now rather than waiting for the reconcile pass. That is what turns "the plugin
            // stopped working" into "the plugin threw, it has been put back".
            CheckPlugins();
        }));
    }

    /// <summary>
    /// Runs the plugin self-check over every carried strip, remedies what it can, and says so.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The question this answers is not "does the plugin sound right" - that needs a known signal
    /// and the only signal available is the user's own music. It is "is the plugin in the audio path
    /// at all", which is the failure the user actually reports: the rack is full, the controls move,
    /// and the sound is untouched. Every case in <see cref="LivenessCause"/> is a way that has
    /// happened here, and each one needs a different answer.
    /// </para>
    /// <para>
    /// The pass is deliberately limited to strips WEN is carrying. A strip that is not carried is
    /// already reported by the note the sync pass writes, and its chain cannot be the problem:
    /// the audio never reaches it.
    /// </para>
    /// </remarks>
    private void CheckPlugins()
    {
        if (_disposed)
        {
            return;
        }

        var mix = Plugins.Mix;
        foreach (var key in _carried)
        {
            if (!_rows.TryGetValue(key, out var row) || mix.FindTrack(key) is not { } track)
            {
                continue;
            }

            var report = PluginLiveness.Inspect(key, track);

            if (report.IsRemediable && TryRemedy(key, track, report) is { } after)
            {
                report = after;
            }

            if (!_liveness.TryGetValue(key, out var previous) || previous.Cause != report.Cause)
            {
                _liveness[key] = report;
                row.ChainNote = NoteFor(key, carried: true, wanted: true);
            }
        }

        // A strip that stopped being carried has no verdict to keep: the next time it is carried
        // the check runs again, and until then its entry would only be a slow leak in a session
        // that opens and closes applications all day.
        if (_liveness.Count > _carried.Count)
        {
            foreach (var key in _liveness.Keys.Where(k => !_carried.Contains(k)).ToArray())
            {
                _liveness.Remove(key);
                _mended.Remove(key);
            }
        }
    }

    /// <summary>
    /// Applies one report's remedy, at most a few times, and only when the last try is old enough.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The limits are not politeness. A remedy flushes delay lines, so retrying one that never
    /// works would turn a silent fault into a click every second - a worse failure than the one
    /// being fixed, and one the user would blame on the plugin. After three consecutive failures
    /// the strip keeps the reason instead, which is the honest end state: something is broken that
    /// only the user can fix, by replacing the plugin or restarting WEN.
    /// </para>
    /// <para>
    /// A remedy that works resets the count, so a plugin that faults once an hour is retried once
    /// an hour rather than being given up on.
    /// </para>
    /// </remarks>
    private LivenessReport? TryRemedy(string key, DspTrack track, LivenessReport report)
    {
        DateTime now = DateTime.UtcNow;
        int attempts = 0;

        if (_remedied.TryGetValue(key, out var last))
        {
            attempts = last.Count;
            bool givenUp = attempts >= RemedyAttemptLimit
                && now - last.At < TimeSpan.FromMinutes(1);
            bool tooSoon = now - last.At < TimeSpan.FromSeconds(2);

            if (givenUp || tooSoon)
            {
                return null;
            }
        }

        var after = ApplyUnderGate(report, track);
        _remedied[key] = (now, after.IsFault ? attempts + 1 : 0);

        if (!after.IsFault)
        {
            // A remedy that worked is worth one sentence, because the badge simply disappearing is
            // indistinguishable from the user not having looked at the right moment.
            _liveness[key] = after;
            _mended[key] = (now, ShortCause(report.Cause));
        }

        return after;
    }

    /// <summary>
    /// Applies a remedy with the audio gate held, because a remedy is a structural edit.
    /// </summary>
    /// <remarks>
    /// Re-attaching the chain alone would be safe without the gate - the engine publishes its stage
    /// array with an atomic write, and that is why a refresh can never leave the render thread
    /// holding half a chain. Resetting a faulted stage is a different matter: it calls into the
    /// stage, and a stage that is halfway through a block must not be reset under itself. The gate
    /// is the same one every other structural edit takes, so this cannot deadlock against them.
    /// </remarks>
    private static LivenessReport ApplyUnderGate(LivenessReport report, DspTrack track)
    {
        lock (DspProcessGate.Gate)
        {
            return PluginLiveness.Remedy(report, track);
        }
    }

    /// <summary>
    /// The one line a strip shows, in priority order: not carried, then a plugin fault, then the
    /// record of a fault the host just repaired.
    /// </summary>
    private string NoteFor(string key, bool carried, bool wanted)
    {
        if (!carried)
        {
            return wanted ? Strings.Current["Tip.NotCarried"] : string.Empty;
        }

        if (_liveness.TryGetValue(key, out var report) && report.IsFault)
        {
            return Describe(report);
        }

        if (_mended.TryGetValue(key, out var mended)
            && DateTime.UtcNow - mended.At < TimeSpan.FromSeconds(5))
        {
            return string.Format(Strings.Current["Tip.LivenessMended"], mended.Text);
        }

        return string.Empty;
    }

    /// <summary>Turns a report into the sentence a user can act on.</summary>
    private static string Describe(LivenessReport report)
    {
        var strings = Strings.Current;
        string subject = report.Subject ?? "插件";

        // The stage's own words are evidence, not decoration: a plugin that says why it failed is
        // the only one that can. Bracketed so an empty detail leaves no stray punctuation.
        string detail = string.IsNullOrWhiteSpace(report.Detail)
            ? string.Empty
            : "（" + report.Detail + "）";

        return report.Cause switch
        {
            LivenessCause.Faulted => string.Format(strings["Tip.LivenessFaulted"], subject, detail),
            LivenessCause.NotAttached => strings["Tip.LivenessNotAttached"],
            LivenessCause.BridgeDead => string.Format(strings["Tip.LivenessBridgeDead"], subject),
            LivenessCause.PluginFailed => string.Format(strings["Tip.LivenessPluginFailed"], subject, detail),
            LivenessCause.NotProcessing => string.Format(strings["Tip.LivenessNotProcessing"], subject, detail),
            _ => string.Empty,
        };
    }

    /// <summary>The short form of a cause, for the note that records a repair.</summary>
    private static string ShortCause(LivenessCause cause)
    {
        var strings = Strings.Current;
        return cause switch
        {
            LivenessCause.Faulted => strings["Liveness.Cause.Faulted"],
            LivenessCause.NotAttached => strings["Liveness.Cause.NotAttached"],
            LivenessCause.BridgeDead => strings["Liveness.Cause.BridgeDead"],
            LivenessCause.PluginFailed => strings["Liveness.Cause.PluginFailed"],
            LivenessCause.NotProcessing => strings["Liveness.Cause.NotProcessing"],
            _ => string.Empty,
        };
    }

    /// <summary>
    /// The engine could not open one application's capture after its volume had been lowered.
    /// </summary>
    /// <remarks>
    /// The handler has to undo the pin, or that application would be inaudible with nothing
    /// carrying it. The process id is remembered so the same application is not tried again until
    /// it restarts — a retry loop here would be a permanent, silent fight with an application WEN
    /// cannot capture.
    /// </remarks>
    private void OnTrackRefused(string key, string reason)
    {
        _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (_disposed)
            {
                return;
            }

            _refused[key] = _rows.TryGetValue(key, out var row) ? row.ProcessId : 0;
            Unpin(key);
            _audioNote = $"无法接管 {key}，已把它的音量放回：{reason}";
            SyncAudio();
        }));
    }

    /// <summary>Stops the audio path and puts every carried application back.</summary>
    private void ShutdownAudio()
    {
        _audio?.Dispose();
        _audio = null;

        // Both collections are walked: a pin that outlived its carried flag would otherwise leave an
        // application silent with nothing carrying it, which is the worst failure this design has.
        foreach (var key in _pinned.Keys.ToList())
        {
            Unpin(key);
        }

        _carried.Clear();
    }

    /// <summary>
    /// Stops the audio path and gives every carried application its volume back.
    /// </summary>
    /// <remarks>
    /// Public because the exit sequence has to run it <b>before</b> the settings flush: clearing the
    /// crash record happens here, and a flush that ran first would leave the record of a clean exit
    /// on disk. Idempotent, so <see cref="Dispose"/> calls it again without effect.
    /// </remarks>
    public void ShutdownAudioPath() => ShutdownAudio();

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

        _settleTimer.Dispose();
        DisarmPinWatch();
        _pinWatch.Dispose();
        _discovery.ReconcilePassed -= OnReconcilePassed;

        // Stop the audio path and hand every carried application back before anything else is
        // torn down: while the engine is running, those sessions are relying on WEN to be audible.
        ShutdownAudio();

        // And the meters, which are streams too: leaving one open would keep a capture client on a
        // device after the product has said it is done with it.
        _inputMetering = false;
        foreach (var channel in Inputs)
        {
            channel.ReleaseMeter();
        }

        // The endpoint controller borrows discovery's enumerator, so it has to be
        // torn down first; discovery releases the enumerator itself.
        if (_master is not null)
        {
            _master.Changed -= OnMasterChanged;
            _master.Dispose();
            _master = null;
        }

        _masterRow = null;

        // Unsubscribe with the delegate that was subscribed. The constructor hooks ScheduleRefresh,
        // not Refresh, so the old line here removed nothing and left a torn-down model listening to
        // a registry that outlives it — a dispatcher post against disposed rows.
        _registry.Changed -= ScheduleRefresh;
        _registry.Changed -= _restore.OnModelChanged;
        _discovery.SessionVolumeObserved -= OnSessionVolumeObserved;
        Plugins.CarryingChanged -= SyncAudio;
        _registry.Dispose();
        _rows.Clear();

        Plugins.PropertyChanged -= OnPluginsChanged;
        Plugins.Dispose();
    }
}
