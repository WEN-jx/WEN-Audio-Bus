using System.Text.Json.Serialization;

namespace WenAudioBus.Core.Settings;

/// <summary>
/// The limits a named mixer snapshot is held to.
/// </summary>
/// <remarks>
/// A snapshot library is user data that grows one entry at a time, and every entry carries a whole
/// mixer. Left unbounded, a file written on every save would eventually be the slowest thing the
/// product does on exit, and it would take the user's library with it if it ever failed. These
/// numbers are the point at which the product says no rather than the point at which it breaks.
/// </remarks>
internal static class MixerSnapshotCaps
{
    /// <summary>The most snapshots the library holds.</summary>
    public const int MaxSnapshots = 64;

    /// <summary>The most applications one snapshot records.</summary>
    public const int MaxApps = 512;

    /// <summary>The most sessions one snapshot records.</summary>
    public const int MaxSessions = 1024;

    /// <summary>The longest a name or an icon can be, in characters.</summary>
    public const int MaxTextLength = 64;

    /// <summary>
    /// The icons a snapshot may carry, as code points in the Windows icon font.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A fixed set rather than free text, because the icon is drawn from a font: an arbitrary string
    /// is either an unreadable glyph or a missing-character box, and neither says anything about the
    /// snapshot it is meant to label.
    /// </para>
    /// <para>
    /// These are pictures of what the snapshots are for — a pair of headphones, a speaker, a
    /// microphone — rather than the geometric shapes the set started with. A triangle and a star
    /// need a legend; a headphone does not. Every code point here was rendered before it was chosen
    /// (the harness can draw the font's candidates), because a code point in the wrong font is an
    /// empty box.
    /// </para>
    /// </remarks>
    public static readonly string[] Icons =
    [
        "\uE7F6", // headphones
        "\uE767", // speaker
        "\uE720", // microphone
        "\uE95B", // headset
        "\uE7FC", // game pad
        "\uE8B2", // film
        "\uE717", // phone
        "\uE8D6", // music note
        "\uE7F4", // monitor
        "\uE93E", // broadcast
    ];

    /// <summary>
    /// The shapes the set used before it was pictures, kept so an old library still reads.
    /// </summary>
    public static readonly string[] LegacyIcons = ["◆", "●", "▲", "★", "■", "♪", "⚡", "⬢"];

    /// <summary>The font the icon code points are drawn from.</summary>
    public const string IconFont = "Segoe MDL2 Assets";

    /// <summary>What each icon means, in the order of <see cref="Icons"/>.</summary>
    private static readonly string[] IconNames =
        ["耳机", "音箱", "麦克风", "耳麦", "游戏", "电影", "通话", "音乐", "显示器", "广播"];

    /// <summary>The word for an icon, for a tooltip. Unknown icons read as the default one.</summary>
    public static string NameOf(string? icon)
    {
        int index = icon is null ? -1 : Array.IndexOf(Icons, icon);
        return index >= 0 ? IconNames[index] : IconNames[0];
    }

    /// <summary>The icon a snapshot gets when none was chosen or the saved one is unknown.</summary>
    public const string DefaultIcon = "\uE7F6";
}

/// <summary>
/// One named snapshot of the whole mixer.
/// </summary>
/// <remarks>
/// <para>
/// This is the second of the two layers the product has, and it is deliberately not the same thing
/// as the plugin chain the settings carry between runs. That one is a crash record: whatever the
/// mixer happened to be when the process ended. This one is a choice — the user named it, and
/// recalling it is expected to put the mixer back to that moment rather than to whatever came last.
/// </para>
/// <para>
/// What it holds is the control plane only: faders, mutes, output settings, and for every plugin
/// the <i>parameters it actually had</i>, not the name of a preset it once pointed at. Saving a
/// preset name is the cheaper thing to write and the wrong thing to restore: a preset edited after
/// the snapshot was taken would silently change what the snapshot means. Plugins are therefore
/// recorded as the same <see cref="PluginChainSnapshot"/> the settings use, payload included.
/// </para>
/// </remarks>
internal sealed class MixerSnapshot
{
    /// <summary>Stable identity, so renaming never breaks a recall.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>The name the user sees.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>One of <see cref="MixerSnapshotCaps.Icons"/>.</summary>
    public string Icon { get; set; } = MixerSnapshotCaps.DefaultIcon;

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    /// <summary>Every application the mixer knew, with the level and mute it had.</summary>
    public List<MixerAppSnapshot> Apps { get; set; } = [];

    /// <summary>
    /// Every session underneath those applications, recorded separately.
    /// </summary>
    /// <remarks>
    /// An application with two sessions has two rows and two levels. Recording only the application
    /// would make a recall flatten them back to one number, which is exactly what V3-1 exists to
    /// stop happening. A session id is only honoured while that session is still alive; the
    /// application-level value is what finds it again after a restart.
    /// </remarks>
    public List<MixerSessionSnapshot> Sessions { get; set; } = [];

    /// <summary>The plugin chains, in processing order, with each plugin's parameters inline.</summary>
    public List<PluginChainSnapshot> Chains { get; set; } = [];

    /// <summary>The output compressor as it was.</summary>
    public OutputSnapshot Output { get; set; } = new();

    /// <summary>The output device that was in use, or null when the mixer was following Windows.</summary>
    public string? PreferredOutputDeviceId { get; set; }

    public MixerSnapshot DeepCopy() => new()
    {
        Id = Id,
        Name = Name,
        Icon = Icon,
        CreatedUtc = CreatedUtc,
        UpdatedUtc = UpdatedUtc,
        Apps = Apps.Select(static a => a with { }).ToList(),
        Sessions = Sessions.Select(static s => s with { }).ToList(),
        Chains = CopyChains(Chains),
        Output = new OutputSnapshot
        {
            Mode = Output.Mode,
            ThresholdDb = Output.ThresholdDb,
            Ratio = Output.Ratio,
            AttackMs = Output.AttackMs,
            ReleaseMs = Output.ReleaseMs,
            MakeupDb = Output.MakeupDb,
        },
        PreferredOutputDeviceId = PreferredOutputDeviceId,
    };

    private static List<PluginChainSnapshot> CopyChains(List<PluginChainSnapshot> chains)
    {
        var copy = new List<PluginChainSnapshot>(chains.Count);

        foreach (var chain in chains)
        {
            copy.Add(new PluginChainSnapshot
            {
                TrackKey = chain.TrackKey,
                Name = chain.Name,
                Gain = chain.Gain,
                Balance = chain.Balance,
                Solo = chain.Solo,
                OutputBus = chain.OutputBus,
                Plugins = chain.Plugins.Select(static slot => new PluginSlotSnapshot
                {
                    InstanceKey = slot.InstanceKey,
                    BinaryPath = slot.BinaryPath,
                    ClassId = slot.ClassId,
                    DisplayName = slot.DisplayName,
                    IsEnabled = slot.IsEnabled,
                    Bypassed = slot.Bypassed,
                    LatencyOverrideMs = slot.LatencyOverrideMs,
                    StateBytes = slot.StateBytes,
                    StateTruncated = slot.StateTruncated,
                    StateIndex = slot.StateIndex,
                    StateBase64 = slot.StateBase64,
                }).ToList(),
            });
        }

        return copy;
    }
}

/// <summary>One application's fader and mute, as a snapshot records them.</summary>
internal sealed record MixerAppSnapshot
{
    /// <summary>The application's stable key, which is what survives a restart.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Last known display name, for a human reading the file.</summary>
    public string? Name { get; set; }

    public float Volume { get; set; } = 1f;

    public bool Mute { get; set; }
}

/// <summary>One audio session's fader and mute, under an application that has several.</summary>
internal sealed record MixerSessionSnapshot
{
    /// <summary>The application this session belongs to.</summary>
    public string AppKey { get; set; } = string.Empty;

    /// <summary>The session's own id, which lasts as long as the session does.</summary>
    public string InstanceId { get; set; } = string.Empty;

    public float Volume { get; set; } = 1f;

    public bool Mute { get; set; }
}

/// <summary>
/// Normalises a snapshot library read from disk.
/// </summary>
/// <remarks>
/// Same principle as every other part of the settings: one bad entry must never cost the whole
/// file. Anything unusable is dropped or clamped, and what survives is guaranteed to be loadable.
/// A snapshot whose plugin payload disagrees with its declared length loses the payload rather than
/// keeping a short read that would look like a valid preset.
/// </remarks>
internal static class MixerSnapshotSanitizer
{
    public static List<MixerSnapshot> Sanitize(List<MixerSnapshot>? snapshots)
    {
        var kept = new List<MixerSnapshot>();

        if (snapshots is null)
        {
            return kept;
        }

        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var snapshot in snapshots)
        {
            if (snapshot is null)
            {
                continue;
            }

            var id = snapshot.Id?.Trim();
            if (string.IsNullOrEmpty(id) || !seenIds.Add(id))
            {
                // Two entries claiming one identity would make "overwrite this snapshot" ambiguous.
                id = Guid.NewGuid().ToString("N");
            }

            snapshot.Id = id;
            snapshot.Name = Text(snapshot.Name) ?? "未命名快照";
            snapshot.Icon = Icon(snapshot.Icon);
            snapshot.CreatedUtc = Timestamp(snapshot.CreatedUtc);
            snapshot.UpdatedUtc = Timestamp(snapshot.UpdatedUtc);

            snapshot.Apps = SanitizeApps(snapshot.Apps);
            snapshot.Sessions = SanitizeSessions(snapshot.Sessions);

            // The chains go through the plugin sanitizer, which is the only place that knows how to
            // tell a real payload from a truncated one.
            snapshot.Chains = PluginSnapshotSanitizer.Sanitize(snapshot.Chains);
            snapshot.Output = OutputSnapshot.Sanitized(snapshot.Output);
            snapshot.PreferredOutputDeviceId = Text(snapshot.PreferredOutputDeviceId);

            kept.Add(snapshot);

            if (kept.Count >= MixerSnapshotCaps.MaxSnapshots)
            {
                break;
            }
        }

        return kept;
    }

    private static List<MixerAppSnapshot> SanitizeApps(List<MixerAppSnapshot>? apps)
    {
        var kept = new List<MixerAppSnapshot>();

        if (apps is null)
        {
            return kept;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var app in apps)
        {
            if (app is null)
            {
                continue;
            }

            var key = app.Key?.Trim();
            if (string.IsNullOrEmpty(key) || !seen.Add(key))
            {
                continue;
            }

            app.Key = key;
            app.Name = Text(app.Name);
            app.Volume = WenSettings.ClampVolume(float.IsFinite(app.Volume) ? app.Volume : 1f);

            kept.Add(app);

            if (kept.Count >= MixerSnapshotCaps.MaxApps)
            {
                break;
            }
        }

        return kept;
    }

    private static List<MixerSessionSnapshot> SanitizeSessions(List<MixerSessionSnapshot>? sessions)
    {
        var kept = new List<MixerSessionSnapshot>();

        if (sessions is null)
        {
            return kept;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var session in sessions)
        {
            if (session is null)
            {
                continue;
            }

            var instanceId = session.InstanceId?.Trim();
            if (string.IsNullOrEmpty(instanceId) || !seen.Add(instanceId))
            {
                continue;
            }

            session.InstanceId = instanceId;
            session.AppKey = session.AppKey?.Trim() ?? string.Empty;
            session.Volume = WenSettings.ClampVolume(float.IsFinite(session.Volume) ? session.Volume : 1f);

            kept.Add(session);

            if (kept.Count >= MixerSnapshotCaps.MaxSessions)
            {
                break;
            }
        }

        return kept;
    }

    /// <summary>Trims to the cap and drops a string that carries nothing.</summary>
    public static string? Text(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length > MixerSnapshotCaps.MaxTextLength
            ? trimmed[..MixerSnapshotCaps.MaxTextLength]
            : trimmed;
    }

    /// <summary>The saved icon when it is one the product draws, and the default when it is not.</summary>
    /// <remarks>
    /// The set used to be geometric shapes. A snapshot saved then still has one, and turning it into
    /// the default would silently make every old snapshot identical; each old shape therefore maps
    /// to the picture in the same position, which keeps them telling apart.
    /// </remarks>
    public static string Icon(string? value)
    {
        var text = Text(value);
        if (text is null)
        {
            return MixerSnapshotCaps.DefaultIcon;
        }

        int index = Array.IndexOf(MixerSnapshotCaps.Icons, text);
        if (index >= 0)
        {
            return text;
        }

        int legacy = Array.IndexOf(MixerSnapshotCaps.LegacyIcons, text);
        return legacy >= 0 ? MixerSnapshotCaps.Icons[legacy % MixerSnapshotCaps.Icons.Length] : MixerSnapshotCaps.DefaultIcon;
    }

    /// <summary>A timestamp that can be shown, whatever the file claimed.</summary>
    private static DateTime Timestamp(DateTime value)
        => value == default ? DateTime.UtcNow : DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
