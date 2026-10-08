namespace WenAudioBus.Core;

/// <summary>
/// Product identity. The single place that owns the product name and version,
/// so that ViewModels and Views never hard-code them.
/// </summary>
internal static class ProductInfo
{
    public const string Name = "WEN Audio Bus";

    public const string Version = "0.3.0";

    public const string Stage = "M3 - App Volume & Mute (single-session per-app volume and mute)";
}
