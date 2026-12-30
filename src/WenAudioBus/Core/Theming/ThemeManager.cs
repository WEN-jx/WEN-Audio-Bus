using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace WenAudioBus.Core.Theming;

/// <summary>
/// Publishes the chosen palette as WPF resources, and keeps it current at runtime.
/// </summary>
/// <remarks>
/// <para>
/// <b>One dictionary, replaced.</b> The palette is inserted as the first merged dictionary of the
/// application, ahead of the styles that name it. Switching themes replaces that one dictionary and
/// nothing else: every <c>DynamicResource</c> that names a role re-resolves against the new one, so
/// open windows repaint in place. This is why the markup asks for roles dynamically and never with
/// <c>StaticResource</c> - a static reference is resolved once, at load, and would keep the old
/// colour for the life of the window.
/// </para>
/// <para>
/// <b>Before there is an application.</b> A check or a headless run has no <see cref="Application"/>,
/// and there is nothing to publish to. The palette is still resolved, still reported by
/// <see cref="Current"/>, and still what <see cref="PaletteBrushes"/> paints with, so the same code
/// path can be verified without a window.
/// </para>
/// </remarks>
public static class ThemeManager
{
    private static ResourceDictionary? _published;
    private static bool _listeningSystemPreference;

    /// <summary>The choice the user made, before "follow the system" is resolved.</summary>
    public static AppTheme Preference { get; private set; } = AppTheme.FollowSystem;

    /// <summary>The palette currently drawn.</summary>
    public static ThemePalette Current { get; private set; } = ThemePalette.Dark;

    /// <summary>Raised after a new palette is in place, for the few things XAML cannot re-resolve.</summary>
    public static event EventHandler? Applied;

    /// <summary>
    /// Puts a palette in place. Safe to call before the first window exists, and again after.
    /// </summary>
    /// <remarks>
    /// Calling it with the choice already in force is allowed and does nothing: the settings window
    /// writes on every change, and a user clicking the current theme again should not repaint the
    /// product.
    /// </remarks>
    public static void Apply(AppTheme preference, bool force = false)
    {
        var resolved = AppThemeChoice.Resolve(preference);

        if (!force && preference == Preference && ReferenceEquals(Current, resolved) && _published is not null)
        {
            return;
        }

        Preference = preference;
        Current = resolved;
        EnsureSystemPreferenceListener(preference == AppTheme.FollowSystem);

        // Code-side brushes first: they are what a playing row's colour comes from, and a palette
        // change that reached the windows but not them would leave the product half-dressed.
        PaletteBrushes.Recolour(resolved);
        Publish(resolved);

        Applied?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Unsubscribes the Windows theme change listener during process shutdown.</summary>
    public static void Shutdown()
    {
        if (!_listeningSystemPreference)
        {
            return;
        }

        _listeningSystemPreference = false;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
    }

    private static void EnsureSystemPreferenceListener(bool listen)
    {
        if (listen && !_listeningSystemPreference)
        {
            _listeningSystemPreference = true;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }
        else if (!listen && _listeningSystemPreference)
        {
            _listeningSystemPreference = false;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        }
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General || Preference != AppTheme.FollowSystem)
        {
            return;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return;
        }

        if (dispatcher.CheckAccess())
        {
            Apply(AppTheme.FollowSystem);
        }
        else
        {
            dispatcher.BeginInvoke(() =>
            {
                if (Preference == AppTheme.FollowSystem)
                {
                    Apply(AppTheme.FollowSystem);
                }
            });
        }
    }

    private static void Publish(ThemePalette palette)
    {
        var application = Application.Current;
        if (application is null)
        {
            return;
        }

        var dictionary = BuildDictionary(palette);

        var merged = application.Resources.MergedDictionaries;
        if (_published is not null && merged.Contains(_published))
        {
            merged[merged.IndexOf(_published)] = dictionary;
        }
        else
        {
            merged.Insert(0, dictionary);
        }

        _published = dictionary;
    }

    /// <summary>
    /// The dictionary a palette becomes: one frozen brush per role, ready for XAML.
    /// </summary>
    /// <remarks>
    /// Split out from <see cref="Publish"/> so it can be checked without an application: what a
    /// palette publishes is the part that can be wrong, and the four lines that insert it into
    /// <see cref="Application.Resources"/> cannot.
    /// </remarks>
    internal static ResourceDictionary BuildDictionary(ThemePalette palette)
    {
        var dictionary = new ResourceDictionary();

        foreach (var key in palette.Keys)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(palette[key]));
            brush.Freeze();
            dictionary[key] = brush;
        }

        return dictionary;
    }
}
