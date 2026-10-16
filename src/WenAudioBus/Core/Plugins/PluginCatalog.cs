namespace WenAudioBus.Core.Plugins;

/// <summary>
/// The result of one full scan, with the bookkeeping a user-facing list needs.
/// </summary>
/// <remarks>
/// A scan is expensive (it touches every plugin binary on the machine) and produces information
/// that does not change between runs, so the catalog is the thing that gets cached and displayed.
/// It is deliberately plain data: no module stays mapped, no instance exists, and nothing here is
/// reachable from the audio path.
/// </remarks>
internal sealed class PluginCatalog
{
    private readonly List<PluginScanEntry> _entries;

    private PluginCatalog(List<PluginScanEntry> entries, DateTimeOffset scannedAt, string[] roots)
    {
        _entries = entries;
        ScannedAt = scannedAt;
        Roots = roots;
    }

    /// <summary>When the scan that produced this catalog ran.</summary>
    public DateTimeOffset ScannedAt { get; }

    /// <summary>The roots that were searched.</summary>
    public IReadOnlyList<string> Roots { get; }

    /// <summary>Every candidate that was inspected, successful or not.</summary>
    public IReadOnlyList<PluginScanEntry> Entries => _entries;

    /// <summary>The modules that were read successfully.</summary>
    public IEnumerable<PluginDescriptor> Modules =>
        _entries.Where(e => e.Descriptor is not null).Select(e => e.Descriptor!);

    /// <summary>The modules that publish at least one audio module.</summary>
    public IEnumerable<PluginDescriptor> UsableModules => Modules.Where(m => m.HasAudioModule);

    /// <summary>The candidates that could not be read, with the reason.</summary>
    public IEnumerable<PluginScanEntry> Failures => _entries.Where(e => !e.Succeeded);

    /// <summary>How many audio modules were found across every usable module.</summary>
    public int AudioModuleCount => UsableModules.Sum(m => m.AudioModules.Count());

    /// <summary>An empty catalog, for when no scan has run.</summary>
    public static PluginCatalog Empty { get; } =
        new(new List<PluginScanEntry>(), DateTimeOffset.MinValue, Array.Empty<string>());

    /// <summary>Builds a catalog from a scan.</summary>
    public static PluginCatalog From(IEnumerable<PluginScanEntry> entries, IEnumerable<string> roots)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(roots);

        return new PluginCatalog(
            entries.ToList(),
            DateTimeOffset.Now,
            roots.ToArray());
    }

    /// <summary>
    /// Finds the descriptor that owns a given binary path, so a saved track can be re-opened.
    /// </summary>
    /// <remarks>
    /// Matching is on the binary path, not on the bundle: a bundle path is user-visible and may be
    /// a symlink, while the binary is what actually gets loaded.
    /// </remarks>
    public PluginDescriptor? FindByBinaryPath(string binaryPath)
    {
        if (string.IsNullOrWhiteSpace(binaryPath))
        {
            return null;
        }

        return Modules.FirstOrDefault(m =>
            string.Equals(m.BinaryPath, binaryPath, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Finds a specific class inside a descriptor by its class id.</summary>
    public static PluginClass? FindClass(PluginDescriptor descriptor, string classId)
    {
        if (descriptor is null || string.IsNullOrWhiteSpace(classId))
        {
            return null;
        }

        return descriptor.Classes.FirstOrDefault(c =>
            string.Equals(c.ClassId, classId, StringComparison.OrdinalIgnoreCase));
    }
}
