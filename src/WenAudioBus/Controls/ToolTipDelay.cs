using System.Windows;
using System.Windows.Controls;

namespace WenAudioBus.Controls;

/// <summary>
/// Gives every tooltip in the product the same delay before it appears.
/// </summary>
/// <remarks>
/// <para>
/// Windows' own default is about half a second, which is short enough that a pointer crossing a
/// toolbar on its way somewhere else leaves a trail of yellow boxes behind it. The product's
/// controls sit close together, so that is not a rarity here, it is what happens every time
/// someone reaches for the far end of a header.
/// </para>
/// <para>
/// A second and a bit is long enough that a tooltip means "I stopped here because I want to know
/// what this is", and short enough that it still feels like the interface answering rather than
/// making the user wait. It is also long enough to read: once a tooltip is up it stays up for
/// eight seconds, because a sentence explaining what a fader can and cannot do takes longer to
/// read than the default five seconds allow.
/// </para>
/// <para>
/// It is applied through a class handler rather than a style because
/// <see cref="ToolTipService.InitialShowDelayProperty"/> does not inherit. A style would have to
/// be repeated for every control type and would miss everything a template generates, which is
/// most of the channel strips. A handler on <see cref="FrameworkElement.LoadedEvent"/> reaches
/// each element as it is loaded, including the ones an <see cref="ItemsControl"/> creates later.
/// </para>
/// </remarks>
internal static class ToolTipDelay
{
    /// <summary>How long the pointer must rest before a tooltip appears.</summary>
    public const int InitialShowMilliseconds = 1200;

    /// <summary>How long a tooltip stays once it is up.</summary>
    public const int ShowMilliseconds = 8000;

    private static bool _registered;

    /// <summary>
    /// Starts applying the delay to every element as it loads.
    /// </summary>
    /// <remarks>
    /// Safe to call more than once: a second call would add a second handler and set the same
    /// values twice, which costs nothing but is not what anyone means by calling this.
    /// </remarks>
    public static void Register()
    {
        if (_registered)
        {
            return;
        }

        _registered = true;

        EventManager.RegisterClassHandler(
            typeof(FrameworkElement),
            FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnElementLoaded));
    }

    private static void OnElementLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not DependencyObject element)
        {
            return;
        }

        ToolTipService.SetInitialShowDelay(element, InitialShowMilliseconds);
        ToolTipService.SetShowDuration(element, ShowMilliseconds);
    }
}
