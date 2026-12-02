namespace WenBusVerify;

/// <summary>
/// What the desktop frame carries besides the application faders: the output strip and the shelf.
/// </summary>
/// <remarks>
/// <para>
/// The frame used to be faders only. That was defensible as a rule - a widget holds what changes
/// while nobody is looking - but it left out the one fader every other fader multiplies into, and
/// the snapshots that are the fastest way back to a mix. Both are on the frame now, and both have a
/// way to go wrong that a picture would not catch:
/// </para>
/// <para>
/// The output strip is a second kind of item in a list of channels, so the selector has to send the
/// mixer itself to the output template and everything else to the channel one. The shelf is not
/// furniture: with no snapshots saved it must not exist at all, because a box that says 快照 on
/// every desktop that never saved one is a row spent on nothing. And a box on a surface that drags
/// from anywhere is a box that has to be excluded from the drag, or pressing it moves the window
/// instead of opening what it holds.
/// </para>
/// </remarks>
internal static class FrameStripChecks
{
    public static IEnumerable<TestCase> All()
    {
        yield return new TestCase(
            "V3-FRM-009",
            "The frame carries the output, with the device it plays to",
            CaseKind.Static,
            "CompactWindow.xaml and CompactWindow.xaml.cs, where the frame's strips are chosen.",
            "Read the frame's markup and its strip wiring.",
            "The frame's list holds the mixer itself before the channels, a selector sends it to a template of its own, that template carries the device name and the master fader, and the width arithmetic counts the extra strip.",
            ctx =>
            {
                var xaml = V3PluginChecks.Source(ctx, "Views", "CompactWindow.xaml");
                var code = V3PluginChecks.Source(ctx, "Views", "CompactWindow.xaml.cs");

                bool template = xaml.Contains("x:Key=\"FrameOutputTemplate\"", StringComparison.Ordinal);
                bool device = xaml.Contains("MasterRow.DeviceName", StringComparison.Ordinal);
                bool fader = xaml.Contains("MasterRow.Volume", StringComparison.Ordinal);

                bool composite = code.Contains("new CompositeCollection", StringComparison.Ordinal)
                    && code.Contains("new object[] { mixer }", StringComparison.Ordinal);
                bool selector = code.Contains("FrameStripTemplateSelector", StringComparison.Ordinal);
                bool width = code.Contains("FrameBaseWidth + FrameOutputWidth", StringComparison.Ordinal);

                // The output must come first: a strip after five channels is a strip that wraps to
                // a second row on a narrow frame, and the first thing read is then the last item.
                int mixerAt = code.IndexOf("new object[] { mixer }", StringComparison.Ordinal);
                int channelsAt = code.IndexOf("Collection = mixer.CompactChannels", StringComparison.Ordinal);
                bool first = mixerAt >= 0 && channelsAt > mixerAt;

                bool ok = template && device && fader && composite && selector && width && first;
                return ok
                    ? CaseVerdict.Pass("output strip first, with its device and its fader, counted in the width")
                    : CaseVerdict.Fail($"template={template}, device={device}, fader={fader}, composite={composite}, selector={selector}, width={width}, first={first}");
            });

        yield return new TestCase(
            "V3-FRM-010",
            "An empty snapshot shelf is nothing at all, not a box with the word on it",
            CaseKind.Static,
            "CompactWindow.xaml, the shelf.",
            "Read the shelf's style and look for the placeholder it used to draw.",
            "The shelf is collapsed until the library has an item, it has no 快照 placeholder of its own any more, and the way in when it is empty is a word in the footer rather than a box on the surface.",
            ctx =>
            {
                var xaml = V3PluginChecks.Source(ctx, "Views", "CompactWindow.xaml");

                bool collapsed = xaml.Contains("<Setter Property=\"Visibility\" Value=\"Collapsed\" />", StringComparison.Ordinal);
                bool reacts = xaml.Contains("Binding=\"{Binding Snapshots.HasItems}\"", StringComparison.Ordinal);

                // The placeholder was a TextBlock bound to Mixer.Snapshots inside the shelf. A
                // shelf that shows the library's items never has to name itself.
                bool placeholder = xaml.Contains("[Mixer.Snapshots]", StringComparison.Ordinal);

                // And the door when it is empty: the footer's link, which is a word, not a box.
                bool footerLink = xaml.Contains("Click=\"OnSnapshots\"", StringComparison.Ordinal)
                    && xaml.Contains("[Compact.Snapshots]", StringComparison.Ordinal);

                bool ok = collapsed && reacts && !placeholder && footerLink;
                return ok
                    ? CaseVerdict.Pass("shelf exists only with a snapshot on it; the footer holds the empty-library door")
                    : CaseVerdict.Fail($"collapsed={collapsed}, reacts={reacts}, placeholder={placeholder}, footer={footerLink}");
            });

        yield return new TestCase(
            "V3-FRM-011",
            "Choosing an output device records it and finishes the job in Windows, it does not pretend to switch it",
            CaseKind.Static,
            "CompactWindow.xaml.cs, the output strip's device menu.",
            "Read what a device press does.",
            "A press records the preference with SetPreferredOutputDevice and opens the Windows page where the default is actually chosen; nothing claims to have moved playback, and no private policy interface is loaded to try.",
            ctx =>
            {
                var code = V3PluginChecks.Source(ctx, "Views", "CompactWindow.xaml.cs");

                bool records = code.Contains("SetPreferredOutputDevice(id)", StringComparison.Ordinal);
                bool opens = code.Contains("OpenWindowsSoundSettings()", StringComparison.Ordinal);
                bool onlyWhenOther = code.Contains("if (!isCurrent)", StringComparison.Ordinal);

                // The route this product rejected: a private COM interface that reassigns the
                // default endpoint. Its absence is the decision.
                bool policy = code.Contains("IPolicyConfig", StringComparison.Ordinal)
                    || code.Contains("SetDefaultEndpoint", StringComparison.Ordinal);

                bool ok = records && opens && onlyWhenOther && !policy;
                return ok
                    ? CaseVerdict.Pass("preference recorded, Windows page opened for a different device, no private switch")
                    : CaseVerdict.Fail($"records={records}, opens={opens}, onlyOther={onlyWhenOther}, private={policy}");
            });

        yield return new TestCase(
            "V3-FRM-012",
            "Pressing the shelf opens the library instead of dragging the window",
            CaseKind.Static,
            "CompactWindow.xaml.cs, the frame's press rule.",
            "Read the press handler and the shelf test it uses.",
            "The press is given back to the shelf before the drag starts, the test walks up from whatever was hit, and the shelf's own press opens the library.",
            ctx =>
            {
                var code = V3PluginChecks.Source(ctx, "Views", "CompactWindow.xaml.cs");

                bool helper = code.Contains("private bool IsWithinShelf(", StringComparison.Ordinal);
                bool reference = code.Contains("ReferenceEquals(node, SnapshotShelf)", StringComparison.Ordinal);
                bool consulted = code.Contains("if (IsWithinShelf(e.OriginalSource as DependencyObject))", StringComparison.Ordinal);

                // The exclusion has to come before DragMove, or the window moves and the press is
                // gone by the time the shelf would have seen it.
                int guardAt = code.IndexOf("IsWithinShelf(e.OriginalSource", StringComparison.Ordinal);
                int dragAt = code.IndexOf("DragMove();", StringComparison.Ordinal);
                bool before = guardAt >= 0 && dragAt > guardAt;

                bool opens = code.Contains("OnSnapshotShelfPress", StringComparison.Ordinal)
                    && code.Contains("App.RequestSnapshots()", StringComparison.Ordinal);

                bool ok = helper && reference && consulted && before && opens;
                return ok
                    ? CaseVerdict.Pass("shelf press is returned to the shelf before the drag, and opens the library")
                    : CaseVerdict.Fail($"helper={helper}, reference={reference}, consulted={consulted}, before={before}, opens={opens}");
            });
    }
}
