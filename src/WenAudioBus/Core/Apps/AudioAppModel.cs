using System.Diagnostics;
using WenAudioBus.Core.Audio;

namespace WenAudioBus.Core.Apps;

/// <summary>
/// Internal lifecycle state of an observed application.
/// </summary>
/// <remarks>
/// Windows itself only reports three per-session states (Active / Inactive /
/// Expired). <see cref="Idle"/> and <see cref="Exited"/> are our own aggregate
/// states for an application whose sessions are all gone:
/// <list type="bullet">
/// <item><see cref="Idle"/> — the owning process is still running (silent but alive).</item>
/// <item><see cref="Exited"/> — the owning process is no longer running.</item>
/// </list>
/// </remarks>
internal enum AppState
{
    Playing,
    Inactive,
    Idle,
    Exited,
}

/// <summary>Immutable projection of one application identity, for the UI.</summary>
internal sealed record AudioAppSnapshot(
    string Key,
    string DisplayName,
    string? ExecutablePath,
    string ProcessName,
    AppState State,
    int SessionCount,
    uint ProcessId,
    DateTime FirstSeen,
    DateTime LastSeen);

/// <summary>
/// Maintains the App Identity model: it groups discovered audio sessions into
/// applications, derives their lifecycle state, and — crucially — never deletes
/// an application identity merely because it stopped making sound.
/// </summary>
/// <remarks>
/// Stable identity: an application is keyed by its executable identity
/// (normalised full path), falling back to process name, then session id.
/// The process id is deliberately NOT part of the key — it is only a
/// diagnostic / instance-liveness hint. Package (MSIX) identity is a
/// documented future extension.
/// </remarks>
internal sealed class AudioAppRegistry : IDisposable
{
    private readonly AudioSessionDiscovery _discovery;
    private readonly Dictionary<string, MutableApp> _apps = new(StringComparer.Ordinal);
    private bool _disposed;

    public AudioAppRegistry(AudioSessionDiscovery discovery)
    {
        _discovery = discovery ?? throw new ArgumentNullException(nameof(discovery));
        _discovery.SessionsChanged += OnSessionsChanged;
    }

    public event Action? Changed;

    public int KnownAppCount => _apps.Count;

    public void Start() => _discovery.Start();

    private void OnSessionsChanged(IReadOnlyList<AudioSessionSnapshot> sessions) => Sync(sessions);

    /// <summary>
    /// Rebuilds the application model from the current session set.
    /// Session removal never removes an application identity; it only moves it
    /// to <see cref="AppState.Idle"/> or <see cref="AppState.Exited"/>.
    /// </summary>
    public void Sync(IReadOnlyList<AudioSessionSnapshot> sessions)
    {
        var now = DateTime.Now;
        var byKey = new Dictionary<string, List<AudioSessionSnapshot>>(StringComparer.Ordinal);

        foreach (var session in sessions)
        {
            var key = BuildKey(session);
            if (!byKey.TryGetValue(key, out var list))
            {
                byKey[key] = list = [];
            }

            list.Add(session);
        }

        var changed = false;

        foreach (var (key, list) in byKey)
        {
            if (!_apps.TryGetValue(key, out var app))
            {
                app = new MutableApp(key, list[0].ExecutablePath, list[0].ProcessName, now);
                _apps[key] = app;
                changed = true;
            }

            app.Sessions = list;
            app.LastSeen = now;
            app.LastKnownProcessId = list[0].ProcessId;
            app.LastKnownProcessName = list[0].ProcessName;

            var displayName = DescribeName(list[0]);
            if (!string.Equals(app.DisplayName, displayName, StringComparison.Ordinal))
            {
                app.DisplayName = displayName;
                changed = true;
            }

            var state = Aggregate(list);
            if (app.State != state)
            {
                app.State = state;
                changed = true;
            }
        }

        // Applications whose sessions have all disappeared: retain the identity,
        // only move its lifecycle state forward.
        foreach (var app in _apps.Values)
        {
            if (byKey.ContainsKey(app.Key) || app.Sessions.Count == 0)
            {
                continue;
            }

            app.Sessions = [];
            var state = IsProcessAlive(app) ? AppState.Idle : AppState.Exited;
            if (app.State != state)
            {
                app.State = state;
                changed = true;
            }
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>Active First, then Inactive, Idle, Exited; alphabetical inside each group.</summary>
    public IReadOnlyList<AudioAppSnapshot> Snapshot()
        => _apps.Values
            .Select(app => new AudioAppSnapshot(
                app.Key,
                app.DisplayName,
                app.ExecutablePath,
                app.ProcessName ?? string.Empty,
                app.State,
                app.Sessions.Count,
                app.LastKnownProcessId,
                app.FirstSeen,
                app.LastSeen))
            .OrderBy(a => Rank(a.State))
            .ThenBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static int Rank(AppState state) => state switch
    {
        AppState.Playing => 0,
        AppState.Inactive => 1,
        AppState.Idle => 2,
        AppState.Exited => 3,
        _ => 4,
    };

    private static AppState Aggregate(List<AudioSessionSnapshot> sessions)
    {
        if (sessions.Any(s => s.State == AudioSessionStateKind.Active))
        {
            return AppState.Playing;
        }

        if (sessions.Any(s => s.State == AudioSessionStateKind.Inactive))
        {
            return AppState.Inactive;
        }

        return AppState.Idle;
    }

    private static bool IsProcessAlive(MutableApp app)
    {
        if (app.LastKnownProcessId == 0)
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById((int)app.LastKnownProcessId);

            // Guard against process id reuse.
            if (app.LastKnownProcessName is not null
                && !string.Equals(process.ProcessName, app.LastKnownProcessName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static string BuildKey(AudioSessionSnapshot session)
    {
        if (session.IsSystemSounds)
        {
            return "sys:sounds";
        }

        if (!string.IsNullOrEmpty(session.ExecutablePath))
        {
            return "exe:" + session.ExecutablePath.Replace('/', '\\').ToLowerInvariant();
        }

        if (!string.IsNullOrEmpty(session.ProcessName))
        {
            return "proc:" + session.ProcessName.ToLowerInvariant();
        }

        if (!string.IsNullOrEmpty(session.SessionId))
        {
            return "sid:" + session.SessionId;
        }

        return "inst:" + session.InstanceId;
    }

    private static string DescribeName(AudioSessionSnapshot session)
    {
        if (session.IsSystemSounds)
        {
            return "System Sounds";
        }

        if (!string.IsNullOrWhiteSpace(session.SessionDisplayName))
        {
            return session.SessionDisplayName;
        }

        if (!string.IsNullOrWhiteSpace(session.FileDescription))
        {
            return session.FileDescription;
        }

        if (!string.IsNullOrWhiteSpace(session.ProcessName))
        {
            return session.ProcessName;
        }

        return "Unknown";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _discovery.SessionsChanged -= OnSessionsChanged;
        _discovery.Dispose();
    }

    private sealed class MutableApp
    {
        public MutableApp(string key, string? executablePath, string? processName, DateTime firstSeen)
        {
            Key = key;
            ExecutablePath = executablePath;
            ProcessName = processName;
            FirstSeen = firstSeen;
            LastSeen = firstSeen;
            LastKnownProcessName = processName;
        }

        public string Key { get; }
        public string DisplayName { get; set; } = "Unknown";
        public string? ExecutablePath { get; }
        public string? ProcessName { get; }
        public AppState State { get; set; } = AppState.Idle;
        public List<AudioSessionSnapshot> Sessions { get; set; } = [];
        public uint LastKnownProcessId { get; set; }
        public string? LastKnownProcessName { get; set; }
        public DateTime FirstSeen { get; }
        public DateTime LastSeen { get; set; }
    }
}
