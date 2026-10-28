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
/// Why an application's volume is or is not controllable.
/// </summary>
internal enum VolumeControlAvailability
{
    /// <summary>One live session, and it exposes ISimpleAudioVolume.</summary>
    Available,

    /// <summary>The application has no live session right now.</summary>
    NoLiveSession,

    /// <summary>
    /// The application has more than one live session.
    /// </summary>
    /// <remarks>
    /// M3 refused to control these at all, because it had no rule for which session
    /// an application's fader should mean. V3-1 answers that: the application track
    /// writes every one of its sessions, and each session is also exposed as its own
    /// row so it can be set independently. Multi-session is therefore a presentation
    /// fact, not a refusal — see <see cref="AudioAppSnapshot.SessionRows"/>.
    /// </remarks>
    /// </summary>
    MultipleSessions,

    /// <summary>One live session, but it does not expose volume control.</summary>
    SessionHasNoVolume,
}

/// <summary>One Windows session underneath an application track, as the UI draws it.</summary>
/// <remarks>
/// This is V3-1's answer to multi-session: an application is one track, and each of its
/// sessions is a row under it. A row carries its own volume and mute, and is written
/// independently of its siblings — measured on this machine, Windows keeps them apart.
/// A row that cannot be written still appears, with <see cref="UnavailableReason"/>
/// saying why, so one silent session cannot hide the rest.
/// </remarks>
internal sealed record AudioSessionRow(
    string InstanceId,
    uint ProcessId,
    AudioSessionStateKind State,
    float Volume,
    bool Mute,
    bool VolumeAvailable,
    string? DeviceId,
    string? UnavailableReason)
{
    public bool IsLive => State != AudioSessionStateKind.Expired;

    /// <summary>True when a write to this row can actually reach Windows.</summary>
    public bool IsControllable => IsLive && VolumeAvailable;

    /// <summary>How the row names itself to the user: the process, then the session tail.</summary>
    public string Label => ProcessId == 0
        ? "系统声音"
        : $"#{ProcessId}";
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
    bool IsMixerEligible,
    IReadOnlyList<AudioSessionRow> SessionRows)
{
    /// <summary>
    /// True when at least one of this application's sessions can be written.
    /// Multi-session counts: the track writes all of them at once.
    /// </summary>
    public bool VolumeAvailable => VolumeAvailability == VolumeControlAvailability.Available
        || VolumeAvailability == VolumeControlAvailability.MultipleSessions;

    public bool IsMultiSession => VolumeAvailability == VolumeControlAvailability.MultipleSessions;

    /// <summary>The sessions that can actually be written right now.</summary>
    public int ControllableSessionCount => SessionRows.Count(row => row.IsControllable);

    /// <summary>
    /// True when the track's sessions disagree, so the single fader position is an
    /// honest reading of none of them. The UI says so instead of inventing one.
    /// </summary>
    public bool SessionsDisagree
    {
        get
        {
            var rows = SessionRows.Where(row => row.IsControllable).ToList();
            if (rows.Count < 2)
            {
                return false;
            }

            return rows.Any(row => Math.Abs(row.Volume - rows[0].Volume) > 0.0005f)
                   || rows.Any(row => row.Mute != rows[0].Mute);
        }
    }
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

    /// <summary>Applications that currently have more than one session. Controllable, as a set.</summary>
    public int MultiSessionAppCount
        => _apps.Values.Count(a => a.VolumeAvailability == VolumeControlAvailability.MultipleSessions);

    /// <summary>Applications a mixer panel may currently draw as a channel.</summary>
    public int EligibleAppCount => _apps.Values.Count(a => a.MixerEligible);

    /// <summary>Known identities deliberately kept out of the mixer right now.</summary>
    public int SuppressedAppCount => _apps.Count - EligibleAppCount;

    public void Start() => _discovery.Start();

    /// <summary>Writes one session's volume. The session, not the application, is the target.</summary>
    public bool TrySetSessionVolume(string instanceId, float level)
        => _discovery.TrySetSessionVolume(instanceId, level);

    /// <summary>Writes one session's mute state.</summary>
    public bool TrySetSessionMute(string instanceId, bool mute)
        => _discovery.TrySetSessionMute(instanceId, mute);

    /// <summary>The rows under one application track, or empty when the identity is unknown.</summary>
    public IReadOnlyList<AudioSessionRow> RowsOf(string appKey)
        => _apps.TryGetValue(appKey, out var app) ? app.Rows : [];

    /// <summary>
    /// Writes a volume to every writable session of one application.
    /// </summary>
    /// <remarks>
    /// This is what the application track's fader means in V3-1: the track is not one
    /// session standing in for the rest, it is the whole set. The count returned is
    /// the number of writes that reached Windows, so a caller can tell "written" from
    /// "attempted" without guessing.
    /// </remarks>
    public int SetAppVolume(string appKey, float level)
    {
        if (!_apps.TryGetValue(appKey, out var app))
        {
            return 0;
        }

        var written = 0;
        foreach (var row in app.Rows)
        {
            if (row.IsControllable && _discovery.TrySetSessionVolume(row.InstanceId, level))
            {
                written++;
            }
        }

        return written;
    }

    /// <summary>Writes a mute state to every writable session of one application.</summary>
    public int SetAppMute(string appKey, bool mute)
    {
        if (!_apps.TryGetValue(appKey, out var app))
        {
            return 0;
        }

        var written = 0;
        foreach (var row in app.Rows)
        {
            if (row.IsControllable && _discovery.TrySetSessionMute(row.InstanceId, mute))
            {
                written++;
            }
        }

        return written;
    }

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
            var sessions = app.Sessions;
            var touched = false;

            for (var i = 0; i < sessions.Count; i++)
            {
                if (string.Equals(sessions[i].InstanceId, instanceId, StringComparison.Ordinal))
                {
                    sessions[i] = sessions[i].WithVolume(volume, mute);
                    touched = true;
                    break;
                }
            }

            if (!touched)
            {
                continue;
            }

            // The row carries its own reading, so the sub-row the user just moved
            // follows the echo instead of waiting for the next full sync.
            var rows = app.Rows;
            for (var i = 0; i < rows.Count; i++)
            {
                if (string.Equals(rows[i].InstanceId, instanceId, StringComparison.Ordinal))
                {
                    app.Rows = rows.Select((row, index) => index == i
                        ? row with { Volume = volume, Mute = mute }
                        : row).ToList();
                    changed = true;
                    break;
                }
            }

            // The track's own value is the one that can be written back, so it
            // tracks a single-session app exactly, and a multi-session app only
            // while its sessions still agree.
            if (app.Rows.Count(static row => row.IsControllable) <= 1
                || string.Equals(app.PrimarySessionInstanceId, instanceId, StringComparison.Ordinal))
            {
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
    /// The V3-1 control rule: every live session is exposed as its own row, and an
    /// application with several of them is controlled by writing all of them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// M3's rule was "exactly one live session or nothing", which left any application
    /// with two sessions — and System Sounds on a machine with more than one output —
    /// permanently uncontrollable. Nothing about Windows forces that: measured
    /// directly, one session's volume and another's mute are independent and both
    /// survive a round trip. The limit was the rule, so the rule changed.
    /// </para>
    /// <para>
    /// What is still never done is guessing. When the sessions disagree there is no
    /// single honest number, so the track shows the first one and
    /// <see cref="AudioAppSnapshot.SessionsDisagree"/> tells the UI to say so; the
    /// track's fader then writes every session, which makes them agree.
    /// </para>
    /// </remarks>
    private static bool ApplyControl(MutableApp app, List<AudioSessionSnapshot> sessions)
    {
        var rows = sessions
            .Select(ToRow)
            .OrderBy(row => row.IsLive ? 0 : 1)
            .ThenBy(row => row.ProcessId)
            .ThenBy(row => row.InstanceId, StringComparer.Ordinal)
            .ToList();

        var live = rows.Where(row => row.IsLive).ToList();
        var writable = live.Where(row => row.VolumeAvailable).ToList();

        string? primaryInstanceId = null;
        var volume = 1f;
        var mute = false;
        VolumeControlAvailability availability;

        if (live.Count == 0)
        {
            availability = VolumeControlAvailability.NoLiveSession;
        }
        else if (writable.Count == 0)
        {
            availability = VolumeControlAvailability.SessionHasNoVolume;
        }
        else if (live.Count == 1)
        {
            var only = live[0];
            availability = VolumeControlAvailability.Available;
            primaryInstanceId = only.InstanceId;
            volume = only.Volume;
            mute = only.Mute;
        }
        else
        {
            // Several sessions: every writable one is a row the user may set on its
            // own, and the track writes the whole set.
            availability = VolumeControlAvailability.MultipleSessions;
            primaryInstanceId = writable[0].InstanceId;
            volume = writable[0].Volume;
            mute = writable.All(row => row.Mute);
        }

        var rowsChanged = !RowsEqual(app.Rows, rows);
        app.Rows = rows;

        var changed = app.VolumeAvailability != availability
                      || !string.Equals(app.PrimarySessionInstanceId, primaryInstanceId, StringComparison.Ordinal)
                      || Math.Abs(app.Volume - volume) > 0.0005f
                      || app.Mute != mute
                      || rowsChanged;

        app.VolumeAvailability = availability;
        app.PrimarySessionInstanceId = primaryInstanceId;
        app.Volume = volume;
        app.Mute = mute;

        return changed;
    }

    /// <summary>Projects one discovered session into a row the UI can draw and write.</summary>
    private static AudioSessionRow ToRow(AudioSessionSnapshot session)
    {
        string? reason = session.State == AudioSessionStateKind.Expired
            ? "会话已结束"
            : session.VolumeAvailable
                ? null
                : "该会话未提供音量控制";

        return new AudioSessionRow(
            session.InstanceId,
            session.ProcessId,
            session.State,
            session.Volume,
            session.Mute,
            session.VolumeAvailable,
            session.DeviceId,
            reason);
    }

    /// <summary>
    /// Row-by-row comparison. The rows are rebuilt on every sync, and the UI is told
    /// only when one of them actually moved, so the panel is not rebuilt on a tick
    /// that changed nothing.
    /// </summary>
    private static bool RowsEqual(IReadOnlyList<AudioSessionRow> left, IReadOnlyList<AudioSessionRow> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            var a = left[i];
            var b = right[i];

            if (!string.Equals(a.InstanceId, b.InstanceId, StringComparison.Ordinal)
                || a.State != b.State
                || a.Mute != b.Mute
                || a.VolumeAvailable != b.VolumeAvailable
                || Math.Abs(a.Volume - b.Volume) > 0.0005f
                || !string.Equals(a.UnavailableReason, b.UnavailableReason, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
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
                app.MixerEligible,
                app.Rows))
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

        // V3-1: the sessions underneath this track, one row each.
        public IReadOnlyList<AudioSessionRow> Rows { get; set; } = [];
    }
}
