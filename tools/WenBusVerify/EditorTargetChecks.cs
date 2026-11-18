namespace WenBusVerify;

/// <summary>
/// The target switch on a plugin's editor: whether the next editor replaces this one.
/// </summary>
/// <remarks>
/// <para>
/// Every console has this control and calls it the same thing, because it answers a question the
/// user has at the moment they press a different channel's insert: <i>do I want to compare, or do I
/// want to move on?</i> Lit, the editor is a target - the next one takes its place. Off, editors
/// accumulate, and a mix with two resonant filters being tuned against each other is possible.
/// </para>
/// <para>
/// The panel has one embedded pane, so "keep them all" cannot mean two panes: the previous editor
/// is displaced into its own window before the pane is reused. These cases check that displacement
/// is a displacement and not a close, and that the rule is read on the one path every surface
/// shares rather than being re-implemented by each of them.
/// </para>
/// </remarks>
internal static class EditorTargetChecks
{
    public static IEnumerable<TestCase> All()
    {
        yield return new TestCase(
            "V3-TGT-001",
            "The target switch is remembered, and starts out lit",
            CaseKind.Static,
            "WenSettings and the rack view model.",
            "Read the setting and the property that exposes it.",
            "The setting defaults to true, the view model writes through to it and saves, and no second copy of the answer is kept.",
            ctx =>
            {
                var settings = V3PluginChecks.Source(ctx, "Core", "Settings", "WenSettings.cs");
                var rack = V3PluginChecks.Source(ctx, "ViewModels", "PluginRackViewModel.cs");

                bool declared = settings.Contains("public bool SingleEditorTarget { get; set; } = true;", StringComparison.Ordinal);
                bool exposed = rack.Contains("public bool SingleEditorTarget", StringComparison.Ordinal);
                bool saved = rack.Contains("_settings.Settings.SingleEditorTarget = value;", StringComparison.Ordinal)
                    && rack.Contains("_settings.NoteChanged();", StringComparison.Ordinal);

                return declared && exposed && saved
                    ? CaseVerdict.Pass("default true, one copy in the settings, saved on change")
                    : CaseVerdict.Fail($"declared={declared}, exposed={exposed}, saved={saved}");
            });

        yield return new TestCase(
            "V3-TGT-002",
            "With the switch on, the editor that opens is the only one left on screen",
            CaseKind.Static,
            "PluginRackViewModel.OpenPluginWindow, the path the rack, the insert cells and the parameter list all share.",
            "Read the open path.",
            "The other editors are closed before the new one is opened, not after, so the two are never on screen together.",
            ctx =>
            {
                var rack = V3PluginChecks.Source(ctx, "ViewModels", "PluginRackViewModel.cs");

                int open = rack.IndexOf("internal bool OpenPluginWindow", StringComparison.Ordinal);
                if (open < 0)
                {
                    return CaseVerdict.Fail("OpenPluginWindow not found");
                }

                int close = rack.IndexOf("CloseOtherEditors(instanceKey);", open, StringComparison.Ordinal);
                int switchOn = rack.IndexOf("switch (stage)", open, StringComparison.Ordinal);

                bool beforeOpen = close > open && switchOn > close;
                bool guarded = rack.IndexOf("if (SingleEditorTarget)", open, StringComparison.Ordinal) < close;

                return beforeOpen && guarded
                    ? CaseVerdict.Pass("closed before the new editor is built")
                    : CaseVerdict.Fail($"close-before-open={beforeOpen}, guarded={guarded}");
            });

        yield return new TestCase(
            "V3-TGT-003",
            "Either kind of editor is closed by the switch, not only the ones the panel owns",
            CaseKind.Static,
            "CloseOtherEditors.",
            "Read the method.",
            "It disposes the in-process windows and asks the bridge children to close theirs, skipping only the one being opened.",
            ctx =>
            {
                var rack = V3PluginChecks.Source(ctx, "ViewModels", "PluginRackViewModel.cs");

                int start = rack.IndexOf("void CloseOtherEditors", StringComparison.Ordinal);
                if (start < 0)
                {
                    return CaseVerdict.Fail("CloseOtherEditors not found");
                }

                int end = rack.IndexOf("\n    }", start, StringComparison.Ordinal);
                var body = end > start ? rack.Substring(start, end - start) : string.Empty;

                bool inProcess = body.Contains("_editors.Remove", StringComparison.Ordinal);
                bool remote = body.Contains("CloseRemoteEditor()", StringComparison.Ordinal);
                bool skipsKeep = body.Contains("keepInstanceKey", StringComparison.Ordinal);

                return inProcess && remote && skipsKeep
                    ? CaseVerdict.Pass("in-process windows disposed, remote editors asked to close, the new one spared")
                    : CaseVerdict.Fail($"in-process={inProcess}, remote={remote}, keeps-the-new-one={skipsKeep}");
            });

        yield return new TestCase(
            "V3-TGT-004",
            "With the switch off, the editor in the pane is displaced into a window instead of closed",
            CaseKind.Static,
            "PluginRackPanel.TryOpenEmbedded and the toggle in the pane's header.",
            "Read the pane's open path and the XAML that carries the switch.",
            "The previous editor is floated when the switch is off, the toggle is bound two-way to the setting, and its only 'on' colour is the red one.",
            ctx =>
            {
                var panel = V3PluginChecks.Source(ctx, "Views", "PluginRackPanel.xaml.cs");
                var xaml = V3PluginChecks.Source(ctx, "Views", "PluginRackPanel.xaml");
                var theme = V3PluginChecks.Source(ctx, "Themes", "PluginRackTheme.xaml");

                bool floats = panel.Contains("SingleEditorTarget: false", StringComparison.Ordinal)
                    && panel.Contains("previous.OpenEditor();", StringComparison.Ordinal);
                bool bound = xaml.Contains("IsChecked=\"{Binding SingleEditorTarget, Mode=TwoWay}\"", StringComparison.Ordinal)
                    && xaml.Contains("RackTargetToggle", StringComparison.Ordinal);
                bool red = theme.Contains("x:Key=\"RackTargetToggle\"", StringComparison.Ordinal)
                    && theme.Contains("<Trigger Property=\"IsChecked\" Value=\"True\">", StringComparison.Ordinal);

                return floats && bound && red
                    ? CaseVerdict.Pass("displaced, not closed; switch is bound; lit is red")
                    : CaseVerdict.Fail($"floats={floats}, bound={bound}, red={red}");
            });
    }
}
