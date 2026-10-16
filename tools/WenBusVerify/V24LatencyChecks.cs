using System.Text.RegularExpressions;
using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Dsp.Stages;

namespace WenBusVerify;

/// <summary>
/// V2-4 — the plugin chain and delay compensation, checked against the V2 constitution amendment.
/// </summary>
/// <remarks>
/// <para>
/// The cases split along the two things §13 actually asks for, which are easy to conflate and must
/// not be: <b>relative</b> alignment between tracks (§13.1.3, §13.1.4, §13.1.7) and the
/// <b>absolute</b> system figure (§13.1.8). Almost every alignment case is therefore written twice —
/// once with compensation and once without — because a case that only ever checks the compensated
/// result cannot tell a correct compensator from one that does nothing.
/// </para>
/// <para>
/// The prototype's E-L numbers are kept in the case names where they apply, so the model results
/// here can be read against the measurements V2-0 recorded on the same arithmetic.
/// </para>
/// <para>
/// Everything here is <see cref="CaseKind.Model"/> or <see cref="CaseKind.Static"/>: the chain, the
/// planner and the compensator are exercised with synthetic buffers and no audio device is opened.
/// A three-plugin chain on the MOTU endpoint is a manual item, listed in the handover checklist.
/// </para>
/// </remarks>
internal static class V24LatencyChecks
{
    private const int SampleRate = 48000;
    private const int BlockFrames = 512;

    /// <summary>The six classes §13.1.6 fixes, in order, and nothing else.</summary>
    private static readonly string[] RatifiedClasses =
    {
        "PluginProcessing",
        "TrackBuffer",
        "SampleRateConversion",
        "AppCapture",
        "MasterBusBuffer",
        "OutputDevice",
    };

    /// <summary>The seven edits §13.1.5 makes a trigger for re-evaluating latency.</summary>
    private static readonly string[] RatifiedTriggers =
    {
        "Inserted",
        "Removed",
        "EnabledChanged",
        "BypassChanged",
        "Reordered",
        "BufferChanged",
        "FormatChanged",
    };

    private static DspFormat Stereo(int sampleRate = SampleRate, int maxBlockFrames = BlockFrames) =>
        DspFormat.Create(sampleRate, 2, maxBlockFrames);

    public static IEnumerable<TestCase> All()
    {
        // ================= Static: the model's shape =================

        yield return new TestCase(
            "V2-4-STA-001",
            "The six latency classes are exactly the six §13.1.6 names, and none of them has been collapsed into a total",
            CaseKind.Static,
            "Core/Dsp/LatencyClass.cs exists.",
            "Parse the LatencyClass enum and compare its members with §13.1.6.",
            "The members are the six ratified classes, in the ratified order, with no seventh added.",
            ctx =>
            {
                var path = Path.Combine(ctx.ProductProjectDirectory, "Core", "Dsp", "LatencyClass.cs");
                if (!File.Exists(path))
                {
                    return CaseVerdict.Fail("LatencyClass.cs not found");
                }

                var text = File.ReadAllText(path);
                var match = Regex.Match(text, @"enum\s+LatencyClass\s*\{(?<body>.*?)\n\}", RegexOptions.Singleline);
                if (!match.Success)
                {
                    return CaseVerdict.Fail("could not locate the LatencyClass enum body");
                }

                var members = Regex.Matches(
                        match.Groups["body"].Value,
                        @"^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*\d+\s*,",
                        RegexOptions.Multiline)
                    .Select(m => m.Groups[1].Value)
                    .ToList();

                if (members.Count != RatifiedClasses.Length)
                {
                    return CaseVerdict.Fail(
                        $"the enum has {members.Count} member(s): {string.Join(", ", members)}");
                }

                if (!members.SequenceEqual(RatifiedClasses))
                {
                    return CaseVerdict.Fail("actual order: " + string.Join(", ", members));
                }

                return CaseVerdict.Pass(string.Join(", ", members));
            });

        yield return new TestCase(
            "V2-4-STA-002",
            "Every edit §13.1.5 names as a latency trigger has a name in the chain's change set",
            CaseKind.Static,
            "Core/Dsp/PluginChainChange.cs exists.",
            "Parse the PluginChainChange enum and check off §13.1.5's seven triggers.",
            "Insert, remove, enable/disable, bypass, reorder and buffer/format change are all represented.",
            ctx =>
            {
                var path = Path.Combine(ctx.ProductProjectDirectory, "Core", "Dsp", "PluginChainChange.cs");
                if (!File.Exists(path))
                {
                    return CaseVerdict.Fail("PluginChainChange.cs not found");
                }

                var text = File.ReadAllText(path);
                var match = Regex.Match(text, @"enum\s+PluginChainChange\s*\{(?<body>.*?)\n\}", RegexOptions.Singleline);
                if (!match.Success)
                {
                    return CaseVerdict.Fail("could not locate the PluginChainChange enum body");
                }

                var members = Regex.Matches(
                        match.Groups["body"].Value,
                        @"^\s*([A-Za-z_][A-Za-z0-9_]*)\s*,",
                        RegexOptions.Multiline)
                    .Select(m => m.Groups[1].Value)
                    .ToList();

                var missing = RatifiedTriggers.Where(t => !members.Contains(t)).ToList();
                return missing.Count == 0
                    ? CaseVerdict.Pass($"all 7 triggers present among {members.Count} change kind(s)")
                    : CaseVerdict.Fail("no change kind for: " + string.Join(", ", missing));
            });

        yield return new TestCase(
            "V2-4-STA-003",
            "A stage cannot step around the host's manual latency correction",
            CaseKind.Static,
            "Core/Dsp/IDspStage.cs exists.",
            "Read the DspStage latency members and check which of them a subclass can replace.",
            "LatencySamples is not virtual and not overridden anywhere; ReportedLatencySamples is the "
            + "virtual one, so the correction in the base class always applies.",
            ctx =>
            {
                var path = Path.Combine(ctx.ProductProjectDirectory, "Core", "Dsp", "IDspStage.cs");
                if (!File.Exists(path))
                {
                    return CaseVerdict.Fail("IDspStage.cs not found");
                }

                var text = File.ReadAllText(path);
                var effective = Regex.Match(text, @"public\s+(?<modifiers>[\w\s]*?)int\s+LatencySamples\s*=>");
                if (!effective.Success)
                {
                    return CaseVerdict.Fail("could not find the effective LatencySamples member");
                }

                var modifiers = effective.Groups["modifiers"].Value;
                if (modifiers.Contains("virtual", StringComparison.Ordinal)
                    || modifiers.Contains("override", StringComparison.Ordinal)
                    || modifiers.Contains("abstract", StringComparison.Ordinal))
                {
                    return CaseVerdict.Fail($"LatencySamples is replaceable: modifiers '{modifiers.Trim()}'");
                }

                if (!Regex.IsMatch(text, @"protected\s+virtual\s+int\s+ReportedLatencySamples"))
                {
                    return CaseVerdict.Fail("ReportedLatencySamples is not the protected virtual member");
                }

                // Nothing in the product may override the effective member either, which is the same
                // claim seen from the other side.
                var offenders = new List<string>();
                foreach (var file in ctx.SourceFiles())
                {
                    if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var source = File.ReadAllText(file);
                    if (Regex.IsMatch(source, @"override\s+int\s+LatencySamples"))
                    {
                        offenders.Add(Path.GetFileName(file));
                    }
                }

                return offenders.Count == 0
                    ? CaseVerdict.Pass("LatencySamples is non-virtual and unoverridden; ReportedLatencySamples carries the plugin's own figure")
                    : CaseVerdict.Fail("overridden in: " + string.Join(", ", offenders));
            });

        yield return new TestCase(
            "V2-4-STA-004",
            "The chain and its compensation are not referenced from any frozen surface",
            CaseKind.Static,
            "Core/Audio, Integration and Platform are the frozen surfaces.",
            "Search the frozen surfaces for the V2-4 types.",
            "No frozen file names the chain, the planner, the compensator or the latency model, so "
            + "removing them cannot break V1.",
            ctx =>
            {
                var frozen = new[] { "Core\\Audio", "Integration", "Platform" };
                var needles = new[]
                {
                    "PluginChain", "LatencyCompensator", "LatencyPlan", "LatencyBudget", "LatencyClass",
                };

                var offenders = new List<string>();
                foreach (var file in ctx.SourceFiles())
                {
                    if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var relative = Path.GetRelativePath(ctx.ProductProjectDirectory, file);
                    if (!frozen.Any(f => relative.StartsWith(f + "\\", StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    var text = File.ReadAllText(file);
                    foreach (var needle in needles)
                    {
                        if (text.Contains(needle, StringComparison.Ordinal))
                        {
                            offenders.Add($"{relative}:{needle}");
                        }
                    }
                }

                return offenders.Count == 0
                    ? CaseVerdict.Pass("no reference from Core\\Audio, Integration or Platform")
                    : CaseVerdict.Fail("frozen surface already depends on V2-4: " + string.Join(" | ", offenders));
            });

        yield return new TestCase(
            "V2-4-STA-005",
            "The compensation stage is a stage: it lives with the other stages and implements the engine's contract",
            CaseKind.Static,
            "Core/Dsp/Stages exists.",
            "Read LatencyCompensator.cs and check its base type, namespace and the members it overrides.",
            "It derives from DspStage in the DSP namespace, and reports no latency of its own.",
            ctx =>
            {
                var path = Path.Combine(
                    ctx.ProductProjectDirectory, "Core", "Dsp", "Stages", "LatencyCompensator.cs");
                if (!File.Exists(path))
                {
                    return CaseVerdict.Fail("Stages/LatencyCompensator.cs not found");
                }

                var text = File.ReadAllText(path);
                var problems = new List<string>();

                if (!text.Contains("namespace WenAudioBus.Core.Dsp.Stages", StringComparison.Ordinal))
                {
                    problems.Add("wrong namespace");
                }

                if (!Regex.IsMatch(text, @"class\s+LatencyCompensator\s*:\s*DspStage"))
                {
                    problems.Add("does not derive from DspStage");
                }

                if (!Regex.IsMatch(text, @"override\s+void\s+Process\s*\("))
                {
                    problems.Add("does not implement Process");
                }

                if (!Regex.IsMatch(text, @"protected\s+override\s+int\s+ReportedLatencySamples\s*=>\s*0"))
                {
                    problems.Add("does not report zero latency of its own");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("DspStage in WenAudioBus.Core.Dsp.Stages, Process implemented, contributes 0 frames")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-4-STA-006",
            "Latency and tail are read from the ratified IAudioProcessor slots, not from a guessed one",
            CaseKind.Static,
            "Core/Plugins/Vst3ProcessorInstance.cs and Vst3Abi.cs exist.",
            "Check which vtable slots the host binds the latency and tail queries to.",
            "Latency comes from slot 6 and tail from slot 10, and both figures reach the chain through "
            + "the stage contract rather than being kept beside it.",
            ctx =>
            {
                var instancePath = Path.Combine(
                    ctx.ProductProjectDirectory, "Core", "Plugins", "Vst3ProcessorInstance.cs");
                if (!File.Exists(instancePath))
                {
                    return CaseVerdict.Fail("Vst3ProcessorInstance.cs not found");
                }

                var text = File.ReadAllText(instancePath);
                var problems = new List<string>();

                if (!Regex.IsMatch(text, @"GetLatencySamplesFn>\s*\(\s*_processor\s*,\s*6\s*\)"))
                {
                    problems.Add("latency is not read from IAudioProcessor slot 6");
                }

                if (!Regex.IsMatch(text, @"GetTailSamplesFn>\s*\(\s*_processor\s*,\s*10\s*\)"))
                {
                    problems.Add("tail is not read from IAudioProcessor slot 10");
                }

                // The chain must see these through the stage, so that the same figure drives the
                // latency sum, the compensation and the tail state machine.
                var stagePath = Path.Combine(
                    ctx.ProductProjectDirectory, "Core", "Plugins", "Vst3PluginStage.cs");
                if (!File.Exists(stagePath))
                {
                    problems.Add("Vst3PluginStage.cs not found");
                }
                else
                {
                    var stage = File.ReadAllText(stagePath);
                    if (!stage.Contains("instance.LatencySamples", StringComparison.Ordinal))
                    {
                        problems.Add("the stage does not take the latency from the instance");
                    }

                    if (!stage.Contains("instance.TailSamples", StringComparison.Ordinal))
                    {
                        problems.Add("the stage does not take the tail from the instance");
                    }
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("latency from slot 6 and tail from slot 10, both reaching the chain through the stage")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        // ================= The six classes =================
        yield return new TestCase(
            "V2-4-LAT-001",
            "The six classes are kept apart, and the system total cannot stand in for track alignment (§13.1.7)",
            CaseKind.Model,
            "Three budgets: one fully accounted, one with only the system classes, one with only the per-track classes.",
            "Read each budget's per-class figures, its total and its compensation verdict.",
            "The full budget totals 896 frames; a budget with only the system classes cannot claim alignment; "
            + "a budget with only the per-track classes can, while its system figure stays incomplete.",
            ctx =>
            {
                var full = new LatencyBudget();
                full.Set(LatencyClass.PluginProcessing, 128);
                full.Set(LatencyClass.TrackBuffer, 512);
                full.Set(LatencyClass.SampleRateConversion, 0);
                full.Set(LatencyClass.AppCapture, 0);
                full.Set(LatencyClass.MasterBusBuffer, 256);
                full.Set(LatencyClass.OutputDevice, 0);

                var problems = new List<string>();

                if (full.TotalFrames != 896)
                {
                    problems.Add($"full total={full.TotalFrames}, expected 896");
                }

                if (full.Frames(LatencyClass.PluginProcessing) != 128
                    || full.Frames(LatencyClass.TrackBuffer) != 512
                    || full.Frames(LatencyClass.MasterBusBuffer) != 256)
                {
                    problems.Add("per-class figures were not kept apart");
                }

                if (!full.IsFullyKnown || !full.RelativeAlignmentIsKnown || full.CompensationIsLimited)
                {
                    problems.Add("a fully accounted budget reported a limitation");
                }

                // §13.1.7: a large absolute figure is not a misalignment, and an incomplete absolute
                // figure is not one either.
                var systemOnly = new LatencyBudget();
                systemOnly.Set(LatencyClass.SampleRateConversion, 0);
                systemOnly.Set(LatencyClass.AppCapture, 1024);
                systemOnly.Set(LatencyClass.MasterBusBuffer, 256);
                systemOnly.Set(LatencyClass.OutputDevice, 480);

                if (systemOnly.RelativeAlignmentIsKnown)
                {
                    problems.Add("the four system classes were accepted as proof that tracks line up");
                }

                if (!systemOnly.CompensationIsLimited)
                {
                    problems.Add("compensation was claimed without the per-track classes");
                }

                var perTrackOnly = new LatencyBudget();
                perTrackOnly.Set(LatencyClass.PluginProcessing, 64);
                perTrackOnly.Set(LatencyClass.TrackBuffer, 0);

                if (!perTrackOnly.RelativeAlignmentIsKnown || perTrackOnly.CompensationIsLimited)
                {
                    problems.Add("known per-track classes were not accepted as an alignment basis");
                }

                if (perTrackOnly.IsFullyKnown)
                {
                    problems.Add("an incomplete system figure was reported as complete");
                }

                if (!perTrackOnly.UnknownClasses.Contains(LatencyClass.OutputDevice))
                {
                    problems.Add("the unaccounted output device was not listed as unknown");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"full=896 frames ({full.TotalMilliseconds(SampleRate):F3} ms); "
                        + "system-only cannot claim alignment; per-track-only can, with an incomplete system figure")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-4-LAT-002",
            "An unaccounted class is not a known zero, and the six-class report names every class (§13.1.8, §13.2)",
            CaseKind.Model,
            "A fresh budget, and the same budget with one class deliberately recorded as a measured zero.",
            "Read the unknown list and the one-line report.",
            "A fresh budget reports all six as unknown; recording a measured zero makes that class known "
            + "while the other five stay unknown.",
            ctx =>
            {
                var fresh = new LatencyBudget();
                var problems = new List<string>();

                if (fresh.UnknownClasses.Count != LatencyBudget.ClassCount)
                {
                    problems.Add($"a fresh budget has {fresh.UnknownClasses.Count} unknown class(es), expected {LatencyBudget.ClassCount}");
                }

                if (fresh.IsFullyKnown || fresh.RelativeAlignmentIsKnown)
                {
                    problems.Add("a fresh budget claimed to know something");
                }

                if (fresh.TotalFrames != 0)
                {
                    problems.Add($"a fresh budget totalled {fresh.TotalFrames}, expected 0");
                }

                // §13.2: zero is only ever a figure somebody recorded, never a default.
                fresh.Set(LatencyClass.OutputDevice, 0, LatencySource.Reported);
                if (!fresh.IsKnown(LatencyClass.OutputDevice))
                {
                    problems.Add("a deliberately recorded zero was not accepted as known");
                }

                if (fresh.IsKnown(LatencyClass.PluginProcessing))
                {
                    problems.Add("recording one class made another known");
                }

                if (fresh.UnknownClasses.Count != LatencyBudget.ClassCount - 1)
                {
                    problems.Add($"after recording one class, {fresh.UnknownClasses.Count} remain unknown, expected {LatencyBudget.ClassCount - 1}");
                }

                var described = fresh.Describe();
                foreach (var latencyClass in RatifiedClasses)
                {
                    // Every class must appear in the report, whether it is known or not, so an
                    // unaccounted one is visible rather than merely absent.
                    var shortName = LatencyBudget.NameOf(Enum.Parse<LatencyClass>(latencyClass));
                    if (!described.Contains(shortName, StringComparison.Ordinal))
                    {
                        problems.Add($"the report omits '{shortName}'");
                    }
                }

                if (!described.Contains("unknown", StringComparison.Ordinal))
                {
                    problems.Add("the report does not say which classes are unknown");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass($"all {LatencyBudget.ClassCount} classes unknown by default; report: {described}")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-4-LAT-003",
            "A plugin that reports zero can be corrected by hand, and the correction is labelled as one (F-5)",
            CaseKind.Model,
            "A stage whose plugin reports 0 frames, and a chain holding it.",
            "Read the latency, apply a 2 ms correction, read it again, then remove the correction.",
            "The report stands at 0 and is marked as a report; the correction resolves to 96 frames and is "
            + "marked as a correction; removing it puts the plugin's own report back in charge.",
            ctx =>
            {
                var stage = new FixedLatencyStage(0, known: true);
                var chain = new PluginChain();
                chain.Append("slot", stage);
                chain.SetTrackBuffer(0);

                var problems = new List<string>();

                if (stage.LatencySamples != 0)
                {
                    problems.Add($"the plugin's report read as {stage.LatencySamples}, expected 0");
                }

                if (stage.LatencySource != LatencySource.Reported)
                {
                    problems.Add($"an uncorrected report was labelled {stage.LatencySource}");
                }

                chain.SetLatencyOverrideMs("slot", 2.0);

                int expected = LatencyConverter.MillisecondsToFrames(2.0, SampleRate);
                if (stage.LatencySamples != expected)
                {
                    problems.Add($"a 2 ms correction resolved to {stage.LatencySamples}, expected {expected}");
                }

                if (stage.LatencySource != LatencySource.ManualOverride)
                {
                    problems.Add($"a correction was labelled {stage.LatencySource}");
                }

                if (chain.PluginLatencyFrames != expected)
                {
                    problems.Add($"the chain read {chain.PluginLatencyFrames}, expected {expected}");
                }

                var budget = chain.BuildBudget();
                if (budget.SourceOf(LatencyClass.PluginProcessing) != LatencySource.ManualOverride)
                {
                    problems.Add("the budget did not record the correction as a correction");
                }

                chain.SetLatencyOverrideMs("slot", null);
                if (stage.LatencySamples != 0 || stage.HasLatencyOverride)
                {
                    problems.Add("removing the correction did not restore the plugin's own report");
                }

                // A non-finite or non-positive correction must not become a known zero.
                stage.LatencyOverrideMs = double.NaN;
                if (stage.HasLatencyOverride || stage.LatencySource != LatencySource.Reported)
                {
                    problems.Add("a NaN correction was stored");
                }

                stage.LatencyOverrideMs = -5.0;
                if (stage.HasLatencyOverride)
                {
                    problems.Add("a negative correction was stored");
                }

                chain.Dispose();

                return problems.Count == 0
                    ? CaseVerdict.Pass($"0 frames reported -> corrected to {expected} frames and labelled ManualOverride -> restored to the report")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-4-LAT-004",
            "A millisecond correction survives a sample-rate change (E-L05)",
            CaseKind.Model,
            "A correction of 21.3333 ms — the duration of 1024 frames at 48 kHz — resolved at four rates.",
            "Convert the duration to frames at 48, 44.1, 96 and 192 kHz.",
            "941, 941, 2048 and 4096 frames: the duration is preserved, not the frame count.",
            ctx =>
            {
                var problems = new List<string>();

                const int framesAt48 = 1024;
                double milliseconds = LatencyConverter.FramesToMilliseconds(framesAt48, 48000);

                if (Math.Abs(milliseconds - 21.3333333) > 1e-6)
                {
                    problems.Add($"{framesAt48} frames at 48 kHz is {milliseconds:F7} ms, expected 21.3333333");
                }

                var expected = new (int Rate, int Frames)[]
                {
                    (48000, 1024),
                    (44100, 941),
                    (96000, 2048),
                    (192000, 4096),
                };

                foreach (var (rate, want) in expected)
                {
                    int got = LatencyConverter.MillisecondsToFrames(milliseconds, rate);
                    if (got != want)
                    {
                        problems.Add($"{milliseconds:F7} ms at {rate} Hz resolved to {got}, expected {want}");
                    }

                    int rescaled = LatencyConverter.RescaleFrames(framesAt48, 48000, rate);
                    if (rescaled != want)
                    {
                        problems.Add($"rescaling {framesAt48} from 48 kHz to {rate} Hz gave {rescaled}, expected {want}");
                    }
                }

                // And the same claim through the stage, which is where it actually matters.
                var stage = new FixedLatencyStage(0, known: true) { LatencyOverrideMs = milliseconds };
                foreach (var (rate, want) in expected)
                {
                    stage.Prepare(DspFormat.Create(rate, 2, BlockFrames));
                    if (stage.LatencySamples != want)
                    {
                        problems.Add($"a stage prepared at {rate} Hz reported {stage.LatencySamples}, expected {want}");
                    }
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("21.3333 ms -> 1024/941/2048/4096 frames at 48/44.1/96/192 kHz, both by conversion and through a stage")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-4-LAT-005",
            "Four tracks at {0, 64, 1024, 997} frames land on the same sample after compensation (E-L01)",
            CaseKind.Model,
            "Four tracks, each a delay of its own latency followed by its own compensation, fed the same impulse.",
            "Sum the four outputs and look for the frames that carry energy.",
            "Exactly one frame carries energy, at the slowest track's latency, with an amplitude of 4.0.",
            ctx =>
            {
                var latencies = new[] { 0, 64, 1024, 997 };
                var plan = LatencyPlan.For(latencies);

                var problems = new List<string>();

                if (plan.TargetFrames != 1024)
                {
                    problems.Add($"target={plan.TargetFrames}, expected 1024");
                }

                var expectedCompensation = new[] { 1024, 960, 0, 27 };
                if (!plan.CompensationFrames.SequenceEqual(expectedCompensation))
                {
                    problems.Add(
                        "compensation=["
                        + string.Join(", ", plan.CompensationFrames)
                        + "], expected ["
                        + string.Join(", ", expectedCompensation)
                        + "]");
                }

                const int frames = 1200;
                var sum = new float[frames * 2];
                for (int i = 0; i < latencies.Length; i++)
                {
                    var output = RunTrack(latencies[i], plan.CompensationFor(i), frames);
                    for (int s = 0; s < sum.Length; s++)
                    {
                        sum[s] += output[s];
                    }
                }

                var hits = FramesCarryingEnergy(sum, frames);
                if (hits.Count != 1)
                {
                    problems.Add($"{hits.Count} frame(s) carry energy: {string.Join(", ", hits.Select(h => h.Frame))}");
                }
                else
                {
                    if (hits[0].Frame != 1024)
                    {
                        problems.Add($"the impulse landed on frame {hits[0].Frame}, expected 1024");
                    }

                    if (hits[0].Left != 4f)
                    {
                        problems.Add($"the summed peak is {hits[0].Left}, expected 4.0");
                    }
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass($"4 tracks aligned on frame 1024, summed peak 4.0; {plan.Describe()}")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-4-LAT-006",
            "Without compensation the same four tracks land on four different samples (E-L02 control)",
            CaseKind.Model,
            "The same four tracks and the same impulse, with every compensation forced to zero.",
            "Look for the frames that carry energy.",
            "Four frames carry energy, at 0, 64, 997 and 1024 — so the alignment case can tell the two apart.",
            ctx =>
            {
                var latencies = new[] { 0, 64, 1024, 997 };
                const int frames = 1200;

                var sum = new float[frames * 2];
                foreach (var latency in latencies)
                {
                    var output = RunTrack(latency, 0, frames);
                    for (int s = 0; s < sum.Length; s++)
                    {
                        sum[s] += output[s];
                    }
                }

                var hits = FramesCarryingEnergy(sum, frames);
                var landed = hits.Select(h => h.Frame).OrderBy(f => f).ToArray();
                var expected = latencies.OrderBy(l => l).ToArray();

                if (!landed.SequenceEqual(expected))
                {
                    return CaseVerdict.Fail(
                        "energy landed on [" + string.Join(", ", landed)
                        + "], expected [" + string.Join(", ", expected) + "]");
                }

                return CaseVerdict.Pass(
                    "uncompensated: energy on [" + string.Join(", ", landed)
                    + "] — the control differs from the compensated case, so LAT-005 has discriminating power");
            });

        yield return new TestCase(
            "V2-4-LAT-007",
            "A serial chain's total latency is the sum of its stages, and the engine agrees (E-L03)",
            CaseKind.Model,
            "A chain of three delay stages declaring 128, 256 and 64 frames.",
            "Read the chain's total, the engine's total, and the frame the impulse actually lands on.",
            "All three are 448: the total is the sum, and the audio proves it.",
            ctx =>
            {
                var chain = new PluginChain();
                chain.Append("a", new DelayModelStage(128));
                chain.Append("b", new DelayModelStage(256));
                chain.Append("c", new DelayModelStage(64));
                chain.SetTrackBuffer(0);

                var engine = new DspEngine();
                chain.ApplyTo(engine);

                var problems = new List<string>();

                if (chain.PluginLatencyFrames != 448)
                {
                    problems.Add($"the chain reported {chain.PluginLatencyFrames}, expected 448");
                }

                if (engine.TotalLatencyFrames != 448)
                {
                    problems.Add($"the engine reported {engine.TotalLatencyFrames}, expected 448");
                }

                if (!engine.AllLatencyKnown)
                {
                    problems.Add("a fully reporting chain was reported as not fully known");
                }

                const int frames = 1024;
                var block = Impulse(frames);
                engine.ProcessInto(block, frames);
                var hits = FramesCarryingEnergy(block, frames);

                if (hits.Count != 1 || hits[0].Frame != 448)
                {
                    problems.Add(
                        "the impulse landed on "
                        + (hits.Count == 1 ? hits[0].Frame.ToString() : $"{hits.Count} frame(s)")
                        + ", expected 448");
                }

                chain.Dispose();

                return problems.Count == 0
                    ? CaseVerdict.Pass("128 + 256 + 64 = 448 frames, reported by both the chain and the engine, and where the audio arrives")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-4-LAT-008",
            "Delays of 0, 1, exactly one block, one block plus one, and several blocks are all sample-exact (E-L04)",
            CaseKind.Model,
            "A delay stage fed eight blocks of 512 frames with the impulse in the first block.",
            "Find the frame the impulse lands on for each declared delay.",
            "Every delay lands exactly where it was declared, including across block boundaries.",
            ctx =>
            {
                var delays = new[] { 0, 1, BlockFrames, BlockFrames + 1, 2000 };
                var problems = new List<string>();
                var landed = new List<string>();

                foreach (var delay in delays)
                {
                    int peak = PeakAcrossBlocks(delay, blocks: 8, blockFrames: BlockFrames);
                    landed.Add($"{delay}->{peak}");

                    if (peak != delay)
                    {
                        problems.Add($"a declared delay of {delay} frames landed on frame {peak}");
                    }
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("declared -> landed: " + string.Join(", ", landed))
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-4-LAT-009",
            "A stage that faults mid-chain is isolated, the rest keeps running, and the plan is unaffected",
            CaseKind.Model,
            "A chain of delay, a stage that throws, and another delay; plus a two-track plan.",
            "Process a block, then re-plan and re-align two tracks.",
            "The fault is isolated and named, the remaining stages still delay by their own amounts, and "
            + "the two tracks still line up afterwards.",
            ctx =>
            {
                var chain = new PluginChain();
                chain.Append("first", new DelayModelStage(64));
                chain.Append("bad", new ThrowingStage());
                chain.Append("last", new DelayModelStage(256));
                chain.SetTrackBuffer(0);

                var engine = new DspEngine();
                chain.ApplyTo(engine);

                var problems = new List<string>();

                const int frames = 1024;
                var block = Impulse(frames);
                engine.ProcessInto(block, frames);

                if (engine.FaultCount != 1)
                {
                    problems.Add($"FaultCount={engine.FaultCount}, expected 1");
                }

                if (engine.LastFaultedStage != "Throwing")
                {
                    problems.Add($"LastFaultedStage={engine.LastFaultedStage ?? "<null>"}");
                }

                if (!new[] { "Disabled", "Ready", "Active", "Tail", "Standby" }.Contains(engine.State.ToString()))
                {
                    problems.Add($"State={engine.State} is not one of the five ratified states");
                }

                // The surviving stages must still be in the chain: the engine's total drops by
                // exactly the faulted stage's own contribution.
                if (engine.TotalLatencyFrames != 320)
                {
                    problems.Add($"after the fault the engine reported {engine.TotalLatencyFrames}, expected 320");
                }

                // And a two-track plan still aligns, because the fault did not touch the arithmetic.
                var plan = LatencyPlan.For(new[] { 64, 512 });
                int trackA = RunTrackPeak(64, plan.CompensationFor(0), 1024);
                int trackB = RunTrackPeak(512, plan.CompensationFor(1), 1024);

                if (trackA != trackB)
                {
                    problems.Add($"the two tracks landed on {trackA} and {trackB} after the fault");
                }

                chain.Dispose();

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"'Throwing' isolated (state {engine.State}); surviving stages total 320 frames; two tracks both land on frame {trackA}")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        // ================= Re-evaluation on every edit (§13.1.5) =================

        yield return new TestCase(
            "V2-4-LAT-010",
            "Every edit §13.1.5 names re-evaluates the latency and announces itself",
            CaseKind.Model,
            "A chain with two delay stages and a subscription to its change event.",
            "Insert, remove, reorder, bypass, correct, enable/disable, change the track buffer and change the format.",
            "Every edit bumps the revision and reports its own reason, and the latency is re-read each time.",
            ctx =>
            {
                var chain = new PluginChain();
                var observed = new List<(PluginChainChange Reason, long Revision)>();
                chain.Changed += (reason, revision) => observed.Add((reason, revision));

                var problems = new List<string>();

                var a = new BypassableDelayStage(64);
                var b = new BypassableDelayStage(256);

                chain.Append("a", a);
                chain.Append("b", b);
                chain.SetTrackBuffer(0);

                if (chain.PluginLatencyFrames != 320)
                {
                    problems.Add($"after two inserts the chain read {chain.PluginLatencyFrames}, expected 320");
                }

                // A stage that comes and goes: insert and remove are both triggers in their own
                // right, and a removal must take the stage's latency with it.
                chain.Append("transient", new DelayModelStage(32));
                if (chain.PluginLatencyFrames != 352)
                {
                    problems.Add($"after inserting a 32-frame stage the chain read {chain.PluginLatencyFrames}, expected 352");
                }

                chain.Remove("transient");
                if (chain.PluginLatencyFrames != 320)
                {
                    problems.Add($"after removing it the chain read {chain.PluginLatencyFrames}, expected 320");
                }

                chain.Move(0, 1);
                if (chain.PluginLatencyFrames != 320)
                {
                    problems.Add("a reorder changed the total, which it must not: a sum has no order");
                }

                chain.SetBypass("a", true);
                if (chain.PluginLatencyFrames != 256)
                {
                    problems.Add($"bypassing a 64-frame stage left the total at {chain.PluginLatencyFrames}, expected 256");
                }

                // The plugin's own report survives the toggle: the instance is still there.
                if (a.LatencySamples != 64 || a.LatencySource != LatencySource.Reported)
                {
                    problems.Add("bypassing lost the plugin's own latency report");
                }

                chain.SetBypass("a", false);
                if (chain.PluginLatencyFrames != 320)
                {
                    problems.Add($"un-bypassing restored {chain.PluginLatencyFrames}, expected 320");
                }

                chain.SetLatencyOverrideMs("b", 10.0);
                int overridden = LatencyConverter.MillisecondsToFrames(10.0, SampleRate);
                if (chain.PluginLatencyFrames != 64 + overridden)
                {
                    problems.Add($"a 10 ms correction left the total at {chain.PluginLatencyFrames}, expected {64 + overridden}");
                }

                chain.SetLatencyOverrideMs("b", null);
                chain.SetTrackBuffer(128);
                chain.SetFormat(DspFormat.Create(44100, 2, BlockFrames));

                // Enable and disable happen in the manager, which owns instances, so the chain is
                // told rather than asked. It still has to be the thing that notices.
                chain.NoteEnabledChanged();

                var reasons = observed.Select(o => o.Reason).ToList();
                var missing = RatifiedTriggers.Where(t => !reasons.Contains(Enum.Parse<PluginChainChange>(t))).ToList();
                if (missing.Count > 0)
                {
                    problems.Add("no event was raised for: " + string.Join(", ", missing));
                }

                var revisions = observed.Select(o => o.Revision).ToList();
                for (int i = 1; i < revisions.Count; i++)
                {
                    if (revisions[i] <= revisions[i - 1])
                    {
                        problems.Add($"revision did not increase at event {i}");
                        break;
                    }
                }

                if (chain.Revision != observed.Count)
                {
                    problems.Add($"Revision={chain.Revision} but {observed.Count} event(s) were raised");
                }

                // A format change must be answered by asking again, not by rescaling a frame count.
                if (chain.Format.SampleRate != 44100)
                {
                    problems.Add($"the chain is still on {chain.Format.SampleRate} Hz");
                }

                chain.Dispose();

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"{observed.Count} edits, {reasons.Distinct().Count()} distinct reason(s), revision 0 -> {chain.Revision}; "
                        + "bypass re-planned the total and kept the plugin's own report")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-4-LAT-011",
            "Inserting, removing and reordering move the total exactly, and the engine follows the chain",
            CaseKind.Model,
            "A chain with three delay stages of 64, 256 and 32 frames.",
            "Insert, remove and reorder, reading the chain's total and the engine's after each.",
            "The two totals always agree, and each edit changes them by exactly the stage involved.",
            ctx =>
            {
                var chain = new PluginChain();
                var engine = new DspEngine();

                var problems = new List<string>();

                chain.Append("a", new DelayModelStage(64));
                chain.Append("b", new DelayModelStage(256));
                chain.ApplyTo(engine);

                var check = (string step, int expected) =>
                {
                    if (chain.PluginLatencyFrames != expected)
                    {
                        problems.Add($"{step}: chain={chain.PluginLatencyFrames}, expected {expected}");
                    }

                    if (engine.TotalLatencyFrames != expected)
                    {
                        problems.Add($"{step}: engine={engine.TotalLatencyFrames}, expected {expected}");
                    }
                };

                check("after two appends", 320);

                chain.Insert(0, "c", new DelayModelStage(32));
                chain.RefreshEngine(engine);
                check("after inserting 32 at the head", 352);

                if (chain.IndexOf("c") != 0)
                {
                    problems.Add($"the inserted slot sits at {chain.IndexOf("c")}, expected 0");
                }

                chain.Move("c", 2);
                chain.RefreshEngine(engine);
                check("after moving it to the tail", 352);

                if (chain.IndexOf("c") != 2 || chain.IndexOf("a") != 0)
                {
                    problems.Add($"after the move the order is c={chain.IndexOf("c")}, a={chain.IndexOf("a")}");
                }

                chain.Remove("a");
                chain.RefreshEngine(engine);
                check("after removing the 64-frame stage", 288);

                if (chain.Count != 2)
                {
                    problems.Add($"the chain holds {chain.Count} slot(s), expected 2");
                }

                chain.Dispose();

                return problems.Count == 0
                    ? CaseVerdict.Pass("320 -> 352 -> 352 -> 288 frames, chain and engine agreeing at every step")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-4-LAT-012",
            "Re-planning after a chain edit re-aligns the tracks",
            CaseKind.Model,
            "Two tracks: one with a 256-frame chain, one with a 64-frame chain. The second is then edited.",
            "Align, verify, add 512 frames of latency to the shorter track, re-plan, verify again.",
            "Both tracks land on the same sample before and after the edit.",
            ctx =>
            {
                var problems = new List<string>();

                var planBefore = LatencyPlan.For(new[] { 256, 64 });
                int beforeA = RunTrackPeak(256, planBefore.CompensationFor(0), 1024);
                int beforeB = RunTrackPeak(64, planBefore.CompensationFor(1), 1024);

                if (beforeA != beforeB)
                {
                    problems.Add($"before the edit the tracks landed on {beforeA} and {beforeB}");
                }

                // The edit: the second track gains a plugin.
                var chain = new PluginChain();
                chain.Append("a", new DelayModelStage(64));
                chain.Append("b", new DelayModelStage(512));
                chain.SetTrackBuffer(0);

                var planAfter = LatencyPlan.For(new[] { 256, chain.PluginLatencyFrames });
                int afterA = RunTrackPeak(256, planAfter.CompensationFor(0), 1024);
                int afterB = RunTrackPeak(chain.PluginLatencyFrames, planAfter.CompensationFor(1), 1024);

                if (afterA != afterB)
                {
                    problems.Add($"after the edit the tracks landed on {afterA} and {afterB}");
                }

                if (planAfter.TargetFrames != 576)
                {
                    problems.Add($"the new target is {planAfter.TargetFrames}, expected 576");
                }

                chain.Dispose();

                return problems.Count == 0
                    ? CaseVerdict.Pass($"both tracks landed on frame {beforeA}, then both on frame {afterA} after the edit (target 576)")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-4-LAT-013",
            "A track whose latency is unknown is compensated best-effort and reported as limited (§13.1.9)",
            CaseKind.Model,
            "A chain with one reporting stage and one stage that cannot report its latency.",
            "Read the chain's flag, the engine's flag, the budget and the plan.",
            "Both flags are false and the plan says best-effort; a manual correction makes them true.",
            ctx =>
            {
                var chain = new PluginChain();
                chain.Append("known", new FixedLatencyStage(64, known: true));
                chain.Append("unknown", new FixedLatencyStage(0, known: false));
                chain.SetTrackBuffer(0);

                var engine = new DspEngine();
                chain.ApplyTo(engine);

                var problems = new List<string>();

                if (chain.AllPluginLatencyKnown)
                {
                    problems.Add("the chain claimed every plugin latency was known");
                }

                if (engine.AllLatencyKnown)
                {
                    problems.Add("the engine claimed every latency was known");
                }

                var budget = chain.BuildBudget();
                if (budget.IsKnown(LatencyClass.PluginProcessing))
                {
                    problems.Add("the budget accepted an unreported plugin latency");
                }

                if (!budget.CompensationIsLimited)
                {
                    problems.Add("compensation was claimed as complete while a plugin latency was unknown");
                }

                var plan = LatencyPlan.For(
                    new[] { chain.PluginLatencyFrames, 512 },
                    new[] { chain.AllPluginLatencyKnown, true });
                if (plan.AllTracksKnown)
                {
                    problems.Add("the plan did not record that a track's latency was unknown");
                }

                // The correction is what turns "limited" into "known", and it must be the user's
                // assertion that does it — nothing may quietly supply a zero instead.
                chain.SetLatencyOverrideMs("unknown", 3.0);
                if (!chain.AllPluginLatencyKnown || !chain.BuildBudget().RelativeAlignmentIsKnown)
                {
                    problems.Add("a manual correction did not restore a known alignment");
                }

                chain.Dispose();

                return problems.Count == 0
                    ? CaseVerdict.Pass("unknown -> limited; corrected -> known; the plan records best-effort while it lasts")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        // ================= The compensator itself =================

        yield return new TestCase(
            "V2-4-LAT-014",
            "The compensator contributes no latency of its own, so re-planning cannot chase itself (§13.1.7)",
            CaseKind.Model,
            "A chain of a 256-frame stage followed by a compensator, planned twice from the same latencies.",
            "Read the engine's total, apply the plan again, and read it once more.",
            "The total stays 256 frames: the compensation is a derived quantity, not a chain contribution.",
            ctx =>
            {
                var chain = new PluginChain();
                chain.Append("a", new DelayModelStage(256));
                chain.SetTrackBuffer(0);

                var engine = new DspEngine();
                var compensator = new LatencyCompensator();
                var plan = LatencyPlan.For(new[] { chain.PluginLatencyFrames, 0 });

                var stages = chain.BuildStages().Append<IDspStage>(compensator).ToArray();
                engine.Borrow(stages, Stereo());

                var problems = new List<string>();

                if (engine.TotalLatencyFrames != 256)
                {
                    problems.Add($"the engine totalled {engine.TotalLatencyFrames} with the compensator attached, expected 256");
                }

                if (compensator.LatencySamples != 0)
                {
                    problems.Add($"the compensator reported {compensator.LatencySamples} frames of its own");
                }

                // Applying the plan is idempotent: the second pass computes the same figure, which it
                // could not if the compensator had inflated the chain's total.
                for (int pass = 0; pass < 2; pass++)
                {
                    int target = Math.Max(chain.PluginLatencyFrames, 256);
                    compensator.SetCompensationFrames(target - chain.PluginLatencyFrames);
                    engine.RefreshChain();

                    if (!compensator.IsReady)
                    {
                        problems.Add($"the compensator was not ready after refresh on pass {pass}");
                    }

                    if (engine.TotalLatencyFrames != 256)
                    {
                        problems.Add($"after pass {pass} the engine totalled {engine.TotalLatencyFrames}, expected 256");
                    }
                }

                if (compensator.CompensationFrames != 0)
                {
                    problems.Add($"the plan asked for {compensator.CompensationFrames} frames of compensation, expected 0");
                }

                // The system figure, which is the other half of §13.1.7.
                var system = chain.BuildSystemBudget(masterBusFrames: 256, outputDeviceFrames: 480);
                if (system.TotalFrames != 256 + 256 + 480)
                {
                    problems.Add($"the system total is {system.TotalFrames}, expected 992");
                }

                if (!system.IsFullyKnown)
                {
                    problems.Add("a fully accounted system budget was reported as incomplete");
                }

                chain.Dispose();

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"chain 256 frames; system {system.TotalFrames} frames ({system.TotalMilliseconds(SampleRate):F3} ms); "
                        + "two planning passes changed nothing")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-4-LAT-015",
            "A zero-delay compensation allocates nothing and is bit-transparent (§13.1.10)",
            CaseKind.Model,
            "A compensator with no delay and one with 1024 frames of delay.",
            "Prepare both, read their buffer counts, and compare the zero-delay output with the input.",
            "The no-op plan holds no buffer at all; the 1024-frame plan holds one and delays by exactly 1024.",
            ctx =>
            {
                var problems = new List<string>();

                var noop = new LatencyCompensator(0);
                noop.Prepare(Stereo());
                if (noop.BufferCount != 0)
                {
                    problems.Add($"a zero-delay compensator holds {noop.BufferCount} buffer(s)");
                }

                if (noop.IsDelaying)
                {
                    problems.Add("a zero-delay compensator claimed to be delaying");
                }

                var input = Impulse(512);
                var copy = (float[])input.Clone();
                noop.Process(input, 0, 512);
                if (!input.SequenceEqual(copy))
                {
                    problems.Add("a zero-delay compensator altered the block");
                }

                var delaying = new LatencyCompensator(1024);
                delaying.Prepare(Stereo());
                if (delaying.BufferCount != 1)
                {
                    problems.Add($"a 1024-frame compensator holds {delaying.BufferCount} buffer(s), expected 1");
                }

                if (!delaying.IsDelaying)
                {
                    problems.Add("a 1024-frame compensator is not delaying");
                }

                // A plan with nothing to do must not build a delay line for every track.
                var flat = LatencyPlan.For(new[] { 256, 256, 256 });
                if (!flat.IsNoOp || flat.MaxCompensationFrames != 0)
                {
                    problems.Add($"an already-aligned plan asked for {flat.MaxCompensationFrames} frames");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("zero delay: 0 buffers, bit-exact; 1024 frames: 1 buffer; an aligned plan is a no-op")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-4-LAT-016",
            "The compensator's audio path allocates nothing over sixty seconds",
            CaseKind.Model,
            "A prepared 997-frame compensator with a stereo format.",
            "Process 60 s of 512-frame blocks and compare the managed heap before and after.",
            "The managed heap grows by less than 100 KiB, and every block was really delayed.",
            ctx =>
            {
                const int delay = 997;
                var compensator = new LatencyCompensator(delay);
                compensator.Prepare(Stereo());

                var block = new float[BlockFrames * 2];
                int blocks = 60 * SampleRate / BlockFrames;

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                long before = GC.GetTotalMemory(true);

                for (int i = 0; i < blocks; i++)
                {
                    // Refill in place: the stage rotates the block through its ring.
                    Array.Fill(block, 0.25f);
                    compensator.Process(block, 0, BlockFrames);
                }

                long after = GC.GetTotalMemory(true);
                long delta = after - before;
                long ceiling = 100 * 1024;

                // A delay of exactly the declared length, checked on a fresh block so the ring's
                // state from the loop above cannot make a wrong answer look right.
                compensator.Reset();
                var probe = Impulse(4096);
                for (int i = 0; i < 4096; i += BlockFrames)
                {
                    compensator.Process(probe, i * 2, BlockFrames);
                }

                int peak = PeakFrame(probe, 4096, 2);
                if (peak != delay)
                {
                    return CaseVerdict.Fail($"the impulse landed on frame {peak}, expected {delay}");
                }

                return delta < ceiling
                    ? CaseVerdict.Pass($"{blocks} blocks / 60 s, heap delta {delta} B (< {ceiling} B); impulse still exact at {delay}")
                    : CaseVerdict.Fail($"{blocks} blocks / 60 s, heap delta {delta} B (>= {ceiling} B)");
            });

        yield return new TestCase(
            "V2-4-LAT-017",
            "The engine borrows the chain's stages, so editing a chain does not dispose the plugins",
            CaseKind.Model,
            "Two counting stages and one engine.",
            "Attach with Configure twice, then with Borrow twice, then unload.",
            "Configure disposes the set it replaced; Borrow never disposes anything; the caller keeps ownership.",
            ctx =>
            {
                var problems = new List<string>();

                var first = new CountingDisposeStage();
                var second = new CountingDisposeStage();
                var engine = new DspEngine();

                engine.Configure(new IDspStage[] { first }, Stereo());
                engine.Configure(new IDspStage[] { second }, Stereo());

                if (first.DisposeCount != 1)
                {
                    problems.Add($"Configure left the replaced stage with {first.DisposeCount} dispose(s), expected 1");
                }

                var third = new CountingDisposeStage();
                var fourth = new CountingDisposeStage();
                var borrowing = new DspEngine();

                borrowing.Borrow(new IDspStage[] { third }, Stereo());
                borrowing.Borrow(new IDspStage[] { fourth }, Stereo());
                borrowing.Unload();

                if (third.DisposeCount != 0)
                {
                    problems.Add($"Borrow disposed the stage it replaced ({third.DisposeCount} time(s))");
                }

                if (fourth.DisposeCount != 0)
                {
                    problems.Add($"Unload disposed a borrowed stage ({fourth.DisposeCount} time(s))");
                }

                // The chain is the owner, and says so by disposing on the way out.
                var chain = new PluginChain();
                var owned = new CountingDisposeStage();
                chain.Append("owned", owned);
                chain.Dispose();

                if (owned.DisposeCount != 1)
                {
                    problems.Add($"the chain disposed its own stage {owned.DisposeCount} time(s), expected 1");
                }

                // And a chain that is applied to an engine twice does not lose its stages.
                var applied = new PluginChain();
                var survivor = new CountingDisposeStage();
                applied.Append("survivor", survivor);
                var host = new DspEngine();
                applied.ApplyTo(host);
                applied.ApplyTo(host);

                if (survivor.DisposeCount != 0)
                {
                    problems.Add($"re-applying the chain disposed its stage ({survivor.DisposeCount} time(s))");
                }

                applied.Dispose();

                return problems.Count == 0
                    ? CaseVerdict.Pass("Configure owns and disposes; Borrow never does; the chain disposes its own stages once")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });
    }

    // ---------------------------------------------------------------------
    // helpers
    // ---------------------------------------------------------------------

    /// <summary>
    /// Runs one track: a delay of its own latency followed by its compensation, fed an impulse on
    /// the left channel at frame zero. Returns the track's output.
    /// </summary>
    /// <remarks>
    /// The delay models a plugin that both delays and reports that delay, which is the only shape in
    /// which "the compensation is correct" is a statement about audio rather than about arithmetic.
    /// </remarks>
    private static float[] RunTrack(int ownLatency, int compensation, int frames)
    {
        var engine = new DspEngine();
        engine.Borrow(
            new IDspStage[] { new DelayModelStage(ownLatency), new LatencyCompensator(compensation) },
            Stereo());

        var block = Impulse(frames);
        engine.ProcessInto(block, frames);
        return block;
    }

    /// <summary>Runs one track and returns the frame its impulse lands on.</summary>
    private static int RunTrackPeak(int ownLatency, int compensation, int frames) =>
        PeakFrame(RunTrack(ownLatency, compensation, frames), frames, 2);

    /// <summary>Feeds several blocks, carrying the delay line's state across them, and finds the peak.</summary>
    private static int PeakAcrossBlocks(int delay, int blocks, int blockFrames)
    {
        var format = DspFormat.Create(SampleRate, 2, blockFrames);
        var engine = new DspEngine();
        engine.Borrow(new IDspStage[] { new DelayModelStage(delay) }, format);

        int totalFrames = blocks * blockFrames;
        var output = new float[totalFrames * 2];
        var block = new float[blockFrames * 2];

        for (int b = 0; b < blocks; b++)
        {
            Array.Clear(block, 0, block.Length);
            if (b == 0)
            {
                block[0] = 1f;
            }

            engine.ProcessInto(block, blockFrames);
            Array.Copy(block, 0, output, b * blockFrames * 2, block.Length);
        }

        return PeakFrame(output, totalFrames, 2);
    }

    /// <summary>An impulse on the left channel at frame zero, in an otherwise silent stereo block.</summary>
    private static float[] Impulse(int frames)
    {
        var block = new float[frames * 2];
        block[0] = 1f;
        return block;
    }

    /// <summary>The frame with the largest left-channel magnitude, or -1 when the block is silent.</summary>
    private static int PeakFrame(float[] buffer, int frames, int channels)
    {
        int peakFrame = -1;
        float peak = 0f;
        for (int frame = 0; frame < frames; frame++)
        {
            float magnitude = Math.Abs(buffer[frame * channels]);
            if (magnitude > peak)
            {
                peak = magnitude;
                peakFrame = frame;
            }
        }

        return peakFrame;
    }

    /// <summary>Every frame that carries energy, with both channels' values.</summary>
    private static List<(int Frame, float Left, float Right)> FramesCarryingEnergy(float[] buffer, int frames)
    {
        const float floor = 1e-6f;
        var hits = new List<(int, float, float)>();
        for (int frame = 0; frame < frames; frame++)
        {
            float left = buffer[frame * 2];
            float right = buffer[(frame * 2) + 1];
            if (Math.Abs(left) > floor || Math.Abs(right) > floor)
            {
                hits.Add((frame, left, right));
            }
        }

        return hits;
    }

    // ---------------------------------------------------------------------
    // test doubles
    // ---------------------------------------------------------------------

    /// <summary>
    /// A stage that delays by a declared number of frames and reports that same number, which is the
    /// shape of a plugin whose latency report is honest.
    /// </summary>
    private class DelayModelStage : DspStage
    {
        private readonly int _delay;
        private float[] _ring = Array.Empty<float>();
        private int _ringFrames;
        private int _writeFrame;

        public DelayModelStage(int delayFrames) => _delay = Math.Max(0, delayFrames);

        public override string Name => $"Delay({_delay})";

        protected override int ReportedLatencySamples => _delay;

        public override int BufferCount => _ring.Length > 0 ? 1 : 0;

        public override void Prepare(DspFormat format)
        {
            base.Prepare(format);
            _ringFrames = _delay;
            _ring = _delay > 0 ? new float[_delay * format.Channels] : Array.Empty<float>();
            _writeFrame = 0;
        }

        public override void Process(float[] buffer, int offset, int frames)
        {
            if (_delay <= 0 || frames <= 0)
            {
                return;
            }

            int channels = Format.Channels;
            int ringSamples = _ringFrames * channels;
            int position = _writeFrame * channels;
            int end = offset + (frames * channels);

            for (int i = offset; i < end; i += channels)
            {
                for (int channel = 0; channel < channels; channel++)
                {
                    float incoming = buffer[i + channel];
                    buffer[i + channel] = _ring[position + channel];
                    _ring[position + channel] = incoming;
                }

                position += channels;
                if (position >= ringSamples)
                {
                    position = 0;
                }
            }

            _writeFrame = position / channels;
        }

        public override void Release()
        {
            _ring = Array.Empty<float>();
            _ringFrames = 0;
            _writeFrame = 0;
        }

        public override void Reset()
        {
            if (_ring.Length > 0)
            {
                Array.Clear(_ring, 0, _ring.Length);
            }

            _writeFrame = 0;
        }
    }

    /// <summary>A delay stage the host can bypass, so bypass's effect on latency is observable.</summary>
    private sealed class BypassableDelayStage : DelayModelStage, IBypassableStage
    {
        private bool _bypassed;

        public BypassableDelayStage(int delayFrames)
            : base(delayFrames)
        {
        }

        public bool Bypassed => _bypassed;

        public override bool Enabled => !_bypassed;

        public void SetBypass(bool bypass) => _bypassed = bypass;
    }

    /// <summary>Declares a fixed latency, and reports whether it claims to know it.</summary>
    private sealed class FixedLatencyStage : DspStage
    {
        private readonly int _frames;
        private readonly bool _known;

        public FixedLatencyStage(int frames, bool known)
        {
            _frames = frames;
            _known = known;
        }

        public override string Name => "FixedLatency";

        protected override int ReportedLatencySamples => _frames;

        protected override bool ReportedLatencyIsKnown => _known;

        public override void Process(float[] buffer, int offset, int frames)
        {
        }
    }

    /// <summary>Throws on every call, so the engine's fault isolation can be exercised mid-chain.</summary>
    private sealed class ThrowingStage : DspStage
    {
        public override string Name => "Throwing";

        public override void Process(float[] buffer, int offset, int frames) =>
            throw new InvalidOperationException("stage exploded (deliberate)");
    }

    /// <summary>Counts how many times it was disposed, so stage ownership can be checked.</summary>
    private sealed class CountingDisposeStage : DspStage
    {
        public override string Name => "CountingDispose";

        public int DisposeCount { get; private set; }

        public override void Process(float[] buffer, int offset, int frames)
        {
        }

        public override void Dispose() => DisposeCount++;
    }
}
