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

/// <summary>
/// Why an application currently has no controllable volume.
/// </summary>
internal enum VolumeControlAvailability
{
    /// <summary>Exactly one live session, and it exposes ISimpleAudioVolume.</summary>
    Available,

    /// <summary>The application has no live session right now.</summary>
    NoLiveSession,

    /// <summary>
    /// The application has more than one live session. M3 deliberately does NOT
    /// aggregate; choosing which session represents the app needs a product
    /// decision (see the M3 report).
    /// </summary>
    MultipleSessions,

    /// <summary>One live session, but it does not expose volume control.</summary>
    SessionHasNoVolume,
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
    DateTime LastSeen,
    VolumeControlAvailability VolumeAvailability,
    string? PrimarySessionInstanceId,
    float Volume,
    bool Mute,
    bool IsMixerEligible)
{
    public bool VolumeAvailable => VolumeAvailability == VolumeControlAvailability.Available;

    public bool IsMultiSession => VolumeAvailability == VolumeControlAvailability.MultipleSessions;
}

/// <summary>
/// Maintains the App Identity model: it groups discovered audio sessions into
/// applications, derives their lifecycle state, and — crucially — never deletes
/// an application identity merely because it stopped making sound.
/// </summary>
/// <remarks>
/// <para>
/// Stable identity: an application is keyed by its executable identity
/// (normalised full path), falling back to process name, then session id.
/// The process id is deliberately NOT part of the key.
/// </para>
/// <para>
/// M3 adds a single, deliberately simple control rule: an application is
/// controllable only when it has EXACTLY ONE live session. Multiple sessions
/// are never aggregated, averaged or guessed at — they are reported as
/// unavailable and recorded.
/// </para>
/// <para>
/// M4 adds Mixer Display Eligibility — see <see cref="MixerDisplayWindow"/>.
/// It decides which applications a mixer panel may show. It changes no
/// identity, no lifecycle and no control rule: an ineligible application stays
/// in the model exactly as before, it is simply not drawn as a mixer channel.
/// </para>
/// </remarks>
internal sealed class AudioAppRegistry : IDisposable
{
    /// <summary>
    /// How long an application stays eligible for a mixer channel after it was
    /// last heard.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Mixer Display Eligibility exists because "the process is running" and
    /// "the process is producing sound" are not the same thing. An application
    /// that merely owns a lingering, silent audio session must not occupy a
    /// channel forever.
    /// </para>
    /// <para>
    /// The rule is deliberately built only from state Windows already gives us
    /// (session state and session lifetime). It uses no meter, no loopback, no
    /// capture and no polling, so the product stays a Control Plane.
    /// </para>
    /// <list type="number">
    /// <item>Playing (at least one Active session) — always eligible.</item>
    /// <item>Inactive (live session, none Active) — eligible while it was heard
    /// within this window.</item>
    /// <item>Idle / Exited (no live session) — never eligible.</item>
    /// </list>
    /// </remarks>
    public static readonly TimeSpan MixerDisplayWindow = TimeSpan.FromSeconds(60);

    private readonly AudioSessionDiscovery _discovery;
    private readonly Dictionary<string, MutableApp> _apps = new(StringComparer.Ordinal);
    private bool _disposed;

    public AudioAppRegistry(AudioSessionDiscovery discovery)
    {
        _discovery = discovery ?? throw new ArgumentNullException(nameof(discovery));
        _discovery.SessionsChanged += OnSessionsChanged;
        _discovery.SessionVolumeChanged += OnSessionVolumeChanged;
        _discovery.ReconcilePassed += OnReconcilePassed;
    }

    public event Action? Changed;

    public int KnownAppCount => _apps.Count;

    /// <summary>Applications currently blocked by the multi-session rule.</summary>
    public int MultiSessionAppCount
        => _apps.Values.Count(a => a.VolumeAvailability == VolumeControlAvailability.MultipleSessions);

    /// <summary>Applications a mixer panel may currently draw as a channel.</summary>
    public int EligibleAppCount => _apps.Values.Count(a => a.MixerEligible);

    /// <summary>Known identities deliberately kept out of the mixer right now.</summary>
    public int SuppressedAppCount => _apps.Count - EligibleAppCount;

    public void Start() => _discovery.Start();

    private void OnSessionsChanged(IReadOnlyList<AudioSessionSnapshot> sessions) => Sync(sessions);

    /// <summary>
    /// Re-examines mixer display eligibility on the existing reconcile tick.
    /// </summary>
    /// <remarks>
    /// This is the one part of the model that ages without anything else
    /// changing: an application can stop producing sound while its session set
    /// stays identical, so <see cref="Sync"/> may not run for a long time. The
    /// re-examination touches no audio API — it only compares timestamps that
    /// are already in memory — and it notifies the UI only when the answer
    /// actually changed.
    /// </remarks>
    private void OnReconcilePassed()
    {
        var now = DateTime.Now;
        var changed = false;

        foreach (var app in _apps.Values)
        {
            if (UpdateEligibility(app, now))
            {
                changed = true;
            }
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Targeted volume/mute update for a single session. No re-enumeration and
    /// no re-grouping: only the owning application's control values change.
    /// </summary>
    private void OnSessionVolumeChanged(string instanceId, float volume, bool mute)
    {
        var changed = false;

        foreach (var app in _apps.Values)
        {
            if (!string.Equals(app.PrimarySessionInstanceId, instanceId, StringComparison.Ordinal))
            {
                continue;
            }

            var sessions = app.Sessions;
            for (var i = 0; i < sessions.Count; i++)
            {
                if (string.Equals(sessions[i].InstanceId, instanceId, StringComparison.Ordinal))
                {
                    sessions[i] = sessions[i].WithVolume(volume, mute);
                    break;
                }
            }

            if (Math.Abs(app.Volume - volume) > 0.0005f)
            {
                app.Volume = volume;
                changed = true;
            }

            if (app.Mute != mute)
            {
                app.Mute = mute;
                changed = true;
            }
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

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
            // WEN's own output is the mix, not an application in it. Listing it would let the user
            // put a chain on the host's own signal — and, because a chain means "carry this app",
            // would make WEN capture itself: its render is the very thing being captured, so the
            // audio thread would wait on itself, and the pin would turn the endpoint's own session
            // down to the capture level. Neither is a state the product should be able to reach, so
            // the filter is here, where applications are identified, rather than in the mixer.
            if (session.ProcessId == (uint)Environment.ProcessId)
            {
                continue;
            }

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

            // "Heard" means an Active session was observed. This timestamp is the
            // only input the eligibility window needs; it is never persisted and
            // never part of the identity.
            if (state == AppState.Playing)
            {
                app.LastActiveUtc = now;
            }

            if (ApplyControl(app, list))
            {
                changed = true;
            }

            if (UpdateEligibility(app, now))
            {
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

            if (ApplyControl(app, app.Sessions))
            {
                changed = true;
            }

            if (UpdateEligibility(app, now))
            {
                changed = true;
            }
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Applies <see cref="MixerDisplayWindow"/>. Returns true when the answer
    /// changed, so the UI is told — including when the only thing that changed
    /// was the passage of time.
    /// </summary>
    private static bool UpdateEligibility(MutableApp app, DateTime now)
    {
        var eligible = app.State switch
        {
            AppState.Playing => true,
            AppState.Inactive => app.LastActiveUtc is { } last && now - last <= MixerDisplayWindow,
            _ => false,
        };

        if (app.MixerEligible == eligible)
        {
            return false;
        }

        app.MixerEligible = eligible;
        return true;
    }

    /// <summary>
    /// The M3 control rule: EXACTLY ONE live session is controllable.
    /// Anything else is reported as unavailable — never aggregated, never guessed.
    /// </summary>
    private static bool ApplyControl(MutableApp app, List<AudioSessionSnapshot> sessions)
    {
        string? primaryInstanceId = null;
        var volume = 1f;
        var mute = false;
        var availability = VolumeControlAvailability.NoLiveSession;

        if (sessions.Count == 1)
        {
            var only = sessions[0];
            if (only.VolumeAvailable)
            {
                availability = VolumeControlAvailability.Available;
                primaryInstanceId = only.InstanceId;
                volume = only.Volume;
                mute = only.Mute;
            }
            else
            {
                availability = VolumeControlAvailability.SessionHasNoVolume;
            }
        }
        else if (sessions.Count > 1)
        {
            availability = VolumeControlAvailability.MultipleSessions;
        }

        var changed = app.VolumeAvailability != availability
                      || !string.Equals(app.PrimarySessionInstanceId, primaryInstanceId, StringComparison.Ordinal)
                      || Math.Abs(app.Volume - volume) > 0.0005f
                      || app.Mute != mute;

        app.VolumeAvailability = availability;
        app.PrimarySessionInstanceId = primaryInstanceId;
        app.Volume = volume;
        app.Mute = mute;

        return changed;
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
                app.LastSeen,
                app.VolumeAvailability,
                app.PrimarySessionInstanceId,
                app.Volume,
                app.Mute,
                app.MixerEligible))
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
        _discovery.SessionVolumeChanged -= OnSessionVolumeChanged;
        _discovery.ReconcilePassed -= OnReconcilePassed;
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

            // An identity discovered mid-sound or mid-session gets the benefit of
            // the doubt for one display window, so a panel opened right after
            // launch is not empty. If it is never heard, it drops out on its own.
            LastActiveUtc = firstSeen;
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

        // M4 mixer display eligibility
        public DateTime? LastActiveUtc { get; set; }
        public bool MixerEligible { get; set; }

        // M3 control projection
        public VolumeControlAvailability VolumeAvailability { get; set; } = VolumeControlAvailability.NoLiveSession;
        public string? PrimarySessionInstanceId { get; set; }
        public float Volume { get; set; } = 1f;
        public bool Mute { get; set; }
    }
}
