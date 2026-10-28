using System.IO;
using System.Text;
using System.Text.Json;

namespace WenAudioBus.Core.Settings;

/// <summary>
/// The named snapshot library, kept in its own file beside the settings.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a second file.</b> The settings file is versioned, and its format is what lets an older
/// build refuse a newer file instead of silently dropping what it does not understand. A snapshot
/// library is not the same kind of data: it is a shelf the user fills, it grows without bound, and
/// losing it is annoying rather than dangerous — whereas a settings file that cannot be read costs
/// every volume the user ever set. Putting the library in the versioned file would mean either
/// bumping the format for a feature, or letting an older build throw the shelf away. Neither is
/// worth it, so the library has its own file and its own rules.
/// </para>
/// <para>
/// <b>Nothing here throws.</b> A missing or corrupt library resolves to an empty one, and a failed
/// save is counted and reported rather than propagated: the product is a mixer first, and a library
/// that cannot be written must not be the reason it stops. There is no timer and no background
/// write — a snapshot is saved when the user asks for one, which is the only moment the file can
/// change.
/// </para>
/// </remarks>
internal sealed class MixerSnapshotStore
{
    public const string FileName = "mixer-snapshots.json";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly List<MixerSnapshot> _snapshots;

    private MixerSnapshotStore(List<MixerSnapshot> snapshots, string directory)
    {
        _snapshots = snapshots;
        Root = directory;
    }

    /// <summary>The directory the library lives in, for diagnostics and tests.</summary>
    /// <remarks>
    /// Not called <c>Directory</c>: that name would shadow <see cref="System.IO.Directory"/>, which
    /// this type uses on every save.
    /// </remarks>
    public string Root { get; }

    public string FilePath => Path.Combine(Root, FileName);

    /// <summary>What the file said when it was read, before anything was sanitised.</summary>
    public MixerSnapshotLoadState LoadState { get; private set; } = MixerSnapshotLoadState.Created;

    /// <summary>One-line reason when the file could not be used as it stood.</summary>
    public string? LoadNote { get; private set; }

    public int SaveFailureCount { get; private set; }

    /// <summary>The last save failure, for diagnostics.</summary>
    public string? LastSaveError { get; private set; }

    /// <summary>The snapshots, in the order the user left them.</summary>
    public IReadOnlyList<MixerSnapshot> Snapshots => _snapshots;

    /// <summary>Reads the library, or an empty one when there is nothing usable to read.</summary>
    public static MixerSnapshotStore Load() => Load(SettingsStore.ResolveDirectory());

    public static MixerSnapshotStore Load(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        List<MixerSnapshot>? read = null;
        var state = MixerSnapshotLoadState.Created;
        string? note = null;

        var path = Path.Combine(directory, FileName);

        if (!File.Exists(path))
        {
            state = MixerSnapshotLoadState.Missing;
        }
        else
        {
            try
            {
                var text = File.ReadAllText(path, Encoding.UTF8);
                if (text.Length == 0)
                {
                    state = MixerSnapshotLoadState.Empty;
                }
                else
                {
                    read = JsonSerializer.Deserialize<List<MixerSnapshot>>(text, Json);
                    state = MixerSnapshotLoadState.Loaded;
                }
            }
            catch (JsonException ex)
            {
                // A corrupt library is not a reason to stop the product, and it is not a reason to
                // throw the file away either: the user may still want it forensically. It is left
                // untouched and reported, and the library starts empty.
                state = MixerSnapshotLoadState.Corrupt;
                note = ex.Message;
            }
            catch (IOException ex)
            {
                state = MixerSnapshotLoadState.Unreadable;
                note = ex.Message;
            }
            catch (UnauthorizedAccessException ex)
            {
                state = MixerSnapshotLoadState.Unreadable;
                note = ex.Message;
            }
        }

        var store = new MixerSnapshotStore(MixerSnapshotSanitizer.Sanitize(read), directory)
        {
            LoadState = state,
            LoadNote = note,
        };

        return store;
    }

    /// <summary>The snapshot with this identity, or null.</summary>
    public MixerSnapshot? Find(string id)
    {
        foreach (var snapshot in _snapshots)
        {
            if (string.Equals(snapshot.Id, id, StringComparison.Ordinal))
            {
                return snapshot;
            }
        }

        return null;
    }

    /// <summary>The snapshot with this name, or null. Names are how the user addresses them.</summary>
    public MixerSnapshot? FindByName(string name)
    {
        foreach (var snapshot in _snapshots)
        {
            if (string.Equals(snapshot.Name, name, StringComparison.Ordinal))
            {
                return snapshot;
            }
        }

        return null;
    }

    /// <summary>Writes a new snapshot, or replaces the one with the same identity.</summary>
    public bool Save(MixerSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var copy = snapshot.DeepCopy();
        copy.UpdatedUtc = DateTime.UtcNow;

        var index = _snapshots.FindIndex(s => string.Equals(s.Id, copy.Id, StringComparison.Ordinal));
        if (index >= 0)
        {
            copy.CreatedUtc = _snapshots[index].CreatedUtc;
            _snapshots[index] = copy;
        }
        else
        {
            if (_snapshots.Count >= MixerSnapshotCaps.MaxSnapshots)
            {
                LastSaveError = $"快照数量已达上限 {MixerSnapshotCaps.MaxSnapshots}";
                SaveFailureCount++;
                return false;
            }

            copy.CreatedUtc = copy.CreatedUtc == default ? copy.UpdatedUtc : copy.CreatedUtc;
            _snapshots.Add(copy);
        }

        return Write();
    }

    /// <summary>Removes a snapshot. False when there is no such identity.</summary>
    public bool Delete(string id)
    {
        var index = _snapshots.FindIndex(s => string.Equals(s.Id, id, StringComparison.Ordinal));
        if (index < 0)
        {
            return false;
        }

        _snapshots.RemoveAt(index);
        return Write();
    }

    /// <summary>Renames a snapshot. False when there is no such identity.</summary>
    public bool Rename(string id, string name)
    {
        var snapshot = Find(id);
        if (snapshot is null)
        {
            return false;
        }

        snapshot.Name = MixerSnapshotSanitizer.Text(name) ?? snapshot.Name;
        snapshot.UpdatedUtc = DateTime.UtcNow;
        return Write();
    }

    /// <summary>Sets a snapshot's icon. False when there is no such identity.</summary>
    public bool SetIcon(string id, string icon)
    {
        var snapshot = Find(id);
        if (snapshot is null)
        {
            return false;
        }

        snapshot.Icon = MixerSnapshotSanitizer.Icon(icon);
        snapshot.UpdatedUtc = DateTime.UtcNow;
        return Write();
    }

    /// <summary>Writes the library back atomically. Never throws.</summary>
    private bool Write()
    {
        var temporary = FilePath + ".tmp";

        try
        {
            Directory.CreateDirectory(Root);

            var json = JsonSerializer.Serialize(_snapshots, Json);
            File.WriteAllText(temporary, json, Utf8NoBom);

            if (File.Exists(FilePath))
            {
                try
                {
                    File.Replace(temporary, FilePath, null, ignoreMetadataErrors: true);
                }
                catch (Exception)
                {
                    File.Copy(temporary, FilePath, overwrite: true);
                    File.Delete(temporary);
                }
            }
            else
            {
                File.Move(temporary, FilePath);
            }

            LastSaveError = null;
            return true;
        }
        catch (Exception ex)
        {
            SaveFailureCount++;
            LastSaveError = ex.GetType().Name + ": " + ex.Message;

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
}

/// <summary>How the snapshot library was obtained. Diagnostics only.</summary>
internal enum MixerSnapshotLoadState
{
    /// <summary>Read from a file that was there.</summary>
    Loaded,

    /// <summary>No library file yet — the first run, or one that has never saved a snapshot.</summary>
    Missing,

    /// <summary>The file was there but empty.</summary>
    Empty,

    /// <summary>The file was there but not valid JSON. Left untouched, and the library starts empty.</summary>
    Corrupt,

    /// <summary>The file could not be read. Left untouched, and the library starts empty.</summary>
    Unreadable,

    /// <summary>No load was attempted (used by tests).</summary>
    Created,
}
