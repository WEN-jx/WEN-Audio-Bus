using System.Text.Json;

namespace WenAudioBus.Core.Plugins;

/// <summary>
/// What one isolated module probe sends back to the scanning process.
/// </summary>
/// <remarks>
/// <para>
/// Reading a VST3 is not a passive act: <c>GetPluginFactory</c> runs the plugin's own code, and a
/// plugin is free to take the process with it. Ten of the seventy modules installed on the
/// development machine do exactly that (the WaveShell builds), which is why the scan cannot run
/// module code in the product's process — one click on 扫描 would end the session.
/// </para>
/// <para>
/// So the product scans the folders itself (plain file-system work, safe anywhere) and reads each
/// module in a short-lived child of its own executable. A child that dies is one entry marked
/// "crashed", and the rest of the catalog still arrives.
/// </para>
/// </remarks>
internal sealed record PluginScanPayload(
    string Path,
    string? BinaryPath,
    string? BundlePath,
    string? Vendor,
    string? VendorUrl,
    string? VendorEmail,
    int FactoryFlags,
    IReadOnlyList<PluginScanClassPayload>? Classes,
    string? Failure)
{
    /// <summary>The argument that turns a second instance into a one-module probe.</summary>
    public const string Argument = "--plugin-scan-module";

    /// <summary>True when this invocation is the probe rather than the product.</summary>
    public static bool IsProbeInvocation(string[] args) =>
        args.Length > 0 && args[0].Equals(Argument, StringComparison.OrdinalIgnoreCase);

    /// <summary>Turns a scan result into the one line the probe prints.</summary>
    public static string Serialize(PluginScanEntry entry)
    {
        var descriptor = entry.Descriptor;

        var payload = new PluginScanPayload(
            entry.Path,
            descriptor?.BinaryPath,
            descriptor?.BundlePath,
            descriptor?.Vendor,
            descriptor?.VendorUrl,
            descriptor?.VendorEmail,
            descriptor?.FactoryFlags ?? 0,
            descriptor?.Classes
                .Select(c => new PluginScanClassPayload(
                    c.Name, c.Category, c.ClassIndex, c.ClassId,
                    string.IsNullOrEmpty(c.SubCategories) ? null : c.SubCategories))
                .ToList(),
            entry.Failure);

        return JsonSerializer.Serialize(payload);
    }

    /// <summary>Rebuilds a scan result from the probe's line, or reports why it cannot.</summary>
    public static bool TryParse(string? line, string path, out PluginScanEntry entry, out string? error)
    {
        entry = new PluginScanEntry(path, null, "the probe returned nothing");
        error = null;

        if (string.IsNullOrWhiteSpace(line))
        {
            error = "the probe returned nothing";
            return false;
        }

        PluginScanPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<PluginScanPayload>(line);
        }
        catch (JsonException ex)
        {
            error = $"the probe's answer is not readable: {ex.Message}";
            return false;
        }

        if (payload is null)
        {
            error = "the probe returned an empty answer";
            return false;
        }

        if (payload.Classes is null || payload.BinaryPath is null || payload.BundlePath is null)
        {
            entry = new PluginScanEntry(payload.Path, null, payload.Failure ?? "the probe could not read the module");
            return true;
        }

        var classes = payload.Classes
            .Select(c => new PluginClass(
                c.Name,
                c.Category,
                c.ClassIndex,
                c.ClassId,
                PluginClass.ClassifyCategory(c.Category),
                SubCategories: c.SubCategories ?? string.Empty))
            .ToList();

        entry = new PluginScanEntry(
            payload.Path,
            new PluginDescriptor(
                payload.BinaryPath,
                payload.BundlePath,
                payload.Vendor ?? string.Empty,
                payload.VendorUrl ?? string.Empty,
                payload.VendorEmail ?? string.Empty,
                payload.FactoryFlags,
                classes),
            null);

        return true;
    }
}

/// <summary>One class inside the module, as the probe reports it.</summary>
internal sealed record PluginScanClassPayload(
    string Name,
    string Category,
    int ClassIndex,
    string ClassId,
    string? SubCategories = null);

/// <summary>
/// The second line a scan probe prints: which audio classes created an editor view.
/// </summary>
/// <remarks>
/// The probe prints its factory line <i>before</i> it starts asking for views, because asking
/// means instantiating the plugin, and a plugin is free to hang or die there. A module whose
/// second line never arrives keeps its catalog entry — with its view tags simply unknown —
/// instead of disappearing from the list for a question it was never required to answer.
/// </remarks>
internal static class PluginScanViewPayload
{
    internal sealed record Answer(int ClassIndex, bool HasView);

    public static string Serialize(IReadOnlyList<Answer> answers) =>
        JsonSerializer.Serialize(answers);

    /// <summary>Reads the second line, or nothing when it is absent or unreadable.</summary>
    public static IReadOnlyList<Answer>? TryParse(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<List<Answer>>(line);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
