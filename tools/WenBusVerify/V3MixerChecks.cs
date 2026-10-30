using System.IO;
using System.Text.Json;
using WenAudioBus.Core.Audio;
using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Plugins;
using WenAudioBus.Core.Settings;

namespace WenBusVerify;

/// <summary>
/// V3-2 (balance and solo), V3-3 (output devices) and V3-4 (named snapshots).
/// </summary>
internal static class V3MixerChecks
{
    private const int SampleRate = 48000;

    public static IEnumerable<TestCase> All()
    {
        yield return Balance();
        yield return BalanceAtCentre();
        yield return Solo();
        yield return WantsWen();
        yield return SnapshotLibrary();
        yield return SnapshotRecallNamesWhatIsMissing();
        yield return DeviceListWithoutAudio();
        yield return SilentDevicesAreNotListed();
        yield return DevicePreference();
    }

    // -----------------------------------------------------------------
    // V3-2 · balance
    // -----------------------------------------------------------------

    private static TestCase Balance() => new(
        "V3-B-MOD-001",
        "A balance leans one channel and leaves the other alone",
        CaseKind.Model,
        "A stereo mix with one track and an empty chain.",
        "Feed both channels the same signal, set the balance to hard left and then hard right, and "
        + "read the bus each time.",
        "One side passes through untouched while the other is attenuated; at hard left the right "
        + "channel is silent and at hard right the left is. It is balance, not pan: no channel is "
        + "ever boosted, and the two never trade places.",
        ctx =>
        {
            const int frames = 128;

            using var mix = new MixGraph(Stereo(frames));
            var track = mix.AddTrack("t");
            mix.Replan();

            float[] Feed(float balance)
            {
                var buffer = new float[frames * 2];
                for (int frame = 0; frame < frames; frame++)
                {
                    buffer[frame * 2] = 0.5f;
                    buffer[(frame * 2) + 1] = 0.5f;
                }

                track.Balance = balance;

                mix.BeginBlock(frames);
                mix.ProcessTrack(0, buffer, frames);
                mix.EndBlock(frames);

                float left = 0f;
                float right = 0f;
                for (int frame = 0; frame < frames; frame++)
                {
                    left = Math.Max(left, Math.Abs(mix.Bus[frame * 2]));
                    right = Math.Max(right, Math.Abs(mix.Bus[(frame * 2) + 1]));
                }

                return [left, right];
            }

            var hard = Feed(-1f);
            var other = Feed(1f);
            var half = Feed(-0.5f);

            bool ok = Math.Abs(hard[0] - 0.5f) < 1e-6        // left untouched
                      && hard[1] < 1e-6                       // right gone
                      && Math.Abs(other[1] - 0.5f) < 1e-6     // right untouched
                      && other[0] < 1e-6                      // left gone
                      && Math.Abs(half[0] - 0.5f) < 1e-6      // still untouched
                      && Math.Abs(half[1] - 0.25f) < 1e-6;    // half of half

            return ok
                ? CaseVerdict.Pass($"L: right {hard[1]:0.###} · R: left {other[0]:0.###} "
                    + $"· L50: right {half[1]:0.###} of {half[0]:0.###}")
                : CaseVerdict.Fail($"L=[{hard[0]:0.####},{hard[1]:0.####}] "
                    + $"R=[{other[0]:0.####},{other[1]:0.####}] L50=[{half[0]:0.####},{half[1]:0.####}]");
        });

    private static TestCase BalanceAtCentre() => new(
        "V3-B-MOD-002",
        "A centred balance is bit-exact, and a balance carries no latency",
        CaseKind.Model,
        "A stereo mix with one track and an empty chain.",
        "Feed a known block with the balance at centre, then set it away and back, and read the "
        + "latency plan before and after.",
        "The block comes out identical to the input, and the reported latency does not move — so "
        + "leaning a channel never costs an alignment replan.",
        ctx =>
        {
            const int frames = 128;

            using var mix = new MixGraph(Stereo(frames));
            var track = mix.AddTrack("t");
            mix.Replan();

            var buffer = new float[frames * 2];
            for (int i = 0; i < buffer.Length; i++)
            {
                buffer[i] = (i % 7) * 0.031f;
            }

            var input = (float[])buffer.Clone();

            int before = track.LatencyFrames;

            mix.BeginBlock(frames);
            mix.ProcessTrack(0, buffer, frames);
            mix.EndBlock(frames);

            bool identical = true;
            for (int i = 0; i < input.Length; i++)
            {
                if (Math.Abs(input[i] - mix.Bus[i]) > 1e-7)
                {
                    identical = false;
                    break;
                }
            }

            track.Balance = -0.8f;
            int during = track.LatencyFrames;
            track.Balance = 0f;
            int after = track.LatencyFrames;

            bool ok = identical && before == 0 && during == 0 && after == 0;

            return ok
                ? CaseVerdict.Pass($"bit-exact at centre, latency {before}/{during}/{after} frames")
                : CaseVerdict.Fail($"identical={identical} latency {before}/{during}/{after}");
        });

    private static TestCase Solo() => new(
        "V3-B-MOD-003",
        "Solo is decided by the mix, once per block, from every track",
        CaseKind.Model,
        "Three tracks, each fed a distinct level.",
        "Sum with nothing soloed; solo the second; drop the solo again.",
        "Nothing soloed sums all three. One soloed sums that one only. Dropping it brings all three "
        + "back. A track cannot answer the question about itself, and neither can a stale flag.",
        ctx =>
        {
            const int frames = 64;

            using var mix = new MixGraph(Stereo(frames));
            var tracks = new[] { mix.AddTrack("a"), mix.AddTrack("b"), mix.AddTrack("c") };
            mix.Replan();

            double Sum()
            {
                mix.BeginBlock(frames);
                for (int t = 0; t < tracks.Length; t++)
                {
                    var buffer = new float[frames * 2];
                    float level = 0.1f * (t + 1);
                    for (int i = 0; i < buffer.Length; i++)
                    {
                        buffer[i] = level;
                    }

                    mix.ProcessTrack(t, buffer, frames);
                }

                mix.EndBlock(frames);

                double total = 0.0;
                for (int i = 0; i < frames * 2; i++)
                {
                    total += Math.Abs(mix.Bus[i]);
                }

                return total / (frames * 2);
            }

            double all = Sum();

            tracks[1].IsSoloed = true;
            bool anySoloed = mix.AnySoloed;
            double soloed = Sum();

            tracks[1].IsSoloed = false;
            double back = Sum();

            bool ok = Math.Abs(all - 0.6) < 1e-6
                      && anySoloed
                      && Math.Abs(soloed - 0.2) < 1e-6
                      && Math.Abs(back - 0.6) < 1e-6;

            return ok
                ? CaseVerdict.Pass($"all {all:0.###} · soloed {soloed:0.###} · released {back:0.###}")
                : CaseVerdict.Fail($"all={all:0.####} anySoloed={anySoloed} soloed={soloed:0.####} "
                    + $"back={back:0.####}");
        });

    private static TestCase WantsWen() => new(
        "V3-B-STA-001",
        "Asking for a balance or a solo is itself a reason to carry an application",
        CaseKind.Static,
        "AudioAppViewModel.cs and MixerViewModel.cs present.",
        "Read what the audio path's membership test asks, and what the row answers.",
        "The test is the row's one predicate, and that predicate names the balance and the solo "
        + "alongside the plugin and the over-unity fader. A control the audio path cannot hear is a "
        + "control that moves and does nothing.",
        ctx =>
        {
            var row = V3PluginChecks.Source(ctx, ["ViewModels", "AudioAppViewModel.cs"]);
            var mixer = V3PluginChecks.Source(ctx, ["ViewModels", "MixerViewModel.cs"]);

            if (row is null || mixer is null)
            {
                return CaseVerdict.Fail("AudioAppViewModel.cs or MixerViewModel.cs not found");
            }

            var problems = new List<string>();

            if (!row.Contains("WantsWen", StringComparison.Ordinal))
            {
                problems.Add("the row does not answer whether it wants to be carried");
            }

            foreach (var reason in new[] { "HasInserts", "_gain > 1.0005f", "_solo", "_balance" })
            {
                if (!row.Contains(reason, StringComparison.Ordinal))
                {
                    problems.Add($"WantsWen does not name {reason}");
                }
            }

            // The audio path has to ask the row, not re-derive the answer: two copies of the rule
            // would drift apart, and the drift would be a channel that silently stops being carried.
            if (!mixer.Contains("row.WantsWen", StringComparison.Ordinal))
            {
                problems.Add("the audio path does not ask the row's predicate");
            }

            if (mixer.Contains("!row.HasInserts && row.Gain <= 1.0005f", StringComparison.Ordinal))
            {
                problems.Add("the audio path still carries its own copy of the rule");
            }

            return problems.Count == 0
                ? CaseVerdict.Pass("the row owns one predicate and the audio path asks it")
                : CaseVerdict.Fail(string.Join("; ", problems));
        });

    // -----------------------------------------------------------------
    // V3-4 · the named snapshot library
    // -----------------------------------------------------------------

    private static TestCase SnapshotLibrary() => new(
        "V3-S-MOD-001",
        "The named library remembers what was saved, and a rename keeps the identity",
        CaseKind.Model,
        "A writable scratch directory.",
        "Save two snapshots, find one by name, rename it, re-icon it, delete the other, and read "
        + "the file back in a fresh store.",
        "Everything comes back out of the file: names, icons, identities and order. A rename moves "
        + "the name and not the identity, so a recall that addressed the old identity still works.",
        ctx =>
        {
            var scratch = Fresh(ctx, "library");
            var store = MixerSnapshotStore.Load(scratch);

            var first = new MixerSnapshot { Name = "录制" };
            first.Apps.Add(new MixerAppSnapshot { Key = "app:probe", Name = "Probe", Volume = 0.4f });
            first.Sessions.Add(new MixerSessionSnapshot
            {
                AppKey = "app:probe",
                InstanceId = "s1",
                Volume = 0.25f,
            });

            var second = new MixerSnapshot { Name = "通话", Icon = "★" };

            bool saved = store.Save(first) && store.Save(second);
            var id = first.Id;

            store.Rename(id, "录音");
            store.SetIcon(id, MixerSnapshotCaps.Icons[6]);

            // Old libraries stored a shape, not a picture. Reading the file lands that shape on the
            // picture in the same slot, so nobody's saved set turns into empty boxes.
            bool legacyRead = string.Equals(MixerSnapshotStore.Load(scratch).Find(second.Id)?.Icon,
                MixerSnapshotCaps.Icons[3], StringComparison.Ordinal);

            var byName = store.FindByName("录音");
            bool gone = store.FindByName("录制") is null;
            store.Delete(second.Id);

            var again = MixerSnapshotStore.Load(scratch);

            bool ok = saved
                      && legacyRead
                      && byName is not null
                      && string.Equals(byName.Id, id, StringComparison.Ordinal)
                      && gone
                      && again.Snapshots.Count == 1
                      && string.Equals(again.Find(id)?.Name, "录音", StringComparison.Ordinal)
                      && string.Equals(again.Find(id)?.Icon, MixerSnapshotCaps.Icons[6],
                          StringComparison.Ordinal)
                      && Math.Abs((again.Find(id)?.Apps[0].Volume ?? 0f) - 0.4f) < 1e-6
                      && again.Find(id)?.Sessions.Count == 1
                      && again.LoadState == MixerSnapshotLoadState.Loaded;

            return ok
                ? CaseVerdict.Pass($"{again.Snapshots.Count} snapshot(s) round-tripped; the rename "
                    + $"kept identity {id[..8]}")
                : CaseVerdict.Fail($"saved={saved} legacyRead={legacyRead} byName={byName?.Name} "
                    + $"gone={gone} count={again.Snapshots.Count} state={again.LoadState}");
        });

    private static TestCase SnapshotRecallNamesWhatIsMissing() => new(
        "V3-S-MOD-002",
        "A snapshot restores what it can and names what it cannot",
        CaseKind.Model,
        "A snapshot library and a plugin snapshot service over one graph.",
        "Capture a mixer with two tracks, take one away, restore, and read what was reported.",
        "The chain that is still there comes back; the one that is gone is named. A snapshot is not "
        + "abandoned because part of it cannot be restored — that silence is what made a half-loaded "
        + "chain look like success.",
        ctx =>
        {
            var service = new PluginSnapshotService();
            service.ResetDiagnostics();

            using var mix = new MixGraph(Stereo(128));
            var kept = mix.AddTrack("kept");
            var dropped = mix.AddTrack("dropped");
            kept.Gain = 1.5f;
            dropped.Balance = -0.75f;
            mix.Replan();

            var chains = service.CaptureChains(mix);
            var output = service.CaptureOutputSnapshot(mix);

            bool captured = chains.Count >= 3                       // two tracks and the master
                            && chains.Any(c => c.TrackKey == "kept" && c.Gain is > 1.4f and < 1.6f)
                            && chains.Any(c => c.TrackKey == "dropped"
                                && c.Balance is < -0.7f and > -0.8f);

            // One of the two tracks is no longer in this mix: the application is not running.
            mix.RemoveTrack("dropped");
            mix.RemoveTrack("kept");
            mix.AddTrack("kept");

            var restore = new PluginSnapshotService();
            restore.ResetDiagnostics();
            restore.ApplySnapshot(mix, chains, output);

            bool named = restore.MissingChains == 1
                         && restore.Notes.Any(note => note.Contains("dropped", StringComparison.Ordinal));

            var rest = mix.FindTrack("kept");
            bool restored = rest is not null && rest.Gain is > 1.4f and < 1.6f;

            return captured && named && restored
                ? CaseVerdict.Pass($"{restore.RestoredChains} chain(s) restored, "
                    + $"{restore.MissingChains} named: {string.Join(" / ", restore.Notes)}")
                : CaseVerdict.Fail($"captured={captured} named={named} ({restore.MissingChains}) "
                    + $"restored={restored} gain={rest?.Gain}");
        });

    // -----------------------------------------------------------------
    // V3-3 · output devices
    // -----------------------------------------------------------------

    private static TestCase DeviceListWithoutAudio() => new(
        "V3-D-MOD-001",
        "A machine with no audio stack gives an empty device list, not a failure",
        CaseKind.Model,
        "No device enumerator.",
        "Ask for the playback devices with a null enumerator, and read what a device says about "
        + "itself in each state.",
        "An empty list comes back and nothing throws. Each state names itself in words: a device "
        + "that is unplugged says so, and a device that is ready says nothing at all.",
        ctx =>
        {
            var devices = OutputDeviceList.Enumerate(null, null);

            var active = new OutputDevice("id", "Speakers", DeviceState.Active) { IsDefault = true };
            var unplugged = new OutputDevice("id2", "Headphones", DeviceState.Unplugged);
            var disabled = new OutputDevice("id3", "Line out", DeviceState.Disabled);

            bool ok = devices.Count == 0
                      && active.IsPresent && active.IsDefault && active.Note is null
                      && !unplugged.IsPresent && unplugged.Note == "已拔下"
                      && disabled.Note == "已禁用";

            return ok
                ? CaseVerdict.Pass($"no enumerator gives {devices.Count} device(s); "
                    + $"unplugged reads 「{unplugged.Note}」, disabled 「{disabled.Note}」")
                : CaseVerdict.Fail($"count={devices.Count} unplugged={unplugged.Note} "
                    + $"disabled={disabled.Note}");
        });

    private static TestCase SilentDevicesAreNotListed() => new(
        "V3-D-MOD-003",
        "A device nobody can hear is not offered as a device to listen on",
        CaseKind.Model,
        "Four devices: one playing, one unplugged, one disabled, one absent — the last of them "
        + "flagged as the default.",
        "Filter the list the way the output column does, and read what survives.",
        "The device that is playing survives, and so does the default one even though Windows says "
        + "it is absent: it is where playback is going, so the column has to be able to name it. "
        + "The unplugged and the disabled ones do not survive — a row the user cannot act on is "
        + "noise, and this is the row that used to fill the column.",
        ctx =>
        {
            var playing = new OutputDevice("a", "Speakers", DeviceState.Active) { IsDefault = true };
            var unplugged = new OutputDevice("b", "Headphones", DeviceState.Unplugged);
            var disabled = new OutputDevice("c", "HDMI out", DeviceState.Disabled);
            var absent = new OutputDevice("d", "USB DAC", DeviceState.NotPresent);

            var shown = OutputDeviceList.Audible([playing, unplugged, disabled, absent]).ToList();

            // The awkward case: playback is going somewhere Windows also calls absent. The column
            // has to be able to name it, so it survives even though it cannot play.
            var stranded = new OutputDevice("e", "Dock", DeviceState.NotPresent) { IsDefault = true };
            var strandedShown = OutputDeviceList.Audible([stranded, unplugged]).ToList();

            bool ok = shown.Count == 1
                      && ReferenceEquals(shown[0], playing)
                      && strandedShown.Count == 1
                      && ReferenceEquals(strandedShown[0], stranded);

            var names = string.Join(", ", shown.Select(device => device.Name));

            return ok
                ? CaseVerdict.Pass(
                    $"4 devices in, {shown.Count} shown ({names}); the default survives even when "
                    + "Windows calls it absent", names)
                : CaseVerdict.Fail(
                    $"expected only the playing device (plus a stranded default), got "
                    + $"{shown.Count}: {names}, stranded {strandedShown.Count}");
        });

    private static TestCase DevicePreference() => new(
        "V3-D-MOD-002",
        "The remembered output device is an id and nothing else",
        CaseKind.Model,
        "The persisted settings model.",
        "Write a preference, save the settings, read them back, and try a preference that is blank "
        + "or absurdly long.",
        "An id survives the round trip. A blank one becomes no preference rather than a preference "
        + "for a device with no name, and a long one is trimmed instead of being written whole.",
        ctx =>
        {
            var settings = new WenSettings();

            settings.PreferredOutputDeviceId = "  {0.0.0.00000000}.{guid}  ";
            settings.Sanitize();
            var trimmed = settings.PreferredOutputDeviceId;

            settings.PreferredOutputDeviceId = "   ";
            settings.Sanitize();
            var blank = settings.PreferredOutputDeviceId;

            settings.PreferredOutputDeviceId = new string('x', 5000);
            settings.Sanitize();
            var long_ = settings.PreferredOutputDeviceId;

            bool ok = trimmed == "{0.0.0.00000000}.{guid}"
                      && blank is null
                      && long_ is not null && long_.Length == 256;

            // The rule that makes this safe: the preference is never a level.
            var json = JsonSerializer.Serialize(settings);
            bool noLevel = !json.Contains("\"DeviceVolume\"", StringComparison.Ordinal);

            return ok && noLevel
                ? CaseVerdict.Pass($"trimmed to {trimmed!.Length} char(s), blank dropped, "
                    + $"long clamped to {long_!.Length}")
                : CaseVerdict.Fail($"trimmed={trimmed} blank={blank ?? "(null)"} "
                    + $"long={long_?.Length} noLevel={noLevel}");
        });

    // -----------------------------------------------------------------
    // helpers
    // -----------------------------------------------------------------

    private static DspFormat Stereo(int frames) => DspFormat.Create(SampleRate, 2, frames);

    private static string Fresh(VerifyContext ctx, string name)
    {
        var path = Path.Combine(ctx.OutputDirectory, "v3-mixer", name);

        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }

        Directory.CreateDirectory(path);
        return path;
    }
}
