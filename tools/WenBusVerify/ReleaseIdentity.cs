namespace WenBusVerify;

/// <summary>
/// The release the verification suite is written against, in one place.
/// </summary>
/// <remarks>
/// <para>
/// The cases that check "the shipped build carries the release version" used to spell the number
/// out. Spelling it out twice - once in the product, once in the check - means every release edit
/// has to touch the checks too, and the natural mistake is to relax the check instead of moving
/// it. This type is the one place the suite states the number; the cases compare every source of
/// truth against it, so the strength of the assertion is unchanged: four csproj properties, the
/// manifest, ProductInfo, the installer, the build script, the README and the built assembly all
/// still have to agree.
/// </para>
/// </remarks>
internal static class ReleaseIdentity
{
    /// <summary>The three-part release version, as every source of truth must state it.</summary>
    public const string Version = "3.0.25";

    /// <summary>The four-part assembly and file version derived from it.</summary>
    public const string FileVersion = Version + ".0";

    /// <summary>The stage this release closes.</summary>
    public const string Stage = "V3";

    /// <summary>The product name the packaging scripts stamp.</summary>
    public const string ProductName = "WEN Audio Bus";
}
