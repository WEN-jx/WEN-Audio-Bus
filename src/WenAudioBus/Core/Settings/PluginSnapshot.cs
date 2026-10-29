using System.Text;
using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Dsp.Routing;
using WenAudioBus.Core.Dsp.Stages;

namespace WenAudioBus.Core.Settings;

/// <summary>
/// The limits a plugin snapshot is held to.
/// </summary>
/// <remarks>
/// <para>
/// Every number here exists because the alternative is a settings file that grows without a bound
/// the product can state. A plugin preset is arbitrary user data of arbitrary size; a snapshot that
/// simply concatenates whatever the plugins hand it would eventually produce a file that cannot be
/// written atomically, cannot be read back in a reasonable time, and would take the user's settings
/// with it when it failed.
/// </para>
/// <para>
/// The two limits answer two different questions. <see cref="MaxStateBytesPerPlugin"/> is about one
/// plugin behaving badly — a reverb that embeds its whole impulse response — and it truncates.
/// <see cref="MaxInlineStateBytes"/> is about the file as a whole, and it moves the payload out of
/// the JSON rather than truncating anything, so no plugin loses data because its neighbours are
/// large.
/// </para>
/// </remarks>
internal static class PluginSnapshotCaps
{
    /// <summary>The most state one plugin may contribute, before truncation.</summary>
    public const int MaxStateBytesPerPlugin = 1024 * 1024;

    /// <summary>
    /// The most state the settings file carries inline. Beyond it the payload moves to
    /// <see cref="StateBlobFileName"/> and the JSON keeps only the references.
    /// </summary>
    public const int MaxInlineStateBytes = 16 * 1024 * 1024;

    /// <summary>The most chains a snapshot may hold.</summary>
    public const int MaxChains = 64;

    /// <summary>The most plugins one chain may hold.</summary>
    public const int MaxPluginsPerChain = 64;

    /// <summary>The sidecar that carries the state when it does not fit inline.</summary>
    public const string StateBlobFileName = "pluginstate.bin";

    /// <summary>
    /// How many bytes a base64 string of <paramref name="bytes"/> would occupy.
    /// </summary>
    /// <remarks>
    /// Used to decide the split <i>before</i> encoding anything: base64 costs 4 bytes for every 3,
    /// and discovering the total after building 16 MB of strings would be too late to be useful.
    /// </remarks>
    public static long Base64Length(long bytes) => bytes <= 0 ? 0 : ((bytes + 2) / 3) * 4;
}

/// <summary>One track's plugin chain, as it survives a restart.</summary>
/// <remarks>
/// <para>
/// A chain is identified by its track's key, not by its position: the mix may be rebuilt in a
/// different order, and a snapshot that matched by index would hand one application's plugins to
/// another. Position is recorded only so the order inside a chain can be restored.
/// </para>
/// <para>
/// What is <b>not</b> here is as deliberate as what is. No latency figures, no engine state, no
/// tail counters, no session ids: all of those are consequences of running, and a snapshot that
/// carried them would claim to know things about a process that has not started yet. The plugin
/// reports its latency when it is loaded again, which is the only moment that figure is true.
/// </para>
/// </remarks>
internal sealed class PluginChainSnapshot
{
    /// <summary>Stable key of the track this chain belongs to.</summary>
    public string TrackKey { get; set; } = string.Empty;

    /// <summary>Last known display name, for humans reading the file.</summary>
    public string? Name { get; set; }

    /// <summary>The plugins, in processing order.</summary>
    public List<PluginSlotSnapshot> Plugins { get; set; } = [];

    /// <summary>
    /// The track's fader position, where 1.0 is 100% and the product's range is 0–200%.
    /// </summary>
    /// <remarks>
    /// Null when the fader is at unity, so a snapshot of an untouched rack is byte-identical to one
    /// written before faders existed. This is control-plane data about the user's choice; the audio
    /// it produces is not recorded, for the same reason no latency figure is.
    /// </remarks>
    public float? Gain { get; set; }

    /// <summary>
    /// The track's stereo balance, -1 (hard left) through 0 to 1 (hard right).
    /// </summary>
    /// <remarks>
    /// Null at centre, so a rack nobody has leaned is written exactly as it was before balance
    /// existed. Like the fader this is control-plane data about a choice, not a recording of audio.
    /// </remarks>
    public float? Balance { get; set; }

    /// <summary>
    /// Whether the track was soloed, or null when it was not.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A solo is not a property of a track on its own — it only means something against the other
    /// tracks — which is why it is easy to leave out of a snapshot and hard to notice. Leaving it
    /// out is not neutral: a mixer saved with one track soloed and reopened with every track
    /// playing is a different mix, and the user's next move would be to go looking for the solo
    /// they already set.
    /// </para>
    /// <para>
    /// Null means "not soloed", so a session that never used solo is written exactly as it was
    /// before this field existed.
    /// </para>
    /// </remarks>
    public bool? Solo { get; set; }

    /// <summary>
    /// The bus this track fed, as a number, or null when it fed the master.
    /// </summary>
    /// <remarks>
    /// Ardour's assignment, not a send: a track feeds one bus, and that bus is where its whole
    /// signal goes. Stored as the bus number rather than as a name because that is what the mix
    /// addresses its buses by, and a name would be a second spelling of the same thing.
    /// </remarks>
    public int? OutputBus { get; set; }

    public PluginSlotSnapshot? Find(string instanceKey)
    {
        foreach (var slot in Plugins)
        {
            if (string.Equals(slot.InstanceKey, instanceKey, StringComparison.Ordinal))
            {
                return slot;
            }
        }

        return null;
    }
}

/// <summary>One plugin's place in a chain, with or without its preset.</summary>
internal sealed class PluginSlotSnapshot
{
    /// <summary>Stable key of this slot inside its chain.</summary>
    public string InstanceKey { get; set; } = string.Empty;

    /// <summary>The binary the plugin was loaded from, so it can be found again.</summary>
    public string? BinaryPath { get; set; }

    /// <summary>The class inside that binary.</summary>
    public string? ClassId { get; set; }

    /// <summary>Display name, for humans.</summary>
    public string? DisplayName { get; set; }

    /// <summary>Whether the plugin was enabled when the snapshot was taken.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>Whether the plugin was bypassed when the snapshot was taken.</summary>
    public bool Bypassed { get; set; }

    /// <summary>A manual latency correction, in milliseconds, or null when there was none.</summary>
    public double? LatencyOverrideMs { get; set; }

    /// <summary>How many bytes of state this slot contributed, after truncation.</summary>
    public int StateBytes { get; set; }

    /// <summary>True when the plugin's state was cut to fit <see cref="PluginSnapshotCaps.MaxStateBytesPerPlugin"/>.</summary>
    public bool StateTruncated { get; set; }

    /// <summary>
    /// Which entry of the state blob holds the payload, or -1 when it is inline.
    /// </summary>
    /// <remarks>
    /// An explicit index rather than an implied position, because the blob and the chains can be
    /// reordered independently: a position-based scheme silently gives one plugin another's preset
    /// the first time a chain is reordered, and there is nothing in the audio to say so.
    /// </remarks>
    public int StateIndex { get; set; } = -1;

    /// <summary>The payload, when it is carried inline. Null when it is in the blob or absent.</summary>
    public string? StateBase64 { get; set; }

    /// <summary>True when this slot claims to have a preset at all.</summary>
    public bool HasState => StateBytes > 0 || !string.IsNullOrEmpty(StateBase64);
}

/// <summary>The output compressor's settings, as they survive a restart.</summary>
/// <remarks>
/// One object, not one per track: there is exactly one output, so there is exactly one of these.
/// Like the faders, it records a choice the user made and nothing about the audio that resulted.
/// </remarks>
internal sealed class OutputSnapshot
{
    /// <summary>Which compressor is in charge of the output.</summary>
    public OutputCompressorMode Mode { get; set; } = OutputCompressorMode.Off;

    public float ThresholdDb { get; set; } = -18f;

    public float Ratio { get; set; } = 3f;

    public float AttackMs { get; set; } = 10f;

    public float ReleaseMs { get; set; } = 150f;

    public float MakeupDb { get; set; }

    /// <summary>
    /// Normalises a saved output section: an unknown mode becomes Off and every figure is clamped to
    /// the range the stage itself enforces, so a hand-edited file cannot put the compressor into a
    /// state the product would never have written.
    /// </summary>
    public static OutputSnapshot Sanitized(OutputSnapshot? saved)
    {
        var result = saved ?? new OutputSnapshot();

        if (!Enum.IsDefined(result.Mode))
        {
            result.Mode = OutputCompressorMode.Off;
        }

        result.ThresholdDb = Clamp(
            result.ThresholdDb, CompressorStage.MinThresholdDb, CompressorStage.MaxThresholdDb, -18f);
        result.Ratio = Clamp(result.Ratio, CompressorStage.MinRatio, CompressorStage.MaxRatio, 3f);
        result.AttackMs = Clamp(
            result.AttackMs, CompressorStage.MinAttackMs, CompressorStage.MaxAttackMs, 10f);
        result.ReleaseMs = Clamp(
            result.ReleaseMs, CompressorStage.MinReleaseMs, CompressorStage.MaxReleaseMs, 150f);
        result.MakeupDb = Clamp(result.MakeupDb, 0f, CompressorStage.MaxMakeupDb, 0f);

        return result;
    }

    /// <summary>Clamps to a range, replacing a non-finite value with the stage's own default.</summary>
    private static float Clamp(float value, float min, float max, float fallback)
    {
        if (!float.IsFinite(value))
        {
            return fallback;
        }

        if (value < min)
        {
            return min;
        }

        return value > max ? max : value;
    }
}

/// <summary>Sanitising for the plugin half of the settings file.</summary>
/// <remarks>
/// Same principle as the application half: one bad entry must never cost the whole file. Anything
/// unreadable is dropped or clamped, and what survives is guaranteed to be loadable.
/// </remarks>
internal static class PluginSnapshotSanitizer
{
    /// <summary>Drops what cannot be used and clamps what is out of range.</summary>
    public static List<PluginChainSnapshot> Sanitize(List<PluginChainSnapshot>? chains)
    {
        var kept = new List<PluginChainSnapshot>();

        if (chains is null)
        {
            return kept;
        }

        var seenTracks = new HashSet<string>(StringComparer.Ordinal);

        foreach (var chain in chains)
        {
            if (chain is null)
            {
                continue;
            }

            var trackKey = chain.TrackKey?.Trim();
            if (string.IsNullOrEmpty(trackKey) || !seenTracks.Add(trackKey))
            {
                continue;
            }

            chain.TrackKey = trackKey;
            chain.Name = Trimmed(chain.Name);
            chain.Gain = SanitizeGain(chain.Gain);
            chain.Balance = SanitizeBalance(chain.Balance);

            // Bus 0 is the master, and "feeds the master" is stored as null so an unrouted track
            // writes nothing. A number outside the bus space is not a routing anyone can have, so
            // it is dropped rather than clamped into a different bus than the one that was saved.
            if (chain.OutputBus is { } bus
                && (bus <= 0 || bus > BusId.MaxNumber))
            {
                chain.OutputBus = null;
            }

            var plugins = new List<PluginSlotSnapshot>();
            var seenSlots = new HashSet<string>(StringComparer.Ordinal);

            if (chain.Plugins is not null)
            {
                foreach (var slot in chain.Plugins)
                {
                    if (slot is null)
                    {
                        continue;
                    }

                    var instanceKey = slot.InstanceKey?.Trim();
                    if (string.IsNullOrEmpty(instanceKey) || !seenSlots.Add(instanceKey))
                    {
                        continue;
                    }

                    slot.InstanceKey = instanceKey;
                    slot.DisplayName = Trimmed(slot.DisplayName);
                    slot.BinaryPath = Trimmed(slot.BinaryPath);
                    slot.ClassId = Trimmed(slot.ClassId);

                    if (slot.LatencyOverrideMs is { } ms
                        && (!double.IsFinite(ms) || ms <= 0.0 || ms > 10_000.0))
                    {
                        slot.LatencyOverrideMs = null;
                    }

                    // A declared length that disagrees with the payload is worse than no payload:
                    // it makes a short read look like a valid preset.
                    if (slot.StateBase64 is { Length: > 0 })
                    {
                        long declared = PluginSnapshotCaps.Base64Length(slot.StateBytes);
                        if (slot.StateBytes <= 0 || slot.StateBase64.Length != declared)
                        {
                            slot.StateBase64 = null;
                            slot.StateBytes = 0;
                            slot.StateIndex = -1;
                        }
                    }
                    else
                    {
                        slot.StateBase64 = null;
                    }

                    if (slot.StateBytes <= 0)
                    {
                        slot.StateIndex = -1;
                        slot.StateTruncated = false;
                    }

                    plugins.Add(slot);

                    if (plugins.Count >= PluginSnapshotCaps.MaxPluginsPerChain)
                    {
                        break;
                    }
                }
            }

            chain.Plugins = plugins;
            kept.Add(chain);

            if (kept.Count >= PluginSnapshotCaps.MaxChains)
            {
                break;
            }
        }

        return kept;
    }

    /// <summary>Trims a display string and drops it when it carries nothing.</summary>
    public static string? Trimmed(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length > 256 ? trimmed[..256] : trimmed;
    }

    /// <summary>
    /// Normalises a saved fader: unity and anything unusable become null (nothing to restore), and
    /// a real figure is clamped to the product's range.
    /// </summary>
    /// <remarks>
    /// Returning null for unity rather than 1.0 keeps an untouched rack's snapshot identical to one
    /// written before faders existed — the difference between restoring a default and overwriting a
    /// choice with a default.
    /// </remarks>
    /// <summary>Clamps a balance into [-1, 1], and drops a value that is not a number.</summary>
    public static float? SanitizeBalance(float? balance)
    {
        if (balance is null || !float.IsFinite(balance.Value))
        {
            return null;
        }

        return balance.Value < -1f ? -1f : balance.Value > 1f ? 1f : balance.Value;
    }

    public static float? SanitizeGain(float? gain)
    {
        if (gain is not { } value || !float.IsFinite(value))
        {
            return null;
        }

        float clamped = value <= 0f ? 0f : value >= GainStage.MaxGain ? GainStage.MaxGain : value;
        return Math.Abs(clamped - 1f) < 0.0005f ? null : clamped;
    }

    /// <summary>Decodes a base64 payload, returning null when it is not valid base64.</summary>
    public static byte[]? TryDecode(string? base64)
    {
        if (string.IsNullOrEmpty(base64))
        {
            return null;
        }

        try
        {
            return Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Encodes a payload, or null when there is nothing to encode.</summary>
    public static string? Encode(byte[]? payload) =>
        payload is { Length: > 0 } ? Convert.ToBase64String(payload) : null;

    /// <summary>Rough byte cost of a chain's inline payloads, for the split decision.</summary>
    public static long InlineCost(IEnumerable<PluginChainSnapshot> chains)
    {
        long total = 0;
        foreach (var chain in chains)
        {
            foreach (var slot in chain.Plugins)
            {
                total += PluginSnapshotCaps.Base64Length(slot.StateBytes);
            }
        }

        return total;
    }

    /// <summary>The text a warning about a truncated preset carries.</summary>
    public static string DescribeTruncation(string trackKey, string instanceKey, int originalBytes)
    {
        var text = new StringBuilder();
        text.Append(trackKey).Append('/').Append(instanceKey).Append(": preset was ")
            .Append(originalBytes).Append(" byte(s), truncated to ")
            .Append(PluginSnapshotCaps.MaxStateBytesPerPlugin);
        return text.ToString();
    }
}
