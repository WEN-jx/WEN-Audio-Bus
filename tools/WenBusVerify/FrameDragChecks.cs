using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using WenAudioBus.Views;

namespace WenBusVerify;

/// <summary>
/// What a left press on the desktop frame is allowed to do.
/// </summary>
/// <remarks>
/// <para>
/// The frame has no title bar, so the press that moves it and the press that works a control are
/// the same gesture on the same surface. Getting the split wrong in one direction gives a widget
/// that cannot be moved; wrong in the other, a fader that jumps the window under the hand while it
/// is being dragged. Both are failures a user meets within a minute of using it, and neither shows
/// up in a build.
/// </para>
/// <para>
/// The rule is checked where it is decided rather than by driving the window with synthetic input:
/// the classification is a function of the element that was hit and of the fader rectangles, so it
/// can be asked directly. The one thing a function cannot prove - that the window actually asks it
/// before moving - is a static case over the two files that wire it up.
/// </para>
/// </remarks>
internal static class FrameDragChecks
{
    public static IEnumerable<TestCase> All()
    {
        yield return new TestCase(
            "V3-FRM-001",
            "A press that lands on a control stays with the control",
            CaseKind.Model,
            "A fader, a switch, a scroll bar and a resize thumb, each inside the panel that usually holds it.",
            "Ask the frame's own rule whether the pressed element is a control.",
            "All four are controls: the frame must not move, because the press is the fader's.",
            _ =>
            {
                var fader = new Slider();
                var toggle = new ToggleButton();
                var bar = new ScrollBar();
                var thumb = new Thumb();

                var host = new StackPanel();
                host.Children.Add(fader);
                host.Children.Add(toggle);
                host.Children.Add(bar);
                host.Children.Add(thumb);

                bool f = FrameDragPolicy.IsControl(fader);
                bool t = FrameDragPolicy.IsControl(toggle);
                bool b = FrameDragPolicy.IsControl(bar);
                bool h = FrameDragPolicy.IsControl(thumb);

                bool ok = f && t && b && h;
                return ok
                    ? CaseVerdict.Pass($"fader={f}, switch={t}, bar={b}, thumb={h}")
                    : CaseVerdict.Fail($"fader={f}, switch={t}, bar={b}, thumb={h}");
            });

        yield return new TestCase(
            "V3-FRM-002",
            "A press on anything else is the plane, and the plane moves the frame",
            CaseKind.Model,
            "A name, an icon and the empty grid they sit in - the three places a press used to reach nothing.",
            "Ask the frame's own rule whether each is a control.",
            "None of them is: a press on a label, an icon or a gap between strips must move the frame, which is what the frame could not do before.",
            _ =>
            {
                var label = new TextBlock { Text = "Spotify" };
                var icon = new TextBlock { Text = "\uE767" };
                var gap = new Grid();
                var card = new Border();
                card.Child = label;
                gap.Children.Add(card);
                gap.Children.Add(icon);

                bool l = FrameDragPolicy.IsControl(label);
                bool i = FrameDragPolicy.IsControl(icon);
                bool g = FrameDragPolicy.IsControl(gap);

                bool ok = !l && !i && !g;
                return ok
                    ? CaseVerdict.Pass($"label={l}, icon={i}, gap={g}")
                    : CaseVerdict.Fail($"label={l}, icon={i}, gap={g}");
            });

        yield return new TestCase(
            "V3-FRM-003",
            "A fader keeps a ring, and the ring does not swallow the plane",
            CaseKind.Model,
            "A fader at (100,100) 58x84, and five presses: on it, inside the ring, on the ring's edge, and two well outside it.",
            "Ask the frame's own rule whether each point is within the fader's clearance.",
            "The fader and its six-pixel ring answer true; a press eight pixels away answers false, so the plane between two strips still moves the frame.",
            _ =>
            {
                var fader = new Rect(100, 100, 58, 84);
                var bounds = new[] { fader };

                bool on = FrameDragPolicy.WithinFaderClearance(new Point(129, 140), bounds);
                bool inside = FrameDragPolicy.WithinFaderClearance(new Point(96, 140), bounds);
                bool edge = FrameDragPolicy.WithinFaderClearance(new Point(94, 140), bounds);
                bool left = FrameDragPolicy.WithinFaderClearance(new Point(92, 140), bounds);
                bool above = FrameDragPolicy.WithinFaderClearance(new Point(129, 92), bounds);

                bool ok = on && inside && edge && !left && !above;
                return ok
                    ? CaseVerdict.Pass($"on={on}, ring={inside}, edge={edge}, 6px-out={left}, 6px-up={above}")
                    : CaseVerdict.Fail($"on={on}, ring={inside}, edge={edge}, 6px-out={left}, 6px-up={above}");
            });

        yield return new TestCase(
            "V3-FRM-004",
            "The window asks the rule before it moves, and the plane no longer drags on its own",
            CaseKind.Static,
            "CompactWindow.xaml and CompactWindow.xaml.cs.",
            "Read the plane's markup and the press handler.",
            "The plane carries no drag handler - that is what made the rim the only handle - and the window takes the press in preview, asks the rule, consumes the press and only then calls DragMove.",
            ctx =>
            {
                var xaml = V3PluginChecks.Source(ctx, "Views", "CompactWindow.xaml");
                var code = V3PluginChecks.Source(ctx, "Views", "CompactWindow.xaml.cs");

                bool planeDragged = xaml.Contains("MouseLeftButtonDown=\"OnFrameDrag\"", StringComparison.Ordinal);
                bool preview = code.Contains("PreviewMouseLeftButtonDown += OnFramePress", StringComparison.Ordinal);
                bool control = code.Contains("FrameDragPolicy.IsControl", StringComparison.Ordinal);
                bool ring = code.Contains("FrameDragPolicy.WithinFaderClearance", StringComparison.Ordinal);

                var body = Slice(code, "private void OnFramePress", "private List<Rect> FaderBounds");
                bool handled = body.Contains("e.Handled = true", StringComparison.Ordinal);
                bool drag = body.Contains("DragMove();", StringComparison.Ordinal);
                bool order = handled && drag
                    && body.IndexOf("e.Handled = true", StringComparison.Ordinal)
                        < body.IndexOf("DragMove();", StringComparison.Ordinal);

                bool ok = !planeDragged && preview && control && ring && order;
                return ok
                    ? CaseVerdict.Pass("plane hands nothing on; press is taken in preview, classified, consumed, then moved")
                    : CaseVerdict.Fail($"plane={planeDragged}, preview={preview}, control={control}, ring={ring}, order={order}");
            });
    }

    private static string Slice(string text, string from, string to)
    {
        var start = text.IndexOf(from, StringComparison.Ordinal);
        if (start < 0)
        {
            return string.Empty;
        }

        var end = text.IndexOf(to, start, StringComparison.Ordinal);
        return end < 0 ? text[start..] : text[start..end];
    }
}
