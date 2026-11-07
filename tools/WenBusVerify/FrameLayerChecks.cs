using WenAudioBus.Platform;

namespace WenBusVerify;

/// <summary>
/// Where the desktop frame sits in the window stack.
/// </summary>
/// <remarks>
/// <para>
/// A widget that is always on top is not a widget, it is a window that follows the user into every
/// application and cannot be put away without closing it. The frame is meant to be part of the
/// desktop - seen when the desktop is seen, covered when anything is opened over it - which means
/// the bottom of the z-order, not the top.
/// </para>
/// <para>
/// "Not topmost" is the easy half and the half that does not work on its own: a normal window still
/// comes to the front when it is clicked or shown, so it spends its life in front anyway. The
/// z-order has to be <i>refused</i>, and the only place that can be done without a timer racing the
/// raise is the window's own position-change notification. The rule inside it is what these cases
/// check: an insertion anywhere other than the bottom is rewritten to the bottom, and a request
/// that only moves the rectangle is left exactly as it was.
/// </para>
/// </remarks>
internal static class FrameLayerChecks
{
    public static IEnumerable<TestCase> All()
    {
        yield return new TestCase(
            "V3-FRM-005",
            "Every insertion is answered with the bottom, except the ones that only move the window",
            CaseKind.Model,
            "A raise from the top, a raise to topmost, a show, a plain move, and a move that keeps its own z-order.",
            "Ask the desktop layer what insert-after value each request should end up with.",
            "Every insertion ends at the bottom; the two SWP_NOZORDER requests keep exactly what they asked for, because those are the drags and resizes that must not change the stack.",
            _ =>
            {
                var top = IntPtr.Zero;
                var topmost = new IntPtr(-1);
                var bottom = new IntPtr(1);

                var raise = DesktopLayer.ZOrderAfter(top, 0x0040);              // SWP_SHOWWINDOW
                var pin = DesktopLayer.ZOrderAfter(topmost, 0);
                var move = DesktopLayer.ZOrderAfter(bottom, 0x0002 | 0x0004);   // SWP_NOMOVE | SWP_NOZORDER
                var resize = DesktopLayer.ZOrderAfter(top, 0x0004);             // SWP_NOZORDER
                var drag = DesktopLayer.ZOrderAfter(top, 0x0001 | 0x0004);      // SWP_NOSIZE | SWP_NOZORDER

                bool ok = raise == DesktopLayer.Bottom
                    && pin == DesktopLayer.Bottom
                    && move == bottom
                    && resize == top
                    && drag == top;

                return ok
                    ? CaseVerdict.Pass($"raise={raise}, topmost={pin}, nozorder-kept={resize}")
                    : CaseVerdict.Fail($"raise={raise}, topmost={pin}, move={move}, resize={resize}, drag={drag}");
            });

        yield return new TestCase(
            "V3-FRM-006",
            "The frame asks for the desktop layer instead of asking to be on top",
            CaseKind.Static,
            "CompactWindow.xaml.cs, where the frame's chrome is configured.",
            "Read the chrome setup and the desktop layer.",
            "The frame sets Topmost = false, hooks the desktop layer when its handle exists, pushes itself down every time it becomes visible, and no longer writes Topmost = true anywhere.",
            ctx =>
            {
                var code = V3PluginChecks.Source(ctx, "Views", "CompactWindow.xaml.cs");
                var layer = V3PluginChecks.Source(ctx, "Platform", "DesktopLayer.cs");

                bool topmostTrue = code.Contains("Topmost = true", StringComparison.Ordinal);
                bool topmostFalse = code.Contains("Topmost = false", StringComparison.Ordinal);
                bool hook = code.Contains("DesktopLayer.StayAtBottom(this)", StringComparison.Ordinal);
                bool reshown = code.Contains("DesktopLayer.SendToBottom(this)", StringComparison.Ordinal);
                bool windowPos = layer.Contains("WmWindowPosChanging", StringComparison.Ordinal)
                    && layer.Contains("0x0046", StringComparison.Ordinal);
                bool notHandled = layer.Contains("ref bool handled", StringComparison.Ordinal)
                    && !layer.Contains("handled = true", StringComparison.Ordinal);

                bool ok = !topmostTrue && topmostFalse && hook && reshown && windowPos && notHandled;
                return ok
                    ? CaseVerdict.Pass("bottom layer hooked, pushed on show, nothing asks for the top")
                    : CaseVerdict.Fail($"topmost-true={topmostTrue}, topmost-false={topmostFalse}, hook={hook}, reshown={reshown}, wm={windowPos}, passthrough={notHandled}");
            });

        yield return new TestCase(
            "V3-FRM-007",
            "Opening the mixer no longer moves the frame anywhere",
            CaseKind.Static,
            "App.xaml.cs, which owns both windows.",
            "Look for any assignment to the frame's Topmost while the mixer opens and closes.",
            "The frame is below every window, the mixer included, so there is nothing left to reconcile - the only Topmost writes left are the tray panel's one-frame raise, which is a different window.",
            ctx =>
            {
                var code = V3PluginChecks.Source(ctx, "App.xaml.cs");

                bool frameTopmost = code.Contains("_frame.Topmost", StringComparison.Ordinal);

                // The old reconciliation was a computed write: the frame was raised whenever the
                // mixer was not visible. Nothing computes a frame's z-order any more.
                bool flip = code.Contains("Topmost = !", StringComparison.Ordinal);

                // The tray panel still needs its raise: a tray click does not make our process
                // foreground, so Activate alone is ignored there.
                bool panelRaise = code.Contains("_compact.Topmost = true", StringComparison.Ordinal);

                bool ok = !frameTopmost && !flip && panelRaise;
                return ok
                    ? CaseVerdict.Pass("frame is never re-stacked; the tray panel keeps its raise")
                    : CaseVerdict.Fail($"frame-topmost={frameTopmost}, computed-flip={flip}, panel-raise={panelRaise}");
            });

        yield return new TestCase(
            "V3-FRM-008",
            "The bottom of the z-order is the bottom, and it is applied without moving the window",
            CaseKind.Static,
            "Platform/DesktopLayer.cs.",
            "Read how the window is pushed down.",
            "HWND_BOTTOM is 1 - the value Windows reserves for it - and the push is a SetWindowPos that asks for no move, no resize and no activation, so putting the frame away cannot shift or focus it.",
            ctx =>
            {
                var layer = V3PluginChecks.Source(ctx, "Platform", "DesktopLayer.cs");

                bool bottom = layer.Contains("new(1)", StringComparison.Ordinal);
                bool noMove = layer.Contains("SwpNoMove | SwpNoSize | SwpNoActivate", StringComparison.Ordinal);
                bool push = layer.Contains("SetWindowPos(handle, Bottom", StringComparison.Ordinal);

                bool ok = bottom && noMove && push;
                return ok
                    ? CaseVerdict.Pass("HWND_BOTTOM=1, pushed with SWP_NOMOVE|SWP_NOSIZE|SWP_NOACTIVATE")
                    : CaseVerdict.Fail($"bottom={bottom}, flags={noMove}, push={push}");
            });
    }
}
