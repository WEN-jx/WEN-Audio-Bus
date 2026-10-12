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
/// Core Audio, and nothing else. No master volume, no output routing, no meter,
/// no capture and no audio processing.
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

    private readonly AudioSessionDiscovery _discovery;
    private readonly AudioAppRegistry _registry;
    private readonly SettingsStore _settings;
    private readonly SnapshotRestore _restore;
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

    private string _startupStatus = "unknown";

    public MixerViewModel(Dispatcher dispatcher, SettingsStore settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));

        _discovery = new AudioSessionDiscovery(dispatcher);
        _registry = new AudioAppRegistry(_discovery);
        _registry.Changed += Refresh;

        // The restore coordinator sees the same model the UI does. It is
        // subscribed after Refresh so the rows are already up to date when it
        // decides whether an application still needs its saved value applied.
        _restore = new SnapshotRestore(_registry, settings, TrySetVolume, TrySetMute);
        _registry.Changed += _restore.OnModelChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string ProductName => ProductInfo.Name;

    public string VersionText => $"Version {ProductInfo.Version}";

    public string StageText => ProductInfo.Stage;

    public string BoundaryText =>
        "A resident mixer over the Windows volume mixer. WEN shows the applications that are " +
        "actually using Windows Audio and controls each one's volume and mute through Core Audio. " +
        "It never changes the default device, the system master volume or the audio routing, and " +
        "the audio path itself is untouched: no capture, no loopback, no processing.";

    /// <summary>Applications with current audio activity, most active first. Unbounded.</summary>
    public ObservableCollection<AudioAppViewModel> MixerChannels { get; } = [];

    /// <summary>The leading slice of <see cref="MixerChannels"/> the compact panel shows.</summary>
    public ObservableCollection<AudioAppViewModel> CompactChannels { get; } = [];

    /// <summary>Known identities deliberately kept out of the mixer right now.</summary>
    public ObservableCollection<AudioAppViewModel> OtherApps { get; } = [];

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
                 + $"settings {load.LoadState}   ·   stored apps {_settings.RecordedAppCount}   ·   writes {_settings.SaveCount} (failed {_settings.SaveFailureCount}, last {_settings.LastSaveMilliseconds:0.0} ms)   ·   startup {StartupStatus}"
                 + Environment.NewLine
                 + $"restored sessions {_restore.RestoredSessionCount}   ·   restore failures {_restore.RestoreFailureCount}   ·   waiting for app {_restore.WaitingCount}   ·   multi-session skipped {_restore.MultiSessionSkipCount}   ·   last ui mode {load.LastUiMode}";
        }
    }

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
        Refresh();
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
            Refresh();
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
                    (id, level) => TrySetVolume(id, level),
                    (id, mute) => TrySetMute(id, mute),
                    OnRowDragStateChanged);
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
        _registry.Changed -= Refresh;
        _registry.Changed -= _restore.OnModelChanged;
        _registry.Dispose();
        _rows.Clear();
    }
}
