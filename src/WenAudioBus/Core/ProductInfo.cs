namespace WenAudioBus.Core;

/// <summary>
/// Product identity. The single place that owns the product name and version,
/// so that ViewModels and Views never hard-code them.
/// </summary>
/// <remarks>
/// M1 scope: identity only. No audio functionality lives in Core yet.
/// </remarks>
internal static class ProductInfo
{
    public const string Name = "WEN Audio Bus";

    public const string Version = "0.1.0";

    public const string Stage = "M1 - Product Skeleton / Architecture Baseline";
}
