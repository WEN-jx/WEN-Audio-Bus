using System.Windows;
using WenAudioBus.Core.Theming;

namespace WenBusVerify;

/// <summary>
/// Loads the product's theme dictionaries into this process, the way the product loads them.
/// </summary>
/// <remarks>
/// Building a product window in the harness fails without them: a control's markup names roles and
/// templates that live in these dictionaries, and a static reference that finds nothing throws
/// while the control is being constructed. Loading them once, exactly as App.xaml does, is what
/// makes a window here behave like a window in the product.
/// </remarks>
internal static class ProductTheme
{
    private static bool _loaded;

    /// <summary>The dictionaries, in the order App.xaml merges them.</summary>
    internal static IReadOnlyList<ResourceDictionary> Dictionaries { get; private set; } = [];

    internal static void Ensure()
    {
        if (_loaded)
        {
            return;
        }

        if (Application.Current is null)
        {
            _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        }

        var application = Application.Current!;
        application.Resources.MergedDictionaries.Clear();

        var loaded = new List<ResourceDictionary>();

        foreach (var name in new[] { "MixerTheme", "PluginRackTheme" })
        {
            var dictionary = new ResourceDictionary
            {
                Source = new Uri(
                    $"pack://application:,,,/WENAudioBus;component/Themes/{name}.xaml",
                    UriKind.Absolute),
            };

            application.Resources.MergedDictionaries.Add(dictionary);
            loaded.Add(dictionary);
        }

        // The palette is what the roles resolve against; the product applies it before its first
        // window for the same reason.
        ThemeManager.Apply(AppTheme.Dark, force: true);

        Dictionaries = loaded;
        _loaded = true;
    }
}
