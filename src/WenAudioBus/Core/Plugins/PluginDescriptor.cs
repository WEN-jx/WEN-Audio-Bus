using System.IO;

namespace WenAudioBus.Core.Plugins;

/// <summary>
/// What kind of VST3 class a descriptor points at.
/// </summary>
/// <remarks>
/// The VST3 spec identifies a plugin class by a category string such as
/// <c>"Audio Module Class"</c> or <c>"Component Controller Class"</c>. Only the audio module
/// is something that processes audio; the others describe the editing half. The V2 host only
/// offers audio modules to a track, so the distinction is modelled rather than left to string
/// comparisons scattered through the loader.
/// </remarks>
internal enum PluginClassKind
{
    /// <summary>Not an audio module — a controller, a test class, or an unknown category.</summary>
    Other,

    /// <summary>An <c>Audio Module Class</c>: the thing that can go on a track.</summary>
    AudioModule,
}

/// <summary>
/// One VST3 class discovered inside a module binary.
/// </summary>
/// <param name="Name">The class's display name as the plugin itself reports it.</param>
/// <param name="Category">The raw category string, kept verbatim for diagnostics.</param>
/// <param name="ClassIndex">The index the factory uses to instantiate this class.</param>
/// <param name="ClassId">The 16-byte class id, held as the canonical 32-character hex string.</param>
/// <param name="Kind">Whether this is an audio module or something else.</param>
/// <param name="HasView">
/// Whether the class created an editor view when the scan asked, or null when the scan could not
/// ask — the module took too long, or died in the asking. Null is not "no": it is "unknown", and
/// the rack shows no tag for it rather than a wrong one.
/// </param>
/// <param name="SubCategories">
/// Optional pipe-separated VST3 subcategories reported by <c>IPluginFactory2::getClassInfo2</c>
/// (for example <c>"Fx|EQ"</c> or <c>"Fx|Dynamics|Compressor"</c>). Empty when the module only
/// implements <c>IPluginFactory</c> or came from an older index.
/// </param>
internal sealed record PluginClass(
    string Name,
    string Category,
    int ClassIndex,
    string ClassId,
    PluginClassKind Kind,
    bool? HasView = null,
    string SubCategories = "")
{
    /// <summary>True when the category string marks this as an audio module.</summary>
    public static PluginClassKind ClassifyCategory(string? category) =>
        category is not null &&
        category.Contains("Audio Module", StringComparison.OrdinalIgnoreCase)
            ? PluginClassKind.AudioModule
            : PluginClassKind.Other;
}

/// <summary>
/// A loadable VST3 module: its binary path, the factory's identity, and the classes it publishes.
/// </summary>
/// <remarks>
/// <para>
/// A descriptor is produced by discovery only — it never holds a live instance. That separation
/// is deliberate: §14.2.5 requires that scanning, preset reading, GUI and management stay off the
/// audio path, and the cheapest way to guarantee it is for the scan product to be plain data that
/// the audio path can never accidentally use.
/// </para>
/// <para>
/// The path is the binary that <c>LoadLibraryEx</c> can actually load. A VST3 bundle is
/// <b>a directory</b> ending in <c>.vst3</c>, and the real PE lives inside it under
/// <c>Contents\x86_64-win\</c>; discovery resolves that and records the resolved binary, because
/// a host that stores the bundle path and loads it directly will fail on every modern plugin.
/// </para>
/// </remarks>
internal sealed record PluginDescriptor(
    string BinaryPath,
    string BundlePath,
    string Vendor,
    string VendorUrl,
    string VendorEmail,
    int FactoryFlags,
    IReadOnlyList<PluginClass> Classes)
{
    /// <summary>The file name of the binary, which is what a user recognises in a list.</summary>
    public string FileName => Path.GetFileName(BinaryPath);

    /// <summary>The audio modules in this module, in factory order.</summary>
    public IEnumerable<PluginClass> AudioModules =>
        Classes.Where(c => c.Kind == PluginClassKind.AudioModule);

    /// <summary>True when the module publishes at least one audio module.</summary>
    public bool HasAudioModule => Classes.Any(c => c.Kind == PluginClassKind.AudioModule);

    /// <summary>
    /// A one-line description of why a module is unusable, or <c>null</c> when it is usable.
    /// Discovery records this instead of silently dropping a module, so a plugin that fails to
    /// load is visible to the user rather than merely absent.
    /// </summary>
    public string? UnusableReason =>
        HasAudioModule ? null : "no Audio Module Class published";
}

/// <summary>
/// The outcome of discovering one candidate path.
/// </summary>
/// <param name="Path">The candidate that was inspected — bundle directory or bare binary.</param>
/// <param name="Descriptor">The module, when it could be read.</param>
/// <param name="Failure">Why it could not be read, when <paramref name="Descriptor"/> is null.</param>
internal sealed record PluginScanEntry(
    string Path,
    PluginDescriptor? Descriptor,
    string? Failure)
{
    /// <summary>True when a descriptor was produced.</summary>
    public bool Succeeded => Descriptor is not null;
}
