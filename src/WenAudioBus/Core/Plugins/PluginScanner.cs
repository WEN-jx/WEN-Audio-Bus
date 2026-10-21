using System.IO;

namespace WenAudioBus.Core.Plugins;

/// <summary>
/// Finds VST3 modules on disk and reads their class lists.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why discovery is separate from loading.</b> A scan touches every plugin binary on the
/// machine, including ones that are broken or hostile. §14.2.5 requires scanning to stay away
/// from the audio path, so discovery produces plain descriptors and never holds a live instance;
/// what it does hold is a module that it unloads before returning. The caller therefore gets
/// data it can cache, sort and display without any plugin code staying resident.
/// </para>
/// <para>
/// <b>Two hazards that were measured, not guessed.</b>
/// </para>
/// <list type="number">
/// <item><description>Recursive enumeration of <c>Common Files\VST3</c> aborts on
/// ACL-restricted subdirectories: <c>EnumerateFiles(..., AllDirectories)</c> throws
/// <see cref="UnauthorizedAccessException"/> partway and the whole scan is lost. The walk here
/// is manual and per-directory, so one unreadable folder costs one folder.</description></item>
/// <item><description>A <c>.vst3</c> is <b>usually a directory</b> (a bundle), and the real PE sits
/// at <c>Contents\x86_64-win\&lt;name&gt;.vst3</c>. A scanner that only looks for files finds
/// almost nothing on a real machine. Both shapes are handled and the resolved binary is what gets
/// recorded.</description></item>
/// </list>
/// <para>
/// Discovery runs on whatever thread calls it. It is expected to be called from a worker, never
/// from the audio thread, and it makes no attempt to be fast: correctness under a hostile
/// filesystem matters more than scan time.
/// </para>
/// </remarks>
internal sealed class PluginScanner
{
    /// <summary>Where VST3 bundles live when they are installed for all users.</summary>
    public const string MachineWideRoot = @"C:\Program Files\Common Files\VST3";

    /// <summary>Where VST3 bundles live when they are installed for one user.</summary>
    public const string UserRootSuffix = @"VST3";

    private readonly Action<string>? _trace;

    /// <param name="trace">Optional diagnostic sink. Null means silent.</param>
    public PluginScanner(Action<string>? trace = null)
    {
        _trace = trace;
    }

    /// <summary>
    /// The roots this scanner searches by default: the machine-wide folder plus every per-user
    /// folder that exists.
    /// </summary>
    public static IReadOnlyList<string> DefaultRoots()
    {
        var roots = new List<string> { MachineWideRoot };

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(userProfile))
        {
            var perUser = Path.Combine(userProfile, UserRootSuffix);
            if (!roots.Contains(perUser, StringComparer.OrdinalIgnoreCase))
            {
                roots.Add(perUser);
            }
        }

        return roots;
    }

    /// <summary>
    /// Scans every given root and returns one entry per candidate found. Roots that do not exist
    /// are skipped silently; a root that cannot be read yields no entries rather than an
    /// exception, because a machine with no plugins is a valid machine.
    /// </summary>
    public IReadOnlyList<PluginScanEntry> Scan(IEnumerable<string> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);

        var entries = new List<PluginScanEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            foreach (var candidate in EnumerateCandidates(root))
            {
                if (!seen.Add(candidate))
                {
                    continue;
                }

                entries.Add(Inspect(candidate));
            }
        }

        return entries;
    }

    /// <summary>
    /// Yields every candidate under <paramref name="roots"/> once, without reading any native
    /// code.
    /// </summary>
    /// <remarks>
    /// This is the half of a scan that cannot crash: it only walks folders. The isolated scanner
    /// uses it and then reads each candidate in a child process, because <see cref="Inspect"/>
    /// loads the module and a module is allowed to take the process down.
    /// </remarks>
    public IEnumerable<string> EnumerateCandidates(IEnumerable<string> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            foreach (var candidate in EnumerateCandidates(root))
            {
                if (seen.Add(candidate))
                {
                    yield return candidate;
                }
            }
        }
    }

    /// <summary>
    /// Yields every <c>.vst3</c> candidate under <paramref name="root"/> — files and directories
    /// alike — without letting one unreadable folder abort the walk.
    /// </summary>
    private IEnumerable<string> EnumerateCandidates(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            if (!string.IsNullOrWhiteSpace(root))
            {
                _trace?.Invoke($"root not present, skipped: {root}");
            }

            yield break;
        }

        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            var directory = pending.Pop();

            string[] subdirectories;
            string[] files;
            try
            {
                subdirectories = Directory.GetDirectories(directory);
                files = Directory.GetFiles(directory);
            }
            catch (UnauthorizedAccessException)
            {
                _trace?.Invoke($"access denied, subtree skipped: {directory}");
                continue;
            }
            catch (IOException)
            {
                _trace?.Invoke($"io error, subtree skipped: {directory}");
                continue;
            }
            catch (Exception)
            {
                // A filesystem that throws something else is still not a reason to lose the scan.
                _trace?.Invoke($"unreadable, subtree skipped: {directory}");
                continue;
            }

            foreach (var file in files)
            {
                if (HasVst3Extension(file))
                {
                    yield return file;
                }
            }

            foreach (var subdirectory in subdirectories)
            {
                if (HasVst3Extension(subdirectory))
                {
                    // A bundle. Its own contents are not walked as if they were plugins.
                    yield return subdirectory;
                    continue;
                }

                pending.Push(subdirectory);
            }
        }
    }

    private static bool HasVst3Extension(string path) =>
        path.EndsWith(".vst3", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Resolves a candidate to the loadable binary and reads its factory.
    /// </summary>
    /// <remarks>
    /// Every failure mode is turned into an <see cref="PluginScanEntry.Failure"/> string rather
    /// than an exception. There is no such thing as a scan that only half-works: either the
    /// caller gets an entry per candidate, or it gets a truncated list it cannot distinguish from
    /// a short one.
    /// </remarks>
    public PluginScanEntry Inspect(string candidate)
    {
        var binary = ResolveBinary(candidate);
        if (binary is null)
        {
            return new PluginScanEntry(candidate, null, "no loadable binary found in bundle");
        }

        if (!File.Exists(binary))
        {
            return new PluginScanEntry(candidate, null, $"binary not found: {binary}");
        }

        var descriptor = Vst3ModuleReader.TryRead(binary, candidate, _trace, out var failure);
        return new PluginScanEntry(candidate, descriptor, failure);
    }

    /// <summary>
    /// Resolves a candidate path to the PE that can be loaded.
    /// </summary>
    /// <remarks>
    /// A bundle's binary is named after the bundle, so the bundle name is tried first, then a
    /// scan of the architecture folder, because some bundles do not match their folder name.
    /// A bare file is returned as itself.
    /// </remarks>
    public static string? ResolveBinary(string candidate)
    {
        if (File.Exists(candidate))
        {
            return candidate;
        }

        if (!Directory.Exists(candidate))
        {
            return null;
        }

        var name = Path.GetFileName(candidate);
        var architectureDirectory = Path.Combine(candidate, "Contents", "x86_64-win");

        var sameName = Path.Combine(architectureDirectory, name);
        if (File.Exists(sameName))
        {
            return sameName;
        }

        if (Directory.Exists(architectureDirectory))
        {
            try
            {
                var first = Directory
                    .GetFiles(architectureDirectory, "*.vst3")
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();
                if (first is not null)
                {
                    return first;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        return null;
    }
}
