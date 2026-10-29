using System.Text.RegularExpressions;
using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Dsp.Stages;
using WenAudioBus.Core.Settings;
using WenAudioBus.ViewModels;

namespace WenBusVerify;

/// <summary>
/// V3-U: the rack's source list — that it can be cleared, and that its width is the user's.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a source list needs a delete at all.</b> The list keeps a row after its application goes
/// quiet, because deleting it would delete the chain the user built on it. Kept long enough, that
/// rule turns the list into a wall of names from weeks ago, and the cost lands on the one thing the
/// panel exists for — finding the source you want right now. Deleting is what makes keeping
/// affordable.
/// </para>
/// <para>
/// <b>Why the width is a case and not a preference.</b> A pane that snaps back every time the window
/// opens was never adjusted, only borrowed. The number has to be written down, and it has to be
/// clamped, because a width read from a file is a number a user never typed.
/// </para>
/// </remarks>
internal static class V3RackUiChecks
{
    private const string PanelPath = "Views/PluginRackPanel.xaml";

    public static IEnumerable<TestCase> All()
    {
        yield return RememberedSourceCanBeRemoved();
        yield return MasterCannotBeRemoved();
        yield return ADismissedSourceDoesNotComeBack();
        yield return ThePaneWidthIsKeptAndClamped();
        yield return ThePanelIsAdjustableAndSaysWhatTheListIs();
    }

    /// <summary>Builds a rack over a scratch settings store with one saved chain on it.</summary>
    private static CaseVerdict WithSources(
        VerifyContext ctx,
        string label,
        Func<SettingsStore, MixGraph, PluginRackViewModel, CaseVerdict> body)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "wenbusverify-v3u-" + label + "-" + Guid.NewGuid().ToString("N")[..8]);

        try
        {
            Directory.CreateDirectory(directory);

            using var store = SettingsStore.Load(ctx.Dispatcher, directory);
            using var mix = new MixGraph(Stereo());

            store.Settings.Chains.Add(new PluginChainSnapshot
            {
                TrackKey = "app:old",
                Name = "Old App",
                Plugins =
                [
                    new PluginSlotSnapshot
                    {
                        InstanceKey = "slot-1",
                        BinaryPath = @"C:\plugins\old.vst3",
                        ClassId = "class-1",
                        DisplayName = "Old Comp",
                    },
                ],
            });

            var rack = new PluginRackViewModel(store, mix, (_, _) => new StageStandIn("Old Comp"));
            try
            {
                rack.SyncTracks([("app:old", "Old App")]);
                rack.RestoreChains();
                return body(store, mix, rack);
            }
            finally
            {
                rack.Dispose();
            }
        }
        catch (Exception ex)
        {
            return CaseVerdict.Fail($"unhandled {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch
            {
                // A scratch directory that will not delete is not a verdict.
            }
        }
    }

    private static DspFormat Stereo() => DspFormat.Create(48000, 2, 1024);

    /// <summary>A source the user removes is gone from the list and from what is saved for it.</summary>
    private static TestCase RememberedSourceCanBeRemoved() => new(
        "V3-U-MOD-001",
        "Removing a source takes its saved chain with it",
        CaseKind.Model,
        "None.",
        "Restore a chain saved for an application, then remove that source from the rack.",
        "The row leaves the list, the track leaves the graph, and the saved chain leaves the "
        + "settings — the removal is a deletion, not a filter, so nothing comes back on a restart.",
        ctx => WithSources(ctx, "remove", (store, mix, rack) =>
        {
            var row = rack.Chains.FirstOrDefault(c => c.Key == "app:old");
            if (row is null)
            {
                return CaseVerdict.Fail($"the restored source is missing; chains = {rack.ChainCount}");
            }

            int before = rack.ChainCount;

            if (!rack.RemoveSource(row, out var failure))
            {
                return CaseVerdict.Fail($"removal refused: {failure}");
            }

            if (rack.Chains.Contains(row))
            {
                return CaseVerdict.Fail("the row is still in the list");
            }

            if (rack.ChainCount != before - 1)
            {
                return CaseVerdict.Fail($"chains went {before} -> {rack.ChainCount}, expected one fewer");
            }

            if (mix.FindTrack("app:old") is not null)
            {
                return CaseVerdict.Fail("the track is still in the graph, so the removal was cosmetic");
            }

            var stillSaved = store.Settings.Chains.Any(c =>
                string.Equals(c.TrackKey, "app:old", StringComparison.Ordinal));
            if (stillSaved)
            {
                return CaseVerdict.Fail("the chain is still saved, so it would return on the next start");
            }

            if (!ReferenceEquals(rack.SelectedChain, rack.Master))
            {
                return CaseVerdict.Fail("removing the selected source left nothing selected");
            }

            return CaseVerdict.Pass(
                $"gone from the list, the graph and the settings; {before} -> {rack.ChainCount} row(s)");
        }));

    private static TestCase MasterCannotBeRemoved() => new(
        "V3-U-MOD-002",
        "Master is not a source, and says so instead of vanishing",
        CaseKind.Model,
        "None.",
        "Try to remove the master row.",
        "The removal is refused with a reason. Master is where everything arrives; a list with no "
        + "master on it is a list that cannot be used.",
        ctx => WithSources(ctx, "master", (store, mix, rack) =>
        {
            if (rack.Master.CanRemove)
            {
                return CaseVerdict.Fail("master offers a remove button");
            }

            if (rack.RemoveSource(rack.Master, out var reason))
            {
                return CaseVerdict.Fail("master was removed");
            }

            return string.IsNullOrWhiteSpace(reason)
                ? CaseVerdict.Fail($"master was refused without saying why "
                    + $"(row={rack.Master.Key} isMaster={rack.Master.IsMaster} "
                    + $"sameInstance={ReferenceEquals(rack.Master, rack.Master)})")
                : CaseVerdict.Pass($"refused: {reason}");
        }));

    private static TestCase ADismissedSourceDoesNotComeBack() => new(
        "V3-U-MOD-003",
        "A source that is still playing does not reappear the moment it is removed",
        CaseKind.Model,
        "None.",
        "Remove a source, then let the mixer ask for that same source again.",
        "It stays gone. A running application cannot be stopped from producing sound, but a remove "
        + "button that appears to do nothing is worse than one that says what it did.",
        ctx => WithSources(ctx, "dismiss", (store, mix, rack) =>
        {
            var row = rack.Chains.FirstOrDefault(c => c.Key == "app:old");
            string? failure = null;
            if (row is null || !rack.RemoveSource(row, out failure))
            {
                return CaseVerdict.Fail($"setup failed: {failure ?? "no row"}");
            }

            rack.EnsureTrackFor("app:old", "Old App", 1f);
            rack.SyncTracks([("app:old", "Old App")]);

            return rack.Chains.Any(c => c.Key == "app:old")
                ? CaseVerdict.Fail("the source came straight back, so the remove button looks broken")
                : CaseVerdict.Pass("it stays gone for the rest of the run");
        }));

    private static TestCase ThePaneWidthIsKeptAndClamped() => new(
        "V3-U-MOD-004",
        "The width the user dragged the list to is remembered, and a nonsense width is not",
        CaseKind.Model,
        "None.",
        "Set the pane width, read it back, then set widths outside the range it is allowed.",
        "A dragged width comes back unchanged. A width below the minimum or above the maximum is "
        + "clamped, and a value that is not a number at all becomes the default rather than zero — "
        + "a pane collapsed to nothing cannot be dragged back.",
        ctx => WithSources(ctx, "width", (store, mix, rack) =>
        {
            var problems = new List<string>();

            rack.SourceListWidth = 260;
            if (Math.Abs(rack.SourceListWidth - 260) > 0.5)
            {
                problems.Add($"260 became {rack.SourceListWidth}");
            }

            rack.SourceListWidth = 10;
            if (Math.Abs(rack.SourceListWidth - WenSettings.MinPaneWidth) > 0.5)
            {
                problems.Add($"10 became {rack.SourceListWidth}, expected {WenSettings.MinPaneWidth}");
            }

            rack.SourceListWidth = 9000;
            if (Math.Abs(rack.SourceListWidth - WenSettings.MaxPaneWidth) > 0.5)
            {
                problems.Add($"9000 became {rack.SourceListWidth}, expected {WenSettings.MaxPaneWidth}");
            }

            rack.SourceListWidth = double.NaN;
            if (Math.Abs(rack.SourceListWidth - WenSettings.DefaultPaneWidth) > 0.5)
            {
                problems.Add($"NaN became {rack.SourceListWidth}, expected the default");
            }

            if (WenSettings.ClampPaneWidth(double.PositiveInfinity) != WenSettings.DefaultPaneWidth)
            {
                problems.Add("an infinite width is not the default");
            }

            return problems.Count == 0
                ? CaseVerdict.Pass(
                    $"kept 260; clamped to [{WenSettings.MinPaneWidth}, {WenSettings.MaxPaneWidth}]; "
                    + $"a non-number falls back to {WenSettings.DefaultPaneWidth}")
                : CaseVerdict.Fail(string.Join("; ", problems));
        }));

    private static TestCase ThePanelIsAdjustableAndSaysWhatTheListIs() => new(
        "V3-U-STA-001",
        "The panel has a draggable divider, a remove button, and a name for the list",
        CaseKind.Static,
        "The rack panel is present.",
        "Read Views/PluginRackPanel.xaml.",
        "A GridSplitter separates the two panes, the list is labelled as the sources it holds, and "
        + "each row carries a remove button — the three things the list was asked for.",
        ctx =>
        {
            var path = Path.Combine(ctx.ProductProjectDirectory, "Views/PluginRackPanel.xaml");
            if (!File.Exists(path))
            {
                return CaseVerdict.Fail($"the panel is missing: {PanelPath}");
            }

            var text = File.ReadAllText(path);
            var problems = new List<string>();

            if (!Regex.IsMatch(text, @"<GridSplitter[^>]*ResizeDirection=""Columns"""))
            {
                problems.Add("no column splitter, so the two panes cannot be resized");
            }

            // Named either by the key it reads (the table) or, before V3-10, by the words
            // themselves. What matters is that the list says what it holds.
            if (!text.Contains("[Rack.Sources]", StringComparison.Ordinal) && !text.Contains("音源输入", StringComparison.Ordinal))
            {
                problems.Add("the list is not named");
            }

            if (!text.Contains("OnRemoveSource", StringComparison.Ordinal))
            {
                problems.Add("no remove handler on a row");
            }

            // The width has to be bound, not written down: a number in the markup is a number the
            // user cannot keep.
            if (!Regex.IsMatch(text, @"Width=""\{Binding SourceListWidth"))
            {
                problems.Add("the list width is not bound to what the user dragged");
            }

            return problems.Count == 0
                ? CaseVerdict.Pass("splitter, name, remove button and a bound width are all present")
                : CaseVerdict.Fail(string.Join("; ", problems));
        });
}
