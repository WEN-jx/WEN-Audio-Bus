namespace WenAudioBus.Core;

/// <summary>
/// Product identity. The single place that owns the product name and version,
/// so that ViewModels and Views never hard-code them.
/// </summary>
internal static class ProductInfo
{
    public const string Name = "WEN Audio Bus";

    public const string Version = "0.2.0";

    public const string Stage = "M2 - App Discovery (read-only audio session discovery)";
}
