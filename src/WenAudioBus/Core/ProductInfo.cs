namespace WenAudioBus.Core;

/// <summary>
/// Product identity. The single place that owns the product name and version,
/// so that ViewModels and Views never hard-code them.
/// </summary>
internal static class ProductInfo
{
    public const string Name = "WEN Audio Bus";

    /// <summary>
    /// Product version. Mirrors <c>Version</c> in WenAudioBus.csproj; the
    /// Stage 7 acceptance suite asserts the two are the same string.
    /// </summary>
    public const string Version = "3.0.18";

    /// <summary>The release this build belongs to.</summary>
    public const string Stage = "V3";
}
