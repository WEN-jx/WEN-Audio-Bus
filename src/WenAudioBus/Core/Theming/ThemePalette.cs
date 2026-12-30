namespace WenAudioBus.Core.Theming;

/// <summary>
/// One palette: the named colours the product draws with, in one theme.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a table and not two dictionaries of XAML.</b> The windows and the two theme dictionaries
/// held 56 different colour values between them, most of them shades of the same two or three greys
/// chosen one at a time. Nothing tied a shade to what it meant, so nothing could be changed as a
/// set - which is exactly what a second theme has to do. This collapses those 56 into 28 named
/// roles, each with a dark and a light value, and both reads them through the same key.
/// </para>
/// <para>
/// <b>What the names mean.</b> A role says where a colour is used, not what colour it is:
/// <c>SurfaceBrush</c> is the panel a control sits on, <c>EdgeBrush</c> is the line that separates
/// two of them, <c>FaintTextBrush</c> is text the user reads only if they are looking for it. A name
/// that said "dark grey" would have to be renamed to be used in the light theme.
/// </para>
/// <para>
/// <b>Both palettes are here, side by side.</b> Like the string table, one line holds both values,
/// so a reviewer can see whether a key is brighter or darker than its neighbours in either theme,
/// and a check can fail if one palette gains a key the other lacks.
/// </para>
/// </remarks>
public sealed class ThemePalette
{
    private readonly Dictionary<string, string> _colors;

    private ThemePalette(
        string name,
        IReadOnlyList<(string Key, string Dark, string Light, string WarmSlate, string Midnight)> entries,
        Func<(string Key, string Dark, string Light, string WarmSlate, string Midnight), string> pick)
    {
        Name = name;
        _colors = entries.ToDictionary(e => e.Key, pick, StringComparer.Ordinal);
        Keys = entries.Select(e => e.Key).ToArray();
    }

    /// <summary>
    /// All four WEN Studio Design System v2.0 palettes side by side.
    /// </summary>
    private static readonly (string Key, string Dark, string Light, string WarmSlate, string Midnight)[] Entries =
    [
        // ---- WEN Studio Design System v2.0 surfaces (Panel, Surface, SurfaceAlt, Canvas, Hover, Pressed) ----
        ("ChromeBrush", "#FF181B20", "#FFF6F8FA", "#FF23211E", "#FF141B27"),
        ("SurfaceBrush", "#FF1E2228", "#FFFFFFFF", "#FF2A2724", "#FF1B2433"),
        ("SurfaceAltBrush", "#FF242931", "#FFF0F3F7", "#FF322F2B", "#FF222D3F"),
        ("RaisedBrush", "#FF242931", "#FFF0F3F7", "#FF322F2B", "#FF222D3F"),
        ("RecessBrush", "#FF121417", "#FFEEF1F5", "#FF1A1917", "#FF0E131C"),
        ("WellBrush", "#FF121417", "#FFEEF1F5", "#FF1A1917", "#FF0E131C"),
        ("ConsoleBrush", "#FF121417", "#FFEEF1F5", "#FF1A1917", "#FF0E131C"),
        ("GrooveBrush", "#FF2B313B", "#FFE5EAF1", "#FF3B3732", "#FF2A374C"),
        ("PressedBrush", "#FF343C48", "#FFD8E0EA", "#FF46413B", "#FF34435C"),

        // ---- lines (1px hairlines: BorderSubtle, Border, BorderStrong) --------------------------------------
        ("DividerBrush", "#FF262B34", "#FFE2E7EE", "#FF35322D", "#FF232E40"),
        ("EdgeBrush", "#FF323944", "#FFCDD5E0", "#FF433F39", "#FF2F3D54"),
        ("SoftEdgeBrush", "#FF262B34", "#FFE2E7EE", "#FF35322D", "#FF232E40"),
        ("StrongEdgeBrush", "#FF444D5B", "#FFAEBAC9", "#FF57524B", "#FF415370"),
        ("HeavyEdgeBrush", "#FF444D5B", "#FFAEBAC9", "#FF57524B", "#FF415370"),

        // ---- text, brightest to faintest -------------------------------------------------------------------
        ("TextBrush", "#FFECEFF4", "#FF171C24", "#FFF2EDE6", "#FFEBF1F8"),
        ("SubTextBrush", "#FFA4AEBC", "#FF434E5E", "#FFB7AEA3", "#FFA2B1C6"),
        ("MutedTextBrush", "#FF8F9AA9", "#FF4F5B6D", "#FFA2998E", "#FF8D9DB5"),
        ("FaintTextBrush", "#FF7E8A9B", "#FF5E6B7D", "#FF8F867B", "#FF7B8CA6"),

        // ---- product accent: Studio Cyan (#22B8CF darks / #0B7C8F light) -----------------------------------
        ("AccentBrush", "#FF22B8CF", "#FF0B7C8F", "#FF22B8CF", "#FF22B8CF"),
        ("AccentBrightBrush", "#FF3BC9DB", "#FF096575", "#FF3BC9DB", "#FF3BC9DB"),
        ("AccentPressedBrush", "#FF0EA5B7", "#FF075260", "#FF0EA5B7", "#FF0EA5B7"),
        ("AccentWellBrush", "#FF11262D", "#FFE3F5F8", "#FF11262D", "#FF11262D"),
        ("AccentFgBrush", "#FF0B1014", "#FFFFFFFF", "#FF0B1014", "#FF0B1014"),
        ("ThumbBrush", "#FFE8ECF2", "#FFFFFFFF", "#FFF0EAE1", "#FFE6EEF8"),

        // ---- semantic states -------------------------------------------------------------------------------
        ("OkBrush", "#FF34D399", "#FF0E7A53", "#FF34D399", "#FF34D399"),
        ("OkWellBrush", "#FF122A22", "#FFE2F6EE", "#FF122A22", "#FF122A22"),
        ("MuteBrush", "#FFEAB308", "#FF9A6B00", "#FFEAB308", "#FFEAB308"),
        ("MuteWellBrush", "#FF292310", "#FFFCF3D6", "#FF292310", "#FF292310"),
        ("MeterPeakBrush", "#FFEF4444", "#FFDC2626", "#FFEF4444", "#FFEF4444"),

        // ---- warning ---------------------------------------------------------------------------------------
        ("WarningBrush", "#FFF5B041", "#FF9A5D00", "#FFF5B041", "#FFF5B041"),
        ("WarningWellBrush", "#FF2B2212", "#FFFDF2DD", "#FF2B2212", "#FF2B2212"),
        ("WarningEdgeBrush", "#FF5C4720", "#FFE2CA92", "#FF5C4720", "#FF5C4720"),
        ("WarningTextBrush", "#FFF7D38C", "#FF694303", "#FFF7D38C", "#FFF7D38C"),
        ("WarningMutedBrush", "#FFD49B35", "#FF855606", "#FFD49B35", "#FFD49B35"),

        // ---- danger ----------------------------------------------------------------------------------------
        ("DangerBrush", "#FFF06464", "#FFC13333", "#FFF06464", "#FFF06464"),
        ("DangerStrongBrush", "#FFD14343", "#FF9F2222", "#FFD14343", "#FFD14343"),
        ("DangerWellBrush", "#FF2D1719", "#FFFDE8E8", "#FF2D1719", "#FF2D1719"),
    ];

    /// <summary>Obsidian dark palette (黑夜工作室).</summary>
    public static ThemePalette Dark { get; } = new("Dark", Entries, static e => e.Dark);

    /// <summary>Studio light palette (明亮白天).</summary>
    public static ThemePalette Light { get; } = new("Light", Entries, static e => e.Light);

    /// <summary>Warm slate dark palette (石墨暖灰).</summary>
    public static ThemePalette WarmSlate { get; } = new("WarmSlate", Entries, static e => e.WarmSlate);

    /// <summary>Midnight navy dark palette (午夜深蓝).</summary>
    public static ThemePalette Midnight { get; } = new("Midnight", Entries, static e => e.Midnight);

    /// <summary>All built-in palettes in display order.</summary>
    public static IReadOnlyList<ThemePalette> All { get; } = [Dark, Light, WarmSlate, Midnight];

    /// <summary>Palette name for diagnostics and reports.</summary>
    public string Name { get; }

    /// <summary>Every role this palette defines.</summary>
    public IReadOnlyList<string> Keys { get; }

    /// <summary>The colour behind a role, as <c>#AARRGGBB</c>.</summary>
    public string this[string key] => _colors.TryGetValue(key, out var hex) ? hex : "#FFFF00FF";

}
