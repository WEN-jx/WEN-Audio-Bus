using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Threading;
using WenAudioBus.Core;
using WenAudioBus.Core.Apps;
using WenAudioBus.Core.Audio;

namespace WenAudioBus.ViewModels;

/// <summary>
/// Observe + per-app volume/mute view model.
/// </summary>
/// <remarks>
/// <para>
/// M3 scope: App discovery (inherited from M2) plus per-app volume and mute for
/// the single-session case. There is still no output routing, no master volume,
/// no meter, no audio capture and no audio processing.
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
internal sealed class MainWindowViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly AudioSessionDiscovery _discovery;
    private readonly AudioAppRegistry _registry;
    private bool _disposed;

    /// <summary>Live rows keyed by application identity, so updates are in place.</summary>
    private readonly Dictionary<string, AudioAppViewModel> _rows = new(StringComparer.Ordinal);

    public MainWindowViewModel(Dispatcher dispatcher)
    {
        _discovery = new AudioSessionDiscovery(dispatcher);
        _registry = new AudioAppRegistry(_discovery);
        _registry.Changed += Refresh;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string ProductName => ProductInfo.Name;

    public string VersionText => $"Version {ProductInfo.Version}";

    public string StageText => ProductInfo.Stage;

    public string BoundaryText =>
        "App volume and mute only. WEN observes which applications are using Windows Audio " +
        "and controls the volume of an application that owns exactly one audio session. " +
        "No master volume, no output routing, no meter, no audio capture, no audio processing.";

    /// <summary>Applications currently producing sound.</summary>
    public ObservableCollection<AudioAppViewModel> PlayingApps { get; } = [];

    /// <summary>Known applications that are silent right now (Inactive / Idle / Exited).</summary>
    public ObservableCollection<AudioAppViewModel> OtherApps { get; } = [];

    public bool HasPlayingApps => PlayingApps.Count > 0;

    public bool HasOtherApps => OtherApps.Count > 0;

    public string DiagnosticsText
    {
        get
        {
            var lastEvent = _discovery.LastSessionEventUtc is { } utc
                ? utc.ToLocalTime().ToString("HH:mm:ss")
                : "none";

            return $"render devices {_discovery.TrackedDeviceCount}   ·   live sessions {_discovery.TrackedSessionCount}   ·   known apps {_registry.KnownAppCount}   ·   multi-session apps {_registry.MultiSessionAppCount}"
                 + Environment.NewLine
                 + $"reconcile {_discovery.ReconcileCount} @ {AudioSessionDiscovery.ReconcileInterval.TotalSeconds:0}s   ·   sessions added by event {_discovery.SessionsDiscoveredByEvent} / by reconcile {_discovery.SessionsDiscoveredByReconcile}   ·   last session event {lastEvent}"
                 + Environment.NewLine
                 + $"volume changes  self {_discovery.SelfOriginatedVolumeChanges} / external {_discovery.ExternalVolumeChanges}   ·   enumeration passes {_discovery.EnumerationPassCount}";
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
    public void TrySetVolume(string? instanceId, float level)
    {
        if (string.IsNullOrEmpty(instanceId))
        {
            return;
        }

        _discovery.TrySetSessionVolume(instanceId, level);
    }

    /// <summary>Writes a session mute state. Called by a row's mute toggle.</summary>
    public void TrySetMute(string? instanceId, bool mute)
    {
        if (string.IsNullOrEmpty(instanceId))
        {
            return;
        }

        _discovery.TrySetSessionMute(instanceId, mute);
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
        var playing = new List<AudioAppViewModel>();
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
                row = new AudioAppViewModel(app, TrySetVolume, TrySetMute);
                _rows[app.Key] = row;
            }

            if (app.State == AppState.Playing)
            {
                playing.Add(row);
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
            PlayingApps.Remove(dead);
            OtherApps.Remove(dead);
        }

        SyncCollection(PlayingApps, playing);
        SyncCollection(OtherApps, other);

        Raise(nameof(HasPlayingApps));
        Raise(nameof(HasOtherApps));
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
        _registry.Dispose();
        _rows.Clear();
    }
}
