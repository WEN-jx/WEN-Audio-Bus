using System.Text.RegularExpressions;
using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Settings;
using WenAudioBus.Core.Dsp.Stages;
using WenAudioBus.ViewModels;

namespace WenBusVerify;

/// <summary>
/// V3-4: snapshots on again, with their failures visible.
/// </summary>
/// <remarks>
/// Chains and presets were switched off in 39cd344, and the reason given was a good one: a chain
/// that half-loads becomes a channel that is quietly wrong. The switch stayed off, so the two
/// round-trip cases went red and stayed red. V3-4 turns it back on and answers the reason instead
/// of the switch — every part of a restore that cannot be honoured is named, so an incomplete
/// chain says which plugin and why.
/// </remarks>
internal static class V34Checks
{
    public static IEnumerable<TestCase> All()
    {
        yield return new TestCase(
            "V3-4-STA-001",
            "Snapshots are on, and the switch is no longer a hidden refusal",
            CaseKind.Static,
            "Core/Settings and the rack view model present.",
            "Read the snapshot switch in PluginRackViewModel.cs.",
            "SnapshotsEnabled is true — saving and restoring chains is a working feature, not a constant to flip later.",
            ctx =>
            {
                var text = File.ReadAllText(Path.Combine(ctx.ProductProjectDirectory, "ViewModels", "PluginRackViewModel.cs"));
                if (text is null)
                {
                    return CaseVerdict.Fail("PluginRackViewModel.cs not found");
                }

                var match = Regex.Match(text, @"SnapshotsEnabled\s*=\s*(true|false)\s*;");
                if (!match.Success)
                {
                    return CaseVerdict.Fail("SnapshotsEnabled not found");
                }

                return match.Groups[1].Value == "true"
                    ? CaseVerdict.Pass("SnapshotsEnabled = true")
                    : CaseVerdict.Fail($"SnapshotsEnabled = {match.Groups[1].Value}");
            });

        yield return new TestCase(
            "V3-4-MOD-001",
            "A plugin that will not load is named, not silently dropped",
            CaseKind.Model,
            "None.",
            "Restore a saved chain whose plugin cannot be created.",
            "The restore reports the failure, names the plugin and the chain, and the rack exposes "
            + "it as a problem the user can see.",
            ctx => InScratch("missing", directory =>
            {
                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                using (var mix = new MixGraph(Stereo()))
                {
                    store.Settings.Chains.Add(new PluginChainSnapshot
                    {
                        TrackKey = "app:gone",
                        Name = "Gone",
                        Plugins =
                        [
                            new PluginSlotSnapshot
                            {
                                InstanceKey = "slot-1",
                                BinaryPath = @"C:\plugins\gone.vst3",
                                ClassId = "class-1",
                                DisplayName = "Missing Comp",
                            },
                        ],
                    });

                    var rack = new PluginRackViewModel(store, mix, (_, _) => null);
                    try
                    {
                        var ok = rack.RestoreChains();

                        if (ok)
                        {
                            return CaseVerdict.Fail("a restore that loaded nothing reported success");
                        }

                        if (!rack.HasSnapshotProblems)
                        {
                            return CaseVerdict.Fail("the failure was not surfaced as a problem");
                        }

                        var problem = rack.SnapshotProblems.FirstOrDefault();
                        if (problem is null
                            || !problem.Contains("Missing Comp", StringComparison.Ordinal)
                            || !problem.Contains("Gone", StringComparison.Ordinal))
                        {
                            return CaseVerdict.Fail($"problem text = \"{problem}\"");
                        }

                        return rack.StatusText.Contains("Missing Comp", StringComparison.Ordinal)
                            ? CaseVerdict.Pass($"named on the rack: \"{problem}\"")
                            : CaseVerdict.Fail($"status text = \"{rack.StatusText}\"");
                    }
                    finally
                    {
                        rack.Dispose();
                    }
                }
            }));

        yield return new TestCase(
            "V3-4-MOD-002",
            "A chain that loads completely reports no problems",
            CaseKind.Model,
            "None.",
            "Restore a saved chain whose plugin loads.",
            "The restore succeeds and the rack reports no problems — the new failure surface must "
            + "not cry wolf, or it becomes the noise that gets ignored.",
            ctx => InScratch("clean", directory =>
            {
                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                using (var mix = new MixGraph(Stereo()))
                {
                    store.Settings.Chains.Add(new PluginChainSnapshot
                    {
                        TrackKey = "app:here",
                        Name = "Here",
                        Plugins =
                        [
                            new PluginSlotSnapshot
                            {
                                InstanceKey = "slot-1",
                                BinaryPath = @"C:\plugins\here.vst3",
                                ClassId = "class-1",
                                DisplayName = "Real Comp",
                            },
                        ],
                    });

                    var rack = new PluginRackViewModel(store, mix, (_, _) => new StageStandIn("Real Comp"));
                    try
                    {
                        rack.SyncTracks([("app:here", "Here")]);
                        var ok = rack.RestoreChains();

                        return ok && !rack.HasSnapshotProblems
                            ? CaseVerdict.Pass($"restored cleanly: \"{rack.StatusText}\"")
                            : CaseVerdict.Fail($"ok={ok}, problems=[{string.Join(" | ", rack.SnapshotProblems)}]");
                    }
                    finally
                    {
                        rack.Dispose();
                    }
                }
            }));
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private static DspFormat Stereo() => DspFormat.Create(48000, 2, 1024);

    private static CaseVerdict InScratch(string label, Func<string, CaseVerdict> body)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "wenbusverify-v34-" + label + "-" + Guid.NewGuid().ToString("N")[..8]);

        try
        {
            Directory.CreateDirectory(directory);
            return body(directory);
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
}

/// <summary>
/// The smallest thing that behaves like a loaded plugin for the restore path: it takes a name and
/// occupies a slot. Used only so a restore can be observed succeeding and failing.
/// </summary>
internal sealed class StageStandIn : DspStage
{
    public StageStandIn(string name) => Name = name;

    public override string Name { get; }

    public override void Process(float[] buffer, int channels, int frames)
    {
    }

    public override void Reset()
    {
    }
}
