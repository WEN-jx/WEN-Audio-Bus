using System.Windows.Media;

namespace WenAudioBus.Core.Theming;

/// <summary>
/// The brushes the product's own code paints with, kept in step with the palette.
/// </summary>
/// <remarks>
/// <para>
/// <b>The problem this solves.</b> XAML asks for a colour by name every time it draws, so swapping
/// the palette re-resolves it for free. Code cannot: a view model that decided "this application is
/// playing, so the row is green" holds a brush object, and a brush object keeps the colour it was
/// built with. Before this, those brushes were <c>static readonly</c> - the green of a playing
/// application was decided once per process, and a light theme would have left it there.
/// </para>
/// <para>
/// <b>How it stays in step.</b> One instance per role is created and never replaced; a theme change
/// writes a new <see cref="SolidColorBrush.Color"/> into the instances already handed out. WPF
/// repaints every element holding one, without any rebinding, any notification and any window being
/// rebuilt - which matters because these brushes are read from bindings that fire on audio frames,
/// not on user actions.
/// </para>
/// <para>
/// <b>Thread.</b> Brushes are dispatcher-affine, so this is created and recoloured on the UI thread
/// only, like every other brush in the product.
/// </para>
/// </remarks>
public static class PaletteBrushes
{
    private static readonly Dictionary<string, SolidColorBrush> Cache = new(StringComparer.Ordinal);

    /// <summary>The brush for a palette role, shared by every caller and updated in place.</summary>
    public static SolidColorBrush For(string key)
    {
        if (Cache.TryGetValue(key, out var brush))
        {
            return brush;
        }

        brush = new SolidColorBrush(ThemeColor(key));
        Cache[key] = brush;
        return brush;
    }

    /// <summary>
    /// Repaints every brush already handed out for a new palette.
    /// </summary>
    /// <remarks>
    /// Only the brushes that exist are touched: a role nothing has asked for yet is created from the
    /// current palette the first time it is asked for, so there is no second cache to invalidate.
    /// </remarks>
    internal static void Recolour(ThemePalette palette)
    {
        foreach (var (key, brush) in Cache)
        {
            brush.Color = Parse(palette[key]);
        }
    }

    private static Color ThemeColor(string key) => Parse(ThemeManager.Current[key]);

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}
