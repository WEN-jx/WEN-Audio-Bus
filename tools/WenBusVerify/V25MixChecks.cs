using System.Diagnostics;
using System.Text.Json;
using WenAudioBus.Core.Audio;
using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Dsp.Stages;
using WenAudioBus.Core.Settings;
using WenAudioBus.ViewModels;

namespace WenBusVerify;

/// <summary>
/// V2-5 — the tracks, the sum and the master bus, checked against §F-D and §F-M.
/// </summary>
/// <remarks>
/// <para>
/// <b>The one case that matters most is the ordering.</b> §F-D-03 requires the master chain to run
/// <i>after</i> the sum. That is only observable with a non-linear master stage: for a linear one
/// <c>Σ f(xᵢ) = f(Σ xᵢ)</c> and the two orderings produce identical audio, so a case that merely
/// checks "something came out" cannot tell them apart. <c>MIX-004</c> therefore uses a squaring
/// stage and compares against the sum-then-master figure, and it also runs the same signal with the
/// master bypassed so that a master stage which silently did nothing cannot pass.
/// </para>
/// <para>
/// <b>Alignment is asserted twice, as in V2-4.</b> <c>MIX-002</c> checks that four tracks with
/// different latencies land on one frame after the plan is applied; <c>MIX-003</c> runs the same
/// four tracks with the compensation explicitly set to zero and checks that they land on four
/// different frames. The second case exists to prove the first has discriminating power — a
/// compensator that did nothing would pass MIX-003 and fail MIX-002, which is the correct outcome.
/// </para>
/// <para>
/// <b>Performance is measured, not asserted from a table.</b> The real-time factors below are
/// wall-clock measurements of the product's own code path with one synthetic 64-frame delay stage
/// per track. They are not a claim about a chain of real VST3 plugins: that figure is
/// <c>U-20</c> and remains NOT VERIFIED until it is measured with the real plugins on the real
/// device.
/// </para>
/// </remarks>
internal static class V25MixChecks
{
    private const int SampleRate = 48000;
    private const int BlockFrames = 512;

    /// <summary>A ceiling the acceptance figure is measured against (§A-5.7).</summary>
    private const double RequiredRealTimeFactor = 50.0;

    /// <summary>
    /// How many times a throughput figure is measured before the best run is taken.
    /// </summary>
    /// <remarks>
    /// Runs are repeated because the machine is shared: other processes keep cores busy for
    /// seconds at a time, so a single run measures the machine as much as the code. The figure
    /// reported is still the best run, because that is the closest the harness can get to the
    /// code's own cost; every run is written into the evidence so the spread stays visible.
    /// </remarks>
    private const int ThroughputRepeats = 7;

    private static DspFormat Stereo(int sampleRate = SampleRate, int maxBlockFrames = BlockFrames) =>
        DspFormat.Create(sampleRate, 2, maxBlockFrames);

    public static IEnumerable<TestCase> All()
    {
        // ================= Static: the shape of the topology =================

        yield return new TestCase(
            "V2-5-STA-001",
            "The master chain runs after the sum, and never once per track",
            CaseKind.Static,
            "Core/Dsp/MixGraph.cs exists.",
            "Read the per-block methods and check where the master engine is invoked.",
            "ProcessTrack accumulates into the bus and never calls the master; EndBlock calls the master.",
            ctx =>
            {
                var path = Path.Combine(ctx.ProductProjectDirectory, "Core", "Dsp", "MixGraph.cs");
                if (!File.Exists(path))
                {
                    return CaseVerdict.Fail("MixGraph.cs not found");
                }

                var text = File.ReadAllText(path);
                var begin = Region(text, "public void BeginBlock", "public bool ProcessTrack");
                var track = Region(text, "public bool ProcessTrack", "public void EndBlock");
                var end = Region(text, "public void EndBlock", "public void Reset");

                if (begin is null || track is null || end is null)
                {
                    return CaseVerdict.Fail("could not locate the three per-block members");
                }

                var problems = new List<string>();

                // V3-9: the track is accumulated into the bus it is routed to, which is the master
                // unless somebody routed it elsewhere. The invariant is unchanged — the master
                // engine is still nowhere near this method — only the name of the destination.
                if (!track.Contains("_buses.MixInto(track.OutputBus, _scratch, samples)", StringComparison.Ordinal))
                {
                    problems.Add("ProcessTrack does not accumulate the track into its output bus");
                }

                if (track.Contains("_masterEngine", StringComparison.Ordinal))
                {
                    problems.Add("ProcessTrack references the master engine");
                }

                if (begin.Contains("_masterEngine", StringComparison.Ordinal))
                {
                    problems.Add("BeginBlock references the master engine");
                }

                // The fold has to come first: a bus is a way station, and the master chain has to
                // see everything that was sent to one.
                if (!end.Contains("_buses.FoldIntoMaster(samples)", StringComparison.Ordinal))
                {
                    problems.Add("EndBlock does not fold the other buses into the master");
                }

                if (!end.Contains("_masterEngine.ProcessInto(bus, frames)", StringComparison.Ordinal))
                {
                    problems.Add("EndBlock does not run the master chain over the summed bus");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("the master is invoked only from EndBlock, over the summed bus")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-5-STA-002",
            "The mix allocates one scratch buffer for all tracks, not one per track",
            CaseKind.Static,
            "Core/Dsp/MixGraph.cs exists.",
            "Check the per-block methods for allocation.",
            "No per-block member allocates; the scratch is created once and reused.",
            ctx =>
            {
                var path = Path.Combine(ctx.ProductProjectDirectory, "Core", "Dsp", "MixGraph.cs");
                if (!File.Exists(path))
                {
                    return CaseVerdict.Fail("MixGraph.cs not found");
                }

                var text = File.ReadAllText(path);
                var regions = new (string Name, string? Body)[]
                {
                    ("BeginBlock", Region(text, "public void BeginBlock", "public bool ProcessTrack")),
                    ("ProcessTrack", Region(text, "public bool ProcessTrack", "public void EndBlock")),
                    ("EndBlock", Region(text, "public void EndBlock", "public void Reset")),
                };

                var problems = new List<string>();
                foreach (var (name, body) in regions)
                {
                    if (body is null)
                    {
                        problems.Add($"{name} not found");
                        continue;
                    }

                    if (body.Contains("new float[", StringComparison.Ordinal))
                    {
                        problems.Add($"{name} allocates");
                    }
                }

                // Two buffers declared, and they are the bus and the one scratch.
                int scratchDeclarations = CountOccurrences(text, "_scratch = new float[");
                if (scratchDeclarations != 2)
                {
                    problems.Add($"the scratch is created {scratchDeclarations} time(s), expected 2 "
                        + "(the constructor and the format change)");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("one scratch for every track; the per-block path allocates nothing")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-5-STA-003",
            "Only the audio path joins the mix graph; the frozen control surface never names it",
            CaseKind.Static,
            "Core/Dsp/MixGraph.cs and Core/Dsp/DspTrack.cs exist.",
            "Scan Core/Audio, Integration and Platform for the two type names, allowing the audio engine itself.",
            "The only file in those directories that references MixGraph or DspTrack is "
                + "Core/Audio/AudioEngine.cs, which is the audio path that runs the mix; every other "
                + "control-plane and platform file is free of them.",
            ctx =>
            {
                var problems = new List<string>();
                int scanned = 0;
                int engineReferences = 0;

                var engine = Path.Combine(
                    ctx.ProductProjectDirectory,
                    "Core".Replace('/', Path.DirectorySeparatorChar),
                    "Audio",
                    "AudioEngine.cs");

                foreach (var directory in new[] { "Core/Audio", "Integration", "Platform" })
                {
                    var root = Path.Combine(
                        ctx.ProductProjectDirectory,
                        directory.Replace('/', Path.DirectorySeparatorChar));

                    if (!Directory.Exists(root))
                    {
                        problems.Add($"{directory} not found");
                        continue;
                    }

                    foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
                    {
                        scanned++;
                        var text = File.ReadAllText(file);
                        bool names = text.Contains("MixGraph", StringComparison.Ordinal)
                            || text.Contains("DspTrack", StringComparison.Ordinal);

                        if (names && string.Equals(file, engine, StringComparison.OrdinalIgnoreCase))
                        {
                            engineReferences++;
                            continue;
                        }

                        if (names)
                        {
                            problems.Add($"{Path.GetFileName(file)} references the mix graph");
                        }
                    }
                }

                if (engineReferences == 0)
                {
                    problems.Add("the audio engine no longer runs the mix graph");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass($"{scanned} file(s) scanned; only AudioEngine.cs references the mix")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        yield return new TestCase(
            "V2-5-STA-004",
            "Track mute is a summing operation, not a session-volume write (§F-D-05)",
            CaseKind.Static,
            "Core/Dsp contains the mix and the tracks.",
            "Scan Core/Dsp for any Windows session-volume API.",
            "No Core/Dsp file references a session-volume interface.",
            ctx =>
            {
                var root = Path.Combine(ctx.ProductProjectDirectory, "Core", "Dsp");
                if (!Directory.Exists(root))
                {
                    return CaseVerdict.Fail("Core/Dsp not found");
                }

                var forbidden = new[]
                {
                    "ISimpleAudioVolume",
                    "IAudioSessionControl",
                    "IAudioEndpointVolume",
                    "SetMasterVolume",
                };

                var problems = new List<string>();
                int scanned = 0;

                foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
                {
                    scanned++;
                    var text = File.ReadAllText(file);
                    foreach (var token in forbidden)
                    {
                        if (text.Contains(token, StringComparison.Ordinal))
                        {
                            problems.Add($"{Path.GetFileName(file)} references {token}");
                        }
                    }
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass($"{scanned} file(s) scanned; mute is decided inside the mix only")
                    : CaseVerdict.Fail(string.Join("; ", problems));
            });

        // ================= Model: summing =================

        yield return new TestCase(
            "V2-5-MIX-001",
            "F-M01 — the sum is the arithmetic sum, to within 1e-6",
            CaseKind.Model,
            "Five tracks with empty chains, so the track path is bit-transparent.",
            "Feed every track a different ramp, sum, compare with the expected sum computed in double.",
            "The largest deviation from the exact sum is below 1e-6.",
            ctx =>
            {
                const int frames = 256;
                const int trackCount = 5;

                using var mix = new MixGraph(Stereo(SampleRate, frames));
                for (int t = 0; t < trackCount; t++)
                {
                    mix.AddTrack($"t{t}");
                }

                mix.Replan();

                var inputs = new float[trackCount][];
                for (int t = 0; t < trackCount; t++)
                {
                    var buffer = new float[frames * 2];
                    for (int frame = 0; frame < frames; frame++)
                    {
                        // Distinct, non-commensurate shapes: a wrong index or a wrong stride shows up.
                        float value = (float)(Math.Sin((frame + 1) * (t + 1) * 0.017) * 0.1);
                        buffer[frame * 2] = value;
                        buffer[(frame * 2) + 1] = -value * 0.5f;
                    }

                    inputs[t] = buffer;
                }

                mix.BeginBlock(frames);
                for (int t = 0; t < trackCount; t++)
                {
                    mix.ProcessTrack(t, inputs[t], frames);
                }

                mix.EndBlock(frames);

                double worst = 0.0;
                for (int i = 0; i < frames * 2; i++)
                {
                    double expected = 0.0;
                    for (int t = 0; t < trackCount; t++)
                    {
                        expected += inputs[t][i];
                    }

                    double deviation = Math.Abs(mix.Bus[i] - expected);
                    if (deviation > worst)
                    {
                        worst = deviation;
                    }
                }

                return worst < 1e-6
                    ? CaseVerdict.Pass($"largest deviation {worst:E3} over {frames} frame(s)")
                    : CaseVerdict.Fail($"largest deviation {worst:E3}, above the 1e-6 bound");
            });

        yield return new TestCase(
            "V2-5-MIX-002",
            "F-M02 / E-L01 — four tracks with different latencies land on one frame after the plan",
            CaseKind.Model,
            "Tracks carrying 0, 64, 1024 and 997 frames of their own latency.",
            "Re-plan, feed each track an impulse, and read the summed bus.",
            "Every impulse lands on frame 1024 and the summed amplitude is 4.0.",
            ctx =>
            {
                const int frames = 2048;
                var latencies = new[] { 0, 64, 1024, 997 };

                using var mix = new MixGraph(Stereo(SampleRate, frames));
                for (int t = 0; t < latencies.Length; t++)
                {
                    var track = mix.AddTrack($"t{t}");
                    track.Chain.Append("d", new DelayModelStage(latencies[t]));
                }

                mix.Replan();

                var compensations = mix.Tracks.Select(t => t.CompensationFrames).ToArray();

                mix.BeginBlock(frames);
                for (int t = 0; t < latencies.Length; t++)
                {
                    mix.ProcessTrack(t, Impulse(frames), frames);
                }

                mix.EndBlock(frames);

                int peakFrame = PeakFrame(mix.Bus, frames, 2);
                float amplitude = peakFrame >= 0 ? mix.Bus[peakFrame * 2] : 0f;
                var hits = FramesCarryingEnergy(mix.Bus, frames);

                var evidence = JsonSerializer.Serialize(new
                {
                    own = latencies,
                    compensation = compensations,
                    target = mix.AlignmentTargetFrames,
                    peakFrame,
                    amplitude,
                    energyFrames = hits.Select(h => h.Frame).ToArray(),
                });

                ctx.WriteEvidence("V2-5-el01-four-tracks.json", evidence);

                var problems = new List<string>();
                if (peakFrame != 1024)
                {
                    problems.Add($"the peak is on frame {peakFrame}, expected 1024");
                }

                if (Math.Abs(amplitude - 4.0f) > 1e-5f)
                {
                    problems.Add($"the summed amplitude is {amplitude:0.######}, expected 4.0");
                }

                if (hits.Count != 1)
                {
                    problems.Add($"energy appears on {hits.Count} frame(s), expected exactly 1");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"own {string.Join(",", latencies)} -> compensation "
                        + $"{string.Join(",", compensations)}, frame 1024, amplitude 4.0",
                        evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            });

        yield return new TestCase(
            "V2-5-MIX-003",
            "E-L02 — the same four tracks without the plan land on four different frames",
            CaseKind.Model,
            "The same tracks as MIX-002, with the compensation explicitly set to zero.",
            "Feed each track an impulse and read the summed bus.",
            "Four distinct energy frames at 0, 64, 997 and 1024, each with amplitude 1.0.",
            ctx =>
            {
                const int frames = 2048;
                var latencies = new[] { 0, 64, 1024, 997 };

                using var mix = new MixGraph(Stereo(SampleRate, frames));
                for (int t = 0; t < latencies.Length; t++)
                {
                    var track = mix.AddTrack($"t{t}");
                    track.Chain.Append("d", new DelayModelStage(latencies[t]));
                }

                // The plan is deliberately undone: this is the control case, and it is what proves
                // MIX-002 could have failed.
                foreach (var track in mix.Tracks)
                {
                    track.SetCompensation(0);
                }

                mix.BeginBlock(frames);
                for (int t = 0; t < latencies.Length; t++)
                {
                    mix.ProcessTrack(t, Impulse(frames), frames);
                }

                mix.EndBlock(frames);

                var hits = FramesCarryingEnergy(mix.Bus, frames);
                var expected = new[] { 0, 64, 997, 1024 };
                var actual = hits.Select(h => h.Frame).OrderBy(f => f).ToArray();

                var evidence = JsonSerializer.Serialize(new
                {
                    own = latencies,
                    energyFrames = actual,
                    amplitudes = hits.OrderBy(h => h.Frame).Select(h => h.Left).ToArray(),
                });

                ctx.WriteEvidence("V2-5-el02-no-compensation.json", evidence);

                var problems = new List<string>();
                if (!actual.SequenceEqual(expected))
                {
                    problems.Add($"energy frames are [{string.Join(",", actual)}], "
                        + $"expected [{string.Join(",", expected)}]");
                }

                foreach (var hit in hits)
                {
                    if (Math.Abs(hit.Left - 1f) > 1e-5f)
                    {
                        problems.Add($"frame {hit.Frame} carries {hit.Left:0.######}, expected 1.0");
                    }
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"energy frames [{string.Join(",", actual)}], one impulse each — "
                        + "so MIX-002 is not passing by accident",
                        evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            });

        yield return new TestCase(
            "V2-5-MIX-004",
            "F-M03 — a non-linear master proves the master runs after the sum",
            CaseKind.Model,
            "Two tracks carrying the constants 2.0 and 3.0, and a squaring master stage.",
            "Run the block, then run it again with the master bypassed.",
            "The bus is 25.0 with the master (2+3 squared), 5.0 without; per-track squaring would give 13.0.",
            ctx =>
            {
                const int frames = 64;

                using var mix = new MixGraph(Stereo(SampleRate, frames));
                var first = mix.AddTrack("a");
                var second = mix.AddTrack("b");
                mix.MasterChain.Append("square", new SquaringStage());
                mix.Replan();

                var two = Constant(frames, 2f);
                var three = Constant(frames, 3f);

                mix.BeginBlock(frames);
                mix.ProcessTrack(0, two, frames);
                mix.ProcessTrack(1, three, frames);
                mix.EndBlock(frames);

                float summed = mix.Bus[0];

                // The control: a master stage that did nothing would make this the same figure.
                mix.MasterBypassed = true;
                mix.BeginBlock(frames);
                mix.ProcessTrack(0, two, frames);
                mix.ProcessTrack(1, three, frames);
                mix.EndBlock(frames);

                float bypassed = mix.Bus[0];

                var evidence = JsonSerializer.Serialize(new
                {
                    tracks = new[] { 2f, 3f },
                    masterStage = "square",
                    sumThenMaster = summed,
                    expectedSumThenMaster = 25.0,
                    perTrackThenSum = 13.0,
                    masterBypassed = bypassed,
                    expectedBypassed = 5.0,
                });

                ctx.WriteEvidence("V2-5-fm03-ordering.json", evidence);

                var problems = new List<string>();
                if (Math.Abs(summed - 25f) > 1e-4f)
                {
                    problems.Add($"the bus is {summed:0.####} with the squaring master, expected 25 "
                        + "(per-track squaring would give 13)");
                }

                if (Math.Abs(bypassed - 5f) > 1e-4f)
                {
                    problems.Add($"the bus is {bypassed:0.####} with the master bypassed, expected 5");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"(2+3)^2 = {summed:0.####} with the master, {bypassed:0.####} bypassed — "
                        + "13 would mean the master ran per track")
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            });

        // ================= Model: the master's place in the latency budget =================

        yield return new TestCase(
            "V2-5-MIX-005",
            "The master's latency adds to the alignment target rather than competing with it",
            CaseKind.Model,
            "Tracks at 100 and 300 frames, a master stage at 50 frames.",
            "Read the target, the master figure and the total.",
            "Target 300, master 50, total 350 — a sum, not a maximum.",
            ctx =>
            {
                using var mix = new MixGraph(Stereo());
                var a = mix.AddTrack("a");
                a.Chain.Append("d", new DelayModelStage(100));
                var b = mix.AddTrack("b");
                b.Chain.Append("d", new DelayModelStage(300));
                mix.MasterChain.Append("m", new DelayModelStage(50));
                mix.Replan();

                var evidence = JsonSerializer.Serialize(new
                {
                    trackLatencies = mix.Tracks.Select(t => t.ChainLatencyFrames).ToArray(),
                    compensation = mix.Tracks.Select(t => t.CompensationFrames).ToArray(),
                    target = mix.AlignmentTargetFrames,
                    master = mix.MasterLatencyFrames,
                    total = mix.TotalLatencyFrames,
                });

                ctx.WriteEvidence("V2-5-master-latency.json", evidence);

                var problems = new List<string>();
                if (mix.AlignmentTargetFrames != 300)
                {
                    problems.Add($"the target is {mix.AlignmentTargetFrames}, expected 300");
                }

                if (mix.MasterLatencyFrames != 50)
                {
                    problems.Add($"the master is {mix.MasterLatencyFrames}, expected 50");
                }

                if (mix.TotalLatencyFrames != 350)
                {
                    problems.Add($"the total is {mix.TotalLatencyFrames}, expected 350 (300 + 50)");
                }

                if (mix.Tracks[0].CompensationFrames != 200 || mix.Tracks[1].CompensationFrames != 0)
                {
                    problems.Add("the compensation did not align to the target of 300");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass("target 300 + master 50 = 350; compensation 200/0")
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            });

        yield return new TestCase(
            "V2-5-MIX-006",
            "Adding a master plugin does not move any track's compensation",
            CaseKind.Model,
            "Two tracks already aligned, master chain empty.",
            "Record the compensation, add a 50-frame master stage, re-plan, compare.",
            "Every track keeps its figure; only the system total grows.",
            ctx =>
            {
                using var mix = new MixGraph(Stereo());
                var a = mix.AddTrack("a");
                a.Chain.Append("d", new DelayModelStage(100));
                var b = mix.AddTrack("b");
                b.Chain.Append("d", new DelayModelStage(300));
                mix.Replan();

                var before = mix.Tracks.Select(t => t.CompensationFrames).ToArray();
                int totalBefore = mix.TotalLatencyFrames;

                mix.MasterChain.Append("m", new DelayModelStage(50));
                mix.Replan();

                var after = mix.Tracks.Select(t => t.CompensationFrames).ToArray();
                int totalAfter = mix.TotalLatencyFrames;

                var evidence = JsonSerializer.Serialize(new
                {
                    before,
                    after,
                    totalBefore,
                    totalAfter,
                });

                ctx.WriteEvidence("V2-5-master-does-not-retime.json", evidence);

                var problems = new List<string>();
                if (!before.SequenceEqual(after))
                {
                    problems.Add($"the compensation moved from [{string.Join(",", before)}] "
                        + $"to [{string.Join(",", after)}]");
                }

                if (totalAfter - totalBefore != 50)
                {
                    problems.Add($"the total moved by {totalAfter - totalBefore}, expected 50");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"compensation [{string.Join(",", after)}] unchanged; "
                        + $"total {totalBefore} -> {totalAfter}")
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            });

        // ================= Model: mute and solo =================

        yield return new TestCase(
            "V2-5-MIX-007",
            "F-D-05 — mute and solo decide participation in the sum, and never retime the mix",
            CaseKind.Model,
            "Three tracks at 100, 300 and 0 frames, all carrying 1.0.",
            "Mute the middle track, then solo the first, then clear both.",
            "A muted track is not summed; the target stays 300 throughout; solo isolates one track.",
            ctx =>
            {
                const int frames = 64;

                using var mix = new MixGraph(Stereo(SampleRate, frames));
                var a = mix.AddTrack("a");
                a.Chain.Append("d", new DelayModelStage(100));
                var b = mix.AddTrack("b");
                b.Chain.Append("d", new DelayModelStage(300));
                var c = mix.AddTrack("c");
                mix.Replan();

                var ones = Constant(frames, 1f);
                int targetBefore = mix.AlignmentTargetFrames;

                // The tracks carry delays of up to 300 frames, and a delay line emits silence until
                // it is full. Priming it first is what makes the figures below amplitudes rather
                // than statements about how far into the line the first block reached.
                for (int prime = 0; prime < 8; prime++)
                {
                    mix.BeginBlock(frames);
                    for (int t = 0; t < 3; t++)
                    {
                        mix.ProcessTrack(t, ones, frames);
                    }

                    mix.EndBlock(frames);
                }

                // --- mute the slowest track, which is the alignment target ---
                b.IsMuted = true;
                mix.BeginBlock(frames);
                bool aIn = mix.ProcessTrack(0, ones, frames);
                bool bIn = mix.ProcessTrack(1, ones, frames);
                bool cIn = mix.ProcessTrack(2, ones, frames);
                mix.EndBlock(frames);
                float mutedSum = mix.Bus[0];
                int targetMuted = mix.AlignmentTargetFrames;

                // --- solo the first track ---
                b.IsMuted = false;
                a.IsSoloed = true;
                mix.BeginBlock(frames);
                bool aSolo = mix.ProcessTrack(0, ones, frames);
                bool bSolo = mix.ProcessTrack(1, ones, frames);
                bool cSolo = mix.ProcessTrack(2, ones, frames);
                mix.EndBlock(frames);
                float soloSum = mix.Bus[0];

                // --- clear everything ---
                a.IsSoloed = false;
                mix.BeginBlock(frames);
                mix.ProcessTrack(0, ones, frames);
                mix.ProcessTrack(1, ones, frames);
                mix.ProcessTrack(2, ones, frames);
                mix.EndBlock(frames);
                float fullSum = mix.Bus[0];

                var evidence = JsonSerializer.Serialize(new
                {
                    targetBefore,
                    targetMuted,
                    muted = new { a = aIn, b = bIn, c = cIn, sum = mutedSum },
                    solo = new { a = aSolo, b = bSolo, c = cSolo, sum = soloSum },
                    full = fullSum,
                });

                ctx.WriteEvidence("V2-5-fd05-mute-solo.json", evidence);

                var problems = new List<string>();
                if (!aIn || bIn || !cIn)
                {
                    problems.Add($"mute reported participation {aIn}/{bIn}/{cIn}, expected True/False/True");
                }

                if (Math.Abs(mutedSum - 2f) > 1e-5f)
                {
                    problems.Add($"the muted sum is {mutedSum:0.####}, expected 2");
                }

                if (targetMuted != targetBefore || targetBefore != 300)
                {
                    problems.Add($"the target moved from {targetBefore} to {targetMuted} when a track "
                        + "was muted");
                }

                if (!aSolo || bSolo || cSolo)
                {
                    problems.Add($"solo reported participation {aSolo}/{bSolo}/{cSolo}, "
                        + "expected True/False/False");
                }

                if (Math.Abs(soloSum - 1f) > 1e-5f)
                {
                    problems.Add($"the soloed sum is {soloSum:0.####}, expected 1");
                }

                if (Math.Abs(fullSum - 3f) > 1e-5f)
                {
                    problems.Add($"the full sum is {fullSum:0.####}, expected 3");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"mute 2.0, solo 1.0, full 3.0; target stayed at {targetBefore} throughout",
                        evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            });

        // ================= Model: the mix-level apply path =================

        yield return new TestCase(
            "V2-5-MIX-008",
            "A plugin that reports no latency is still heard after the plan is applied",
            CaseKind.Model,
            "One track with a 0.5 gain plugin, whose latency report leaves the plan unchanged.",
            "Append the plugin, re-plan, then feed a constant 1.0.",
            "The bus carries 0.5 — the plugin ran. A refresh tied to a changed figure would leave 1.0.",
            ctx =>
            {
                const int frames = 64;

                using var mix = new MixGraph(Stereo(SampleRate, frames));
                var track = mix.AddTrack("a");
                mix.Replan();

                var ones = Constant(frames, 1f);

                mix.BeginBlock(frames);
                mix.ProcessTrack(0, ones, frames);
                mix.EndBlock(frames);
                float before = mix.Bus[0];

                // A gain reports zero latency, so the alignment target does not move and the
                // compensation does not change. This is the exact shape that once left a newly
                // added plugin in the chain and out of the audio.
                track.Chain.Append("gain", new GainStage(0.5f));
                int targetBefore = mix.AlignmentTargetFrames;
                mix.Replan();
                int targetAfter = mix.AlignmentTargetFrames;

                mix.BeginBlock(frames);
                mix.ProcessTrack(0, ones, frames);
                mix.EndBlock(frames);
                float after = mix.Bus[0];

                var evidence = JsonSerializer.Serialize(new
                {
                    before,
                    after,
                    expectedAfter = 0.5,
                    targetBefore,
                    targetAfter,
                    compensation = track.CompensationFrames,
                });

                ctx.WriteEvidence("V2-5-zero-latency-plugin.json", evidence);

                var problems = new List<string>();
                if (Math.Abs(before - 1f) > 1e-5f)
                {
                    problems.Add($"the track was {before:0.####} before the plugin, expected 1");
                }

                if (Math.Abs(after - 0.5f) > 1e-5f)
                {
                    problems.Add($"the track is {after:0.####} after adding a 0.5 gain, expected 0.5");
                }

                if (targetBefore != targetAfter)
                {
                    problems.Add($"the target moved from {targetBefore} to {targetAfter}, so this case "
                        + "did not reproduce the condition it is meant to guard");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"1.0 -> {after:0.####} with an unchanged target of {targetAfter} — "
                        + "the apply path does not depend on the plan changing",
                        evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            });

        yield return new TestCase(
            "V2-5-MIX-009",
            "The track ceiling is enforced and the warning arrives before the ceiling",
            CaseKind.Model,
            "A mix limited to 4 tracks with a warning at 2.",
            "Add tracks one at a time and read the warning, then exceed the ceiling.",
            "No warning at 1 track, a warning from 2, a refusal at 5 that explains itself.",
            ctx =>
            {
                using var mix = new MixGraph(Stereo(), maxTracks: 4, warningTracks: 2);

                mix.AddTrack("a");
                bool warnAt1 = mix.ResourceWarning;
                mix.AddTrack("b");
                bool warnAt2 = mix.ResourceWarning;
                string? reason = mix.ResourceWarningReason;
                mix.AddTrack("c");
                mix.AddTrack("d");
                bool added5 = mix.TryAddTrack("e", out _, out var refusal);

                bool threw = false;
                try
                {
                    mix.AddTrack("f");
                }
                catch (InvalidOperationException)
                {
                    threw = true;
                }

                var evidence = JsonSerializer.Serialize(new
                {
                    maxTracks = mix.MaxTracks,
                    warningTracks = mix.WarningTracks,
                    warnAt1,
                    warnAt2,
                    reason,
                    added5,
                    refusal,
                    threw,
                    count = mix.TrackCount,
                });

                ctx.WriteEvidence("V2-5-track-ceiling.json", evidence);

                var problems = new List<string>();
                if (warnAt1)
                {
                    problems.Add("the warning appeared with one track in a mix that warns at two");
                }

                if (!warnAt2)
                {
                    problems.Add("no warning at the warning threshold");
                }

                if (added5)
                {
                    problems.Add("a fifth track was accepted by a four-track mix");
                }

                if (refusal is null || !refusal.Contains("maximum", StringComparison.Ordinal))
                {
                    problems.Add($"the refusal does not explain itself: {refusal ?? "(null)"}");
                }

                if (!threw)
                {
                    problems.Add("AddTrack did not throw past the ceiling");
                }

                if (mix.TrackCount != 4)
                {
                    problems.Add($"the mix holds {mix.TrackCount} tracks, expected 4");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass($"warning at 2, refusal at 5: {refusal}", evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            });

        yield return new TestCase(
            "V2-5-MIX-019",
            "The track and master faders are WEN's own gain, 0-200%, and add no latency",
            CaseKind.Model,
            "Two tracks fed a constant 1.0, with the faders moved.",
            "Sum at unity, boost one track to 150%, boost the master to 200%, then ask for 300% and -1.",
            "The bus scales by exactly the fader; the request clamps to 200%; the alignment target never moves.",
            ctx =>
            {
                const int frames = 64;

                using var mix = new MixGraph(Stereo(SampleRate, frames));
                var a = mix.AddTrack("a");
                mix.AddTrack("b");
                mix.Replan();

                var ones = Constant(frames, 1f);

                float Sum()
                {
                    mix.BeginBlock(frames);
                    mix.ProcessTrack(0, ones, frames);
                    mix.ProcessTrack(1, ones, frames);
                    mix.EndBlock(frames);
                    return mix.Bus[0];
                }

                // A fader travels to its new position instead of snapping to it, because a snap
                // is a step in the waveform and a step is a click. The travel is twenty
                // milliseconds, so a block of 64 frames needs several of them before the fader
                // has arrived — this runs blocks until the figure stops moving, then reads it.
                float Settled()
                {
                    float previous = Sum();

                    for (int i = 0; i < 256; i++)
                    {
                        float value = Sum();
                        if (Math.Abs(value - previous) < 1e-6f)
                        {
                            return value;
                        }

                        previous = value;
                    }

                    return previous;
                }

                int targetAtUnity = mix.AlignmentTargetFrames;
                float atUnity = Sum();

                a.Gain = 1.5f;
                float trackBoosted = Settled();

                mix.MasterGain = 2f;
                float masterBoosted = Settled();
                int targetAfter = mix.AlignmentTargetFrames;

                a.Gain = 3f;
                float clampedHigh = a.Gain;

                a.Gain = -1f;
                float clampedLow = a.Gain;
                a.Gain = 1.5f;

                mix.MasterGain = 1f;

                var evidence = JsonSerializer.Serialize(new
                {
                    atUnity,
                    trackBoosted,
                    masterBoosted,
                    clampedHigh,
                    clampedLow,
                    ceiling = GainStage.MaxGain,
                    targetAtUnity,
                    targetAfter,
                });

                ctx.WriteEvidence("V2-5-faders.json", evidence);

                var problems = new List<string>();
                if (Math.Abs(atUnity - 2f) > 1e-4f)
                {
                    problems.Add($"the sum at unity was {atUnity:0.####}, expected 2");
                }

                if (Math.Abs(trackBoosted - 2.5f) > 1e-4f)
                {
                    problems.Add($"a 150% track gave {trackBoosted:0.####}, expected 2.5");
                }

                if (Math.Abs(masterBoosted - 5f) > 1e-4f)
                {
                    problems.Add($"a 200% master gave {masterBoosted:0.####}, expected 5");
                }

                if (clampedHigh != GainStage.MaxGain)
                {
                    problems.Add($"300% resolved to {clampedHigh}, expected the {GainStage.MaxGain} ceiling");
                }

                if (clampedLow != 0f)
                {
                    problems.Add($"a negative fader resolved to {clampedLow}, expected silence");
                }

                if (targetAtUnity != targetAfter)
                {
                    problems.Add($"the fader moved the alignment target from {targetAtUnity} to {targetAfter}");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"unity={atUnity:0.##}, 150% track={trackBoosted:0.##}, "
                        + $"200% master={masterBoosted:0.##}, ceiling={GainStage.MaxGain}", evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            });

        yield return new TestCase(
            "V2-5-MIX-020",
            "The output compressor is one of three modes, and only the built-in one processes",
            CaseKind.Model,
            "A one-track mix fed a constant 0.5, with the output mode walked through all three values.",
            "Run the same block with the output compressor off, native and plugin; also read a saved mode back.",
            "Off and plugin leave the bus untouched; native pulls it down; a saved section round-trips and clamps.",
            ctx =>
            {
                const int frames = 4096;

                using var mix = new MixGraph(Stereo(SampleRate, frames));
                mix.AddTrack("a");
                mix.Replan();

                var ones = Constant(frames, 0.5f);

                // Full strength, so the effect is unmistakable rather than at the edge of a tolerance.
                mix.OutputCompressor.SetAmount(1f);

                float Run(OutputCompressorMode mode)
                {
                    mix.OutputMode = mode;
                    mix.OutputCompressor.Reset();
                    mix.BeginBlock(frames);
                    mix.ProcessTrack(0, ones, frames);
                    mix.EndBlock(frames);

                    // The end of the block, not the start: the attack has finished there, so this is
                    // the steady state rather than the compressor's behaviour before it has reacted.
                    return MathF.Abs(mix.Bus[(frames - 1) * 2]);
                }

                float off = Run(OutputCompressorMode.Off);
                float native = Run(OutputCompressorMode.Native);
                bool enabledInNative = mix.OutputCompressorEnabled;
                float reduction = mix.OutputCompressor.GainReductionDb;
                float plugin = Run(OutputCompressorMode.Plugin);
                bool enabledInPlugin = mix.OutputCompressorEnabled;

                var saved = OutputSnapshot.Sanitized(new OutputSnapshot
                {
                    Mode = OutputCompressorMode.Native,
                    Ratio = 1000f,
                    ThresholdDb = float.NaN,
                });

                var evidence = JsonSerializer.Serialize(new
                {
                    off,
                    native,
                    plugin,
                    reduction,
                    savedMode = saved.Mode.ToString(),
                    savedRatio = saved.Ratio,
                    savedThreshold = saved.ThresholdDb,
                });

                ctx.WriteEvidence("V2-5-output-compressor.json", evidence);

                var problems = new List<string>();
                if (Math.Abs(off - 0.5f) > 1e-4f)
                {
                    problems.Add($"with the compressor off the bus was {off:0.####}, expected 0.5");
                }

                if (!(native < off - 0.05f))
                {
                    problems.Add($"native mode did not pull the bus down: {native:0.####}");
                }

                if (!enabledInNative)
                {
                    problems.Add("native mode did not report the built-in compressor as engaged");
                }

                if (reduction < 1f)
                {
                    problems.Add($"native mode reported only {reduction:0.##} dB of reduction");
                }

                if (Math.Abs(plugin - off) > 1e-4f)
                {
                    problems.Add($"plugin mode left the bus at {plugin:0.####}, expected the untouched {off:0.####}");
                }

                if (enabledInPlugin)
                {
                    problems.Add("plugin mode still ran the built-in compressor");
                }

                if (saved.Mode != OutputCompressorMode.Native
                    || saved.Ratio != CompressorStage.MaxRatio
                    || saved.ThresholdDb != -18f)
                {
                    problems.Add("a saved output section did not sanitise as expected");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"off {off:0.###}, native {native:0.###} ({reduction:0.#} dB down), "
                        + $"plugin {plugin:0.###}; the saved mode round-trips", evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            });

        yield return new TestCase(
            "V2-5-MIX-021",
            "The balance hint is offered only when the applications really are uneven, and only while no compressor is running",
            CaseKind.Model,
            "Five measuring situations, plus the offer/withhold decision in each of the three output modes.",
            "Feed each set of measured peaks to the advisor, then put its verdict through the offer policy.",
            "Only the genuinely large gap suggests compressing; a quiet outlier is ignored; the meter clamps its input; the offer is withheld once any compressor mode is chosen.",
            ctx =>
            {
                var alone = LevelBalanceAdvisor.Assess(new[] { new SessionPeak("A", 0.5f) });

                var even = LevelBalanceAdvisor.Assess(new[]
                {
                    new SessionPeak("A", 0.50f),
                    new SessionPeak("B", 0.45f),
                });

                var uneven = LevelBalanceAdvisor.Assess(new[]
                {
                    new SessionPeak("网易云音乐", 0.80f),
                    new SessionPeak("聊天软件", 0.08f),
                });

                var outlier = LevelBalanceAdvisor.Assess(new[]
                {
                    new SessionPeak("A", 0.80f),
                    new SessionPeak("B", 0.45f),
                    new SessionPeak("C", 0.50f),
                    new SessionPeak("D", 0.01f),
                });

                var bothQuiet = LevelBalanceAdvisor.Assess(new[]
                {
                    new SessionPeak("A", 0.10f),
                    new SessionPeak("B", 0.03f),
                });

                float clampedHigh = SessionMeter.Sanitize(1.5f);
                float clampedLow = SessionMeter.Sanitize(-1f);
                float clampedNaN = SessionMeter.Sanitize(float.NaN);

                // The same verdict, put through the offer policy in each mode. The measurement does not
                // change when WEN compresses, so without this gate the strip would return on every
                // refresh to ask for something the user has already answered.
                bool offeredOff = LevelHintPolicy.ShouldOffer(uneven.Suggest, OutputCompressorMode.Off);
                bool offeredNative = LevelHintPolicy.ShouldOffer(uneven.Suggest, OutputCompressorMode.Native);
                bool offeredPlugin = LevelHintPolicy.ShouldOffer(uneven.Suggest, OutputCompressorMode.Plugin);
                bool offeredWhenEven = LevelHintPolicy.ShouldOffer(even.Suggest, OutputCompressorMode.Off);

                var evidence = JsonSerializer.Serialize(new
                {
                    alone = alone.Suggest,
                    even = even.Suggest,
                    uneven = uneven.Suggest,
                    unevenSpreadDb = uneven.SpreadDb,
                    outlier = outlier.Suggest,
                    outlierSpreadDb = outlier.SpreadDb,
                    bothQuiet = bothQuiet.Suggest,
                    clampedHigh,
                    clampedLow,
                    clampedNaN,
                    offeredOff,
                    offeredNative,
                    offeredPlugin,
                    offeredWhenEven,
                });

                ctx.WriteEvidence("V2-5-balance-hint.json", evidence);

                var problems = new List<string>();
                if (alone.Suggest)
                {
                    problems.Add("one application was enough to suggest balancing");
                }

                if (even.Suggest)
                {
                    problems.Add($"two applications 0.9 dB apart were called uneven");
                }

                if (!uneven.Suggest)
                {
                    problems.Add($"a 20 dB gap was not offered (spread {uneven.SpreadDb:0.0} dB)");
                }

                if (uneven.LoudestName != "网易云音乐")
                {
                    problems.Add($"the loudest application was named '{uneven.LoudestName}'");
                }

                // The quiet outlier is not playing; counting it would make this look uneven too.
                if (outlier.Suggest)
                {
                    problems.Add($"a quiet outlier made an even mix look uneven (spread {outlier.SpreadDb:0.0} dB)");
                }

                // A gap between two quiet applications is not worth compressing.
                if (bothQuiet.Suggest)
                {
                    problems.Add("a gap between two quiet applications was offered");
                }

                if (clampedHigh != 1f || clampedLow != 0f || clampedNaN != 0f)
                {
                    problems.Add($"the meter sanitiser returned {clampedHigh} / {clampedLow} / {clampedNaN}");
                }

                if (!offeredOff || offeredNative || offeredPlugin || offeredWhenEven)
                {
                    problems.Add(
                        $"the offer policy returned off={offeredOff}, native={offeredNative}, "
                        + $"plugin={offeredPlugin}, even={offeredWhenEven}; only off-and-uneven may offer");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"gap {uneven.SpreadDb:0.0} dB offered (loudest '{uneven.LoudestName}'); "
                        + "even, outlier and quiet gaps stay silent; the offer is withheld in the "
                        + "native and plugin modes", evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            });

        // ================= Model: memory and time =================

        yield return new TestCase(
            "V2-5-MIX-010",
            "F-M05 — the mix's own memory is two buffers and does not grow with the track count",
            CaseKind.Model,
            "A mix with empty chains, then one with a stage on every track.",
            "Read the live buffer count at 8 and at 64 tracks, then process 60 s and measure allocation "
            + "on the thread that does the processing.",
            "Two buffers regardless of track count; zero bytes allocated by the processing thread over 60 s of audio.",
            ctx =>
            {
                using var empty = new MixGraph(Stereo());
                for (int t = 0; t < 8; t++)
                {
                    empty.AddTrack($"t{t}");
                }

                int at8 = empty.LiveBufferCount;

                for (int t = 8; t < 64; t++)
                {
                    empty.AddTrack($"t{t}");
                }

                int at64 = empty.LiveBufferCount;

                const int trackCount = 8;
                const int frames = BlockFrames;
                int blocks = (int)Math.Round(60.0 * SampleRate / frames);

                using var mix = new MixGraph(Stereo(SampleRate, frames));
                for (int t = 0; t < trackCount; t++)
                {
                    var track = mix.AddTrack($"t{t}");
                    track.Chain.Append("d", new DelayModelStage(64));
                }

                mix.Replan();

                var input = Constant(frames, 0.25f);

                for (int b = 0; b < 64; b++)
                {
                    mix.BeginBlock(frames);
                    for (int t = 0; t < trackCount; t++)
                    {
                        mix.ProcessTrack(t, input, frames);
                    }

                    mix.EndBlock(frames);
                }

                // Per thread, not per process. The property being asserted is "processing a block does
                // not allocate", which is a claim about the thread that processes it; a process-wide
                // counter also counts whatever the runtime's own threads happen to do during the
                // loop, and a single background allocation then reads as a mix that allocates.
                // (This was observed once in four runs once other stages started creating settings
                // stores and a WPF Application in the same process: 98 352 bytes appeared from
                // nowhere and the audio path had not changed.)
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int b = 0; b < blocks; b++)
                {
                    mix.BeginBlock(frames);
                    for (int t = 0; t < trackCount; t++)
                    {
                        mix.ProcessTrack(t, input, frames);
                    }

                    mix.EndBlock(frames);
                }

                long after = GC.GetAllocatedBytesForCurrentThread();
                long delta = after - before;

                var evidence = JsonSerializer.Serialize(new
                {
                    buffersAt8Empty = at8,
                    buffersAt64Empty = at64,
                    buffersWithStages = mix.LiveBufferCount,
                    blocks,
                    seconds = 60.0,
                    allocatedBytes = delta,
                });

                ctx.WriteEvidence("V2-5-memory.json", evidence);

                var problems = new List<string>();
                if (at8 != 2 || at64 != 2)
                {
                    problems.Add($"the empty mix holds {at8} buffer(s) at 8 tracks and {at64} at 64, "
                        + "expected 2 and 2");
                }

                if (delta != 0)
                {
                    problems.Add($"{delta} byte(s) allocated over {blocks} block(s) of audio");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"2 buffers at 8 and at 64 tracks; 0 B allocated over 60 s ({blocks} blocks)",
                        evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            });

        yield return new TestCase(
            "V2-5-MIX-011",
            "F-M06 — throughput stays above the acceptance figure across block sizes 64 to 1920",
            CaseKind.Model,
            "Eight tracks, one 64-frame delay stage each, two seconds of audio per block size.",
            "Measure the real-time factor at 64, 128, 256, 512, 1024 and 1920 frames.",
            "Every block size clears 50x real time and the spread between them stays within 3x.",
            ctx =>
            {
                var sizes = new[] { 64, 128, 256, 512, 1024, 1920 };
                var results = new List<(int Block, double Factor, double NsPerTrackFrame)>();

                var runs = new List<(int Block, double[] Factors)>();

                // Warm every size once and throw the figures away. Whichever
                // size is measured first otherwise pays for the JIT and for the
                // heap settling, and that tax is worth an order of magnitude
                // here - large enough to look like a property of the block size
                // when it is only a property of the order they were tried in.
                foreach (int size in sizes)
                {
                    Measure(8, size, 0.25, repeats: 1);
                }

                foreach (int size in sizes)
                {
                    var measured = Measure(8, size, 2.0, repeats: ThroughputRepeats);
                    results.Add((size, measured.RealTimeFactor, measured.NanosecondsPerTrackFrame));
                    runs.Add((size, measured.Factors));
                }

                var evidence = JsonSerializer.Serialize(new
                {
                    tracks = 8,
                    audioSeconds = 2.0,
                    repeats = ThroughputRepeats,
                    measurements = results.Select(r => new
                    {
                        blockFrames = r.Block,
                        realTimeFactor = Math.Round(r.Factor, 1),
                        nanosecondsPerTrackFrame = Math.Round(r.NsPerTrackFrame, 2),
                    }).ToArray(),
                    // Every run, not only the best one: the spread within a block
                    // size is how much of the result belongs to the machine.
                    runsPerBlockSize = runs.Select(r => new
                    {
                        blockFrames = r.Block,
                        factors = r.Factors.Select(f => Math.Round(f, 1)).ToArray(),
                    }).ToArray(),
                    required = RequiredRealTimeFactor,
                });

                ctx.WriteEvidence("V2-5-block-size.json", evidence);

                var problems = new List<string>();
                foreach (var (block, factor, _) in results)
                {
                    if (factor < RequiredRealTimeFactor)
                    {
                        problems.Add($"{block}-frame blocks reach {factor:0.0}x, below the "
                            + $"{RequiredRealTimeFactor:0}x figure");
                    }
                }

                double slowest = results.Min(r => r.Factor);
                double fastest = results.Max(r => r.Factor);
                if (fastest / slowest > 3.0)
                {
                    problems.Add($"the factor varies from {slowest:0.0}x to {fastest:0.0}x, "
                        + $"a spread of {fastest / slowest:0.00}x");
                }

                var summary = string.Join(", ", results.Select(r => $"{r.Block}:{r.Factor:0}x"));

                return problems.Count == 0
                    ? CaseVerdict.Pass($"{summary} (required {RequiredRealTimeFactor:0}x)", evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            });

        yield return new TestCase(
            "V2-5-MIX-012",
            "A-5.7 — sixty-four tracks process faster than 50x real time",
            CaseKind.Model,
            "Sixty-four tracks, one 64-frame delay stage each, 512-frame blocks, five seconds of audio.",
            "Measure the wall-clock time to process the audio and derive the real-time factor.",
            "The factor exceeds 50x, and the per-track cost is reported alongside it.",
            ctx =>
            {
                // One warm-up run, discarded, for the same reason V2-5-MIX-011
                // warms each block size: the first run carries the JIT.
                Measure(64, BlockFrames, 0.5, repeats: 1);

                var measured = Measure(64, BlockFrames, 5.0, repeats: ThroughputRepeats);

                var evidence = JsonSerializer.Serialize(new
                {
                    tracks = 64,
                    blockFrames = BlockFrames,
                    audioSeconds = 5.0,
                    repeats = ThroughputRepeats,
                    // Every run, so a reader can see how much of the figure is
                    // the code and how much is whatever else the machine is doing.
                    allRuns = measured.Factors.Select(f => Math.Round(f, 1)).ToArray(),
                    realTimeFactor = Math.Round(measured.RealTimeFactor, 1),
                    secondsTaken = Math.Round(measured.Seconds, 4),
                    nanosecondsPerTrackFrame = Math.Round(measured.NanosecondsPerTrackFrame, 2),
                    required = RequiredRealTimeFactor,
                    stage = "one 64-frame delay per track (synthetic)",
                    note = "A real VST3 chain is U-20 and remains NOT VERIFIED.",
                });

                ctx.WriteEvidence("V2-5-multitrack.json", evidence);

                return measured.RealTimeFactor > RequiredRealTimeFactor
                    ? CaseVerdict.Pass(
                        $"64 tracks at {measured.RealTimeFactor:0.0}x real time "
                        + $"({measured.Seconds * 1000:0} ms for 5 s, "
                        + $"{measured.NanosecondsPerTrackFrame:0.00} ns/track-frame)",
                        evidence)
                    : CaseVerdict.Fail(
                        $"64 tracks reach {measured.RealTimeFactor:0.0}x, below "
                        + $"{RequiredRealTimeFactor:0}x",
                        evidence);
            });

        yield return new TestCase(
            "V2-5-MIX-013",
            "F-M04 — the cost per track grows by less than 1.6x from 8 tracks to 64",
            CaseKind.Model,
            "The same topology at 8 and at 64 tracks.",
            "Measure nanoseconds per track-frame at both sizes and compare.",
            "The 64-track figure is under 1.6x the 8-track figure, so the mix is not superlinear.",
            ctx =>
            {
                Measure(8, BlockFrames, 0.25, repeats: 1);
                Measure(64, BlockFrames, 0.25, repeats: 1);

                var eight = Measure(8, BlockFrames, 2.0, repeats: ThroughputRepeats);
                var sixtyFour = Measure(64, BlockFrames, 2.0, repeats: ThroughputRepeats);

                double ratio = eight.NanosecondsPerTrackFrame > 0
                    ? sixtyFour.NanosecondsPerTrackFrame / eight.NanosecondsPerTrackFrame
                    : double.PositiveInfinity;

                var evidence = JsonSerializer.Serialize(new
                {
                    perTrackFrame = new
                    {
                        at8 = Math.Round(eight.NanosecondsPerTrackFrame, 2),
                        at64 = Math.Round(sixtyFour.NanosecondsPerTrackFrame, 2),
                    },
                    ratio = Math.Round(ratio, 3),
                    limit = 1.6,
                });

                ctx.WriteEvidence("V2-5-per-track.json", evidence);

                return ratio < 1.6
                    ? CaseVerdict.Pass(
                        $"{eight.NanosecondsPerTrackFrame:0.00} ns at 8 tracks, "
                        + $"{sixtyFour.NanosecondsPerTrackFrame:0.00} ns at 64 — ratio {ratio:0.00}x",
                        evidence)
                    : CaseVerdict.Fail(
                        $"the per-track cost grew {ratio:0.00}x from 8 to 64 tracks, above the 1.6x "
                        + "bound",
                        evidence);
            });

        // ================= Model: planning and re-planning =================

        yield return new TestCase(
            "V2-5-MIX-014",
            "Re-planning is idempotent, and a slower track lengthens the others by exactly the delta",
            CaseKind.Model,
            "Two tracks at 100 and 300 frames, then a third at 500.",
            "Re-plan twice, then add the slowest track and read the compensation.",
            "The second plan changes nothing; the third raises each figure by exactly 200.",
            ctx =>
            {
                using var mix = new MixGraph(Stereo());
                var a = mix.AddTrack("a");
                a.Chain.Append("d", new DelayModelStage(100));
                var b = mix.AddTrack("b");
                b.Chain.Append("d", new DelayModelStage(300));
                mix.Replan();

                var first = mix.Tracks.Select(t => t.CompensationFrames).ToArray();
                mix.Replan();
                var second = mix.Tracks.Select(t => t.CompensationFrames).ToArray();

                var c = mix.AddTrack("c");
                c.Chain.Append("d", new DelayModelStage(500));
                mix.Replan();

                var third = mix.Tracks.Select(t => t.CompensationFrames).ToArray();

                var evidence = JsonSerializer.Serialize(new
                {
                    first,
                    second,
                    afterAdding500 = third,
                    target = mix.AlignmentTargetFrames,
                });

                ctx.WriteEvidence("V2-5-replan.json", evidence);

                var problems = new List<string>();
                if (!first.SequenceEqual(second))
                {
                    problems.Add($"re-planning changed the figures from [{string.Join(",", first)}] "
                        + $"to [{string.Join(",", second)}]");
                }

                var expected = new[] { 400, 200, 0 };
                if (!third.SequenceEqual(expected))
                {
                    problems.Add($"after adding the 500-frame track the figures are "
                        + $"[{string.Join(",", third)}], expected [{string.Join(",", expected)}]");
                }

                if (mix.AlignmentTargetFrames != 500)
                {
                    problems.Add($"the target is {mix.AlignmentTargetFrames}, expected 500");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"[{string.Join(",", first)}] stable on re-plan, then "
                        + $"[{string.Join(",", third)}] — each grew by exactly 200",
                        evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            });

        // ================= Model: containment and limits =================

        yield return new TestCase(
            "V2-5-MIX-015",
            "A faulting track costs one block, then passes through while the rest of the mix keeps playing",
            CaseKind.Model,
            "Two tracks; the first carries a stage that throws.",
            "Run two blocks and read the bus, the fault count and the second track's output.",
            "Block one is the healthy track alone; block two is both, because the faulted stage is "
            + "taken out and its track passes through. One fault is recorded, not one per block.",
            ctx =>
            {
                const int frames = 64;

                using var mix = new MixGraph(Stereo(SampleRate, frames));
                var broken = mix.AddTrack("broken");
                broken.Chain.Append("boom", new ThrowingStage());
                var healthy = mix.AddTrack("healthy");
                mix.Replan();

                var ones = Constant(frames, 1f);

                mix.BeginBlock(frames);
                bool firstIn = mix.ProcessTrack(0, ones, frames);
                bool secondIn = mix.ProcessTrack(1, ones, frames);
                mix.EndBlock(frames);
                float firstBlock = mix.Bus[0];
                int faultsAfterFirst = broken.Engine.FaultCount;

                mix.BeginBlock(frames);
                mix.ProcessTrack(0, ones, frames);
                mix.ProcessTrack(1, ones, frames);
                mix.EndBlock(frames);
                float secondBlock = mix.Bus[0];
                int faultsAfterSecond = broken.Engine.FaultCount;

                var evidence = JsonSerializer.Serialize(new
                {
                    firstBlock,
                    secondBlock,
                    expectedFirst = 1.0,
                    expectedSecond = 2.0,
                    firstIn,
                    secondIn,
                    faultsAfterFirst,
                    faultsAfterSecond,
                    faultedStages = broken.Engine.FaultedStageCount,
                    healthyState = healthy.Engine.State.ToString(),
                });

                ctx.WriteEvidence("V2-5-fault-containment.json", evidence);

                var problems = new List<string>();
                if (!firstIn || !secondIn)
                {
                    problems.Add("a faulting track stopped participating in the sum");
                }

                if (Math.Abs(firstBlock - 1f) > 1e-5f)
                {
                    problems.Add($"the first block is {firstBlock:0.####}, expected 1 "
                        + "(the faulting track silenced, the healthy one heard)");
                }

                if (Math.Abs(secondBlock - 2f) > 1e-5f)
                {
                    problems.Add($"the second block is {secondBlock:0.####}, expected 2 "
                        + "(the faulted stage taken out, its track passing through)");
                }

                if (faultsAfterFirst != 1 || faultsAfterSecond != 1)
                {
                    problems.Add($"the fault count is {faultsAfterFirst} then {faultsAfterSecond}, "
                        + "expected 1 then 1 (the stage is taken out, not retried every block)");
                }

                if (broken.Engine.FaultedStageCount != 1)
                {
                    problems.Add($"{broken.Engine.FaultedStageCount} stage(s) are marked faulted, "
                        + "expected 1");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"block one 1.0 (one block lost), block two {secondBlock:0.####} "
                        + $"(the stage is gone, the track is not), one fault, healthy track "
                        + $"still {healthy.Engine.State}",
                        evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            });

        yield return new TestCase(
            "V2-5-MIX-016",
            "§13.1.9 — a compensation beyond the confirmation window is reported as inexact",
            CaseKind.Model,
            "One track at 12000 frames and one at 0, with a 200 ms confirmation window at 48 kHz.",
            "Re-plan and read the exactness flag and the stated reason.",
            "The alignment is reported as not exact, and the reason names the track and the ceiling.",
            ctx =>
            {
                using var mix = new MixGraph(Stereo());
                var slow = mix.AddTrack("slow");
                slow.Chain.Append("d", new DelayModelStage(12000));
                var fast = mix.AddTrack("fast");
                mix.Replan();

                int ceiling = mix.CompensationCeilingFrames;
                int needed = fast.CompensationFrames;
                bool exact = mix.AlignmentIsExact;
                string? reason = mix.AlignmentLimitationReason;

                var evidence = JsonSerializer.Serialize(new
                {
                    ceiling,
                    needed,
                    exact,
                    reason,
                });

                ctx.WriteEvidence("V2-5-compensation-ceiling.json", evidence);

                var problems = new List<string>();
                if (ceiling != 9600)
                {
                    problems.Add($"the ceiling is {ceiling}, expected 9600 (200 ms at 48 kHz)");
                }

                if (needed != 12000)
                {
                    problems.Add($"the compensation is {needed}, expected 12000");
                }

                if (exact)
                {
                    problems.Add("the alignment claims to be exact beyond the window");
                }

                if (reason is null || !reason.Contains("12000", StringComparison.Ordinal))
                {
                    problems.Add($"the reason does not state the figure: {reason ?? "(null)"}");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass($"not exact, and it says why: {reason}", evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            });

        yield return new TestCase(
            "V2-5-MIX-017",
            "§13.1.9 — relative alignment is known from the per-track classes alone",
            CaseKind.Model,
            "A mix with a 128-frame track and a 64-frame track buffer declared.",
            "Build the budget with the system classes unknown, then with them declared.",
            "Relative alignment is known in both; the six-class completeness follows the caller's claim.",
            ctx =>
            {
                using var mix = new MixGraph(Stereo());
                var a = mix.AddTrack("a");
                a.Chain.Append("d", new DelayModelStage(128));
                mix.AddTrack("b");
                mix.SetTrackBuffer(64);
                mix.Replan();

                var declared = mix.BuildBudget(appCaptureFrames: 480, systemClassesKnown: true);
                var unknown = mix.BuildBudget(appCaptureFrames: 480, systemClassesKnown: false);

                var evidence = JsonSerializer.Serialize(new
                {
                    declared = new
                    {
                        pluginProcessing = declared.Frames(LatencyClass.PluginProcessing),
                        trackBuffer = declared.Frames(LatencyClass.TrackBuffer),
                        appCapture = declared.Frames(LatencyClass.AppCapture),
                        relativeKnown = declared.RelativeAlignmentIsKnown,
                        fullyKnown = declared.IsFullyKnown,
                    },
                    systemUnknown = new
                    {
                        relativeKnown = unknown.RelativeAlignmentIsKnown,
                        fullyKnown = unknown.IsFullyKnown,
                        unknownClasses = unknown.UnknownClasses.Select(c => c.ToString()).ToArray(),
                    },
                });

                ctx.WriteEvidence("V2-5-budget.json", evidence);

                var problems = new List<string>();
                if (declared.Frames(LatencyClass.PluginProcessing) != 128)
                {
                    problems.Add($"class 1 is {declared.Frames(LatencyClass.PluginProcessing)}, "
                        + "expected 128");
                }

                if (declared.Frames(LatencyClass.TrackBuffer) != 64)
                {
                    problems.Add($"class 2 is {declared.Frames(LatencyClass.TrackBuffer)}, expected 64");
                }

                if (!declared.RelativeAlignmentIsKnown || !unknown.RelativeAlignmentIsKnown)
                {
                    problems.Add("relative alignment is reported unknown although both per-track "
                        + "classes are known");
                }

                if (!declared.IsFullyKnown)
                {
                    problems.Add("the budget is incomplete although every class was declared");
                }

                if (unknown.IsFullyKnown)
                {
                    problems.Add("the budget claims completeness although four classes are unknown");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"class 1 = 128, class 2 = 64; relative known either way, completeness "
                        + $"declared={declared.IsFullyKnown}/unknown={unknown.IsFullyKnown}",
                        evidence)
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            });

        yield return new TestCase(
            "V2-5-MIX-018",
            "E-L05 — a millisecond correction resolves to the right frame count at each rate",
            CaseKind.Model,
            "One track with a 21.3333 ms correction, and a second track with no plugins.",
            "Read the latency at 48 kHz, change the mix to 44.1 kHz, read it again.",
            "1024 frames at 48 kHz and 941 at 44.1 kHz, and the second track's compensation follows.",
            ctx =>
            {
                using var mix = new MixGraph(Stereo(48000, 1024));
                var corrected = mix.AddTrack("corrected");
                corrected.Chain.Append("d", new DelayModelStage(0));
                corrected.Chain.SetLatencyOverrideMs("d", 21.3333);
                var other = mix.AddTrack("other");
                mix.Replan();

                int at48 = corrected.ChainLatencyFrames;
                int compensation48 = other.CompensationFrames;

                mix.SetFormat(Stereo(44100, 1024));

                int at44 = corrected.ChainLatencyFrames;
                int compensation44 = other.CompensationFrames;

                var evidence = JsonSerializer.Serialize(new
                {
                    correctionMs = 21.3333,
                    at48000 = at48,
                    compensation48000 = compensation48,
                    at44100 = at44,
                    compensation44100 = compensation44,
                    truncationWouldGive = 940,
                });

                ctx.WriteEvidence("V2-5-rate-rescale.json", evidence);

                var problems = new List<string>();
                if (at48 != 1024 || compensation48 != 1024)
                {
                    problems.Add($"at 48 kHz the figures are {at48}/{compensation48}, expected 1024/1024");
                }

                if (at44 != 941 || compensation44 != 941)
                {
                    problems.Add($"at 44.1 kHz the figures are {at44}/{compensation44}, expected "
                        + "941/941 (truncation would give 940)");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"21.3333 ms = {at48} frames at 48 kHz and {at44} at 44.1 kHz; "
                        + "the plan followed the rate")
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            });

        yield return new TestCase(
            "V2-5-RUN-001",
            "Per-application peak metering reads the live sessions without changing anything",
            CaseKind.Runtime,
            "Discovery is started on the real Core Audio stack and at least one session is active.",
            "Start discovery, ask for the current per-application peaks, and compare the answer with the sessions it knows about.",
            "The read completes, every peak is inside [0, 1], and no more applications are reported than are active. Whether this machine's endpoint offers meters at all is recorded as evidence, not assumed.",
            ctx =>
            {
                // This machine is quiet most of the time: no browser, no player, nothing with a
                // session. Rather than reporting that as blocked, play one - an ordinary
                // application outputting sound, which is exactly what the meter is for.
                using var tone = ToneSource.Start(ctx, 25, out var toneFailure);
                if (tone is null)
                {
                    return CaseVerdict.Blocked($"no tone could be played, so there is nothing to meter: {toneFailure}");
                }

                Thread.Sleep(1500);

                using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
                discovery.Start();

                if (discovery.LastError is not null)
                {
                    return CaseVerdict.Blocked($"discovery did not start: {discovery.LastError}");
                }

                Thread.Sleep(1000);

                var sessions = discovery.Snapshot();
                var active = sessions.Count(s => s.State == AudioSessionStateKind.Active);
                if (active == 0)
                {
                    return CaseVerdict.Blocked("the tone was playing but no active session was found to meter");
                }

                IReadOnlyList<SessionPeak> peaks;
                try
                {
                    peaks = discovery.ReadSessionPeaks();
                }
                catch (Exception ex)
                {
                    return CaseVerdict.Fail($"reading peaks threw {ex.GetType().Name}: {ex.Message}");
                }

                var outside = peaks.Where(p => !float.IsFinite(p.Peak) || p.Peak < 0f || p.Peak > 1f).ToList();
                if (outside.Count > 0)
                {
                    return CaseVerdict.Fail($"{outside.Count} peak(s) outside [0, 1], first {outside[0].Peak}");
                }

                if (peaks.Count > active)
                {
                    return CaseVerdict.Fail($"{peaks.Count} peaks reported for {active} active session(s)");
                }

                var evidence = JsonSerializer.Serialize(new
                {
                    activeSessions = active,
                    meteredSessions = peaks.Count,
                    peaks = peaks.Select(p => new { p.Name, Peak = Math.Round(p.Peak, 4) }).ToArray(),
                });

                ctx.WriteEvidence("V2-5-session-peaks.json", evidence);

                // An active session that is silent reads 0, and a session whose endpoint offers no
                // meter is simply absent — so a short answer is a fact about this machine rather than
                // a failure of the read. What is asserted is that the read itself is safe and sane.
                return CaseVerdict.Pass(
                    $"{peaks.Count} of {active} active session(s) offered a meter; "
                    + "every peak was in range", evidence);
            });
    }

    // ---------------------------------------------------------------------
    // helpers
    // ---------------------------------------------------------------------

    private sealed record Throughput(double RealTimeFactor, double NanosecondsPerTrackFrame, double Seconds, double[] Factors);

    /// <summary>
    /// Processes a fixed span of audio through the mix and returns the best of several runs.
    /// </summary>
    /// <remarks>
    /// The best run rather than the mean, because the quantity being compared is the code's cost and
    /// not the machine's scheduling noise. Every run builds its own mix so a warm cache from the
    /// previous size cannot flatter the next one.
    /// </remarks>
    private static Throughput Measure(int trackCount, int blockFrames, double audioSeconds, int repeats)
    {
        int blocks = (int)Math.Round(audioSeconds * SampleRate / blockFrames);
        double bestSeconds = double.MaxValue;
        double nanosecondsPerTrackFrame = 0.0;
        var factors = new List<double>();

        for (int run = 0; run < repeats; run++)
        {
            // Take the collection out of the measured window. On a machine that
            // is doing other things the interference is sustained rather than
            // spiky, so more runs are needed to catch a comparatively quiet
            // moment, and a collection landing mid-run costs more than the run.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            var format = Stereo(SampleRate, blockFrames);
            using var mix = new MixGraph(format);

            for (int t = 0; t < trackCount; t++)
            {
                var track = mix.AddTrack($"t{t}");
                track.Chain.Append("d", new DelayModelStage(64));
            }

            // One apply for the whole topology: the plan re-attaches every track's chain.
            mix.Replan();

            var input = Constant(blockFrames, 0.25f);

            for (int b = 0; b < 32; b++)
            {
                mix.BeginBlock(blockFrames);
                for (int t = 0; t < trackCount; t++)
                {
                    mix.ProcessTrack(t, input, blockFrames);
                }

                mix.EndBlock(blockFrames);
            }

            var sw = Stopwatch.StartNew();
            for (int b = 0; b < blocks; b++)
            {
                mix.BeginBlock(blockFrames);
                for (int t = 0; t < trackCount; t++)
                {
                    mix.ProcessTrack(t, input, blockFrames);
                }

                mix.EndBlock(blockFrames);
            }

            sw.Stop();

            double seconds = sw.Elapsed.TotalSeconds;
            factors.Add(audioSeconds / seconds);
            if (seconds < bestSeconds)
            {
                bestSeconds = seconds;
                nanosecondsPerTrackFrame = seconds * 1e9 / ((double)blocks * blockFrames * trackCount);
            }
        }

        return new Throughput(audioSeconds / bestSeconds, nanosecondsPerTrackFrame, bestSeconds, factors.ToArray());
    }

    /// <summary>An impulse on the left channel at frame zero, in an otherwise silent stereo block.</summary>
    private static float[] Impulse(int frames)
    {
        var block = new float[frames * 2];
        block[0] = 1f;
        return block;
    }

    /// <summary>A block filled with one value on both channels.</summary>
    private static float[] Constant(int frames, float value)
    {
        var block = new float[frames * 2];
        for (int i = 0; i < block.Length; i++)
        {
            block[i] = value;
        }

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

    /// <summary>The source text between two markers, or null when either is missing.</summary>
    private static string? Region(string text, string startMarker, string endMarker)
    {
        int start = text.IndexOf(startMarker, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        int end = text.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        return end < 0 ? text[start..] : text[start..end];
    }

    private static int CountOccurrences(string text, string token)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += token.Length;
        }

        return count;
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
            if (_delay <= 0 || _ring.Length == 0 || frames <= 0)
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

    /// <summary>
    /// A deliberately non-linear master stage. Its only purpose is to make the order of "sum" and
    /// "master" observable: with this stage <c>Σ f(xᵢ)</c> and <c>f(Σ xᵢ)</c> differ.
    /// </summary>
    private sealed class SquaringStage : DspStage
    {
        public override string Name => "Square";

        public override void Process(float[] buffer, int offset, int frames)
        {
            int end = offset + (frames * Channels);
            for (int i = offset; i < end; i++)
            {
                buffer[i] *= buffer[i];
            }
        }
    }

    /// <summary>A stage that fails on every block, to check containment.</summary>
    private sealed class ThrowingStage : DspStage
    {
        public override string Name => "Throw";

        public override void Process(float[] buffer, int offset, int frames) =>
            throw new InvalidOperationException("this stage always fails");
    }
}
