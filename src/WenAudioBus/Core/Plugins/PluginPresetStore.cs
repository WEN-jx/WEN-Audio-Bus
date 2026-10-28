using System.IO;
using System.Text;
using System.Text.Json;
using WenAudioBus.Core.Settings;

namespace WenAudioBus.Core.Plugins;

/// <summary>
/// One plugin's own preset: the bytes the plugin gave, and enough to find the plugin again.
/// </summary>
/// <remarks>
/// A preset is deliberately <b>not</b> a snapshot. A snapshot records a whole mixer at a moment;
/// this records one plugin's settings, to be put on another instance of the same plugin somewhere
/// else — another track, another project, another machine. That is why it carries the binary path
/// and the class id: without them the bytes are unaddressable, and a preset that cannot be found
/// again is not a preset.
/// </remarks>
internal sealed class PluginPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = string.Empty;

    /// <summary>The binary the plugin was loaded from.</summary>
    public string BinaryPath { get; set; } = string.Empty;

    /// <summary>The class inside that binary, as the factory addresses it.</summary>
    public string? ClassId { get; set; }

    /// <summary>The plugin's name, so a list of presets is readable without loading anything.</summary>
    public string? DisplayName { get; set; }

    public string? Vendor { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    /// <summary>The plugin's own serialised state, base64 so the file stays text.</summary>
    public string? StateBase64 { get; set; }

    /// <summary>Length of the decoded state, for the list and for a short read.</summary>
    public int StateBytes { get; set; }

    public PluginPreset DeepCopy() => new()
    {
        Id = Id,
        Name = Name,
        BinaryPath = BinaryPath,
        ClassId = ClassId,
        DisplayName = DisplayName,
        Vendor = Vendor,
        CreatedUtc = CreatedUtc,
        UpdatedUtc = UpdatedUtc,
        StateBase64 = StateBase64,
        StateBytes = StateBytes,
    };

    /// <summary>Two presets for the same plugin, so the list can say which ones apply here.</summary>
    public bool Matches(string binaryPath, string? classId) =>
        string.Equals(BinaryPath, binaryPath, StringComparison.OrdinalIgnoreCase)
        && string.Equals(ClassId ?? string.Empty, classId ?? string.Empty, StringComparison.Ordinal);
}

/// <summary>What an import did, so the UI can say it instead of appearing to do nothing.</summary>
internal sealed record PluginPresetImport(int Added, int Renamed, int Skipped, string? Error);

/// <summary>
/// The preset library: one file beside the settings, one entry per saved preset.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a separate file again.</b> The settings are versioned and the snapshot library is a shelf
/// of mixers; presets are neither. They are small, they are per-plugin rather than per-setup, and
/// they are the only one of the three a user is likely to want to hand to somebody else. One more
/// file is cheaper than one more meaning for an existing one.
/// </para>
/// <para>
/// <b>Nothing here throws.</b> A library that cannot be read starts empty and says so, and a failed
/// write is counted. The product is a mixer first.
/// </para>
/// <para>
/// <b>An import never overwrites.</b> Bringing in a preset whose name is already taken puts it
/// beside the existing one with a new name. Silently replacing a preset the user saved would be
/// destroying work they did not ask to have destroyed, and it is the one thing an import must not
/// do.
/// </para>
/// </remarks>
internal sealed class PluginPresetStore
{
    public const string FileName = "plugin-presets.json";

    /// <summary>The extension a preset travels under.</summary>
    public const string ExportExtension = ".wenpreset";

    public const int MaxPresets = 512;

    public const int MaxNameLength = 64;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly List<PluginPreset> _presets;

    private PluginPresetStore(List<PluginPreset> presets, string directory)
    {
        _presets = presets;
        Root = directory;
    }

    /// <summary>The directory the library lives in.</summary>
    public string Root { get; }

    public string FilePath => Path.Combine(Root, FileName);

    public int SaveFailureCount { get; private set; }

    public string? LastSaveError { get; private set; }

    public IReadOnlyList<PluginPreset> Presets => _presets;

    public static PluginPresetStore Load(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        List<PluginPreset>? read = null;

        try
        {
            var path = Path.Combine(directory, FileName);
            if (File.Exists(path))
            {
                var text = File.ReadAllText(path, Encoding.UTF8);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    read = JsonSerializer.Deserialize<List<PluginPreset>>(text, Json);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            read = null;
        }

        return new PluginPresetStore(Sanitize(read), directory);
    }

    /// <summary>Adds a preset, or replaces the one with the same identity.</summary>
    public bool Save(PluginPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);

        var copy = preset.DeepCopy();
        copy.UpdatedUtc = DateTime.UtcNow;
        copy.Name = Text(copy.Name) ?? "未命名预设";

        int index = _presets.FindIndex(p => string.Equals(p.Id, copy.Id, StringComparison.Ordinal));
        if (index >= 0)
        {
            copy.CreatedUtc = _presets[index].CreatedUtc;
            _presets[index] = copy;
        }
        else
        {
            if (_presets.Count >= MaxPresets)
            {
                LastSaveError = $"预设数量已达上限 {MaxPresets}";
                SaveFailureCount++;
                return false;
            }

            copy.CreatedUtc = copy.CreatedUtc == default ? copy.UpdatedUtc : copy.CreatedUtc;
            _presets.Add(copy);
        }

        return Write();
    }

    public PluginPreset? Find(string id)
    {
        foreach (var preset in _presets)
        {
            if (string.Equals(preset.Id, id, StringComparison.Ordinal))
            {
                return preset;
            }
        }

        return null;
    }

    public bool Rename(string id, string name)
    {
        var preset = Find(id);
        if (preset is null)
        {
            return false;
        }

        var text = Text(name);
        if (text is null)
        {
            LastSaveError = "名称不能为空";
            return false;
        }

        preset.Name = text;
        preset.UpdatedUtc = DateTime.UtcNow;
        return Write();
    }

    public bool Delete(string id)
    {
        int index = _presets.FindIndex(p => string.Equals(p.Id, id, StringComparison.Ordinal));
        if (index < 0)
        {
            return false;
        }

        _presets.RemoveAt(index);
        return Write();
    }

    /// <summary>The presets that belong to this plugin, newest first.</summary>
    public List<PluginPreset> For(string binaryPath, string? classId)
    {
        var matches = new List<PluginPreset>();

        foreach (var preset in _presets)
        {
            if (preset.Matches(binaryPath, classId))
            {
                matches.Add(preset);
            }
        }

        matches.Sort(static (left, right) => right.UpdatedUtc.CompareTo(left.UpdatedUtc));
        return matches;
    }

    /// <summary>Writes one preset to a file of its own, so it can be handed to someone else.</summary>
    public bool Export(string id, string path)
    {
        var preset = Find(id);
        if (preset is null)
        {
            LastSaveError = "没有这个预设";
            return false;
        }

        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(preset.DeepCopy(), Json), Utf8NoBom);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            SaveFailureCount++;
            LastSaveError = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Reads a preset file in beside what is already here.
    /// </summary>
    /// <remarks>
    /// A name that is taken gets a number rather than a replacement. A file that is not a preset —
    /// or one that is, but whose payload does not match its declared length — is skipped and
    /// counted, so "I imported it and it did not appear" is answered rather than left hanging.
    /// </remarks>
    public PluginPresetImport Import(string path)
    {
        try
        {
            var text = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(text))
            {
                return new PluginPresetImport(0, 0, 1, "the file is empty");
            }

            var incoming = new List<PluginPreset>();

            // One preset, or a list of them: both are written by this product, and accepting both
            // means a library can be moved in one file.
            if (text.TrimStart().StartsWith('['))
            {
                incoming.AddRange(JsonSerializer.Deserialize<List<PluginPreset>>(text, Json) ?? []);
            }
            else
            {
                var one = JsonSerializer.Deserialize<PluginPreset>(text, Json);
                if (one is not null)
                {
                    incoming.Add(one);
                }
            }

            int added = 0;
            int renamed = 0;
            int skipped = 0;

            foreach (var preset in incoming)
            {
                if (preset is null || string.IsNullOrWhiteSpace(preset.BinaryPath))
                {
                    skipped++;
                    continue;
                }

                // The payload has to match the length it declares. A short read that looks like a
                // valid preset is worse than one that is refused here.
                var payload = PluginSnapshotSanitizer.TryDecode(preset.StateBase64);
                if (payload is null || payload.Length == 0 || payload.Length != preset.StateBytes)
                {
                    skipped++;
                    continue;
                }

                if (_presets.Count >= MaxPresets)
                {
                    skipped++;
                    continue;
                }

                preset.Id = Guid.NewGuid().ToString("N");
                preset.Name = Text(preset.Name) ?? "未命名预设";
                preset.CreatedUtc = Timestamp(preset.CreatedUtc);

                if (_presets.Any(existing => string.Equals(existing.Name, preset.Name, StringComparison.Ordinal)))
                {
                    preset.Name = NextName(preset.Name);
                    renamed++;
                }

                preset.UpdatedUtc = DateTime.UtcNow;
                _presets.Add(preset);
                added++;
            }

            if (added > 0 && !Write())
            {
                return new PluginPresetImport(added, renamed, skipped, LastSaveError);
            }

            return new PluginPresetImport(added, renamed, skipped, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new PluginPresetImport(0, 0, 1, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private string NextName(string name)
    {
        for (int suffix = 2; suffix < 1000; suffix++)
        {
            var candidate = $"{name} ({suffix})";
            if (!_presets.Any(p => string.Equals(p.Name, candidate, StringComparison.Ordinal)))
            {
                return candidate;
            }
        }

        return name + " " + Guid.NewGuid().ToString("N")[..4];
    }

    private bool Write()
    {
        var temporary = FilePath + ".tmp";

        try
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(temporary, JsonSerializer.Serialize(_presets, Json), Utf8NoBom);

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
            LastSaveError = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    private static List<PluginPreset> Sanitize(List<PluginPreset>? presets)
    {
        var kept = new List<PluginPreset>();

        if (presets is null)
        {
            return kept;
        }

        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var preset in presets)
        {
            if (preset is null)
            {
                continue;
            }

            var id = preset.Id?.Trim();
            if (string.IsNullOrEmpty(id) || !seenIds.Add(id))
            {
                id = Guid.NewGuid().ToString("N");
            }

            preset.Id = id;
            preset.Name = Text(preset.Name) ?? "未命名预设";
            preset.BinaryPath = preset.BinaryPath?.Trim() ?? string.Empty;
            preset.ClassId = Text(preset.ClassId);
            preset.DisplayName = Text(preset.DisplayName);
            preset.Vendor = Text(preset.Vendor);
            preset.CreatedUtc = Timestamp(preset.CreatedUtc);
            preset.UpdatedUtc = Timestamp(preset.UpdatedUtc);

            // A preset whose payload disagrees with its declared length loses the payload: a short
            // read that looked like a valid preset is worse than an empty one that says so.
            var payload = PluginSnapshotSanitizer.TryDecode(preset.StateBase64);
            if (payload is not null && payload.Length != preset.StateBytes)
            {
                preset.StateBase64 = null;
                preset.StateBytes = 0;
            }

            if (preset.BinaryPath.Length == 0 || preset.StateBase64 is null)
            {
                continue;
            }

            kept.Add(preset);

            if (kept.Count >= MaxPresets)
            {
                break;
            }
        }

        return kept;
    }

    public static string? Text(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length > MaxNameLength ? trimmed[..MaxNameLength] : trimmed;
    }

    private static DateTime Timestamp(DateTime value)
        => value == default ? DateTime.UtcNow : DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
