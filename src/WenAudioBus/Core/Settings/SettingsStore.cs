using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;

namespace WenAudioBus.Core.Settings;

/// <summary>
/// Reads and writes the settings snapshot.
/// </summary>
/// <remarks>
/// <para>
/// The whole point of this type is that nothing it does can stop WEN from
/// running. Loading never throws: a missing, empty, truncated, malformed or
/// newer-versioned file all resolve to "carry on with defaults". Saving never
/// throws either — a failure is counted and reported, not propagated.
/// </para>
/// <para>
/// Writes are atomic: the new content goes to a temporary file first and only
/// replaces the real one once it is fully on disk, so an interrupted write
/// cannot leave a half-written settings file behind. The previous good file is
/// kept as <c>settings.backup.json</c>.
/// </para>
/// <para>
/// Writes are also coalesced. Dragging a volume slider produces a change per
/// pixel; writing the file each time would be pointless work, so changes mark
/// the store dirty and a short one-shot timer does the actual write once the
/// user stops moving. Anything still pending is flushed synchronously on exit.
/// </para>
/// </remarks>
internal sealed class SettingsStore : IDisposable
{
    /// <summary>Fixed location for the settings snapshot.</summary>
    public const string DirectoryPath = @"E:\WEN Audio Bus Data";

    /// <summary>
    /// Names an environment variable that repoints the data directory. Set only by a V3
    /// development run, so that developing V3 cannot read or write the settings of the
    /// installed V1/V2 product; when it is absent, which is every real launch, the fixed
    /// <see cref="DirectoryPath"/> is used and this type behaves exactly as it did before.
    /// </summary>
    public const string DirectoryOverrideVariable = "WEN_AUDIO_BUS_DATA";

    public const string FileName = "settings.json";

    public const string BackupFileName = "settings.backup.json";

    /// <summary>How long after the last change the file is written.</summary>
    private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(1.5);

    /// <summary>The properties a settings file carries: public, settable, not runtime bookkeeping.</summary>
    private static readonly System.Reflection.PropertyInfo[] PersistedProperties =
        typeof(WenSettings)
            .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite)
            .Where(p => !p.IsDefined(typeof(System.Text.Json.Serialization.JsonIgnoreAttribute), inherit: true))
            .ToArray();

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>UTF-8 with no byte-order mark, so the file is plain readable text.</summary>
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly DispatcherTimer _timer;
    private readonly string _directory;
    private bool _dirty;
    private bool _disposed;

    private SettingsStore(Dispatcher dispatcher, WenSettings settings, string directory)
    {
        Settings = settings;
        _directory = directory;

        // A one-shot coalescing timer. It is not a polling loop: it is armed by
        // a change and disarmed by the write it triggers.
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = SaveDelay,
        };

        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            Flush();
        };
    }

    public WenSettings Settings { get; }

    /// <summary>
    /// The directory this store reads and writes.
    /// </summary>
    /// <remarks>
    /// Not called <c>Directory</c>: that would shadow <see cref="System.IO.Directory"/> inside this
    /// type, which saves depend on. Everything that needs to put a file next to the settings — the
    /// plugin index, the named snapshot library — asks this instead of re-deriving it, so a run with
    /// an overridden data directory gets one directory and not three.
    /// </remarks>
    public string DataDirectory => _directory;

    /// <summary>Full path of the settings file (for diagnostics and tests).</summary>
    public string SettingsPath => Path.Combine(_directory, FileName);

    public string BackupPath => Path.Combine(_directory, BackupFileName);

    /// <summary>Full path of the sidecar that carries plugin presets.</summary>
    public string StateBlobPath => Path.Combine(_directory, PluginSnapshotCaps.StateBlobFileName);

    // ---- Diagnostics (surfaced in the full mixer; also used by the stage report) ----

    public int SaveCount { get; private set; }

    public int SaveFailureCount { get; private set; }

    public string? LastSaveError { get; private set; }

    /// <summary>Wall-clock cost of the most recent write, in milliseconds.</summary>
    public double LastSaveMilliseconds { get; private set; }

    public int RecordedAppCount => Settings.Apps.Count;

    public bool IsDirty => _dirty;

    /// <summary>
    /// The directory this launch reads and writes: <see cref="DirectoryPath"/>, unless a V3
    /// development run has set <see cref="DirectoryOverrideVariable"/> to keep its own state
    /// apart from the installed product's.
    /// </summary>
    public static string ResolveDirectory()
    {
        var overridden = Environment.GetEnvironmentVariable(DirectoryOverrideVariable);
        return string.IsNullOrWhiteSpace(overridden) ? DirectoryPath : overridden.Trim();
    }

    /// <summary>
    /// Loads the settings, falling back to defaults for anything unusable.
    /// This method does not throw.
    /// </summary>
    public static SettingsStore Load(Dispatcher dispatcher) => Load(dispatcher, ResolveDirectory());

    /// <summary>
    /// Loads the settings from a specific directory.
    /// </summary>
    /// <remarks>
    /// The product only ever uses <see cref="Load(Dispatcher)"/>, which points at
    /// <see cref="DirectoryPath"/>. This overload exists so the acceptance
    /// harness can exercise the real load / save / recover paths against a
    /// scratch directory instead of the user's own settings file. It adds no
    /// behaviour: it is the same code with a different root.
    /// </remarks>
    public static SettingsStore Load(Dispatcher dispatcher, string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        var settings = Read(directory, out var needsWrite);
        var store = new SettingsStore(dispatcher, settings, directory)
        {
            _dirty = needsWrite,
        };

        return store;
    }

    private static WenSettings Read(string directory, out bool needsWrite)
    {
        needsWrite = false;
        var settings = new WenSettings();

        var primary = Path.Combine(directory, FileName);
        var backup = Path.Combine(directory, BackupFileName);

        if (!File.Exists(primary))
        {
            // Missing file: defaults, and a valid file is created so the user has
            // something readable to inspect from the very first run.
            settings.LoadState = SettingsLoadState.Created;
            settings.LoadNote = "no settings file yet";
            needsWrite = true;
            return settings;
        }

        if (TryRead(primary, settings, out var note))
        {
            // A newer-versioned file is left exactly as it is.
            settings.LoadState = settings.CanSave ? SettingsLoadState.Loaded : SettingsLoadState.NewerVersion;
            settings.LoadNote = note;

            // A version 1 file is migrated by being re-saved as version 2, not by being rewritten
            // in place on read: the values are already correct in memory, and the only thing that
            // has to change on disk is the version number and the (empty) chain list.
            if (settings.CanSave && settings.LoadedVersion < WenSettings.CurrentVersion)
            {
                needsWrite = true;
                settings.LoadNote = note + $"; migrated from version {settings.LoadedVersion}";
            }

            return settings;
        }

        // The primary file is unusable. Try the backup before giving up, but make
        // sure a failed recovery cannot also destroy the backup.
        var primaryNote = note;

        if (File.Exists(backup))
        {
            var recovered = new WenSettings();
            if (TryRead(backup, recovered, out _))
            {
                recovered.LoadState = SettingsLoadState.RecoveredFromBackup;
                recovered.LoadNote = "primary unusable (" + primaryNote + "); recovered from backup";
                needsWrite = true;
                return recovered;
            }
        }

        settings.LoadState = SettingsLoadState.Invalid;
        settings.LoadNote = primaryNote;
        needsWrite = true;
        return settings;
    }

    /// <summary>
    /// Reads one file into <paramref name="target"/>. Returns false with a
    /// one-line reason when the file cannot be used as-is.
    /// </summary>
    private static bool TryRead(string path, WenSettings target, out string note)
    {
        note = string.Empty;

        try
        {
            var text = File.ReadAllText(path, Encoding.UTF8);

            if (string.IsNullOrWhiteSpace(text))
            {
                note = "file is empty";
                return false;
            }

            var parsed = JsonSerializer.Deserialize<WenSettings>(text, Json);
            if (parsed is null)
            {
                note = "file contains no settings object";
                return false;
            }

            if (parsed.Version > WenSettings.CurrentVersion)
            {
                // Written by a newer WEN. Do not guess at it and do not overwrite
                // it — that would silently destroy the newer settings.
                target.Version = parsed.Version;
                target.LoadedVersion = parsed.Version;
                target.CanSave = false;
                note = $"file version {parsed.Version} is newer than {WenSettings.CurrentVersion}";
                return true;
            }

            // Every persisted property, copied rather than listed.
            //
            // The list this replaces had five entries while the file had eleven. The ones that
            // were missing were saved faithfully and never read back, so they reset on every
            // launch: the output compressor's settings, the device the user last worked with, the
            // width they dragged the rack's source list to, and the language. Nothing failed and
            // nothing complained - a preference that is written and never read looks exactly like
            // a preference that works, until the user notices it forgot.
            //
            // Reading the property list from the type makes the file the definition. A property
            // added later is restored without anyone remembering to come back here, and the ones
            // marked [JsonIgnore] are runtime bookkeeping that must not travel.
            foreach (var property in PersistedProperties)
            {
                if (property.Name == nameof(WenSettings.Version))
                {
                    // Handled below: the file's version is what the loader decides about, not a
                    // value to be overwritten by an older file.
                    continue;
                }

                property.SetValue(target, property.GetValue(parsed));
            }

            target.Version = WenSettings.CurrentVersion;
            target.LoadedVersion = parsed.Version;
            target.Apps ??= [];
            target.Chains ??= [];
            target.Sanitize();

            // The presets live in their own file when they did not fit inline. Reading them here
            // rather than on first use keeps the whole snapshot in one place, and means a missing
            // or damaged sidecar is reported once instead of per plugin.
            var blobNote = string.Empty;
            if (target.StateBlob is { Length: > 0 } blob)
            {
                var blobPath = Path.Combine(Path.GetDirectoryName(path) ?? ".", blob);
                target.LoadedStateBlob = PluginStateBlob.Read(blobPath, out var readNote);
                if (!string.IsNullOrEmpty(readNote))
                {
                    blobNote = "; presets: " + readNote;
                }
            }

            note = $"version {parsed.Version}, {target.Apps.Count} app(s), "
                + $"{target.Chains.Count} chain(s)" + blobNote;
            return true;
        }
        catch (JsonException ex)
        {
            note = "malformed json: " + ex.Message;
            return false;
        }
        catch (Exception ex)
        {
            note = ex.GetType().Name + ": " + ex.Message;
            return false;
        }
    }

    /// <summary>Records one application's current volume and mute.</summary>
    /// <remarks>
    /// Called with the value the model currently observes, which — because the
    /// restore path declines to record a session it has just written — is either
    /// the user's own adjustment or the value WEN restored earlier.
    /// </remarks>
    public void NoteApp(string key, string? name, float volume, bool mute)
    {
        if (_disposed || !Settings.CanSave || string.IsNullOrEmpty(key))
        {
            return;
        }

        var entry = Settings.Find(key);

        if (entry is null)
        {
            entry = new AppSetting { Key = key };
            Settings.Apps.Add(entry);
        }

        var clamped = WenSettings.ClampVolume(volume);
        var unchanged = Math.Abs(entry.Volume - clamped) < 0.0005f
                        && entry.Mute == mute
                        && string.Equals(entry.Name, name, StringComparison.Ordinal);

        if (unchanged)
        {
            return;
        }

        entry.Volume = clamped;
        entry.Mute = mute;
        entry.Name = name;

        MarkDirty();
    }

    public void NoteStartup(bool enabled)
    {
        if (_disposed || !Settings.CanSave || Settings.StartupEnabled == enabled)
        {
            return;
        }

        Settings.StartupEnabled = enabled;
        MarkDirty();
    }

    public void NoteUiMode(UiMode mode)
    {
        if (_disposed || !Settings.CanSave || Settings.LastUiMode == mode)
        {
            return;
        }

        Settings.LastUiMode = mode;
        MarkDirty();
    }

    public void NoteFullWindow(WindowGeometry geometry)
    {
        if (_disposed || !Settings.CanSave)
        {
            return;
        }

        var current = Settings.FullWindow;
        if (current is not null
            && current.X == geometry.X
            && current.Y == geometry.Y
            && current.Width == geometry.Width
            && current.Height == geometry.Height)
        {
            return;
        }

        Settings.FullWindow = geometry;
        MarkDirty();
    }

    /// <summary>Remembers where the desktop frame was left, so it comes back there.</summary>
    public void NoteCompactFrame(WindowGeometry geometry)
    {
        if (_disposed || !Settings.CanSave)
        {
            return;
        }

        var current = Settings.CompactFrame;
        if (current is not null
            && current.X == geometry.X
            && current.Y == geometry.Y
            && current.Width == geometry.Width
            && current.Height == geometry.Height)
        {
            return;
        }

        Settings.CompactFrame = geometry;
        MarkDirty();
    }

    /// <summary>Remembers whether the desktop frame is wanted, so the next launch agrees.</summary>
    public void NoteCompactFrameEnabled(bool enabled)
    {
        if (_disposed || !Settings.CanSave || Settings.CompactFrameEnabled == enabled)
        {
            return;
        }

        Settings.CompactFrameEnabled = enabled;
        MarkDirty();
    }

    /// <summary>
    /// Remembers how solid the desktop frame is.
    /// </summary>
    /// <remarks>
    /// Clamped on the way in rather than on the way out: a value outside the range can only come
    /// from a hand-edited file, and a window at zero opacity is a window the user cannot find
    /// again to fix it.
    /// </remarks>
    public void NoteCompactFrameOpacity(double opacity)
    {
        var clamped = Math.Clamp(opacity, WenSettings.MinCompactFrameOpacity, 1.0);

        if (_disposed || !Settings.CanSave || Math.Abs(Settings.CompactFrameOpacity - clamped) < 0.001)
        {
            return;
        }

        Settings.CompactFrameOpacity = clamped;
        MarkDirty();
    }

    /// <summary>Marks the store dirty and (re)arms the coalescing write.</summary>
    private void MarkDirty()
    {
        _dirty = true;
        _timer.Stop();
        _timer.Start();
    }

    /// <summary>
    /// Announces a change the store did not make itself, such as a plugin snapshot being replaced.
    /// </summary>
    /// <remarks>
    /// The store's own mutators all check <see cref="WenSettings.CanSave"/> first, because a file
    /// from a newer version must never be written. A caller that edits the settings object directly
    /// has no way to make that check, so this member makes it for them rather than trusting them to.
    /// </remarks>
    public void NoteChanged()
    {
        if (_disposed || !Settings.CanSave)
        {
            return;
        }

        MarkDirty();
    }

    /// <summary>
    /// Writes the file now if anything is pending. Synchronous and bounded: the
    /// payload is a few kilobytes written to a temporary file and then swapped
    /// in, so there is nothing to wait indefinitely for.
    /// </summary>
    public bool Flush()
    {
        _timer.Stop();

        if (!_dirty || !Settings.CanSave)
        {
            return true;
        }

        Settings.SavedUtc = DateTime.UtcNow;

        var stopwatch = Stopwatch.StartNew();
        var ok = TryWrite(out var error);
        stopwatch.Stop();

        LastSaveMilliseconds = stopwatch.Elapsed.TotalMilliseconds;

        if (ok)
        {
            _dirty = false;
            SaveCount++;
            return true;
        }

        SaveFailureCount++;
        LastSaveError = error;
        return false;
    }

    private bool TryWrite(out string? error)
    {
        error = null;
        var temporary = SettingsPath + ".tmp";

        try
        {
            Directory.CreateDirectory(_directory);

            var json = JsonSerializer.Serialize(Settings, Json);

            // 1. Full content to a temporary file.
            File.WriteAllText(temporary, json, Utf8NoBom);

            // 2. Swap it in, keeping the previous good file as the backup.
            if (File.Exists(SettingsPath))
            {
                try
                {
                    File.Replace(temporary, SettingsPath, BackupPath, ignoreMetadataErrors: true);
                }
                catch (Exception)
                {
                    // Replace can be unavailable on some filesystems; a copy plus
                    // delete gets the same end state.
                    File.Copy(temporary, SettingsPath, overwrite: true);
                    File.Delete(temporary);
                }
            }
            else
            {
                File.Move(temporary, SettingsPath);
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ": " + ex.Message;

            // Do not leave a stray temporary file behind on failure.
            try
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
            catch
            {
            }

            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _timer.Stop();
        _disposed = true;
    }
}
