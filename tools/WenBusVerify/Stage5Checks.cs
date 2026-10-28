using System.Text;
using System.Text.Json;
using WenAudioBus.Core.Apps;
using WenAudioBus.Core.Audio;
using WenAudioBus.Core.Settings;

namespace WenBusVerify;

/// <summary>
/// Stage 5 — snapshot, persistence and lifetime. Every store case runs against
/// a scratch directory under the verifier's own output folder, never against
/// the product's real data directory, so no user setting can be read or written
/// by this suite.
/// </summary>
/// <remarks>
/// The store cases are marked Runtime because they perform real file I/O
/// (create, replace, recover). No audio device is involved.
/// </remarks>
internal static class Stage5Checks
{
    private const string ExeA = @"C:\apps\alpha\player.exe";
    private const string ExeB = @"C:\apps\beta\player.exe";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static IEnumerable<TestCase> All()
    {
        // ================= Static: persistence design =================

        yield return new TestCase(
            "S5-STA-001",
            "The scratch-directory seam is test-only and the product never uses it",
            CaseKind.Static,
            "App.xaml.cs and Core/Settings/SettingsStore.cs present.",
            "Read the product's load call and scan src for any custom-directory load.",
            "The product loads with the single-argument Load and no product file passes a directory.",
            ctx => SeamIsTestOnly(ctx));

        yield return new TestCase(
            "S5-STA-002",
            "The snapshot carries application-level data only",
            CaseKind.Static,
            "Core/Settings/WenSettings.cs present.",
            "Look for any master-volume field in the persisted model, and check how an output "
            + "device is remembered if one is.",
            "No level is persisted (ruling C-3). V3-3's remembered output device is allowed as an "
            + "id, and nothing else about a device is.",
            ctx => SnapshotScope(ctx));

        yield return new TestCase(
            "S5-STA-003",
            "Saving is atomic and keeps the previous good file as a backup",
            CaseKind.Static,
            "Core/Settings/SettingsStore.cs present.",
            "Read the write path.",
            "Content goes to a .tmp file, then File.Replace with a backup, with a copy+delete fallback and a move for the first write.",
            ctx => RequireContains("SettingsStore.cs", Source(ctx, "Core", "Settings", "SettingsStore.cs"),
                "SettingsPath + \".tmp\"",
                "File.Replace(temporary, SettingsPath, BackupPath",
                "File.Copy(temporary, SettingsPath, overwrite: true)",
                "File.Move(temporary, SettingsPath)"));

        yield return new TestCase(
            "S5-STA-004",
            "The settings file is UTF-8 without a byte-order mark",
            CaseKind.Static,
            "Core/Settings/SettingsStore.cs present.",
            "Read the encoding used for the file.",
            "A UTF-8 encoding with the BOM suppressed is used.",
            ctx => RequireContains("SettingsStore.cs", Source(ctx, "Core", "Settings", "SettingsStore.cs"),
                "encoderShouldEmitUTF8Identifier: false"));

        yield return new TestCase(
            "S5-STA-005",
            "Writes are coalesced by a one-shot timer and flushed on exit",
            CaseKind.Static,
            "SettingsStore.cs and App.xaml.cs present.",
            "Read the delay, the timer arming and the exit path.",
            "A 1.5 s one-shot timer coalesces writes and OnExit flushes synchronously.",
            ctx =>
            {
                var store = RequireContains("SettingsStore.cs", Source(ctx, "Core", "Settings", "SettingsStore.cs"),
                    "TimeSpan.FromSeconds(1.5)", "Interval = SaveDelay", "_timer.Stop();", "_timer.Start();");
                if (store.Outcome != Outcome.Pass)
                {
                    return store;
                }

                return RequireContains("App.xaml.cs", Source(ctx, "App.xaml.cs"),
                    "protected override void OnExit(ExitEventArgs e)", "_settings?.Flush();");
            });

        yield return new TestCase(
            "S5-STA-006",
            "A file from a newer version is never overwritten",
            CaseKind.Static,
            "Core/Settings/SettingsStore.cs present.",
            "Read the version guard in the reader.",
            "A higher file version clears CanSave and the writer refuses to write.",
            ctx => RequireContains("SettingsStore.cs", Source(ctx, "Core", "Settings", "SettingsStore.cs"),
                "parsed.Version > WenSettings.CurrentVersion", "target.CanSave = false;"));

        yield return new TestCase(
            "S5-STA-007",
            "Restore is one-shot per session instance and has no timer",
            CaseKind.Static,
            "Core/Settings/SnapshotRestore.cs present.",
            "Read the restored-session set and look for any timer.",
            "Restored sessions are keyed by instance id and nothing in the type polls.",
            ctx =>
            {
                var text = Source(ctx, "Core", "Settings", "SnapshotRestore.cs");
                var required = RequireContains("SnapshotRestore.cs", text,
                    "_restoredSessions.Contains(row.InstanceId)", "_restoredSessions.Add(row.InstanceId);");
                if (required.Outcome != Outcome.Pass)
                {
                    return required;
                }

                return text!.Contains("Timer", StringComparison.Ordinal)
                    ? CaseVerdict.Fail("SnapshotRestore uses a timer")
                    : CaseVerdict.Pass("keyed by session instance id; no timer");
            });

        yield return new TestCase(
            "S5-STA-008",
            "A multi-session application is restored on every session, and only an unwritable one is skipped",
            CaseKind.Static,
            "Core/Settings/SnapshotRestore.cs present.",
            "Read the multi-session branch.",
            "V3-1: the saved value is applied to each writable session row in turn, and an "
            + "application with no writable session is counted and skipped before any write.",
            ctx => RequireContains("SnapshotRestore.cs", Source(ctx, "Core", "Settings", "SnapshotRestore.cs"),
                "app.SessionRows.Where(row => row.IsControllable)",
                "MultiSessionSkipCount = multiSession;"));

        yield return new TestCase(
            "S5-STA-009",
            "A failed restore is counted and never recorded as done",
            CaseKind.Static,
            "Core/Settings/SnapshotRestore.cs present.",
            "Read the success and failure branches of the restore write.",
            "Success adds the instance to the restored set; failure increments the failure counter and writes nothing.",
            ctx => RequireContains("SnapshotRestore.cs", Source(ctx, "Core", "Settings", "SnapshotRestore.cs"),
                "_restoredSessions.Add(row.InstanceId);", "RestoreFailureCount++;", "Deliberately not recorded on this pass"));

        yield return new TestCase(
            "S5-STA-010",
            "Loading and saving never throw",
            CaseKind.Static,
            "Core/Settings/SettingsStore.cs present.",
            "Read the reader and writer error handling.",
            "A malformed file is caught and a failed write is counted instead of propagated.",
            ctx => RequireContains("SettingsStore.cs", Source(ctx, "Core", "Settings", "SettingsStore.cs"),
                "catch (JsonException ex)", "SaveFailureCount++;", "LastSaveError = error;"));

        yield return new TestCase(
            "S5-STA-011",
            "Values off disk are bounded before they are trusted",
            CaseKind.Static,
            "Core/Settings/WenSettings.cs present.",
            "Read the volume clamp and the window-geometry bounds.",
            "A non-finite stored volume becomes full volume and geometry is bounded to [200, 20000].",
            ctx => RequireContains("WenSettings.cs", Source(ctx, "Core", "Settings", "WenSettings.cs"),
                "private const int MinSize = 200;", "private const int MaxSize = 20000;", "return 1f;"));

        yield return new TestCase(
            "S5-STA-012",
            "Duplicate and unusable stored entries are dropped, not the whole file",
            CaseKind.Static,
            "Core/Settings/WenSettings.cs present.",
            "Read Sanitize.",
            "Entries with an empty or duplicate key are skipped and the rest is kept.",
            ctx => RequireContains("WenSettings.cs", Source(ctx, "Core", "Settings", "WenSettings.cs"),
                "if (string.IsNullOrEmpty(key) || !seen.Add(key))", "if (kept.Count >= MaxStoredApps)"));

        // ================= Model: pure snapshot rules =================

        yield return new TestCase(
            "S5-MOD-001",
            "A stored volume is clamped, and an unreadable one becomes full volume",
            CaseKind.Model,
            "None.",
            "Clamp NaN, infinities and out-of-range values.",
            "NaN and infinities become 1.0; values below 0 become 0 and above 1 become 1.",
            ctx =>
            {
                var nan = WenSettings.ClampVolume(float.NaN);
                var posInf = WenSettings.ClampVolume(float.PositiveInfinity);
                var negInf = WenSettings.ClampVolume(float.NegativeInfinity);
                var below = WenSettings.ClampVolume(-2f);
                var mid = WenSettings.ClampVolume(0.37f);
                var above = WenSettings.ClampVolume(2f);

                var ok = Math.Abs(nan - 1f) < 1e-6f && Math.Abs(posInf - 1f) < 1e-6f && Math.Abs(negInf - 1f) < 1e-6f
                      && Math.Abs(below) < 1e-6f && Math.Abs(mid - 0.37f) < 1e-6f && Math.Abs(above - 1f) < 1e-6f;

                return ok
                    ? CaseVerdict.Pass($"NaN -> {nan}, +inf -> {posInf}, -inf -> {negInf}, -2 -> {below}, 0.37 -> {mid}, 2 -> {above}")
                    : CaseVerdict.Fail($"unexpected: {nan}, {posInf}, {negInf}, {below}, {mid}, {above}");
            });

        yield return new TestCase(
            "S5-MOD-002",
            "Sanitize drops empty and duplicate keys, clamps values and bounds the list",
            CaseKind.Model,
            "None.",
            "Build a snapshot with a null entry, an empty key, a duplicate key, an out-of-range volume and an over-long name, then sanitize.",
            "Only the distinct usable entries survive, clamped and truncated.",
            ctx =>
            {
                var settings = new WenSettings
                {
                    Apps =
                    [
                        null!,
                        new AppSetting { Key = "  ", Volume = 0.5f },
                        new AppSetting { Key = "exe:a", Name = "A", Volume = -3f },
                        new AppSetting { Key = "exe:a", Name = "duplicate", Volume = 0.9f },
                        new AppSetting { Key = "exe:b", Name = new string('x', 200), Volume = 4f },
                    ],
                };

                settings.Sanitize();

                if (settings.Apps.Count != 2)
                {
                    return CaseVerdict.Fail($"{settings.Apps.Count} entries survived, expected 2");
                }

                var a = settings.Find("exe:a")!;
                var b = settings.Find("exe:b")!;

                if (Math.Abs(a.Volume) > 1e-6f || a.Name != "A")
                {
                    return CaseVerdict.Fail($"exe:a kept volume {a.Volume}, name {a.Name}");
                }

                if (Math.Abs(b.Volume - 1f) > 1e-6f || b.Name?.Length != 128)
                {
                    return CaseVerdict.Fail($"exe:b volume {b.Volume}, name length {b.Name?.Length}");
                }

                return CaseVerdict.Pass($"2 entries kept; exe:a clamped to {a.Volume}, exe:b clamped to {b.Volume} with a {b.Name!.Length}-char name");
            });

        yield return new TestCase(
            "S5-MOD-003",
            "Application lookup is an exact, case-sensitive key match",
            CaseKind.Model,
            "None.",
            "Look up a present key, a differently-cased key and a missing key.",
            "Only the exact key is found.",
            ctx =>
            {
                var settings = new WenSettings { Apps = [new AppSetting { Key = "exe:a", Volume = 0.3f }] };

                var exact = settings.Find("exe:a");
                var cased = settings.Find("EXE:A");
                var missing = settings.Find("exe:z");

                return exact is not null && cased is null && missing is null
                    ? CaseVerdict.Pass("exact match found; different case and missing key both return null")
                    : CaseVerdict.Fail($"exact={exact is not null}, cased={cased is not null}, missing={missing is not null}");
            });

        yield return new TestCase(
            "S5-MOD-004",
            "Stored window geometry is rejected when it is unusable",
            CaseKind.Model,
            "None.",
            "Sanitize null, too-small, too-large and off-the-scale rectangles.",
            "Unusable rectangles become null; a sane rectangle is kept as-is.",
            ctx =>
            {
                var none = WindowGeometry.Sanitized(null);
                var tiny = WindowGeometry.Sanitized(new WindowGeometry { X = 0, Y = 0, Width = 100, Height = 100 });
                var huge = WindowGeometry.Sanitized(new WindowGeometry { X = 0, Y = 0, Width = 30000, Height = 600 });
                var wild = WindowGeometry.Sanitized(new WindowGeometry { X = 99999, Y = 0, Width = 800, Height = 600 });
                var good = WindowGeometry.Sanitized(new WindowGeometry { X = 100, Y = 120, Width = 900, Height = 640 });

                var ok = none is null && tiny is null && huge is null && wild is null
                      && good is { X: 100, Y: 120, Width: 900, Height: 640 };

                return ok
                    ? CaseVerdict.Pass("null / 100px / 30000px / X=99999 all rejected; 900x640 kept")
                    : CaseVerdict.Fail($"none={none is null}, tiny={tiny is null}, huge={huge is null}, wild={wild is null}, good={good is not null}");
            });

        yield return new TestCase(
            "S5-MOD-005",
            "The snapshot round-trips through JSON with its values intact",
            CaseKind.Model,
            "None.",
            "Serialise a populated snapshot and deserialise it again.",
            "Version, startup flag, UI mode, geometry and every application entry survive.",
            ctx =>
            {
                var original = new WenSettings
                {
                    Version = WenSettings.CurrentVersion,
                    StartupEnabled = false,
                    LastUiMode = UiMode.Full,
                    FullWindow = new WindowGeometry { X = 10, Y = 20, Width = 900, Height = 640 },
                    Apps =
                    [
                        new AppSetting { Key = "exe:a", Name = "Alpha", Volume = 0.25f, Mute = true },
                        new AppSetting { Key = "exe:b", Name = "Beta", Volume = 0.75f, Mute = false },
                    ],
                };

                var json = JsonSerializer.Serialize(original, JsonOptions);
                var restored = JsonSerializer.Deserialize<WenSettings>(json, JsonOptions);

                if (restored is null)
                {
                    return CaseVerdict.Fail("deserialisation returned null");
                }

                var ok = restored.Version == original.Version
                      && restored.StartupEnabled == false
                      && restored.LastUiMode == UiMode.Full
                      && restored.FullWindow is { X: 10, Y: 20, Width: 900, Height: 640 }
                      && restored.Apps.Count == 2
                      && Math.Abs(restored.Find("exe:a")!.Volume - 0.25f) < 1e-6f
                      && restored.Find("exe:a")!.Mute
                      && Math.Abs(restored.Find("exe:b")!.Volume - 0.75f) < 1e-6f
                      && !restored.Find("exe:b")!.Mute;

                return ok
                    ? CaseVerdict.Pass($"round-tripped {restored.Apps.Count} entries, version {restored.Version}, ui mode {restored.LastUiMode}")
                    : CaseVerdict.Fail("a value did not survive the round trip");
            });

        yield return new TestCase(
            "S5-MOD-006",
            "Runtime-only state is never written to the file",
            CaseKind.Model,
            "None.",
            "Serialise a snapshot whose load state, note and CanSave flag have been changed.",
            "LoadState, LoadNote and CanSave are absent from the JSON.",
            ctx =>
            {
                var settings = new WenSettings
                {
                    LoadState = SettingsLoadState.Invalid,
                    LoadNote = "something went wrong",
                    CanSave = false,
                };

                var json = JsonSerializer.Serialize(settings, JsonOptions);
                var leaked = new[] { "LoadState", "LoadNote", "CanSave", "something went wrong" }
                    .Where(n => json.Contains(n, StringComparison.Ordinal))
                    .ToList();

                return leaked.Count == 0
                    ? CaseVerdict.Pass("no runtime-only member appears in the serialised snapshot")
                    : CaseVerdict.Fail($"leaked: {string.Join(" | ", leaked)}");
            });

        // ================= Runtime: real files in a scratch directory =================

        yield return new TestCase(
            "S5-RUN-001",
            "A first run creates a readable, BOM-free settings file",
            CaseKind.Runtime,
            "A scratch directory is writable.",
            "Load with no file present, then flush.",
            "The load reports Created and dirty, and the flush writes a UTF-8 file with no BOM that parses.",
            ctx => ScratchCase(ctx, "first-run", dir =>
            {
                using var store = SettingsStore.Load(ctx.Dispatcher, dir);

                if (store.Settings.LoadState != SettingsLoadState.Created)
                {
                    return CaseVerdict.Fail($"LoadState = {store.Settings.LoadState}");
                }

                if (File.Exists(store.SettingsPath))
                {
                    return CaseVerdict.Fail("a settings file already existed");
                }

                if (!store.IsDirty)
                {
                    return CaseVerdict.Fail("a first run was not marked for writing");
                }

                if (!store.Flush())
                {
                    return CaseVerdict.Fail($"flush failed: {store.LastSaveError}");
                }

                if (!File.Exists(store.SettingsPath))
                {
                    return CaseVerdict.Fail("no file was written");
                }

                var bytes = File.ReadAllBytes(store.SettingsPath);
                var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
                if (hasBom)
                {
                    return CaseVerdict.Fail("the file starts with a UTF-8 BOM");
                }

                try
                {
                    using var _ = JsonDocument.Parse(File.ReadAllText(store.SettingsPath, Encoding.UTF8));
                }
                catch (JsonException ex)
                {
                    return CaseVerdict.Fail("the written file does not parse: " + ex.Message);
                }

                return CaseVerdict.Pass($"Created then flushed {bytes.Length} bytes, no BOM, parses, SaveCount={store.SaveCount}");
            }));

        yield return new TestCase(
            "S5-RUN-002",
            "A second save keeps the previous good file as the backup",
            CaseKind.Runtime,
            "A scratch directory is writable.",
            "Save once, change something, then save again.",
            "Two successful saves, a backup file exists and the primary holds the newer value.",
            ctx => ScratchCase(ctx, "backup", dir =>
            {
                using var store = SettingsStore.Load(ctx.Dispatcher, dir);

                store.NoteUiMode(UiMode.Full);
                if (!store.Flush())
                {
                    return CaseVerdict.Fail($"first flush failed: {store.LastSaveError}");
                }

                store.NoteUiMode(UiMode.Compact);
                if (!store.Flush())
                {
                    return CaseVerdict.Fail($"second flush failed: {store.LastSaveError}");
                }

                if (!File.Exists(store.BackupPath))
                {
                    return CaseVerdict.Fail("no backup file was created by the second save");
                }

                var primary = File.ReadAllText(store.SettingsPath, Encoding.UTF8);
                var backup = File.ReadAllText(store.BackupPath, Encoding.UTF8);

                if (!primary.Contains("Compact", StringComparison.Ordinal))
                {
                    return CaseVerdict.Fail("the primary file does not hold the newest value");
                }

                if (!backup.Contains("Full", StringComparison.Ordinal))
                {
                    return CaseVerdict.Fail("the backup does not hold the previous value");
                }

                return CaseVerdict.Pass($"SaveCount={store.SaveCount}, primary=Compact, backup=Full, {store.LastSaveMilliseconds:0.0} ms");
            }));

        yield return new TestCase(
            "S5-RUN-003",
            "A damaged primary file is recovered from the backup",
            CaseKind.Runtime,
            "A scratch directory is writable.",
            "Write a damaged primary and a good backup, then load.",
            "The load reports RecoveredFromBackup and keeps the backup's application entry.",
            ctx => ScratchCase(ctx, "recover", dir =>
            {
                File.WriteAllText(Path.Combine(dir, SettingsStore.FileName), "{ not json at all", Utf8NoBom);
                File.WriteAllText(Path.Combine(dir, SettingsStore.BackupFileName), SnapshotJson((Key(ExeA), 0.30f)), Utf8NoBom);

                using var store = SettingsStore.Load(ctx.Dispatcher, dir);

                if (store.Settings.LoadState != SettingsLoadState.RecoveredFromBackup)
                {
                    return CaseVerdict.Fail($"LoadState = {store.Settings.LoadState} ({store.Settings.LoadNote})");
                }

                if (store.Settings.Find(Key(ExeA)) is null)
                {
                    return CaseVerdict.Fail("the backup's application entry was not recovered");
                }

                return store.IsDirty
                    ? CaseVerdict.Pass($"RecoveredFromBackup, 1 app entry recovered, marked for repair")
                    : CaseVerdict.Fail("a recovery did not mark the store for writing");
            }));

        yield return new TestCase(
            "S5-RUN-004",
            "Two unusable files fall back to defaults without throwing",
            CaseKind.Runtime,
            "A scratch directory is writable.",
            "Write damaged content to both the primary and the backup, then load.",
            "The load reports Invalid, carries defaults, stays writable and does not throw.",
            ctx => ScratchCase(ctx, "invalid", dir =>
            {
                File.WriteAllText(Path.Combine(dir, SettingsStore.FileName), "}{", Utf8NoBom);
                File.WriteAllText(Path.Combine(dir, SettingsStore.BackupFileName), string.Empty, Utf8NoBom);

                using var store = SettingsStore.Load(ctx.Dispatcher, dir);

                if (store.Settings.LoadState != SettingsLoadState.Invalid)
                {
                    return CaseVerdict.Fail($"LoadState = {store.Settings.LoadState}");
                }

                if (store.Settings.Apps.Count != 0)
                {
                    return CaseVerdict.Fail($"{store.Settings.Apps.Count} entries came from an unusable file");
                }

                return store.Settings.CanSave
                    ? CaseVerdict.Pass($"Invalid with defaults in use and saving still allowed (note: {store.Settings.LoadNote})")
                    : CaseVerdict.Fail("defaults were loaded but saving was disabled");
            }));

        yield return new TestCase(
            "S5-RUN-005",
            "A file from a newer version is left exactly as it was",
            CaseKind.Runtime,
            "A scratch directory is writable.",
            "Write a file with a higher version, load it, change something and flush.",
            "The load reports NewerVersion, saving is disabled and the file content is byte-for-byte unchanged.",
            ctx => ScratchCase(ctx, "newer", dir =>
            {
                var primary = Path.Combine(dir, SettingsStore.FileName);
                var content = "{ \"Version\": " + (WenSettings.CurrentVersion + 1) + ", \"StartupEnabled\": false, \"LastUiMode\": \"Full\", \"Apps\": [] }";
                File.WriteAllText(primary, content, Utf8NoBom);

                using var store = SettingsStore.Load(ctx.Dispatcher, dir);

                if (store.Settings.LoadState != SettingsLoadState.NewerVersion)
                {
                    return CaseVerdict.Fail($"LoadState = {store.Settings.LoadState}");
                }

                if (store.Settings.CanSave)
                {
                    return CaseVerdict.Fail("saving was still allowed for a newer-version file");
                }

                store.NoteUiMode(UiMode.Compact);
                store.Flush();

                var after = File.ReadAllText(primary, Encoding.UTF8);
                return after == content
                    ? CaseVerdict.Pass($"NewerVersion, CanSave=false, file unchanged ({after.Length} bytes)")
                    : CaseVerdict.Fail("the newer-version file was overwritten");
            }));

        yield return new TestCase(
            "S5-RUN-006",
            "Restore only touches the applications that are actually present",
            CaseKind.Runtime,
            "A scratch directory is writable.",
            "Save settings for two applications, bring up only the first one's session, and run the restore pass.",
            "The present application is restored; the one known but silent is counted as waiting and keeps its saved value.",
            ctx => ScratchCase(ctx, "partial", dir =>
            {
                File.WriteAllText(
                    Path.Combine(dir, SettingsStore.FileName),
                    SnapshotJson((Key(ExeA), 0.25f), (Key(ExeB), 0.75f)),
                    Utf8NoBom);

                using var store = SettingsStore.Load(ctx.Dispatcher, dir);
                using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
                using var registry = new AudioAppRegistry(discovery);

                var writes = new List<string>();
                var restore = new SnapshotRestore(registry, store,
                    (id, level) => { writes.Add($"vol {id}={level:0.###}"); return true; },
                    (id, mute) => { writes.Add($"mute {id}={mute}"); return true; });

                // Both applications are seen, then the second one goes silent. Its
                // identity stays in the model, so it is a "known but not controllable"
                // application rather than an unknown one.
                registry.Sync([Session("I-A", 100, ExeA, volume: 0.90f), Session("I-B", 200, ExeB, volume: 0.90f)]);
                registry.Sync([Session("I-A", 100, ExeA, volume: 0.90f)]);
                restore.OnModelChanged();

                if (writes.Count != 1 || !writes[0].Contains("I-A", StringComparison.Ordinal) || !writes[0].Contains("0.25", StringComparison.Ordinal))
                {
                    return CaseVerdict.Fail($"unexpected writes: [{string.Join(", ", writes)}]");
                }

                if (restore.RestoredSessionCount != 1)
                {
                    return CaseVerdict.Fail($"RestoredSessionCount = {restore.RestoredSessionCount}, expected 1");
                }

                if (restore.WaitingCount != 1)
                {
                    return CaseVerdict.Fail($"WaitingCount = {restore.WaitingCount}, expected 1");
                }

                var silent = store.Settings.Find(Key(ExeB));
                if (silent is null)
                {
                    return CaseVerdict.Fail("the silent application's saved setting was deleted");
                }

                if (Math.Abs(silent.Volume - 0.75f) > 1e-6f)
                {
                    return CaseVerdict.Fail($"the silent application's saved value was altered: {silent.Volume}");
                }

                return CaseVerdict.Pass($"restored I-A to 0.25, WaitingCount=1, {Key(ExeB)} still 0.75");
            }));

        yield return new TestCase(
            "S5-RUN-007",
            "A session is restored once and never written to again",
            CaseKind.Runtime,
            "A scratch directory is writable.",
            "Restore a session, then run the restore pass again for the same session instance.",
            "Exactly one write happens and the restored-session count stays at one.",
            ctx => ScratchCase(ctx, "one-shot", dir =>
            {
                File.WriteAllText(Path.Combine(dir, SettingsStore.FileName), SnapshotJson((Key(ExeA), 0.25f)), Utf8NoBom);

                using var store = SettingsStore.Load(ctx.Dispatcher, dir);
                using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
                using var registry = new AudioAppRegistry(discovery);

                var writes = new List<string>();
                var restore = new SnapshotRestore(registry, store,
                    (id, level) => { writes.Add($"vol {id}={level:0.###}"); return true; },
                    (id, mute) => { writes.Add($"mute {id}={mute}"); return true; });

                registry.Sync([Session("I-A", 100, ExeA, volume: 0.90f)]);
                restore.OnModelChanged();
                var afterFirst = writes.Count;

                registry.Sync([Session("I-A", 100, ExeA, volume: 0.90f)]);
                restore.OnModelChanged();
                restore.OnModelChanged();

                return afterFirst == 1 && writes.Count == 1 && restore.RestoredSessionCount == 1
                    ? CaseVerdict.Pass($"1 write on first pass, 0 more on the next two; RestoredSessionCount={restore.RestoredSessionCount}")
                    : CaseVerdict.Fail($"writes after first={afterFirst}, total={writes.Count}, RestoredSessionCount={restore.RestoredSessionCount}");
            }));

        yield return new TestCase(
            "S5-RUN-008",
            "A new session instance of the same application is restored again",
            CaseKind.Runtime,
            "A scratch directory is writable.",
            "Restore one session, then bring up a fresh session instance for the same application.",
            "The fresh session is treated as a new restore target.",
            ctx => ScratchCase(ctx, "reopen", dir =>
            {
                File.WriteAllText(Path.Combine(dir, SettingsStore.FileName), SnapshotJson((Key(ExeA), 0.25f)), Utf8NoBom);

                using var store = SettingsStore.Load(ctx.Dispatcher, dir);
                using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
                using var registry = new AudioAppRegistry(discovery);

                var writes = new List<string>();
                var restore = new SnapshotRestore(registry, store,
                    (id, level) => { writes.Add($"vol {id}={level:0.###}"); return true; },
                    (id, mute) => { writes.Add($"mute {id}={mute}"); return true; });

                registry.Sync([Session("I-A", 100, ExeA, volume: 0.90f)]);
                restore.OnModelChanged();
                var first = restore.RestoredSessionCount;

                // The application is closed and reopened: a brand new instance id.
                registry.Sync([Session("I-A2", 300, ExeA, volume: 0.90f)]);
                restore.OnModelChanged();

                return first == 1 && restore.RestoredSessionCount == 2
                    ? CaseVerdict.Pass($"session I-A restored, then the new instance I-A2 was restored again (count {first} -> {restore.RestoredSessionCount})")
                    : CaseVerdict.Fail($"first={first}, after reopen={restore.RestoredSessionCount}");
            }));

        yield return new TestCase(
            "S5-RUN-009",
            "A failed restore never overwrites the user's saved value",
            CaseKind.Runtime,
            "A scratch directory is writable.",
            "Make the restore write fail, then run the restore pass.",
            "The failure is counted and the stored value is left untouched.",
            ctx => ScratchCase(ctx, "failure", dir =>
            {
                File.WriteAllText(Path.Combine(dir, SettingsStore.FileName), SnapshotJson((Key(ExeA), 0.25f)), Utf8NoBom);

                using var store = SettingsStore.Load(ctx.Dispatcher, dir);
                using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
                using var registry = new AudioAppRegistry(discovery);

                var attempts = 0;
                var restore = new SnapshotRestore(registry, store,
                    (id, level) => { attempts++; return false; },
                    (id, mute) => { attempts++; return false; });

                registry.Sync([Session("I-A", 100, ExeA, volume: 0.90f)]);
                restore.OnModelChanged();

                if (restore.RestoreFailureCount != 1)
                {
                    return CaseVerdict.Fail($"RestoreFailureCount = {restore.RestoreFailureCount}, expected 1");
                }

                if (restore.RestoredSessionCount != 0)
                {
                    return CaseVerdict.Fail("a failed restore was counted as restored");
                }

                var saved = store.Settings.Find(Key(ExeA));
                if (saved is null || Math.Abs(saved.Volume - 0.25f) > 1e-6f)
                {
                    return CaseVerdict.Fail($"the saved value was overwritten: {saved?.Volume}");
                }

                return CaseVerdict.Pass($"{attempts} attempt(s), RestoreFailureCount=1, saved value still 0.25");
            }));

        yield return new TestCase(
            "S5-RUN-010",
            "An application with several sessions is restored on each of them, not guessed at",
            CaseKind.Runtime,
            "A scratch directory is writable.",
            "Give one application two live sessions and run the restore pass.",
            "V3-1: the saved value is written to both sessions, nothing is skipped, and the "
            + "saved value is not overwritten by the values it just replaced.",
            ctx => ScratchCase(ctx, "multi", dir =>
            {
                File.WriteAllText(Path.Combine(dir, SettingsStore.FileName), SnapshotJson((Key(ExeA), 0.25f)), Utf8NoBom);

                using var store = SettingsStore.Load(ctx.Dispatcher, dir);
                using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
                using var registry = new AudioAppRegistry(discovery);

                var writes = new List<string>();
                var restore = new SnapshotRestore(registry, store,
                    (id, level) => { writes.Add($"vol {id} {level:0.##}"); return true; },
                    (id, mute) => { writes.Add($"mute {id}"); return true; });

                registry.Sync([Session("I-A", 100, ExeA, volume: 0.90f), Session("I-B", 100, ExeA, volume: 0.80f)]);
                restore.OnModelChanged();

                // One write per session, both carrying the saved 0.25 — the whole point of
                // the change: the setting belongs to the application, not to one session.
                var volumes = writes.Where(w => w.StartsWith("vol ", StringComparison.Ordinal)).ToList();
                if (volumes.Count != 2
                    || !volumes.Any(w => w == "vol I-A 0.25")
                    || !volumes.Any(w => w == "vol I-B 0.25"))
                {
                    return CaseVerdict.Fail($"writes = [{string.Join(", ", writes)}], expected one 0.25 per session");
                }

                if (restore.MultiSessionSkipCount != 0)
                {
                    return CaseVerdict.Fail($"MultiSessionSkipCount = {restore.MultiSessionSkipCount}, expected 0");
                }

                if (restore.RestoredSessionCount != 2)
                {
                    return CaseVerdict.Fail($"RestoredSessionCount = {restore.RestoredSessionCount}, expected 2");
                }

                var saved = store.Settings.Find(Key(ExeA));
                return saved is not null && Math.Abs(saved.Volume - 0.25f) < 1e-6f
                    ? CaseVerdict.Pass("restored 0.25 onto both sessions, no skip, saved value intact")
                    : CaseVerdict.Fail($"the saved value changed: {saved?.Volume}");
            }));
    }

    // ---------------------------------------------------------------------

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private static string Key(string exe) => "exe:" + exe.ToLowerInvariant();

    private static string? Source(VerifyContext ctx, params string[] parts)
    {
        var path = Path.Combine([ctx.ProductProjectDirectory, .. parts]);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private static CaseVerdict RequireContains(string label, string? text, params string[] needles)
    {
        if (text is null)
        {
            return CaseVerdict.Fail($"{label} not found");
        }

        var missing = needles.Where(n => !text.Contains(n, StringComparison.Ordinal)).ToList();
        return missing.Count == 0
            ? CaseVerdict.Pass($"{label}: all {needles.Length} marker(s) present")
            : CaseVerdict.Fail($"{label} missing: {string.Join(" | ", missing)}");
    }

    private static CaseVerdict SeamIsTestOnly(VerifyContext ctx)
    {
        var app = Source(ctx, "App.xaml.cs");
        if (app is null)
        {
            return CaseVerdict.Fail("App.xaml.cs not found");
        }

        if (!app.Contains("SettingsStore.Load(Dispatcher)", StringComparison.Ordinal))
        {
            return CaseVerdict.Fail("the product does not load settings with the single-argument Load");
        }

        var hits = new List<string>();
        foreach (var file in ctx.SourceFiles())
        {
            if (Path.GetFileName(file).Equals("SettingsStore.cs", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (File.ReadAllText(file).Contains("SettingsStore.Load(Dispatcher,", StringComparison.Ordinal))
            {
                hits.Add(Path.GetFileName(file));
            }
        }

        return hits.Count == 0
            ? CaseVerdict.Pass("product uses Load(Dispatcher); no product file passes a scratch directory")
            : CaseVerdict.Fail($"product code uses the seam: {string.Join(" | ", hits)}");
    }

    private static CaseVerdict SnapshotScope(VerifyContext ctx)
    {
        var text = Source(ctx, "Core", "Settings", "WenSettings.cs");
        if (text is null)
        {
            return CaseVerdict.Fail("WenSettings.cs not found");
        }

        // Ruling C-3 is about volumes, not about devices: what must never be persisted is a level
        // WEN took from Windows or wrote to it. V3-3 (route A, decided under D-1) adds a remembered
        // output device, which is an id and nothing else — no level, no endpoint volume, and no
        // claim that WEN chose the device. That one member is therefore read separately, and what
        // is left is scanned for anything that would mean a persisted volume.
        // The two members the preference needs, and nothing else: the property itself and the
        // clamp that keeps it a bare id.
        string[] allowedDeviceMembers = ["PreferredOutputDeviceId", "SanitizeDeviceId"];

        var lines = text.Split('\n')
            .Where(line => !allowedDeviceMembers.Any(m => line.Contains(m, StringComparison.Ordinal)))
            .ToArray();
        var body = string.Join('\n', lines);

        string[] forbidden =
        [
            "MasterVolume", "EndpointVolume", "IAudioEndpointVolume", "DefaultDevice", "DeviceVolume",
        ];
        var hits = forbidden.Where(n => body.Contains(n, StringComparison.Ordinal)).ToList();

        // A remembered device is only allowed as an id. Anything that looks like a saved level
        // alongside it is the thing C-3 forbids, however it is spelled.
        if (body.Contains("DeviceId", StringComparison.Ordinal))
        {
            hits.Add("DeviceId outside the remembered preference");
        }

        return hits.Count == 0
            ? CaseVerdict.Pass("no volume is persisted; the output device is remembered as an id only "
                + "(ruling C-3, with V3-3's route-A preference)")
            : CaseVerdict.Fail($"forbidden persisted member(s): {string.Join(" | ", hits)}");
    }

    private static CaseVerdict ScratchCase(VerifyContext ctx, string name, Func<string, CaseVerdict> body)
    {
        var directory = Path.Combine(ctx.OutputDirectory, "s5scratch", name);
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }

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
            }
        }
    }

    private static string SnapshotJson(params (string Key, float Volume)[] entries)
    {
        var settings = new WenSettings();
        foreach (var (key, volume) in entries)
        {
            settings.Apps.Add(new AppSetting { Key = key, Name = key, Volume = volume, Mute = false });
        }

        return JsonSerializer.Serialize(settings, JsonOptions);
    }

    private static AudioSessionSnapshot Session(
        string instanceId,
        uint processId,
        string? exe,
        AudioSessionStateKind state = AudioSessionStateKind.Active,
        float volume = 1f)
        => new()
        {
            InstanceId = instanceId,
            SessionId = "session-" + instanceId,
            ProcessId = processId,
            State = state,
            DeviceId = "{0.0.0.00000000}.{verify}",
            ExecutablePath = exe,
            Volume = volume,
            VolumeAvailable = true,
        };
}
