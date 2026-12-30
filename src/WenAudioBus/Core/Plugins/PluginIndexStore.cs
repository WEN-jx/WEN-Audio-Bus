using System.IO;
using System.Text.Json;
using WenAudioBus.Core.Settings;

namespace WenAudioBus.Core.Plugins;

/// <summary>One VST3 class, as the index remembers it.</summary>
internal sealed record PluginIndexClass(
    string Name,
    string Category,
    int ClassIndex,
    string ClassId,
    PluginClassKind Kind,
    bool? HasView = null,
    string? SubCategories = null);

/// <summary>One module, as the index remembers it. Null in an entry means the module failed.</summary>
internal sealed record PluginIndexModule(
    string BinaryPath,
    string BundlePath,
    string Vendor,
    string VendorUrl,
    string VendorEmail,
    int FactoryFlags,
    List<PluginIndexClass> Classes);

/// <summary>
/// What the index knows about one candidate: what it was, and what the last read produced.
/// </summary>
/// <param name="Path">The candidate path — a <c>.vst3</c> bundle directory or a bare binary.</param>
/// <param name="Fingerprint">What the file looked like when it was read. See <see cref="PluginIndexStore.FingerprintOf"/>.</param>
/// <param name="Module">The module, when it could be read.</param>
/// <param name="Failure">Why it could not be read, otherwise.</param>
/// <param name="ScannedUtc">When it was read, for the tooltip and for stale entries.</param>
internal sealed record PluginIndexEntry(
    string Path,
    string Fingerprint,
    PluginIndexModule? Module,
    string? Failure,
    long ScannedUtc);

/// <summary>The index file's whole contents.</summary>
internal sealed record PluginIndex(int Version, List<PluginIndexEntry> Entries);

/// <summary>Why an index came back the way it did.</summary>
internal enum PluginIndexState
{
    Loaded,
    Missing,
    Empty,
    Corrupt,
    Unreadable,
}

/// <summary>An index and the state it was read in, so a caller can say which happened.</summary>
internal sealed record PluginIndexLoadResult(PluginIndexState State, PluginIndex Index, string? Detail);

/// <summary>
/// Remembers what a scan of the VST3 folders produced, so the next one does not have to ask
/// every module again.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why it exists.</b> Reading one module means starting a child process and running that
/// module's code until its factory answers. On a machine with a few dozen plugins that is tens of
/// seconds, and it is the same work every single time the product starts. Nothing about an
/// unchanged module can change its answer, so asking again is pure cost — and it is cost paid in
/// child processes on a user's machine, which is the last thing this product should be doing
/// quietly in the background.
/// </para>
/// <para>
/// <b>What the key is.</b> The resolved binary's path, length and last-write time. A module that
/// was reinstalled, updated or repaired changes at least one of those; a module that was left
/// alone changes none. The path is part of the key because a module moved to another folder is a
/// different module as far as loading goes, even if the bytes are identical.
/// </para>
/// <para>
/// <b>What it deliberately does not trust.</b> A fingerprint is not a hash. A plugin updated in
/// place with the same length and a written-back timestamp would be missed, which is why the
/// folder scan still runs every time: the index answers "what was in this file", never "which
/// files exist". A user who wants the question asked again presses rescan, and the index is
/// rewritten from what the modules say rather than patched.
/// </para>
/// <para>
/// <b>Failures are remembered too.</b> A module that crashes the scanner is not retried on every
/// start either — that is the whole point of isolating it, and re-running a crash once per launch
/// would turn a one-off into a ritual. The failure text is stored so the list still says why the
/// plugin is missing.
/// </para>
/// </remarks>
internal sealed class PluginIndexStore
{
    /// <summary>
    /// The schema this build writes. An index from another version is ignored, not migrated.
    /// </summary>
    /// <remarks>
    /// Version 2 added the per-class view answer. An older index knows the modules but not their
    /// tags, and rather than half-believe a file that answers a question it was never asked, the
    /// scan reads every module once more — in children, with the index rewritten from the answers.
    /// </remarks>
    public const int CurrentVersion = 2;

    /// <summary>A bound on the file, so a machine with an absurd number of modules cannot grow it without end.</summary>
    public const int MaxEntries = 4096;

    private const string FileName = "plugin-index.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
    };

    /// <param name="directory">
    /// Where the file lives. Defaults to the launch's data directory, the same place the settings
    /// come from, so an index never outlives the profile it was written for.
    /// </param>
    public PluginIndexStore(string? directory = null)
    {
        Root = string.IsNullOrWhiteSpace(directory) ? SettingsStore.ResolveDirectory() : directory.Trim();
        FilePath = Path.Combine(Root, FileName);
    }

    /// <summary>The directory the file is read from and written to.</summary>
    public string Root { get; }

    /// <summary>The file itself.</summary>
    public string FilePath { get; }

    /// <summary>How many times a write has failed, for diagnostics.</summary>
    public int SaveFailureCount { get; private set; }

    /// <summary>Why the last write failed, for diagnostics.</summary>
    public string? LastSaveError { get; private set; }

    /// <summary>
    /// What one candidate looks like right now: the bytes a read would be based on.
    /// </summary>
    /// <remarks>
    /// The resolved binary rather than the <c>.vst3</c> directory, because a bundle's directory
    /// timestamp changes when anything inside it is touched while the binary — the thing that is
    /// actually loaded — did not. Reading the binary is also one fewer directory walk per module.
    /// </remarks>
    public static string FingerprintOf(string candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return "missing";
        }

        try
        {
            var binary = PluginScanner.ResolveBinary(candidate);
            var file = string.IsNullOrEmpty(binary) ? candidate : binary;

            if (!File.Exists(file))
            {
                // A directory (a bundle) has no length; its newest member is the honest stand-in.
                if (Directory.Exists(file))
                {
                    return $"{file}|{NewestMemberTicks(file)}";
                }

                return "missing";
            }

            var info = new FileInfo(file);
            return $"{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "missing";
        }
    }

    /// <summary>
    /// The newest last-write time inside a bundle, or the bundle's own when its contents cannot be
    /// listed.
    /// </summary>
    /// <remarks>
    /// Some installed plugins protect their bundle: the folder can be opened by name but not
    /// walked, and an attempt to enumerate it raises. Such a module cannot be fingerprinted from
    /// its members, and returning nothing would make it the one module re-read on every launch —
    /// which for a plugin nobody can load anyway is pure cost. The directory's own timestamp is a
    /// weaker fingerprint than the newest member, but it is a fingerprint, and it is stable.
    /// </remarks>
    private static long NewestMemberTicks(string directory)
    {
        try
        {
            long newest = 0;
            foreach (var member in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                var ticks = File.GetLastWriteTimeUtc(member).Ticks;
                if (ticks > newest)
                {
                    newest = ticks;
                }
            }

            return newest;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            try
            {
                return Directory.GetLastWriteTimeUtc(directory).Ticks;
            }
            catch (Exception inner) when (inner is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return 0;
            }
        }
    }

    /// <summary>Reads the index. Never throws: a missing or broken index means a full scan, not a failure.</summary>
    public PluginIndexLoadResult Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return new PluginIndexLoadResult(PluginIndexState.Missing, Empty(), null);
            }

            var text = File.ReadAllText(FilePath);
            if (string.IsNullOrWhiteSpace(text))
            {
                return new PluginIndexLoadResult(PluginIndexState.Empty, Empty(), null);
            }

            var index = JsonSerializer.Deserialize<PluginIndex>(text, Json);
            if (index is null || index.Version != CurrentVersion || index.Entries is null)
            {
                return new PluginIndexLoadResult(
                    PluginIndexState.Corrupt,
                    Empty(),
                    index is null ? "the file held nothing" : $"version {index.Version} is not {CurrentVersion}");
            }

            return new PluginIndexLoadResult(PluginIndexState.Loaded, index, null);
        }
        catch (JsonException ex)
        {
            // The file was there and could be read; it simply was not an index. Calling that
            // "unreadable" would be a lie about the disk, and the two are told apart so a user whose
            // file is genuinely locked is not sent looking for corruption.
            return new PluginIndexLoadResult(PluginIndexState.Corrupt, Empty(), ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new PluginIndexLoadResult(PluginIndexState.Unreadable, Empty(), $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Writes the index atomically. Never throws.</summary>
    public bool Save(IEnumerable<PluginIndexEntry> entries)
    {
        var list = entries
            .Where(entry => entry is not null && !string.IsNullOrWhiteSpace(entry.Path))
            .Take(MaxEntries)
            .ToList();

        var index = new PluginIndex(CurrentVersion, list);

        try
        {
            Directory.CreateDirectory(Root);

            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(index, Json));

            // Replace rather than overwrite: a crash between the two leaves the previous index
            // intact, and a partial index is worse than an old one because it would hide modules
            // that are still installed.
            if (File.Exists(FilePath))
            {
                File.Replace(temp, FilePath, null);
            }
            else
            {
                File.Move(temp, FilePath, true);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            SaveFailureCount++;
            LastSaveError = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    /// <summary>Forgets everything, so the next scan asks every module again.</summary>
    public bool Clear() => Save([]);

    private static PluginIndex Empty() => new(CurrentVersion, []);
}
