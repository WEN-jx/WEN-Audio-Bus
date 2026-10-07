using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Threading;
using WenAudioBus.Core;
using WenAudioBus.Core.Apps;
using WenAudioBus.Core.Audio;

namespace WenAudioBus.ViewModels;

/// <summary>
/// Observe-only view model.
/// </summary>
/// <remarks>
/// M2 scope: it wires the App Identity model to the window and nothing else.
/// There is no volume, mute, routing, tray, meter or snapshot surface here.
/// </remarks>
internal sealed class MainWindowViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly AudioSessionDiscovery _discovery;
    private readonly AudioAppRegistry _registry;
    private bool _disposed;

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
        "Discovery only. WEN currently observes which applications are using Windows Audio. " +
        "No volume, no mute, no output routing, no audio capture, no audio processing.";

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

            return $"render devices {_discovery.TrackedDeviceCount}   ·   live sessions {_discovery.TrackedSessionCount}   ·   known apps {_registry.KnownAppCount}"
                 + Environment.NewLine
                 + $"reconcile {_discovery.ReconcileCount} @ {AudioSessionDiscovery.ReconcileInterval.TotalSeconds:0}s   ·   sessions added by event {_discovery.SessionsDiscoveredByEvent} / by reconcile {_discovery.SessionsDiscoveredByReconcile}   ·   last session event {lastEvent}";
        }
    }

    public void Start()
    {
        _registry.Start();
        Refresh();
    }

    private void Refresh()
    {
        var apps = _registry.Snapshot();

        PlayingApps.Clear();
        OtherApps.Clear();

        foreach (var app in apps)
        {
            var row = new AudioAppViewModel(app);
            if (app.State == AppState.Playing)
            {
                PlayingApps.Add(row);
            }
            else
            {
                OtherApps.Add(row);
            }
        }

        Raise(nameof(HasPlayingApps));
        Raise(nameof(HasOtherApps));
        Raise(nameof(DiagnosticsText));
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
    }
}
