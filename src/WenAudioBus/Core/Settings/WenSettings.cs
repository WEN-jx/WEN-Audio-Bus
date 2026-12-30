using System.Text.Json.Serialization;
using WenAudioBus.Core.Localization;
using WenAudioBus.Core.Theming;

namespace WenAudioBus.Core.Settings;

/// <summary>Which window the user was last working in.</summary>
internal enum UiMode
{
    Compact,
    Full,
}

/// <summary>How the settings file came back on this run.</summary>
internal enum SettingsLoadState
{
    /// <summary>No file yet: defaults are in use and a fresh file will be written.</summary>
    Created,

    /// <summary>Loaded and accepted.</summary>
    Loaded,

    /// <summary>The primary file was unusable and the backup was used instead.</summary>
    RecoveredFromBackup,

    /// <summary>Neither file was usable: defaults are in use.</summary>
    Invalid,

    /// <summary>The file is from a newer WEN. It is left untouched and never overwritten.</summary>
    NewerVersion,
}

/// <summary>
/// The persisted settings snapshot.
/// </summary>
/// <remarks>
/// <para>
/// Deliberately a plain data object: it holds what survives a restart and
/// nothing else. No process ids, no audio session ids, no COM objects, no
/// device handles, no engine state — none of those mean anything in the next
/// process, and persisting them would make the file actively misleading.
/// </para>
/// <para>
/// Application identity is the M2 stable key (executable identity, see
/// <c>AudioAppRegistry.BuildKey</c>). The stored name is for human readers of
/// the file only; it is never used to match anything.
/// </para>
/// </remarks>
internal sealed class WenSettings
{
    /// <summary>Format version of the file itself.</summary>
    /// <remarks>
    /// <para>
    /// Version 2 adds <see cref="Chains"/>. A version 1 file has no such field, so reading one
    /// leaves the list empty and every application setting exactly as it was — the migration is
    /// therefore a re-save, not a transformation. That is deliberate: a migration that rewrites
    /// existing values is a migration that can lose them.
    /// </para>
    /// <para>
    /// The number only ever moves forward. A file from a newer version is never guessed at and
    /// never overwritten (see <see cref="CanSave"/>).
    /// </para>
    /// </remarks>
    public const int CurrentVersion = 2;

    /// <summary>Width the source list starts at, before the user has dragged it.</summary>
    public const double DefaultPaneWidth = 190;

    /// <summary>Narrower than this and the names are unreadable, so the drag stops here.</summary>
    public const double MinPaneWidth = 110;

    /// <summary>
    /// Wider than this and the plugins are the ones with no room, which is the panel's whole point.
    /// </summary>
    public const double MaxPaneWidth = 520;

    /// <summary>
    /// Which language the product speaks, as chosen or not chosen by the user.
    /// </summary>
    /// <remarks>
    /// Follow-the-system is the default and is stored as its own value, so "never asked" and
    /// "asked for Chinese" stay different answers in the file.
    /// </remarks>
    public AppLanguage Language { get; set; } = AppLanguage.FollowSystem;

    /// <summary>
    /// Which palette the product draws with, as chosen or not chosen by the user.
    /// </summary>
    /// <remarks>
    /// Stored next to the language and for the same reason: "never asked" is its own answer, and a
    /// user who has said nothing should follow Windows rather than be pinned to what the product
    /// happened to look like the first time it ran.
    /// </remarks>
    public AppTheme Theme { get; set; } = AppTheme.FollowSystem;

    /// <summary>Upper bound on stored applications, purely to keep the file sane.</summary>
    /// <remarks>
    /// Nothing is ever pruned automatically — an application that has not been
    /// seen for months keeps its setting, exactly like its identity is kept in
    /// the model. This is a guard against a pathological file, not an eviction
    /// policy.
    /// </remarks>
    public const int MaxStoredApps = 2000;

    public int Version { get; set; } = CurrentVersion;

    /// <summary>Whether WEN registers itself to start when the user signs in.</summary>
    public bool StartupEnabled { get; set; } = true;

    /// <summary>Last window the user worked in. Recorded, never auto-opened.</summary>
    public UiMode LastUiMode { get; set; } = UiMode.Compact;

    /// <summary>Last full-mixer rectangle, in physical pixels. Null until it has been used.</summary>
    public WindowGeometry? FullWindow { get; set; }

    /// <summary>Last desktop-frame rectangle, in physical pixels. Null until it has been moved.</summary>
    public WindowGeometry? CompactFrame { get; set; }

    /// <summary>
    /// Whether the desktop frame is up.
    /// </summary>
    /// <remarks>
    /// Opt-in: the frame is furniture on somebody's desktop, and nothing in the product may put
    /// furniture there without being asked. Once asked, the answer is remembered - that is the
    /// whole reason it exists, so that opening the mixer does not mean finding the tray first.
    /// </remarks>
    public bool CompactFrameEnabled { get; set; }

    /// <summary>
    /// How solid the desktop frame's backing plane is, 0.2 to 1.
    /// </summary>
    /// <remarks>
    /// The frame sits over somebody's wallpaper all day, so how much of it shows through is the
    /// user's call and not a constant in the theme. One is allowed: a frame that paints a solid
    /// rectangle is still a frame, just an opaque one, and refusing it would be a preference the
    /// product has decided for the person who has to look at it.
    /// </remarks>
    public double CompactFrameOpacity { get; set; } = DefaultCompactFrameOpacity;

    /// <summary>The opacity a frame gets before anyone has moved the slider.</summary>
    public const double DefaultCompactFrameOpacity = 0.88;

    /// <summary>
    /// The least solid the frame may get and still be findable.
    /// </summary>
    /// <remarks>
    /// Not zero: a fully transparent widget is a widget the user has lost, with no surface left to
    /// grab, right-click or move. Twenty percent is faint enough to read the wallpaper through and
    /// still enough to see where the frame is.
    /// </remarks>
    public const double MinCompactFrameOpacity = 0.2;

    /// <summary>When the file was last written, for diagnostics.</summary>
    public DateTime? SavedUtc { get; set; }

    public List<AppSetting> Apps { get; set; } = [];

    /// <summary>
    /// Whether plugin chains and their parameters stay saved automatically across restarts and
    /// Windows reboots until the user manually removes them or turns this switch off.
    /// </summary>
    public bool AutoPersistPlugins { get; set; } = true;

    /// <summary>The plugin chains, one per track, with their presets.</summary>
    /// <remarks>
    /// Absent from a version 1 file, which is why the version had to move: a V1 reader would ignore
    /// this list, and a V1 writer would drop it. Both are worse than refusing to write, so the
    /// version number is what stops either from happening.
    /// </remarks>
    public List<PluginChainSnapshot> Chains { get; set; } = [];

    /// <summary>
    /// The sidecar file holding the presets, or null when they are carried inline.
    /// </summary>
    /// <remarks>
    /// A file name rather than a path, so the settings file stays relocatable and a user who moves
    /// the data directory does not end up pointing at the old one.
    /// </remarks>
    public string? StateBlob { get; set; }

    /// <summary>The output compressor's mode and settings.</summary>
    public OutputSnapshot Output { get; set; } = new();

    /// <summary>
    /// Sessions WEN lowered to carry an application's audio and has not put back yet.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the crash record. While WEN carries an application, that application's Windows
    /// session volume is held near zero, so the untouched original cannot be heard alongside the
    /// processed copy. If the process is killed hard, nothing gets a chance to undo that write and
    /// the application would stay silent — so the originals are written here before the level is
    /// changed, and restored on the next start.
    /// </para>
    /// <para>
    /// Empty in normal operation: a clean stop restores the sessions and clears the list. It only
    /// holds anything after an unclean end, and only for the applications that were being carried.
    /// </para>
    /// </remarks>
    public List<PinnedSession> PinnedSessions { get; set; } = [];

    /// <summary>
    /// Whether opening a plugin's editor replaces the one already on screen, instead of leaving it
    /// open beside the new one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Remembered, because it is a working habit.</b> Someone mixing one channel at a time wants
    /// one editor at a time and would otherwise turn the same switch off on every launch; someone
    /// comparing two resonances wants both. Neither is a bug in the other's answer, so the answer
    /// is kept rather than chosen for them.
    /// </para>
    /// <para>
    /// <b>Why the default is "replace".</b> The panel already behaves that way, and it is what every
    /// console does: pressing a different channel's insert shows that channel. The default only has
    /// to preserve what a returning user already expects.
    /// </para>
    /// </remarks>
    public bool SingleEditorTarget { get; set; } = true;

    /// <summary>
    /// Whether the one-time repair of faders written by an older build as a compensation ratio has
    /// run.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>What it repairs.</b> An older build wrote the application's own Windows level into the
    /// saved fader instead of leaving it in the audio path: carrying an application whose session
    /// sat at 92% left a chain fader of 1/0.92 = 1.085, whose only meaning was "multiply back what
    /// the session removed". The current build keeps that number inside the engine and never
    /// authors it, so a fader in that shape can only be a leftover.
    /// </para>
    /// <para>
    /// <b>Why it has to be repaired rather than ignored.</b> A fader past unity is one of the
    /// product's three reasons to carry an application. A leftover ratio therefore claims the
    /// application on every launch: WEN lowers its Windows volume to −80 dB to keep the original
    /// from being heard twice, and the user opens the Windows volume mixer and finds a slider at
    /// the bottom for an application they never asked WEN to touch. The number is not a mixing
    /// decision — it is arithmetic from a build that no longer exists — so it goes back to unity
    /// once, and this flag is what makes it once.
    /// </para>
    /// </remarks>
    public bool CompensationGainsRepaired { get; set; }

    /// <summary>
    /// The playback device the user was last on, or null to follow whatever Windows says.
    /// </summary>
    /// <remarks>
    /// A memory and not a command. WEN plays on the default endpoint and never moves an application
    /// to another device — that needs a private Windows interface, which this project does not use —
    /// so what is recorded here is what the user chose, and it is shown so that a machine which came
    /// back from a dock on the wrong output says so instead of silently playing somewhere else.
    /// </remarks>
    public string? PreferredOutputDeviceId { get; set; }

    /// <summary>
    /// How wide the source list in the plugin rack is, in pixels.
    /// </summary>
    /// <remarks>
    /// A number the user produces by dragging, and the only reason to keep it is that a panel which
    /// has to be re-adjusted every time it is opened was never really adjustable. It is appearance
    /// and nothing else — no part of the audio path reads it.
    /// </remarks>
    public double RackSourceListWidth { get; set; } = DefaultPaneWidth;

    // ---- Runtime-only, never serialised ----

    /// <summary>How this instance was obtained. Diagnostics only.</summary>
    [JsonIgnore]
    public SettingsLoadState LoadState { get; set; } = SettingsLoadState.Created;

    /// <summary>One-line reason when the file could not be used as-is.</summary>
    [JsonIgnore]
    public string? LoadNote { get; set; }

    /// <summary>True when writing the file back is allowed (false for a newer-version file).</summary>
    [JsonIgnore]
    public bool CanSave { get; set; } = true;

    /// <summary>The version the file actually declared, before it was migrated in memory.</summary>
    [JsonIgnore]
    public int LoadedVersion { get; set; } = CurrentVersion;

    /// <summary>
    /// The presets read from the sidecar, indexed by <see cref="PluginSlotSnapshot.StateIndex"/>.
    /// </summary>
    /// <remarks>
    /// Held as bytes rather than as base64 so the apply path never re-decodes: a snapshot with a
    /// dozen megabyte-sized presets would otherwise pay for the decoding twice.
    /// </remarks>
    [JsonIgnore]
    public IReadOnlyList<byte[]?> LoadedStateBlob { get; set; } = [];

    /// <summary>True when any chain carries a plugin at all.</summary>
    [JsonIgnore]
    public bool HasChains => Chains.Count > 0;

    /// <summary>
    /// A device id is Windows' and can be long; it is trimmed and a blank one becomes "no
    /// preference" rather than a preference for a device with no name.
    /// </summary>
    public static string? SanitizeDeviceId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var trimmed = id.Trim();
        return trimmed.Length > 256 ? trimmed[..256] : trimmed;
    }

    /// <summary>
    /// Clamps a dragged pane width, and falls back to the default when the file carried a number
    /// that is not one at all.
    /// </summary>
    /// <remarks>
    /// A non-finite width coming off disk is treated as "never dragged" rather than as zero: a pane
    /// collapsed to nothing would look like the panel losing half of itself, and there is no way
    /// back from that by dragging something that is no longer there.
    /// </remarks>
    public static double ClampPaneWidth(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return DefaultPaneWidth;
        }

        return value < MinPaneWidth ? MinPaneWidth : value > MaxPaneWidth ? MaxPaneWidth : value;
    }

    public AppSetting? Find(string key)
    {
        foreach (var entry in Apps)
        {
            if (string.Equals(entry.Key, key, StringComparison.Ordinal))
            {
                return entry;
            }
        }

        return null;
    }

    /// <summary>
    /// Drops anything the file should never have carried and clamps what is out
    /// of range. A single bad entry must not cost the whole file.
    /// </summary>
    public void Sanitize()
    {

        // A language read from a file is a number nobody typed, and an undefined value would send
        // every lookup down the "not Chinese" branch by accident.
        if (!Enum.IsDefined(Language))
        {
            Language = AppLanguage.FollowSystem;
        }

        // Same for the theme: a value outside the three that exist would leave the product with no
        // palette at all, which is worse than the one it was designed around.
        if (!Enum.IsDefined(Theme))
        {
            Theme = AppTheme.FollowSystem;
        }

        PreferredOutputDeviceId = SanitizeDeviceId(PreferredOutputDeviceId);
        RackSourceListWidth = ClampPaneWidth(RackSourceListWidth);

        if (!Enum.IsDefined(LastUiMode))
        {
            LastUiMode = UiMode.Compact;
        }

        FullWindow = WindowGeometry.Sanitized(FullWindow);

        // The chains are sanitised before the early return below, so an unusable application list
        // cannot also cost the plugin snapshot.
        Chains = PluginSnapshotSanitizer.Sanitize(Chains);
        Output = OutputSnapshot.Sanitized(Output);

        // A crash record is only useful if it names a session and a level that can be written back.
        // Anything else is dropped rather than written to Core Audio on the next start.
        if (PinnedSessions is null)
        {
            PinnedSessions = [];
        }
        else
        {
            var pinned = new List<PinnedSession>(PinnedSessions.Count);
            var seenSessions = new HashSet<string>(StringComparer.Ordinal);

            foreach (var entry in PinnedSessions)
            {
                var id = entry?.InstanceId?.Trim();
                if (entry is null || string.IsNullOrEmpty(id) || !seenSessions.Add(id))
                {
                    continue;
                }

                entry.InstanceId = id;
                entry.Volume = ClampVolume(entry.Volume);
                pinned.Add(entry);

                if (pinned.Count >= 256)
                {
                    break;
                }
            }

            PinnedSessions = pinned;
        }

        if (StateBlob is { Length: > 0 } blob
            && !string.Equals(blob, PluginSnapshotCaps.StateBlobFileName, StringComparison.Ordinal))
        {
            // A file name the product does not write is not a reference worth following.
            StateBlob = null;
        }

        if (Apps is null)
        {
            Apps = [];
            return;
        }

        var kept = new List<AppSetting>(Apps.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var entry in Apps)
        {
            if (entry is null)
            {
                continue;
            }

            var key = entry.Key?.Trim();
            if (string.IsNullOrEmpty(key) || !seen.Add(key))
            {
                continue;
            }

            entry.Key = key;
            entry.Volume = ClampVolume(entry.Volume);

            // A name is only ever displayed, so anything odd is simply dropped.
            if (string.IsNullOrWhiteSpace(entry.Name))
            {
                entry.Name = null;
            }
            else if (entry.Name.Length > 128)
            {
                entry.Name = entry.Name[..128];
            }

            kept.Add(entry);

            if (kept.Count >= MaxStoredApps)
            {
                break;
            }
        }

        Apps = kept;
    }

    /// <summary>Clamps to [0, 1]; a non-finite value becomes the neutral 1.0.</summary>
    /// <remarks>
    /// Note the difference from <c>SessionVolumeControl.Sanitize</c>, which maps a
    /// non-finite value to 0 because it is about to write to Windows. Here the
    /// value came off disk, and a file we cannot trust should not be allowed to
    /// silence an application — so an unreadable number falls back to full volume.
    /// </remarks>
    public static float ClampVolume(float value)
    {
        if (float.IsNaN(value) || float.IsInfinity(value))
        {
            return 1f;
        }

        return value < 0f ? 0f : value > 1f ? 1f : value;
    }
}

/// <summary>Saved volume / mute for one application identity.</summary>
internal sealed class AppSetting
{
    /// <summary>M2 stable application key (executable identity).</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Last known display name. For humans reading the file; not identity.</summary>
    public string? Name { get; set; }

    /// <summary>Session volume in [0, 1].</summary>
    public float Volume { get; set; } = 1f;

    public bool Mute { get; set; }
}

/// <summary>One session WEN lowered and still owes a restore.</summary>
internal sealed class PinnedSession
{
    /// <summary>The session this record belongs to, as Windows names it right now.</summary>
    public string InstanceId { get; set; } = string.Empty;

    /// <summary>The volume the session had before WEN lowered it, in [0, 1].</summary>
    public float Volume { get; set; } = 1f;

    /// <summary>The mute state the session had before WEN unmuted it.</summary>
    public bool Mute { get; set; }
}

/// <summary>A window rectangle in physical pixels.</summary>
internal sealed class WindowGeometry
{
    public int X { get; set; }

    public int Y { get; set; }

    public int Width { get; set; }

    public int Height { get; set; }

    /// <summary>Smallest rectangle worth restoring; anything below is discarded.</summary>
    private const int MinSize = 200;

    /// <summary>Largest rectangle worth restoring, so a corrupt file cannot ask for a 40000px window.</summary>
    private const int MaxSize = 20000;

    public static WindowGeometry? Sanitized(WindowGeometry? geometry)
    {
        if (geometry is null)
        {
            return null;
        }

        if (geometry.Width < MinSize || geometry.Height < MinSize
            || geometry.Width > MaxSize || geometry.Height > MaxSize)
        {
            return null;
        }

        if (Math.Abs(geometry.X) > MaxSize || Math.Abs(geometry.Y) > MaxSize)
        {
            return null;
        }

        return geometry;
    }
}
