using System.Windows;

namespace WenAudioBus.Controls;

/// <summary>
/// Tells a channel strip whether its fader has to lie down.
/// </summary>
/// <remarks>
/// <para>
/// A standing fader needs height, and the height a channel gets is whatever the window leaves
/// it. Below a certain height the fader does not become shorter, it becomes unusable: a few
/// dozen pixels of travel cannot express 0-200%, and a control that cannot be aimed is worse
/// than a control that reads differently. So the strip lays the fader on its side, where it has
/// width to spare and the travel stays long.
/// </para>
/// <para>
/// This is an inheriting attached property rather than a view-model flag for two reasons. It is
/// a fact about one window's layout, and the compact panel and the full mixer are open at the
/// same time with different heights, so a single shared flag would let one decide for both. And
/// because it inherits, every control inside the channel template sees it without having to
/// search for an ancestor - a template cannot know how far up its window is.
/// </para>
/// </remarks>
internal static class FaderLayout
{
    /// <summary>
    /// The shortest standing fader that is still worth drawing.
    /// </summary>
    /// <remarks>
    /// Below this the travel is too short to aim, and the strip is better off with the fader on
    /// its side. It is a measurement of the fader, not of the channel, so the caller subtracts
    /// whatever else the strip needs before comparing.
    /// </remarks>
    public const double MinimumStandingHeight = 64.0;

    public static readonly DependencyProperty HorizontalProperty =
        DependencyProperty.RegisterAttached(
            "Horizontal",
            typeof(bool),
            typeof(FaderLayout),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetHorizontal(DependencyObject element) =>
        (bool)element.GetValue(HorizontalProperty);

    public static void SetHorizontal(DependencyObject element, bool value) =>
        element.SetValue(HorizontalProperty, value);

    /// <summary>
    /// Sets <see cref="HorizontalProperty"/> on <paramref name="element"/> from the height the
    /// channel area actually has.
    /// </summary>
    /// <param name="element">The window or panel the channels are drawn inside.</param>
    /// <param name="availableHeight">
    /// The height left for one channel's fader: the channel area's height less the rows that do
    /// not change size. Zero or negative means the area has not been laid out yet, which leaves
    /// the property as it is rather than switching every fader during startup.
    /// </param>
    public static void Update(DependencyObject element, double availableHeight)
    {
        if (availableHeight <= 0)
        {
            return;
        }

        SetHorizontal(element, availableHeight < MinimumStandingHeight);
    }
}
