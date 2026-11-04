using WenAudioBus.Core.Plugins;

namespace WenBusVerify;

/// <summary>
/// V3-5: the scan remembers what it found, so a second launch does not ask every module again.
/// </summary>
/// <remarks>
/// These are model tests over real files in a scratch directory, not real VST3 folders: the claim
/// under test is about the remembering, and a claim about remembering is cheapest held in place by
/// a directory the case controls. What a real machine does is measured separately with
/// <c>WenChainLab --index</c>, because that measurement is a wall-clock number and a wall-clock
/// number does not belong in a pass/fail assertion.
/// </remarks>
internal static class V3IndexChecks
{
    public static IEnumerable<TestCase> All()
    {
        yield return new TestCase(
            "V3-I-MOD-001",
            "An index survives a round trip: what is written is what comes back",
            CaseKind.Model,
            "A writable scratch directory.",
            "Save three entries — one module, one failure, one whose classes include several kinds — "
            + "then read the file again with a fresh store.",
            "Every field survives: paths, vendor text, factory flags, class names, categories, "
            + "indices, class ids and kinds, and the failure text of the entry that had none.",
            ctx =>
            {
                var scratch = Fresh(ctx, "roundtrip");

                var classes = new List<PluginIndexClass>
                {
                    new("Pure Plate", "Audio Module Class", 0, "AAAABBBBCCCCDDDDEEEEFFFF00001111", PluginClassKind.AudioModule),
                    new("Not Audio", "Some Other Class", 1, "11112222333344445555666677778888", PluginClassKind.Other),
                };

                var module = new PluginIndexModule(
                    @"C:\Plug\A.vst3\Contents\x86_64-win\A.vst3",
                    @"C:\Plug\A.vst3",
                    "A Vendor",
                    "https://vendor.example",
                    "hi@vendor.example",
                    7,
                    classes);

                var entries = new List<PluginIndexEntry>
                {
                    new(@"C:\Plug\A.vst3", "1234|5678", module, null, 1000L),
                    new(@"C:\Plug\B.vst3", "9|10", null, "the module crashed the scanner (0xC0000005)", 2000L),
                    new(@"C:\Plug\C.vst3", "missing", null, "no such file", 3000L),
                };

                var writer = new PluginIndexStore(scratch);
                bool saved = writer.Save(entries);

                var reader = new PluginIndexStore(scratch);
                var loaded = reader.Load();

                if (!saved)
                {
                    return CaseVerdict.Fail($"save failed: {writer.LastSaveError}");
                }

                if (loaded.State != PluginIndexState.Loaded)
                {
                    return CaseVerdict.Fail($"state={loaded.State} detail={loaded.Detail}");
                }

                var back = loaded.Index.Entries;
                if (back.Count != 3)
                {
                    return CaseVerdict.Fail($"{back.Count} entries came back, 3 were written");
                }

                var first = back.Single(e => e.Path == @"C:\Plug\A.vst3");
                var failed = back.Single(e => e.Path == @"C:\Plug\B.vst3");

                bool ok = first.Module is { } m
                          && m.BinaryPath == module.BinaryPath
                          && m.BundlePath == module.BundlePath
                          && m.Vendor == "A Vendor"
                          && m.VendorUrl == "https://vendor.example"
                          && m.VendorEmail == "hi@vendor.example"
                          && m.FactoryFlags == 7
                          && m.Classes.Count == 2
                          && m.Classes[0].Name == "Pure Plate"
                          && m.Classes[0].Category == "Audio Module Class"
                          && m.Classes[0].ClassIndex == 0
                          && m.Classes[0].ClassId == "AAAABBBBCCCCDDDDEEEEFFFF00001111"
                          && m.Classes[0].Kind == PluginClassKind.AudioModule
                          && m.Classes[1].Kind == PluginClassKind.Other
                          && first.Failure is null
                          && failed.Module is null
                          && failed.Failure == "the module crashed the scanner (0xC0000005)";

                return ok
                    ? CaseVerdict.Pass("paths, vendor, flags, two class kinds and a failure all came back intact")
                    : CaseVerdict.Fail("a field did not survive the round trip");
            });

        yield return new TestCase(
            "V3-I-MOD-002",
            "A fingerprint changes when the file changes, and not otherwise",
            CaseKind.Model,
            "A writable scratch directory.",
            "Fingerprint one file twice, then rewrite it with a different length and read it again; "
            + "then rewrite it with the same length and an older timestamp.",
            "Unchanged gives the same string; a different length gives a different one; a different "
            + "timestamp gives a different one. A candidate that is not there reads as missing, and "
            + "asking never throws.",
            ctx =>
            {
                var scratch = Fresh(ctx, "fingerprint");
                var file = Path.Combine(scratch, "module.vst3");

                // Writing the same bytes again moves the timestamp, so "untouched" has to be
                // written back by hand: what is being tested is that nothing but the length and the
                // timestamp go into the answer.
                var stamp = new DateTime(2020, 5, 4, 3, 2, 1, DateTimeKind.Utc);

                File.WriteAllText(file, new string('a', 100));
                File.SetLastWriteTimeUtc(file, stamp);
                var first = PluginIndexStore.FingerprintOf(file);

                File.WriteAllText(file, new string('a', 100));
                File.SetLastWriteTimeUtc(file, stamp);
                var again = PluginIndexStore.FingerprintOf(file);

                File.WriteAllText(file, new string('a', 200));
                File.SetLastWriteTimeUtc(file, stamp);
                var longer = PluginIndexStore.FingerprintOf(file);

                File.SetLastWriteTimeUtc(file, new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
                var older = PluginIndexStore.FingerprintOf(file);

                var missing = PluginIndexStore.FingerprintOf(Path.Combine(scratch, "nope.vst3"));
                var blank = PluginIndexStore.FingerprintOf(string.Empty);

                bool ok = first == again
                          && first != longer
                          && longer != older
                          && !string.Equals(first, "missing", StringComparison.Ordinal)
                          && string.Equals(missing, "missing", StringComparison.Ordinal)
                          && string.Equals(blank, "missing", StringComparison.Ordinal);

                return ok
                    ? CaseVerdict.Pass($"stable when untouched ({first}), different at {longer} and {older}, missing when absent")
                    : CaseVerdict.Fail($"first={first} again={again} longer={longer} older={older} "
                        + $"missing={missing} blank={blank}");
            });

        yield return new TestCase(
            "V3-I-MOD-003",
            "The second scan answers unchanged modules from the index instead of reading them",
            CaseKind.Model,
            "A writable scratch directory and this harness's own executable to re-launch as the "
            + "per-module probe.",
            "Point a scanner at a scratch folder holding two made-up bundles, scan it, then scan the "
            + "same folder again with the same index, then force a rescan.",
            "The first scan reads both; the second reads none and reuses both, and reports the same "
            + "number of candidates; the forced one reads both again. Nothing about the answer "
            + "changes, only how much work it cost.",
            ctx =>
            {
                var scratch = Fresh(ctx, "reuse");
                var folder = Path.Combine(scratch, "VST3");
                Directory.CreateDirectory(Path.Combine(folder, "One.vst3"));
                Directory.CreateDirectory(Path.Combine(folder, "Two.vst3"));

                var index = new PluginIndexStore(Path.Combine(scratch, "index"));
                var roots = new[] { folder };

                var cold = new IsolatedPluginScanner { Index = index, ForceRescan = true };
                var coldEntries = cold.Scan(roots);

                var warm = new IsolatedPluginScanner { Index = index };
                var warmEntries = warm.Scan(roots);

                var forced = new IsolatedPluginScanner { Index = index, ForceRescan = true };
                var forcedEntries = forced.Scan(roots);

                bool ok = coldEntries.Count == warmEntries.Count
                          && warmEntries.Count == forcedEntries.Count
                          && cold.LastScanProbed == coldEntries.Count
                          && cold.LastScanFromIndex == 0
                          && warm.LastScanProbed == 0
                          && warm.LastScanFromIndex == warmEntries.Count
                          && forced.LastScanProbed == forcedEntries.Count
                          && forced.LastScanFromIndex == 0;

                return ok
                    ? CaseVerdict.Pass($"{coldEntries.Count} candidate(s): cold read "
                        + $"{cold.LastScanProbed}/reused {cold.LastScanFromIndex}, warm read "
                        + $"{warm.LastScanProbed}/reused {warm.LastScanFromIndex}, forced read "
                        + $"{forced.LastScanProbed}/reused {forced.LastScanFromIndex}")
                    : CaseVerdict.Fail($"cold {cold.LastScanProbed}/{cold.LastScanFromIndex}, "
                        + $"warm {warm.LastScanProbed}/{warm.LastScanFromIndex}, "
                        + $"forced {forced.LastScanProbed}/{forced.LastScanFromIndex}, "
                        + $"counts {coldEntries.Count}/{warmEntries.Count}/{forcedEntries.Count}");
            });

        yield return new TestCase(
            "V3-I-MOD-004",
            "A remembered failure is not believed for ever",
            CaseKind.Model,
            "A writable scratch directory.",
            "Ask whether a failure recorded a moment ago is still fresh, then whether one recorded "
            + "before the retry window is.",
            "A fresh failure is reused so a broken module is not retried on every launch; one older "
            + "than the window is read again, so a repaired plugin comes back on its own. A success "
            + "is never retried on age alone.",
            ctx =>
            {
                var scratch = Fresh(ctx, "retry");
                var folder = Path.Combine(scratch, "VST3");
                Directory.CreateDirectory(Path.Combine(folder, "One.vst3"));

                var index = new PluginIndexStore(Path.Combine(scratch, "index"));

                // A failure recorded now: the next scan must not read the module again.
                var recent = new IsolatedPluginScanner { Index = index, ForceRescan = true };
                recent.Scan([folder]);

                var afterRecent = new IsolatedPluginScanner { Index = index };
                afterRecent.Scan([folder]);

                // The same failure, backdated past the window: now it must be asked again.
                var stored = index.Load();
                var backdated = stored.Index.Entries
                    .Select(entry => entry with { ScannedUtc = DateTimeOffset.UtcNow.Ticks - TimeSpan.TicksPerDay * 30 })
                    .ToList();
                index.Save(backdated);

                var afterStale = new IsolatedPluginScanner { Index = index };
                afterStale.Scan([folder]);

                bool ok = afterRecent.LastScanProbed == 0
                          && afterRecent.LastScanFromIndex == 1
                          && afterStale.LastScanProbed == 1
                          && afterStale.LastScanFromIndex == 0
                          && IsolatedPluginScanner.FailureRetryAfter > TimeSpan.Zero;

                return ok
                    ? CaseVerdict.Pass("a fresh failure is reused; one 30 days old is asked again "
                        + $"(window {IsolatedPluginScanner.FailureRetryAfter.TotalDays:0} days)")
                    : CaseVerdict.Fail($"recent read {afterRecent.LastScanProbed}/reused "
                        + $"{afterRecent.LastScanFromIndex}, stale read {afterStale.LastScanProbed}/reused "
                        + $"{afterStale.LastScanFromIndex}");
            });

        yield return new TestCase(
            "V3-I-MOD-005",
            "A broken index costs a full scan, never a failure",
            CaseKind.Model,
            "A writable scratch directory.",
            "Write garbage where the index should be, then read it; then write a file holding an "
            + "index from a different version.",
            "Both come back as an empty index with a state that names what happened. Neither throws, "
            + "and neither is mistaken for an index that says no plugins exist.",
            ctx =>
            {
                var scratch = Fresh(ctx, "broken");

                var store = new PluginIndexStore(scratch);

                var absent = store.Load();
                File.WriteAllText(store.FilePath, "not json at all {");
                var corrupt = store.Load();
                File.WriteAllText(store.FilePath, "{\"Version\":99,\"Entries\":[]}");
                var wrongVersion = store.Load();
                File.WriteAllText(store.FilePath, string.Empty);
                var empty = store.Load();

                bool ok = absent.State == PluginIndexState.Missing
                          && corrupt.State == PluginIndexState.Corrupt
                          && wrongVersion.State == PluginIndexState.Corrupt
                          && empty.State == PluginIndexState.Empty
                          && corrupt.Index.Entries.Count == 0
                          && wrongVersion.Index.Entries.Count == 0;

                return ok
                    ? CaseVerdict.Pass($"missing={absent.State} unparsable={corrupt.State} "
                        + $"version99={wrongVersion.State} blank={empty.State}; every one usable")
                    : CaseVerdict.Fail($"missing={absent.State} unparsable={corrupt.State} "
                        + $"version99={wrongVersion.State} blank={empty.State}");
            });

        yield return new TestCase(
            "V3-I-MOD-006",
            "The view answer survives both hops: probe line and index entry",
            CaseKind.Model,
            "A writable scratch directory.",
            "Serialize three view answers and read them back, including a line that is not one; then "
            + "write an index whose classes carry view answers of all three states and read it again.",
            "A real answer line round trips exactly; a blank or malformed one reads as nothing rather "
            + "than as an answer. An index entry keeps true, false and unknown as distinct states, so "
            + "the rack can show 有界面, 无界面 and no tag without confusing them.",
            ctx =>
            {
                var scratch = Fresh(ctx, "views");

                var answers = new List<PluginScanViewPayload.Answer>
                {
                    new(0, true),
                    new(1, false),
                    new(2, true),
                };

                var line = PluginScanViewPayload.Serialize(answers);
                var back = PluginScanViewPayload.TryParse(line);

                bool lineOk = back is { Count: 3 }
                              && back![0].ClassIndex == 0 && back[0].HasView
                              && back[1].ClassIndex == 1 && !back[1].HasView
                              && back[2].ClassIndex == 2 && back[2].HasView
                              && PluginScanViewPayload.TryParse(string.Empty) is null
                              && PluginScanViewPayload.TryParse("not json") is null;

                var classes = new List<PluginIndexClass>
                {
                    new("With Window", "Audio Module Class", 0, "AAAABBBBCCCCDDDDEEEEFFFF00001111", PluginClassKind.AudioModule, true),
                    new("Without Window", "Audio Module Class", 1, "11112222333344445555666677778888", PluginClassKind.AudioModule, false),
                    new("Unasked", "Audio Module Class", 2, "22223333444455556666777788889999", PluginClassKind.AudioModule, null),
                };

                var module = new PluginIndexModule(
                    @"C:\Plug\V.vst3\Contents\x86_64-win\V.vst3",
                    @"C:\Plug\V.vst3",
                    "A Vendor",
                    "https://vendor.example",
                    "hi@vendor.example",
                    0,
                    classes);

                var writer = new PluginIndexStore(scratch);
                var entries = new List<PluginIndexEntry>
                {
                    new(@"C:\Plug\V.vst3", "1|2", module, null, 1000L),
                };

                bool saved = writer.Save(entries);
                var loaded = new PluginIndexStore(scratch).Load();

                bool indexOk = saved
                               && loaded.State == PluginIndexState.Loaded
                               && loaded.Index.Entries.Count == 1
                               && loaded.Index.Entries[0].Module is { } m
                               && m.Classes.Count == 3
                               && m.Classes[0].HasView == true
                               && m.Classes[1].HasView == false
                               && m.Classes[2].HasView is null;

                return lineOk && indexOk
                    ? CaseVerdict.Pass("three answers over the line, and true/false/unknown kept apart in the index")
                    : CaseVerdict.Fail($"line={lineOk} index={indexOk}");
            });
    }

    /// <summary>A scratch directory no other case has used.</summary>
    private static string Fresh(VerifyContext ctx, string name)
    {
        var path = Path.Combine(ctx.OutputDirectory, "v3-index", name);

        // Deleted first: a case that ends by writing a broken file would otherwise see that same
        // file at the start of the next run, and "a missing index" would be tested against one that
        // is there.
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }

        Directory.CreateDirectory(path);
        return path;
    }
}
