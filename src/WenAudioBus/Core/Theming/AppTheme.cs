using System.IO;
using Microsoft.Win32;

namespace WenAudioBus.Core.Theming;

/// <summary>
/// Which palette the product draws with, as a choice the user made.
/// </summary>
/// <remarks>
/// Kept apart from <see cref="Localization.AppLanguage"/> on purpose: a user can want English with
/// the dark console look, or Chinese with the light one, and tying the two together would take that
/// choice away for no reason.
/// </remarks>
public enum AppTheme
{
    /// <summary>Whatever Windows is set to.</summary>
    FollowSystem = 0,

    /// <summary>Obsidian dark console (黑夜工作室).</summary>
    Dark = 1,

    /// <summary>Studio light surface for bright rooms (明亮白天).</summary>
    Light = 2,

    /// <summary>Warm graphite slate dark console (石墨暖灰).</summary>
    WarmSlate = 3,

    /// <summary>Midnight navy dark console (午夜深蓝).</summary>
    Midnight = 4,
}

/// <summary>Turns a theme preference into the palette actually drawn.</summary>
public static class AppThemeChoice
{
    /// <summary>Whether the preference resolves to one of the dark palettes on this machine.</summary>
    public static bool IsDark(AppTheme preference) => preference switch
    {
        AppTheme.Dark or AppTheme.WarmSlate or AppTheme.Midnight => true,
        AppTheme.Light => false,
        _ => !WindowsPrefersLight(),
    };

    /// <summary>The palette a preference resolves to.</summary>
    public static ThemePalette Resolve(AppTheme preference) => preference switch
    {
        AppTheme.Dark => ThemePalette.Dark,
        AppTheme.Light => ThemePalette.Light,
        AppTheme.WarmSlate => ThemePalette.WarmSlate,
        AppTheme.Midnight => ThemePalette.Midnight,
        _ => WindowsPrefersLight() ? ThemePalette.Light : ThemePalette.Dark,
    };

    /// <summary>
    /// Whether Windows is set to light app mode.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why the registry.</b> This is the one place where reading it is the documented way to ask
    /// the question: <c>AppsUseLightTheme</c> is the value Windows' own Settings page writes, and no
    /// public WPF surface reports it. The read is a peek at one DWORD under the current user; it
    /// creates nothing, changes nothing, and needs no rights. Writing is what the product's startup
    /// design avoids, and that has not changed.
    /// </para>
    /// <para>
    /// <b>When the answer is missing.</b> An unreadable value - a machine with the key removed, a
    /// restricted account, a future Windows that moves it - falls back to dark, which is the palette
    /// the product is designed around, rather than to a guess that might be wrong.
    /// </para>
    /// </remarks>
    private static bool WindowsPrefersLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");

            return key?.GetValue("AppsUseLightTheme") is int value && value != 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException
                                       or UnauthorizedAccessException
                                       or IOException)
        {
            return false;
        }
    }
}
