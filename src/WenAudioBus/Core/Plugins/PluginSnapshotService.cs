using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Dsp.Routing;
using WenAudioBus.Core.Settings;

namespace WenAudioBus.Core.Plugins;

/// <summary>
/// Takes a plugin snapshot from the live mix and puts one back.
/// </summary>
/// <remarks>
/// <para>
/// <b>The two directions are deliberately asymmetric.</b> Capture is all-or-nothing per plugin and
/// is allowed to truncate, because it is the only moment the preset exists at all. Restore is
/// per-plugin and allowed to fail, because it happens in a process that has just started and may
/// find a plugin missing, a version changed, or a preset the plugin now rejects. A restore that
/// insisted on all-or-nothing would make one stale plugin cost the whole mix its settings.
/// </para>
/// <para>
/// <b>Why matching is by key and never by position.</b> A track is identified by its key and a slot
/// by its instance key. Matching by index would hand one application's chain to another the first
/// time a track was removed, and nothing in the audio would say so.
/// </para>
/// <para>
/// <b>Control plane only.</b> Everything here allocates, touches the file system and calls into
/// plugins. None of it may run on the audio path (§14.1); the host calls it when the user saves,
/// when the mix is rebuilt, and on shutdown.
/// </para>
/// </remarks>
internal sealed class PluginSnapshotService
{
    /// <summary>The key the master bus chain is stored under.</summary>
    public const string MasterTrackKey = "master";

    private readonly List<string> _notes = [];

    // ---- Capture diagnostics ----

    public int CapturedChains { get; private set; }

    public int CapturedPlugins { get; private set; }

    public int PluginsWithoutState { get; private set; }

    public int TruncatedPlugins { get; private set; }

    public long CapturedStateBytes { get; private set; }

    /// <summary>True when the last capture moved the presets into the sidecar.</summary>
    public bool SplitToSidecar { get; private set; }

    // ---- Restore diagnostics ----

    public int RestoredChains { get; private set; }

    public int RestoredPlugins { get; private set; }

    public int MissingChains { get; private set; }

    public int MissingPlugins { get; private set; }

    public int UnavailableStates { get; private set; }

    public int RejectedStates { get; private set; }

    /// <summary>Every problem the last capture or restore met, in the order it met them.</summary>
    public IReadOnlyList<string> Notes => _notes;

    /// <summary>Clears the diagnostics, so a second call reports only its own work.</summary>
    public void ResetDiagnostics()
    {
        _notes.Clear();
        CapturedChains = 0;
        CapturedPlugins = 0;
        PluginsWithoutState = 0;
        TruncatedPlugins = 0;
        CapturedStateBytes = 0;
        SplitToSidecar = false;
        RestoredChains = 0;
        RestoredPlugins = 0;
        MissingChains = 0;
        MissingPlugins = 0;
        UnavailableStates = 0;
        RejectedStates = 0;
    }

    /// <summary>
    /// Reads the mix into the settings object, writing the sidecar when the presets are too large
    /// to carry inline.
    /// </summary>
    /// <remarks>
    /// The split is decided here rather than in the store, because this is the only place that has
    /// all the payloads at once. Doing it in the store would mean re-reading and re-writing the
    /// presets on every save, including the saves that only changed a volume.
    /// </remarks>
    public void Capture(MixGraph mix, SettingsStore store)
    {
        ArgumentNullException.ThrowIfNull(mix);
        ArgumentNullException.ThrowIfNull(store);

        var settings = store.Settings;

        var chains = CaptureChains(mix);

        settings.Chains = chains;
        CapturedChains = chains.Count;
        settings.Output = CaptureOutput(mix);

        var inlineCost = PluginSnapshotSanitizer.InlineCost(chains);
        if (inlineCost <= PluginSnapshotCaps.MaxInlineStateBytes)
        {
            settings.StateBlob = null;
            SplitToSidecar = false;

            // A sidecar from a previous, larger snapshot is now unreferenced.
            PluginStateBlob.Delete(store.StateBlobPath);
        }
        else
        {
            SplitToSidecar = true;
            MoveStatesToSidecar(chains, settings, store);
        }

        store.NoteChanged();
    }

    /// <summary>
    /// Reads the chains as they stand right now, with every plugin's parameters still inline.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Separate from <see cref="Capture"/> because a named snapshot needs the same reading without
    /// the second half: <see cref="Capture"/> decides afterwards whether the payloads belong in the
    /// settings file or in its sidecar, and a snapshot library lives in a file of its own, which
    /// cannot reference the sidecar's entries. Reading the chains before that decision is what lets
    /// both callers share one definition of "what the mixer is".
    /// </para>
    /// <para>
    /// Nothing is written here. The caller decides where the result goes.
    /// </para>
    /// </remarks>
    public List<PluginChainSnapshot> CaptureChains(MixGraph mix)
    {
        ArgumentNullException.ThrowIfNull(mix);

        var chains = new List<PluginChainSnapshot>(mix.TrackCount + 1);

        foreach (var track in mix.Tracks)
        {
            var snapshot = CaptureChain(track.Name, track.Name, track.Chain);
            snapshot.Gain = PluginSnapshotSanitizer.SanitizeGain(track.Gain);
            snapshot.Balance = PluginSnapshotSanitizer.SanitizeBalance(track.Balance);
            snapshot.Solo = track.IsSoloed ? true : null;

            // Bus 0 is the master and is written as "no preference", so a track that was never
            // routed anywhere leaves the file byte-identical to one saved before routing existed.
            snapshot.OutputBus = track.OutputBus.Number == 0 ? null : track.OutputBus.Number;
            chains.Add(snapshot);
        }

        var master = CaptureChain(MasterTrackKey, "Master", mix.MasterChain);
        master.Gain = PluginSnapshotSanitizer.SanitizeGain(mix.MasterGain);
        chains.Add(master);

        return chains;
    }

    /// <summary>Reads the output compressor as it stands right now.</summary>
    public OutputSnapshot CaptureOutputSnapshot(MixGraph mix)
    {
        ArgumentNullException.ThrowIfNull(mix);
        return CaptureOutput(mix);
    }

    /// <summary>
    /// Puts the saved presets back onto chains that already exist.
    /// </summary>
    /// <remarks>
    /// Rebuilding the chains themselves needs the plugin manager, which belongs to whoever owns the
    /// mix; this method therefore assumes the structure is already there and reports a chain it
    /// cannot find rather than creating one. That keeps the failure visible: a track that failed to
    /// come back should be a message, not an empty chain the user cannot explain.
    /// </remarks>
    public void Apply(MixGraph mix, SettingsStore store)
    {
        ArgumentNullException.ThrowIfNull(mix);
        ArgumentNullException.ThrowIfNull(store);

        var settings = store.Settings;
        ApplySnapshot(mix, settings.Chains, settings.Output, settings);
    }

    /// <summary>
    /// Puts a named mixer snapshot's own chains and output back, rather than the settings'.
    /// </summary>
    /// <remarks>
    /// A named snapshot carries its presets inline, so unlike the settings path there is no sidecar
    /// to resolve them from. <paramref name="blob"/> may therefore be null, and a slot that still
    /// asks for the sidecar is reported as unavailable instead of being read from the wrong place.
    /// </remarks>
    public void ApplySnapshot(
        MixGraph mix,
        IReadOnlyList<PluginChainSnapshot> chains,
        OutputSnapshot output,
        WenSettings? blob = null)
    {
        ArgumentNullException.ThrowIfNull(mix);
        ArgumentNullException.ThrowIfNull(chains);

        foreach (var saved in chains)
        {
            var chain = ResolveChain(mix, saved.TrackKey);
            if (chain is null)
            {
                MissingChains++;
                _notes.Add($"'{saved.TrackKey}': no such track in the mix");
                continue;
            }

            RestoredChains++;

            ApplyGain(mix, saved);
            ApplyBalance(mix, saved);
            ApplySolo(mix, saved);
            ApplyOutputBus(mix, saved);

            foreach (var slot in saved.Plugins)
            {
                ApplySlot(chain, saved.TrackKey, slot, blob);
            }
        }

        ApplyOutput(mix, output);
    }

    /// <summary>Writes the presets to the sidecar and leaves references in the JSON.</summary>
    private void MoveStatesToSidecar(
        List<PluginChainSnapshot> chains,
        WenSettings settings,
        SettingsStore store)
    {
        var entries = new List<byte[]?>();
        var problems = new List<string>();

        foreach (var chain in chains)
        {
            foreach (var slot in chain.Plugins)
            {
                var payload = PluginSnapshotSanitizer.TryDecode(slot.StateBase64);
                if (payload is null || payload.Length == 0)
                {
                    slot.StateIndex = -1;
                    slot.StateBase64 = null;
                    continue;
                }

                slot.StateIndex = entries.Count;
                slot.StateBase64 = null;
                entries.Add(payload);
            }
        }

        if (!PluginStateBlob.TryWrite(store.StateBlobPath, entries, out var error))
        {
            // The presets could not be moved out. Rather than leave the settings pointing at a file
            // that does not exist, they are dropped with a note: a snapshot without presets is
            // still a usable snapshot, and the alternative is a file that lies about what it holds.
            foreach (var chain in chains)
            {
                foreach (var slot in chain.Plugins)
                {
                    if (slot.StateIndex >= 0)
                    {
                        slot.StateIndex = -1;
                        slot.StateBytes = 0;
                        slot.StateTruncated = false;
                    }
                }
            }

            settings.StateBlob = null;
            SplitToSidecar = false;
            problems.Add("presets could not be written: " + (error ?? "unknown"));
        }
        else
        {
            settings.StateBlob = PluginSnapshotCaps.StateBlobFileName;
        }

        _notes.AddRange(problems);
    }

    private PluginChainSnapshot CaptureChain(string trackKey, string? name, PluginChain chain)
    {
        var snapshot = new PluginChainSnapshot { TrackKey = trackKey, Name = name };

        foreach (var slot in chain.Slots)
        {
            var entry = new PluginSlotSnapshot
            {
                InstanceKey = slot.InstanceKey,
                DisplayName = slot.Name,
                IsEnabled = slot.IsEnabled,
                Bypassed = slot.IsBypassed,
                LatencyOverrideMs = slot.LatencyOverrideMs,
            };

            if (slot.Stage is IPluginStateStage stateful)
            {
                entry.BinaryPath = stateful.PluginBinaryPath;
                entry.ClassId = stateful.PluginClassId;

                var payload = stateful.CaptureState();
                if (payload is null || payload.Length == 0)
                {
                    PluginsWithoutState++;
                }
                else
                {
                    if (payload.Length > PluginSnapshotCaps.MaxStateBytesPerPlugin)
                    {
                        // Truncated, and said so. A preset that does not fit is worth less than a
                        // settings file that cannot be written, but the user is entitled to know
                        // which plugin lost data rather than discovering it on the next restore.
                        TruncatedPlugins++;
                        _notes.Add(PluginSnapshotSanitizer.DescribeTruncation(
                            trackKey, slot.InstanceKey, payload.Length));
                        payload = payload.AsSpan(0, PluginSnapshotCaps.MaxStateBytesPerPlugin).ToArray();
                        entry.StateTruncated = true;
                    }

                    entry.StateBytes = payload.Length;
                    entry.StateBase64 = PluginSnapshotSanitizer.Encode(payload);
                    CapturedStateBytes += payload.Length;
                }
            }
            else
            {
                PluginsWithoutState++;
            }

            snapshot.Plugins.Add(entry);
            CapturedPlugins++;
        }

        return snapshot;
    }

    private void ApplySlot(
        PluginChain chain,
        string trackKey,
        PluginSlotSnapshot saved,
        WenSettings? settings)
    {
        var live = chain.Find(saved.InstanceKey);
        if (live is null)
        {
            MissingPlugins++;
            _notes.Add($"{trackKey}/{saved.InstanceKey}: not in the chain");
            return;
        }

        // Bypass and the manual latency correction are host state, not plugin state, so they are
        // restored even for a plugin that cannot serialise.
        if (live.SupportsBypass && live.IsBypassed != saved.Bypassed)
        {
            chain.SetBypass(saved.InstanceKey, saved.Bypassed);
        }

        if (live.LatencyOverrideMs != saved.LatencyOverrideMs)
        {
            chain.SetLatencyOverrideMs(saved.InstanceKey, saved.LatencyOverrideMs);
        }

        if (!saved.HasState)
        {
            return;
        }

        if (live.Stage is not IPluginStateStage stateful)
        {
            UnavailableStates++;
            _notes.Add($"{trackKey}/{saved.InstanceKey}: plugin does not serialise");
            return;
        }

        var payload = ResolvePayload(saved, settings);
        if (payload is null || payload.Length == 0)
        {
            UnavailableStates++;
            _notes.Add($"{trackKey}/{saved.InstanceKey}: the saved preset is not available");
            return;
        }

        if (stateful.RestoreState(payload))
        {
            RestoredPlugins++;
        }
        else
        {
            RejectedStates++;
            _notes.Add($"{trackKey}/{saved.InstanceKey}: the plugin rejected its preset");
        }
    }

    private static byte[]? ResolvePayload(PluginSlotSnapshot slot, WenSettings? settings)
    {
        if (slot.StateIndex >= 0)
        {
            // A named snapshot keeps its presets inline, so asking for the sidecar here means the
            // entry was written by the settings path and is being restored from somewhere else.
            return settings is not null && slot.StateIndex < settings.LoadedStateBlob.Count
                ? settings.LoadedStateBlob[slot.StateIndex]
                : null;
        }

        return PluginSnapshotSanitizer.TryDecode(slot.StateBase64);
    }

    /// <summary>Puts a saved stereo balance back on its track.</summary>
    private static void ApplyBalance(MixGraph mix, PluginChainSnapshot saved)
    {
        float balance = PluginSnapshotSanitizer.SanitizeBalance(saved.Balance) ?? 0f;

        // The master bus is the finished sum of both channels; leaning it would move the whole
        // output rather than one voice inside it.
        if (string.Equals(saved.TrackKey, MasterTrackKey, StringComparison.Ordinal))
        {
            return;
        }

        var track = mix.FindTrack(saved.TrackKey);
        if (track is not null)
        {
            track.Balance = balance;
        }
    }

    private static PluginChain? ResolveChain(MixGraph mix, string trackKey)
    {
        if (string.Equals(trackKey, MasterTrackKey, StringComparison.Ordinal))
        {
            return mix.MasterChain;
        }

        return mix.FindTrack(trackKey)?.Chain;
    }

    /// <summary>Puts a saved fader back on its track or on the master bus.</summary>
    /// <remarks>
    /// A chain that resolved but whose track is gone cannot happen (the chain comes from the track),
    /// so this only has to distinguish master from track. A missing or unity figure restores 100%,
    /// which is what "no saved fader" means.
    /// </remarks>
    /// <summary>
    /// Puts the track's solo back.
    /// </summary>
    /// <remarks>
    /// The master has no solo, and a solo on it would be a mix where only the master is heard -
    /// which is every mix, or none. It is skipped rather than obeyed.
    /// </remarks>
    private static void ApplySolo(MixGraph mix, PluginChainSnapshot saved)
    {
        if (saved.Solo != true
            || string.Equals(saved.TrackKey, MasterTrackKey, StringComparison.Ordinal))
        {
            return;
        }

        var track = mix.FindTrack(saved.TrackKey);
        if (track is not null)
        {
            track.IsSoloed = true;
        }
    }

    /// <summary>Puts back which bus this track fed.</summary>
    /// <remarks>
    /// The number is validated on the way out of the file and again here, because a file is not a
    /// trusted source and a bus that does not exist would be a track that silently stopped
    /// reaching the device.
    /// </remarks>
    private static void ApplyOutputBus(MixGraph mix, PluginChainSnapshot saved)
    {
        if (saved.OutputBus is not { } number
            || string.Equals(saved.TrackKey, MasterTrackKey, StringComparison.Ordinal))
        {
            return;
        }

        var bus = new BusId(number);
        if (!bus.IsValid)
        {
            return;
        }

        mix.SetTrackBus(saved.TrackKey, bus);
    }

    private static void ApplyGain(MixGraph mix, PluginChainSnapshot saved)
    {
        float gain = PluginSnapshotSanitizer.SanitizeGain(saved.Gain) ?? 1f;

        if (string.Equals(saved.TrackKey, MasterTrackKey, StringComparison.Ordinal))
        {
            mix.MasterGain = gain;
            return;
        }

        var track = mix.FindTrack(saved.TrackKey);
        if (track is not null)
        {
            track.Gain = gain;
        }
    }

    /// <summary>Reads the output compressor's mode and settings off the mix.</summary>
    private static OutputSnapshot CaptureOutput(MixGraph mix)
    {
        var compressor = mix.OutputCompressor;
        return new OutputSnapshot
        {
            Mode = mix.OutputMode,
            ThresholdDb = compressor.ThresholdDb,
            Ratio = compressor.Ratio,
            AttackMs = compressor.AttackMs,
            ReleaseMs = compressor.ReleaseMs,
            MakeupDb = compressor.MakeupDb,
        };
    }

    /// <summary>Puts the saved output compressor settings back on the mix.</summary>
    /// <remarks>
    /// The mode is restored <b>last</b>, because it is what makes the stage audible. Writing the
    /// settings first means a restore never briefly runs the compressor at whoever's parameters were
    /// lying around before the saved ones arrived.
    /// </remarks>
    private static void ApplyOutput(MixGraph mix, OutputSnapshot saved)
    {
        var snapshot = OutputSnapshot.Sanitized(saved);
        var compressor = mix.OutputCompressor;

        compressor.ThresholdDb = snapshot.ThresholdDb;
        compressor.Ratio = snapshot.Ratio;
        compressor.AttackMs = snapshot.AttackMs;
        compressor.ReleaseMs = snapshot.ReleaseMs;
        compressor.MakeupDb = snapshot.MakeupDb;

        mix.OutputMode = snapshot.Mode;
    }
}
