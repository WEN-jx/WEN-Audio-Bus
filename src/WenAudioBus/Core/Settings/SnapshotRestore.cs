using WenAudioBus.Core.Apps;

namespace WenAudioBus.Core.Settings;

/// <summary>
/// Puts saved volume and mute back onto an application's audio session when it
/// appears.
/// </summary>
/// <remarks>
/// <para>
/// This is the whole "设好，就不用管了" mechanism, and it is deliberately tiny.
/// It watches the application model, and the moment an application has exactly
/// one controllable session, it writes that application's saved volume and mute
/// once — and then never touches that session again for the rest of the run.
/// </para>
/// <para>
/// "Once" is what keeps WEN from fighting the user. After the first write the
/// session is remembered, so a manual change in WEN or in the Windows volume
/// mixer is the last word; WEN never re-asserts the snapshot behind the user's
/// back. There is no timer here, no polling, and no periodic re-application.
/// </para>
/// <para>
/// Applications with more than one live session are skipped entirely: which
/// session would represent the application is an open product question (see the
/// M3 report), and guessing would be worse than doing nothing. Their saved
/// settings are left untouched, and the other applications restore normally.
/// </para>
/// <para>
/// An application that is not running is simply not seen. Its saved settings
/// are never removed for being absent, so starting it later still restores.
/// </para>
/// </remarks>
internal sealed class SnapshotRestore
{
    private readonly AudioAppRegistry _registry;
    private readonly SettingsStore _store;
    private readonly Func<string, float, bool> _setVolume;
    private readonly Func<string, bool, bool> _setMute;

    /// <summary>Session instances already restored in this run.</summary>
    /// <remarks>
    /// Keyed by session instance id rather than by application, so an
    /// application that is closed and reopened gets its setting back — that is a
    /// genuinely new session starting from the Windows default — while the
    /// session the user is currently adjusting is never written to again.
    /// </remarks>
    private readonly HashSet<string> _restoredSessions = new(StringComparer.Ordinal);

    public SnapshotRestore(
        AudioAppRegistry registry,
        SettingsStore store,
        Func<string, float, bool> setVolume,
        Func<string, bool, bool> setMute)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _setVolume = setVolume ?? throw new ArgumentNullException(nameof(setVolume));
        _setMute = setMute ?? throw new ArgumentNullException(nameof(setMute));
    }

    // ---- Diagnostics (surfaced in the full mixer; also used by the stage report) ----

    /// <summary>Sessions whose saved volume/mute was written back.</summary>
    public int RestoredSessionCount { get; private set; }

    /// <summary>Sessions the model offered that could not be written to.</summary>
    public int RestoreFailureCount { get; private set; }

    /// <summary>Applications currently skipped because they have several sessions.</summary>
    public int MultiSessionSkipCount { get; private set; }

    /// <summary>Applications with a saved setting whose session has not appeared yet.</summary>
    public int WaitingCount { get; private set; }

    /// <summary>Current value of every application the model can control.</summary>
    public void OnModelChanged()
    {
        var waiting = 0;
        var multiSession = 0;

        foreach (var app in _registry.Snapshot())
        {
            if (app.VolumeAvailability == VolumeControlAvailability.MultipleSessions)
            {
                multiSession++;
                continue;
            }

            // No single controllable session: nothing to restore, and nothing
            // trustworthy to record either — the row's volume is a placeholder,
            // not a reading. Writing it to the settings file would invent data.
            if (!app.VolumeAvailable)
            {
                if (_store.Settings.Find(app.Key) is not null)
                {
                    waiting++;
                }

                continue;
            }

            var instanceId = app.PrimarySessionInstanceId;
            if (string.IsNullOrEmpty(instanceId))
            {
                continue;
            }

            var saved = _store.Settings.Find(app.Key);

            if (saved is not null && !_restoredSessions.Contains(instanceId))
            {
                if (Apply(instanceId, app.Volume, app.Mute, saved))
                {
                    _restoredSessions.Add(instanceId);
                    RestoredSessionCount++;
                }
                else
                {
                    RestoreFailureCount++;
                }

                // Deliberately not recorded on this pass: the value the model is
                // showing is the one we are replacing, and persisting it would
                // overwrite the very setting being restored.
                continue;
            }

            // From here on the model's value is the truth: it is either what the
            // user set or what WEN restored above, so it is what gets persisted.
            _store.NoteApp(app.Key, app.DisplayName, app.Volume, app.Mute);
        }

        MultiSessionSkipCount = multiSession;
        WaitingCount = waiting;
    }

    /// <summary>Writes the saved values, skipping writes that would change nothing.</summary>
    private bool Apply(string instanceId, float currentVolume, bool currentMute, AppSetting saved)
    {
        var ok = true;

        if (Math.Abs(currentVolume - saved.Volume) >= 0.0005f)
        {
            ok &= _setVolume(instanceId, saved.Volume);
        }

        if (currentMute != saved.Mute)
        {
            ok &= _setMute(instanceId, saved.Mute);
        }

        return ok;
    }
}
