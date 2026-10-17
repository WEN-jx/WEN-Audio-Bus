using System.Text.Json;
using System.Text.RegularExpressions;
using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Plugins;
using WenAudioBus.Core.Settings;

namespace WenBusVerify;

/// <summary>
/// V2-6 — the plugin snapshot, checked against §F-9 and the amendment's §10.3 / C-3.
/// </summary>
/// <remarks>
/// <para>
/// The cases split along the two things a snapshot has to get right and which are easy to conflate:
/// <b>fidelity</b> (the value that comes back is the value that went in) and <b>degradation</b>
/// (a plugin that is missing, refuses its preset, or has lost its payload costs that plugin and
/// nothing else). A snapshot that is faithful but all-or-nothing fails the second, and one that
/// degrades gracefully but loses a preset fails the first; both are covered.
/// </para>
/// <para>
/// Every case that touches the file system uses a scratch directory and removes it afterwards, so
/// no case can read or write the user's own <c>settings.json</c>. The product's own data directory
/// is never touched by this suite.
/// </para>
/// </remarks>
internal static class V26SnapshotChecks
{
    private const int SampleRate = 48000;
    private const int BlockFrames = 512;

    private static DspFormat Stereo(int sampleRate = SampleRate, int maxBlockFrames = BlockFrames) =>
        DspFormat.Create(sampleRate, 2, maxBlockFrames);

    public static IEnumerable<TestCase> All()
    {
        // ================= Static: the shape of the snapshot =================

        yield return new TestCase(
            "V2-6-STA-001",
            "The settings format is version 2 and carries a chain list and a sidecar reference",
            CaseKind.Static,
            "Core/Settings/WenSettings.cs exists.",
            "Read the version constant and the declared properties.",
            "CurrentVersion is 2, with Chains and StateBlob declared.",
            ctx =>
            {
                var path = Path.Combine(ctx.ProductProjectDirectory, "Core", "Settings", "WenSettings.cs");
                if (!File.Exists(path))
                {
                    return CaseVerdict.Fail("WenSettings.cs not found");
                }

                var text = File.ReadAllText(path);
                var version = Regex.Match(text, @"CurrentVersion\s*=\s*(?<v>\d+)\s*;");

                if (!version.Success)
                {
                    return CaseVerdict.Fail("could not read CurrentVersion");
                }

                var problems = new List<string>();
                int declared = int.Parse(version.Groups["v"].Value);
                if (declared != 2)
                {
                    problems.Add($"CurrentVersion is {declared}, expected 2");
                }

                if (!text.Contains("public List<PluginChainSnapshot> Chains", StringComparison.Ordinal))
                {
                    problems.Add("Chains is not declared");
                }

                if (!text.Contains("public string? StateBlob", StringComparison.Ordinal))
                {
                    problems.Add("StateBlob is not declared");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("version 2, Chains and StateBlob declared")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-6-STA-002",
            "C-3 holds: the master volume is not part of the snapshot",
            CaseKind.Static,
            "The settings model and the snapshot model exist.",
            "Scan both for a master volume field.",
            "Neither carries a master volume, and neither writes one.",
            ctx =>
            {
                var files = new[]
                {
                    Path.Combine(ctx.ProductProjectDirectory, "Core", "Settings", "WenSettings.cs"),
                    Path.Combine(ctx.ProductProjectDirectory, "Core", "Settings", "PluginSnapshot.cs"),
                    Path.Combine(ctx.ProductProjectDirectory, "Core", "Plugins", "PluginSnapshotService.cs"),
                };

                var problems = new List<string>();
                foreach (var file in files)
                {
                    if (!File.Exists(file))
                    {
                        problems.Add($"{Path.GetFileName(file)} not found");
                        continue;
                    }

                    var text = File.ReadAllText(file);
                    if (text.Contains("MasterVolume", StringComparison.Ordinal)
                        || text.Contains("EndpointVolume", StringComparison.Ordinal))
                    {
                        problems.Add($"{Path.GetFileName(file)} carries a master volume");
                    }
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("no master volume in the settings or the snapshot")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-6-STA-003",
            "The atomic write and the no-BOM encoding survive the version change",
            CaseKind.Static,
            "Core/Settings/SettingsStore.cs exists.",
            "Read the write path.",
            "It still writes a temporary file, replaces it, falls back to copy, and encodes without a BOM.",
            ctx =>
            {
                var path = Path.Combine(ctx.ProductProjectDirectory, "Core", "Settings", "SettingsStore.cs");
                if (!File.Exists(path))
                {
                    return CaseVerdict.Fail("SettingsStore.cs not found");
                }

                var text = File.ReadAllText(path);
                var problems = new List<string>();

                if (!text.Contains("SettingsPath + \".tmp\"", StringComparison.Ordinal))
                {
                    problems.Add("the temporary file is gone");
                }

                if (!text.Contains("File.Replace(", StringComparison.Ordinal))
                {
                    problems.Add("the atomic replace is gone");
                }

                if (!text.Contains("ignoreMetadataErrors: true", StringComparison.Ordinal))
                {
                    problems.Add("the replace no longer tolerates metadata errors");
                }

                if (!text.Contains("File.Copy(temporary, SettingsPath, overwrite: true)", StringComparison.Ordinal))
                {
                    problems.Add("the copy fallback is gone");
                }

                if (!text.Contains("encoderShouldEmitUTF8Identifier: false", StringComparison.Ordinal))
                {
                    problems.Add("the file is no longer written without a BOM");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("temp file, atomic replace, copy fallback, UTF-8 without BOM")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-6-STA-004",
            "The snapshot's limits are the ones the stage route states",
            CaseKind.Static,
            "Core/Settings/PluginSnapshot.cs exists.",
            "Read the caps.",
            "1 MiB per plugin, 16 MiB inline, 64 chains, 64 plugins per chain, and a named sidecar.",
            ctx =>
            {
                var path = Path.Combine(ctx.ProductProjectDirectory, "Core", "Settings", "PluginSnapshot.cs");
                if (!File.Exists(path))
                {
                    return CaseVerdict.Fail("PluginSnapshot.cs not found");
                }

                var text = File.ReadAllText(path);
                var problems = new List<string>();

                void Check(string name, int expected)
                {
                    var match = Regex.Match(text, name + @"\s*=\s*(?<v>[^;]+);");
                    if (!match.Success)
                    {
                        problems.Add($"{name} is not declared");
                        return;
                    }

                    var expression = match.Groups["v"].Value.Replace(" ", string.Empty);
                    int value;
                    try
                    {
                        value = expression.Contains('*')
                            ? expression.Split('*').Aggregate(1, (a, b) => a * int.Parse(b))
                            : int.Parse(expression);
                    }
                    catch (FormatException)
                    {
                        problems.Add($"{name} is not a plain integer: {expression}");
                        return;
                    }

                    if (value != expected)
                    {
                        problems.Add($"{name} is {value}, expected {expected}");
                    }
                }

                Check("MaxStateBytesPerPlugin", 1024 * 1024);
                Check("MaxInlineStateBytes", 16 * 1024 * 1024);
                Check("MaxChains", 64);
                Check("MaxPluginsPerChain", 64);

                if (!text.Contains("pluginstate.bin", StringComparison.Ordinal))
                {
                    problems.Add("the sidecar has no name");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("1 MiB / 16 MiB / 64 / 64, sidecar pluginstate.bin")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        // ================= Model: migration =================

        yield return new TestCase(
            "V2-6-SNAP-001",
            "A version 1 file migrates without losing a single value",
            CaseKind.Model,
            "A hand-written version 1 settings file.",
            "Load it, compare every V1 field, then flush and read the version back.",
            "Every V1 value is identical, the chains are empty, and the file is rewritten as version 2.",
            ctx => InScratchDirectory(ctx, "migrate", directory =>
            {
                var v1 = """
                    {
                      "Version": 1,
                      "StartupEnabled": false,
                      "LastUiMode": "Full",
                      "FullWindow": { "X": 100, "Y": 200, "Width": 900, "Height": 600 },
                      "SavedUtc": "2026-10-01T10:00:00Z",
                      "Apps": [
                        { "Key": "app:one", "Name": "One", "Volume": 0.42, "Mute": true },
                        { "Key": "app:two", "Name": "Two", "Volume": 0.8, "Mute": false }
                      ]
                    }
                    """;

                File.WriteAllText(Path.Combine(directory, SettingsStore.FileName), v1);

                using var store = SettingsStore.Load(ctx.Dispatcher, directory);
                var settings = store.Settings;

                var problems = new List<string>();

                if (settings.Version != WenSettings.CurrentVersion)
                {
                    problems.Add($"the in-memory version is {settings.Version}, expected "
                        + WenSettings.CurrentVersion);
                }

                if (settings.LoadedVersion != 1)
                {
                    problems.Add($"the file was recorded as version {settings.LoadedVersion}, expected 1");
                }

                if (settings.StartupEnabled)
                {
                    problems.Add("StartupEnabled was lost");
                }

                if (settings.LastUiMode != UiMode.Full)
                {
                    problems.Add($"LastUiMode is {settings.LastUiMode}, expected Full");
                }

                if (settings.FullWindow is not { X: 100, Y: 200, Width: 900, Height: 600 })
                {
                    problems.Add("FullWindow was lost");
                }

                if (settings.Apps.Count != 2)
                {
                    problems.Add($"{settings.Apps.Count} app(s) survived, expected 2");
                }
                else
                {
                    if (Math.Abs(settings.Apps[0].Volume - 0.42f) > 1e-4f || !settings.Apps[0].Mute)
                    {
                        problems.Add("the first application's value changed");
                    }

                    if (settings.Apps[1].Key != "app:two")
                    {
                        problems.Add("the second application's key changed");
                    }
                }

                if (settings.Chains.Count != 0)
                {
                    problems.Add("a version 1 file produced chains");
                }

                if (settings.LoadState != SettingsLoadState.Loaded)
                {
                    problems.Add($"LoadState is {settings.LoadState}, expected Loaded");
                }

                if (settings.LoadNote is null || !settings.LoadNote.Contains("migrated", StringComparison.Ordinal))
                {
                    problems.Add($"the migration was not recorded: {settings.LoadNote ?? "(null)"}");
                }

                store.Flush();

                var rewritten = File.ReadAllText(Path.Combine(directory, SettingsStore.FileName));
                if (!Regex.IsMatch(rewritten, @"""Version"":\s*2"))
                {
                    problems.Add("the file was not rewritten as version 2");
                }

                if (!rewritten.Contains("app:one", StringComparison.Ordinal))
                {
                    problems.Add("the application settings did not survive the re-save");
                }

                var evidence = JsonSerializer.Serialize(new
                {
                    loadedVersion = settings.LoadedVersion,
                    inMemoryVersion = settings.Version,
                    apps = settings.Apps.Count,
                    chains = settings.Chains.Count,
                    note = settings.LoadNote,
                    rewrittenHasVersion2 = Regex.IsMatch(rewritten, @"""Version"":\s*2"),
                });

                ctx.WriteEvidence("V2-6-migration.json", evidence);

                return problems.Count == 0
                    ? CaseVerdict.Pass("every V1 value preserved, chains empty, file rewritten as version 2", evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            }));

        yield return new TestCase(
            "V2-6-SNAP-002",
            "A version from a newer WEN is never written over",
            CaseKind.Model,
            "A settings file declaring version 3.",
            "Load it and flush.",
            "CanSave is false, the state is NewerVersion, and the file is byte-identical afterwards.",
            ctx => InScratchDirectory(ctx, "newer", directory =>
            {
                var path = Path.Combine(directory, SettingsStore.FileName);
                var future = """
                    { "Version": 3, "StartupEnabled": true, "Apps": [] }
                    """;
                File.WriteAllText(path, future);

                using var store = SettingsStore.Load(ctx.Dispatcher, directory);
                var settings = store.Settings;

                var problems = new List<string>();
                if (settings.CanSave)
                {
                    problems.Add("CanSave is true for a newer-version file");
                }

                if (settings.LoadState != SettingsLoadState.NewerVersion)
                {
                    problems.Add($"LoadState is {settings.LoadState}, expected NewerVersion");
                }

                var flushResult = store.Flush();
                var after = File.ReadAllText(path);

                if (after != future)
                {
                    problems.Add("the newer file was modified");
                }

                if (!flushResult)
                {
                    problems.Add("Flush reported failure for a file it correctly declined to write");
                }

                var evidence = JsonSerializer.Serialize(new
                {
                    canSave = settings.CanSave,
                    loadState = settings.LoadState.ToString(),
                    unchanged = after == future,
                });

                ctx.WriteEvidence("V2-6-newer-version.json", evidence);

                return problems.Count == 0
                    ? CaseVerdict.Pass("CanSave false, NewerVersion, file untouched", evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            }));

        // ================= Model: fidelity =================

        yield return new TestCase(
            "V2-6-SNAP-003",
            "D-23/D-24 — save, change, restore: 0.5 goes to 0.9 and comes back as 0.5",
            CaseKind.Model,
            "One track with a plugin that serialises a single value.",
            "Capture, flush, reload, change the value, apply.",
            "The value is 0.5 again, and the restore is counted as one success.",
            ctx => InScratchDirectory(ctx, "roundtrip", directory =>
            {
                var problems = new List<string>();

                using var mix = new MixGraph(Stereo());
                var track = mix.AddTrack("app:roundtrip");
                var stage = new StatefulStage("Gain", 0.5f);
                track.Chain.Append("gain", stage);
                mix.Replan();

                var service = new PluginSnapshotService();

                int captured;
                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                {
                    service.Capture(mix, store);
                    captured = store.Settings.Chains.Count;
                    store.Flush();
                }

                stage.Value = 0.9f;

                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                {
                    service.ResetDiagnostics();
                    service.Apply(mix, store);
                }

                if (captured != 2)
                {
                    problems.Add($"{captured} chain(s) captured, expected 2 (one track and the master)");
                }

                if (Math.Abs(stage.Value - 0.5f) > 1e-4f)
                {
                    problems.Add($"the value came back as {stage.Value:0.####}, expected 0.5");
                }

                if (service.RestoredPlugins != 1)
                {
                    problems.Add($"{service.RestoredPlugins} plugin(s) restored, expected 1");
                }

                var evidence = JsonSerializer.Serialize(new
                {
                    captured,
                    valueAfterRestore = stage.Value,
                    restoredPlugins = service.RestoredPlugins,
                    capturedStateBytes = service.CapturedStateBytes,
                });

                ctx.WriteEvidence("V2-6-roundtrip.json", evidence);

                return problems.Count == 0
                    ? CaseVerdict.Pass("0.5 -> 0.9 -> 0.5 across a save and a reload", evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            }));

        yield return new TestCase(
            "V2-6-SNAP-004",
            "A preset larger than 1 MiB is truncated, and the truncation is reported",
            CaseKind.Model,
            "One plugin claiming a 2 MiB preset.",
            "Capture and read the recorded length, the flag and the notes.",
            "Exactly 1 MiB is stored, the slot is marked truncated, and a note names the plugin.",
            ctx => InScratchDirectory(ctx, "truncate", directory =>
            {
                using var mix = new MixGraph(Stereo());
                var track = mix.AddTrack("app:huge");
                var stage = new StatefulStage("Huge") { PayloadSize = 2 * 1024 * 1024 };
                track.Chain.Append("huge", stage);
                mix.Replan();

                var service = new PluginSnapshotService();
                using var store = SettingsStore.Load(ctx.Dispatcher, directory);
                service.Capture(mix, store);

                var saved = store.Settings.Chains[0].Plugins[0];
                var problems = new List<string>();

                if (saved.StateBytes != PluginSnapshotCaps.MaxStateBytesPerPlugin)
                {
                    problems.Add($"{saved.StateBytes} byte(s) stored, expected "
                        + PluginSnapshotCaps.MaxStateBytesPerPlugin);
                }

                if (!saved.StateTruncated)
                {
                    problems.Add("the slot is not marked truncated");
                }

                if (service.TruncatedPlugins != 1)
                {
                    problems.Add($"{service.TruncatedPlugins} truncation(s) counted, expected 1");
                }

                if (!service.Notes.Any(n => n.Contains("truncated", StringComparison.Ordinal)))
                {
                    problems.Add("no note mentions the truncation");
                }

                var evidence = JsonSerializer.Serialize(new
                {
                    declared = 2 * 1024 * 1024,
                    stored = saved.StateBytes,
                    truncated = saved.StateTruncated,
                    notes = service.Notes.ToArray(),
                });

                ctx.WriteEvidence("V2-6-truncation.json", evidence);

                return problems.Count == 0
                    ? CaseVerdict.Pass($"2 MiB cut to {saved.StateBytes} byte(s) and reported", evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            }));

        yield return new TestCase(
            "V2-6-SNAP-005",
            "Presets beyond the inline budget move to the sidecar, and the JSON stops carrying them",
            CaseKind.Model,
            "Thirteen plugins each claiming a 1 MiB preset, so the base64 payload exceeds 16 MiB.",
            "Capture, flush, inspect both files, then reload and apply.",
            "The JSON references pluginstate.bin, the sidecar holds the payloads, and a reload restores them.",
            ctx => InScratchDirectory(ctx, "sidecar", directory =>
            {
                const int trackCount = 13;

                using var mix = new MixGraph(Stereo());
                for (int i = 0; i < trackCount; i++)
                {
                    var track = mix.AddTrack($"app:{i}");
                    track.Chain.Append("p", new StatefulStage($"P{i}") { PayloadSize = 1024 * 1024 });
                }

                mix.Replan();

                var service = new PluginSnapshotService();
                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                {
                    service.Capture(mix, store);
                    store.Flush();
                }

                var jsonPath = Path.Combine(directory, SettingsStore.FileName);
                var blobPath = Path.Combine(directory, PluginSnapshotCaps.StateBlobFileName);
                var json = File.ReadAllText(jsonPath);

                var problems = new List<string>();

                if (!service.SplitToSidecar)
                {
                    problems.Add("the capture did not split");
                }

                if (!File.Exists(blobPath))
                {
                    problems.Add("the sidecar was not written");
                }

                if (!json.Contains("\"StateBlob\": \"pluginstate.bin\"", StringComparison.Ordinal))
                {
                    problems.Add("the settings file does not reference the sidecar");
                }

                if (json.Contains("\"StateBase64\": \"", StringComparison.Ordinal))
                {
                    problems.Add("the settings file still carries inline presets");
                }

                long blobBytes = File.Exists(blobPath) ? new FileInfo(blobPath).Length : 0;

                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                {
                    service.ResetDiagnostics();
                    service.Apply(mix, store);
                }

                if (service.RestoredPlugins != trackCount)
                {
                    problems.Add($"{service.RestoredPlugins} plugin(s) restored from the sidecar, "
                        + $"expected {trackCount}");
                }

                var evidence = JsonSerializer.Serialize(new
                {
                    tracks = trackCount,
                    split = service.SplitToSidecar,
                    jsonBytes = new FileInfo(jsonPath).Length,
                    blobBytes,
                    restoredFromSidecar = service.RestoredPlugins,
                    notes = service.Notes.Take(4).ToArray(),
                });

                ctx.WriteEvidence("V2-6-sidecar.json", evidence);

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"JSON {new FileInfo(jsonPath).Length} byte(s), sidecar {blobBytes} byte(s), "
                        + $"{service.RestoredPlugins} preset(s) restored", evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            }));

        yield return new TestCase(
            "V2-6-SNAP-006",
            "A snapshot that fits stays inline, and no sidecar is left behind",
            CaseKind.Model,
            "One plugin with a four-byte preset.",
            "Capture and inspect the settings file.",
            "The preset is inline, StateBlob is null, and no sidecar exists.",
            ctx => InScratchDirectory(ctx, "inline", directory =>
            {
                using var mix = new MixGraph(Stereo());
                var track = mix.AddTrack("app:small");
                track.Chain.Append("gain", new StatefulStage("Gain", 0.25f));
                mix.Replan();

                var service = new PluginSnapshotService();
                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                {
                    service.Capture(mix, store);
                    store.Flush();
                }

                var json = File.ReadAllText(Path.Combine(directory, SettingsStore.FileName));
                var blobPath = Path.Combine(directory, PluginSnapshotCaps.StateBlobFileName);

                var problems = new List<string>();
                if (service.SplitToSidecar)
                {
                    problems.Add("a four-byte preset caused a split");
                }

                if (File.Exists(blobPath))
                {
                    problems.Add("a sidecar exists although nothing was split");
                }

                if (!json.Contains("\"StateBase64\": \"", StringComparison.Ordinal))
                {
                    problems.Add("the preset is not inline");
                }

                if (json.Contains("pluginstate.bin", StringComparison.Ordinal))
                {
                    problems.Add("the settings file references a sidecar it did not write");
                }

                var evidence = JsonSerializer.Serialize(new
                {
                    split = service.SplitToSidecar,
                    sidecarExists = File.Exists(blobPath),
                    inline = json.Contains("\"StateBase64\": \"", StringComparison.Ordinal),
                    jsonBytes = json.Length,
                });

                ctx.WriteEvidence("V2-6-inline.json", evidence);

                return problems.Count == 0
                    ? CaseVerdict.Pass($"preset inline, no sidecar ({json.Length} byte settings file)", evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            }));

        // ================= Model: degradation =================

        yield return new TestCase(
            "V2-6-SNAP-007",
            "A missing plugin, a rejected preset and a good one: only the good one is affected",
            CaseKind.Model,
            "Three saved slots; one removed from the chain, one whose plugin rejects its preset.",
            "Apply the snapshot and read the counters.",
            "One missing, one rejected, one restored — and no exception escapes.",
            ctx => InScratchDirectory(ctx, "degrade", directory =>
            {
                using var mix = new MixGraph(Stereo());
                var track = mix.AddTrack("app:degrade");
                var gone = new StatefulStage("Gone", 0.1f);
                var picky = new StatefulStage("Picky", 0.2f);
                var good = new StatefulStage("Good", 0.3f);
                track.Chain.Append("gone", gone);
                track.Chain.Append("picky", picky);
                track.Chain.Append("good", good);
                mix.Replan();

                var service = new PluginSnapshotService();
                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                {
                    service.Capture(mix, store);
                    store.Flush();
                }

                // The plugin is no longer on the track, and the other one now refuses presets.
                track.Chain.Remove("gone");
                picky.RejectRestore = true;
                picky.Value = 0.99f;
                good.Value = 0.99f;

                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                {
                    service.ResetDiagnostics();
                    service.Apply(mix, store);
                }

                var problems = new List<string>();
                if (service.MissingPlugins != 1)
                {
                    problems.Add($"{service.MissingPlugins} missing plugin(s), expected 1");
                }

                if (service.RejectedStates != 1)
                {
                    problems.Add($"{service.RejectedStates} rejected preset(s), expected 1");
                }

                if (service.RestoredPlugins != 1)
                {
                    problems.Add($"{service.RestoredPlugins} restored plugin(s), expected 1");
                }

                if (Math.Abs(good.Value - 0.3f) > 1e-4f)
                {
                    problems.Add($"the good plugin is at {good.Value:0.####}, expected 0.3");
                }

                if (Math.Abs(picky.Value - 0.99f) > 1e-4f)
                {
                    problems.Add("the rejecting plugin was changed although it refused the preset");
                }

                var evidence = JsonSerializer.Serialize(new
                {
                    missing = service.MissingPlugins,
                    rejected = service.RejectedStates,
                    restored = service.RestoredPlugins,
                    goodValue = good.Value,
                    pickyValue = picky.Value,
                    notes = service.Notes.ToArray(),
                });

                ctx.WriteEvidence("V2-6-degradation.json", evidence);

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        "one missing, one rejected, one restored; the good plugin is back at 0.3",
                        evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            }));

        yield return new TestCase(
            "V2-6-SNAP-008",
            "A deleted sidecar costs the presets and not the chain structure",
            CaseKind.Model,
            "A split snapshot whose sidecar is then removed.",
            "Reload, apply, and read the structure and the counters.",
            "The chains still load, every preset is reported unavailable, and nothing throws.",
            ctx => InScratchDirectory(ctx, "nosidecar", directory =>
            {
                const int trackCount = 13;

                using var mix = new MixGraph(Stereo());
                for (int i = 0; i < trackCount; i++)
                {
                    var track = mix.AddTrack($"app:{i}");
                    track.Chain.Append("p", new StatefulStage($"P{i}") { PayloadSize = 1024 * 1024 });
                }

                mix.Replan();

                var service = new PluginSnapshotService();
                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                {
                    service.Capture(mix, store);
                    store.Flush();
                }

                File.Delete(Path.Combine(directory, PluginSnapshotCaps.StateBlobFileName));

                int chains;
                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                {
                    chains = store.Settings.Chains.Count;
                    service.ResetDiagnostics();
                    service.Apply(mix, store);
                }

                var problems = new List<string>();
                if (chains != trackCount + 1)
                {
                    problems.Add($"{chains} chain(s) loaded, expected {trackCount + 1}");
                }

                if (service.UnavailableStates != trackCount)
                {
                    problems.Add($"{service.UnavailableStates} unavailable preset(s), expected {trackCount}");
                }

                if (service.RestoredPlugins != 0)
                {
                    problems.Add($"{service.RestoredPlugins} plugin(s) restored from a file that does not exist");
                }

                var evidence = JsonSerializer.Serialize(new
                {
                    chainsLoaded = chains,
                    unavailable = service.UnavailableStates,
                    restored = service.RestoredPlugins,
                    notes = service.Notes.Take(3).ToArray(),
                });

                ctx.WriteEvidence("V2-6-missing-sidecar.json", evidence);

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"{chains} chain(s) intact, {service.UnavailableStates} preset(s) reported unavailable",
                        evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            }));

        yield return new TestCase(
            "V2-6-SNAP-009",
            "A truncated sidecar yields the entries before the cut and null after it",
            CaseKind.Model,
            "A split snapshot whose sidecar is cut short.",
            "Reload, apply, and compare the restored count with the damaged one.",
            "Some presets restore, the damaged ones are reported unavailable, and the file still loads.",
            ctx => InScratchDirectory(ctx, "shortsidecar", directory =>
            {
                const int trackCount = 13;
                const int entryBytes = 1024 * 1024;

                using var mix = new MixGraph(Stereo());
                for (int i = 0; i < trackCount; i++)
                {
                    var track = mix.AddTrack($"app:{i}");
                    track.Chain.Append("p", new StatefulStage($"P{i}") { PayloadSize = entryBytes });
                }

                mix.Replan();

                var service = new PluginSnapshotService();
                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                {
                    service.Capture(mix, store);
                    store.Flush();
                }

                var blobPath = Path.Combine(directory, PluginSnapshotCaps.StateBlobFileName);
                var length = new FileInfo(blobPath).Length;

                // Cut two and a half entries off the end.
                using (var stream = new FileStream(blobPath, FileMode.Open, FileAccess.Write))
                {
                    stream.SetLength(Math.Max(0, length - ((2 * entryBytes) + (entryBytes / 2))));
                }

                int restored;
                int unavailable;
                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                {
                    service.ResetDiagnostics();
                    service.Apply(mix, store);
                    restored = service.RestoredPlugins;
                    unavailable = service.UnavailableStates;
                }

                var problems = new List<string>();
                if (restored + unavailable != trackCount)
                {
                    problems.Add($"{restored} restored and {unavailable} unavailable do not add up to "
                        + $"{trackCount}");
                }

                if (restored == 0)
                {
                    problems.Add("no preset survived a cut that left ten entries intact");
                }

                if (unavailable == 0)
                {
                    problems.Add("no preset was reported unavailable although three were cut");
                }

                var evidence = JsonSerializer.Serialize(new
                {
                    entries = trackCount,
                    originalBytes = length,
                    cutTo = length - ((2 * entryBytes) + (entryBytes / 2)),
                    restored,
                    unavailable,
                });

                ctx.WriteEvidence("V2-6-truncated-sidecar.json", evidence);

                return problems.Count == 0
                    ? CaseVerdict.Pass($"{restored} restored, {unavailable} unavailable, file still loaded", evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            }));

        yield return new TestCase(
            "V2-6-SNAP-010",
            "A plugin that does not serialise still gets its place in the chain recorded",
            CaseKind.Model,
            "One track carrying a plain stage that is not a plugin.",
            "Capture and read the recorded slot.",
            "The slot is recorded with no preset, and the capture counts it as stateless rather than failing.",
            ctx => InScratchDirectory(ctx, "stateless", directory =>
            {
                using var mix = new MixGraph(Stereo());
                var track = mix.AddTrack("app:plain");
                track.Chain.Append("plain", new PlainStage());
                mix.Replan();

                var service = new PluginSnapshotService();
                using var store = SettingsStore.Load(ctx.Dispatcher, directory);
                service.Capture(mix, store);

                var saved = store.Settings.Chains[0];
                var problems = new List<string>();

                if (saved.Plugins.Count != 1)
                {
                    problems.Add($"{saved.Plugins.Count} slot(s) recorded, expected 1");
                }
                else
                {
                    if (saved.Plugins[0].HasState)
                    {
                        problems.Add("a stateless stage was recorded with a preset");
                    }

                    if (saved.Plugins[0].InstanceKey != "plain")
                    {
                        problems.Add("the slot key was not recorded");
                    }
                }

                if (service.PluginsWithoutState != 1)
                {
                    problems.Add($"{service.PluginsWithoutState} stateless plugin(s), expected 1");
                }

                var evidence = JsonSerializer.Serialize(new
                {
                    slots = saved.Plugins.Count,
                    hasState = saved.Plugins.Count > 0 && saved.Plugins[0].HasState,
                    stateless = service.PluginsWithoutState,
                });

                ctx.WriteEvidence("V2-6-stateless.json", evidence);

                return problems.Count == 0
                    ? CaseVerdict.Pass("the slot is recorded without a preset", evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            }));

        yield return new TestCase(
            "V2-6-SNAP-011",
            "The sanitiser drops what it cannot use and never lets it cost the whole file",
            CaseKind.Model,
            "A settings object with duplicate track keys, an empty key, a lying state length and 80 plugins.",
            "Sanitise and read what survived.",
            "One chain, 64 plugins, the lying preset dropped, and the duplicates gone.",
            ctx =>
            {
                var settings = new WenSettings
                {
                    Chains =
                    [
                        new PluginChainSnapshot
                        {
                            TrackKey = "app:one",
                            Plugins = BuildLyingSlots(),
                        },
                        new PluginChainSnapshot { TrackKey = "app:one" },
                        new PluginChainSnapshot { TrackKey = "  " },
                    ],
                };

                settings.Sanitize();

                var problems = new List<string>();
                if (settings.Chains.Count != 1)
                {
                    problems.Add($"{settings.Chains.Count} chain(s) survived, expected 1");
                }

                var chain = settings.Chains[0];
                if (chain.Plugins.Count != PluginSnapshotCaps.MaxPluginsPerChain)
                {
                    problems.Add($"{chain.Plugins.Count} plugin(s) survived, expected "
                        + PluginSnapshotCaps.MaxPluginsPerChain);
                }

                var liar = chain.Find("liar");
                if (liar is not null && liar.HasState)
                {
                    problems.Add("a preset whose declared length disagreed with its payload was kept");
                }

                var honest = chain.Find("honest");
                if (honest is null || !honest.HasState)
                {
                    problems.Add("a valid preset was dropped");
                }

                var evidence = JsonSerializer.Serialize(new
                {
                    chains = settings.Chains.Count,
                    plugins = chain.Plugins.Count,
                    liarHasState = liar?.HasState ?? false,
                    honestHasState = honest?.HasState ?? false,
                });

                ctx.WriteEvidence("V2-6-sanitizer.json", evidence);

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"1 chain, {chain.Plugins.Count} plugins, the inconsistent preset dropped, "
                        + "the valid one kept", evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            });

        yield return new TestCase(
            "V2-6-SNAP-012",
            "The snapshot carries no state that only means something inside a running process",
            CaseKind.Static,
            "Core/Settings/PluginSnapshot.cs exists.",
            "Scan the model for latency figures, tail counters and session identifiers.",
            "None of them is present: they are consequences of running, not settings.",
            ctx =>
            {
                var path = Path.Combine(ctx.ProductProjectDirectory, "Core", "Settings", "PluginSnapshot.cs");
                if (!File.Exists(path))
                {
                    return CaseVerdict.Fail("PluginSnapshot.cs not found");
                }

                var text = File.ReadAllText(path);
                var forbidden = new[]
                {
                    "LatencySamples",
                    "TailBlocks",
                    "SessionInstanceId",
                    "ChildProcessId",
                    "ProcessId",
                };

                var found = forbidden.Where(token => text.Contains(token, StringComparison.Ordinal)).ToList();

                return found.Count == 0
                    ? CaseVerdict.Pass("no latency, tail, session or process identifier in the snapshot")
                    : CaseVerdict.Fail("the snapshot carries: " + string.Join(", ", found));
            });
    }

    // ---------------------------------------------------------------------
    // helpers
    // ---------------------------------------------------------------------

    /// <summary>
    /// Runs a case in its own scratch directory and removes it afterwards.
    /// </summary>
    /// <remarks>
    /// The product's data directory is never used here. A verification run that wrote to the user's
    /// own <c>settings.json</c> would be a test that damages what it is testing.
    /// </remarks>
    private static CaseVerdict InScratchDirectory(
        VerifyContext ctx,
        string label,
        Func<string, CaseVerdict> body)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "wenbusverify-v26-" + label + "-" + Guid.NewGuid().ToString("N")[..8]);

        try
        {
            Directory.CreateDirectory(directory);
            return body(directory);
        }
        catch (Exception ex)
        {
            return CaseVerdict.Fail($"unhandled {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
            catch
            {
                // A leftover scratch directory is not a verification failure.
            }
        }
    }

    /// <summary>Eighty slots, one of which lies about the length of its preset.</summary>
    private static List<PluginSlotSnapshot> BuildLyingSlots()
    {
        var slots = new List<PluginSlotSnapshot>();

        for (int i = 0; i < 80; i++)
        {
            var payload = new byte[] { 1, 2, 3, 4 };
            slots.Add(new PluginSlotSnapshot
            {
                InstanceKey = i == 1 ? "liar" : i == 2 ? "honest" : $"p{i}",
                DisplayName = $"P{i}",
                StateBytes = i == 1 ? 64 : payload.Length,
                StateBase64 = Convert.ToBase64String(payload),
            });
        }

        return slots;
    }

    // ---------------------------------------------------------------------
    // test doubles
    // ---------------------------------------------------------------------

    /// <summary>
    /// A plugin that serialises one value, and can be told to refuse a preset.
    /// </summary>
    /// <remarks>
    /// A four-byte payload rather than a real VST3 preset, because the property under test is the
    /// snapshot's bookkeeping — that the bytes that went in are the bytes that come back, and that a
    /// refusal is contained. A real plugin is exercised by the V2-3 runtime cases.
    /// </remarks>
    private sealed class StatefulStage : DspStage, IPluginStateStage
    {
        private readonly string _name;

        public StatefulStage(string name, float value = 0f)
        {
            _name = name;
            Value = value;
        }

        public override string Name => _name;

        /// <summary>Pass-through: this double exists for its preset, not for its audio.</summary>
        public override void Process(float[] buffer, int offset, int frames)
        {
        }

        public string? PluginBinaryPath => "/fixture/stateful.vst3";

        public string? PluginClassId => "00112233445566778899aabbccddeeff";

        /// <summary>When above zero, the stage claims a payload of exactly this many bytes.</summary>
        public int PayloadSize { get; init; }

        public bool RejectRestore { get; set; }

        public float Value { get; set; }

        public int RestoreCount { get; private set; }

        public byte[]? CaptureState()
        {
            if (PayloadSize > 0)
            {
                var payload = new byte[PayloadSize];
                payload[0] = 0x5A;
                payload[^1] = 0xA5;
                return payload;
            }

            return BitConverter.GetBytes(Value);
        }

        public bool RestoreState(byte[] state)
        {
            RestoreCount++;

            if (RejectRestore)
            {
                return false;
            }

            if (state.Length == sizeof(float))
            {
                Value = BitConverter.ToSingle(state);
            }

            return true;
        }
    }

    /// <summary>A stage that is not a plugin: it has no preset and no identity to reload.</summary>
    private sealed class PlainStage : DspStage
    {
        public override string Name => "Plain";

        public override void Process(float[] buffer, int offset, int frames)
        {
        }
    }
}
