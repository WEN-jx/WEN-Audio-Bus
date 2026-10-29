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

    private ThemePalette(string name, IReadOnlyList<(string Key, string Dark, string Light)> entries, bool dark)
    {
        Name = name;
        _colors = entries.ToDictionary(e => e.Key, e => dark ? e.Dark : e.Light, StringComparer.Ordinal);
        Keys = entries.Select(e => e.Key).ToArray();
    }

    /// <summary>
    /// The colours themselves.
    /// </summary>
    /// <remarks>
    /// Grouped by what they are for, because that is the order a reader needs them in: surfaces from
    /// the window inwards, then lines, then text, then the three colours that carry meaning.
    /// </remarks>
    private static readonly (string Key, string Dark, string Light)[] Entries =
    [
        // ---- surfaces, from the window inwards ---------------------------------------------
        ("ChromeBrush", "#FF1B1E24", "#FFF2F4F7"),
        ("SurfaceBrush", "#FF232830", "#FFFFFFFF"),
        ("SurfaceAltBrush", "#FF20242B", "#FFF7F8FA"),
        ("RaisedBrush", "#FF262A32", "#FFEBEEF3"),
        ("RecessBrush", "#FF1E222A", "#FFE8ECF1"),
        ("WellBrush", "#FF12161C", "#FFDDE3E9"),
        ("ConsoleBrush", "#FF1A1E25", "#FFEAEEF2"),
        ("GrooveBrush", "#FF55606D", "#FFC9D1DA"),

        // ---- lines -------------------------------------------------------------------------
        ("DividerBrush", "#FF333B46", "#FFDCE1E7"),
        ("EdgeBrush", "#FF323A46", "#FFD2D8DF"),
        ("SoftEdgeBrush", "#FF2E353F", "#FFE3E7EC"),
        ("StrongEdgeBrush", "#FF3A4048", "#FFBFC6CF"),
        ("HeavyEdgeBrush", "#FF3A4453", "#FFA9B2BD"),

        // ---- text, brightest to faintest ---------------------------------------------------
        ("TextBrush", "#FFDCDCDC", "#FF1B1E24"),
        ("SubTextBrush", "#FF8E97A6", "#FF4E5865"),
        ("MutedTextBrush", "#FF7A8490", "#FF6C7784"),
        ("FaintTextBrush", "#FF5F6874", "#FF8B94A0"),

        // ---- the accent: what is on, and what the user should look at -----------------------
        ("AccentBrush", "#FF6FCF97", "#FF15875A"),
        ("AccentBrightBrush", "#FF7BD9A2", "#FF0E9A64"),
        ("AccentWellBrush", "#FF2E4A3C", "#FFD9F2E7"),
        ("ThumbBrush", "#FFF2F4F6", "#FFFFFFFF"),

        // ---- a warning: something is playing that WEN cannot carry, or a value out of range -
        ("WarningBrush", "#FFD9A441", "#FF9A6A05"),
        ("WarningWellBrush", "#FF2C2620", "#FFFFF5DF"),
        ("WarningEdgeBrush", "#FF4A3F2A", "#FFE7D2A5"),
        ("WarningTextBrush", "#FFD8C8A8", "#FF6B5218"),
        ("WarningMutedBrush", "#FF7A6A4A", "#FF97711F"),

        // ---- a failure: a plugin that will not load, a session that cannot be written ------
        ("DangerBrush", "#FFD98A8A", "#FFB2332E"),
        ("DangerStrongBrush", "#FFB45B5B", "#FFA02B27"),
        ("DangerWellBrush", "#FF4A2A2E", "#FFFDECE9"),
    ];

    /// <summary>The palette the product is designed around.</summary>
    public static ThemePalette Dark { get; } = new("Dark", Entries, dark: true);

    /// <summary>The light palette: the same roles, the other way round.</summary>
    public static ThemePalette Light { get; } = new("Light", Entries, dark: false);

    /// <summary>"Dark" or "Light", for a report.</summary>
    public string Name { get; }

    /// <summary>Every role this palette defines.</summary>
    public IReadOnlyList<string> Keys { get; }

    /// <summary>The colour behind a role, as <c>#AARRGGBB</c>.</summary>
    public string this[string key] => _colors.TryGetValue(key, out var hex) ? hex : "#FFFF00FF";

}
