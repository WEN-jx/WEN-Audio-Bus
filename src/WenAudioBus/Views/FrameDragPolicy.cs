using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace WenAudioBus.Views;

/// <summary>
/// Decides what a left press on the desktop frame means: move the window, or the control under it.
/// </summary>
/// <remarks>
/// <para>
/// A frameless widget has no title bar, so the only way to move it is a press that lands on the
/// plane. The plane is behind everything, which made the rule "the plane drags" true in the wrong
/// way: a press on a gap between two strips only reached the plane where no other element claimed
/// the point, and every card, scroll viewer and panel between the pointer and the plane took the
/// press first. The result was a frame that could only be moved by its rim - sixteen pixels of it,
/// around the inside edge - which is not a way to move something a person keeps on the desktop.
/// </para>
/// <para>
/// So the question is inverted: a press moves the frame <i>unless</i> it belongs to a control. What
/// counts as a control is decided by type rather than by name, because the strips are templates -
/// the fader, the two switches and anything the theme puts between them are all found by walking
/// up from whatever was actually hit.
/// </para>
/// <para>
/// The faders get a ring of clearance on top of that. A fader is the one control on the strip that
/// is asked for by feel: a press a few pixels off its edge is meant for the fader, and answering it
/// with a window that jumps under the hand is worse than not moving at all. The ring is small
/// enough that the plane around it - the gaps between strips, the band over the icons, the rim -
/// still moves the frame.
/// </para>
/// </remarks>
internal static class FrameDragPolicy
{
    /// <summary>
    /// How far around a fader a press still belongs to the fader, in device-independent pixels.
    /// </summary>
    public const double FaderClearance = 6.0;

    /// <summary>
    /// True when the pressed element, or anything it sits inside, is a control that answers presses
    /// itself.
    /// </summary>
    /// <remarks>
    /// <see cref="ScrollBar"/> and <see cref="Thumb"/> are named explicitly even though both derive
    /// from controls: a scroll bar's own press must scroll, and the frame's eight resize handles are
    /// thumbs with no face, which a hit test on "is it a control" would otherwise miss because a
    /// bare thumb has no visual to hit.
    /// </remarks>
    public static bool IsControl(DependencyObject? node)
    {
        while (node is not null and not Window)
        {
            if (node is Slider or Thumb or ButtonBase or ScrollBar or TextBoxBase or Selector)
            {
                return true;
            }

            node = node is Visual
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }

        return false;
    }

    /// <summary>
    /// True when <paramref name="point"/> falls inside one of the fader rectangles, plus its ring.
    /// </summary>
    public static bool WithinFaderClearance(Point point, IEnumerable<Rect> faderBounds)
    {
        foreach (var bounds in faderBounds)
        {
            if (bounds.IsEmpty)
            {
                continue;
            }

            var ring = bounds;
            ring.Inflate(FaderClearance, FaderClearance);

            if (ring.Contains(point))
            {
                return true;
            }
        }

        return false;
    }
}
