using System.Text.Json;
using WenAudioBus.Core.Dsp;

namespace WenBusVerify;

/// <summary>
/// Drives the engine's one unlocked pair — the stage array and the fault flags — from two threads
/// at once, which is the arrangement the audio path actually runs in.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="DspEngine.ProcessInto"/> takes no lock by design (§14.1), so the two arrays it reads
/// are published by reference writes on the control thread. They are a pair: a fault flag is
/// indexed by stage position, so the flags must never be shorter than the stages. Publishing the
/// stage array first makes "new, longer stages with the old, shorter flags" reachable for the few
/// nanoseconds between the two writes, and the block that lands in that window reads past the end
/// of the flags.
/// </para>
/// <para>
/// That window is invisible to a code review and unhittable by clicking, which is why this mode
/// exists: it swaps the chain continuously while several threads process blocks, and counts any
/// exception that escapes <c>ProcessInto</c>. In a host, that exception is inside the audio
/// callback — it is silence, a restart, or both.
/// </para>
/// </remarks>
internal static class EngineRaceProbe
{
    /// <summary>The widest chain the writer builds. Wide enough that the stage loop runs long.</summary>
    private const int MaxWidth = 24;

    private sealed class PassThrough : DspStage
    {
        public override string Name => "race-pass";

        public override void Process(float[] buffer, int offset, int frames)
        {
            // Deliberately empty. The question is whether the engine can walk this stage and its
            // flag without running off the end, not what the stage would do to the samples.
        }
    }

    public static int Run(double seconds, string outputPath)
    {
        var format = DspFormat.Default;
        using var engine = new DspEngine();

        // A host that is playing keeps reporting the source alive. Without it the engine reads
        // silence as "the source stopped" and stops walking the chain — which is the very walk
        // this mode needs on every block.
        engine.SetSourceActive(true);

        var duration = seconds > 0 ? seconds : 3.0;
        long swaps = 0;
        long blocks = 0;
        long overruns = 0;
        long faults = 0;
        string? firstFailure = null;
        var stop = 0;
        var failureGate = new object();

        var writer = new Thread(() =>
        {
            var width = 1;
            var growing = true;

            while (Volatile.Read(ref stop) == 0)
            {
                var chain = new IDspStage[width];
                for (var i = 0; i < width; i++)
                {
                    chain[i] = new PassThrough();
                }

                engine.Borrow(chain, format);
                Interlocked.Increment(ref swaps);

                // Snaking between one and twenty-four stages. Growing is the direction that made
                // the stage array longer than the flags; shrinking is what removing a plugin does.
                // Both directions have to stay safe.
                if (growing)
                {
                    width++;
                    if (width >= MaxWidth)
                    {
                        growing = false;
                    }
                }
                else
                {
                    width--;
                    if (width <= 1)
                    {
                        growing = true;
                    }
                }
            }
        })
        {
            IsBackground = true,
            Name = "engine-race-writer",
        };

        Thread NewReader()
        {
            return new Thread(() =>
            {
                // Its own block: the engine writes the block in place, and sharing one buffer
                // across readers would measure buffer corruption instead of the array pairing.
                var block = new float[format.SampleCount(format.MaxBlockFrames)];
                for (var i = 0; i < block.Length; i++)
                {
                    block[i] = 0.05f;
                }

                while (Volatile.Read(ref stop) == 0)
                {
                    try
                    {
                        engine.ProcessInto(block, format.MaxBlockFrames);
                        Interlocked.Increment(ref blocks);
                    }
                    catch (Exception ex)
                    {
                        if (ex is IndexOutOfRangeException)
                        {
                            Interlocked.Increment(ref overruns);
                        }
                        else
                        {
                            Interlocked.Increment(ref faults);
                        }

                        lock (failureGate)
                        {
                            firstFailure ??= $"{ex.GetType().Name}: {ex.Message}";
                        }
                    }
                }
            })
            {
                IsBackground = true,
                Name = "engine-race-reader",
            };
        }

        var readers = new[] { NewReader(), NewReader(), NewReader(), NewReader() };

        writer.Start();
        foreach (var reader in readers)
        {
            reader.Start();
        }

        Thread.Sleep(TimeSpan.FromSeconds(duration));
        Volatile.Write(ref stop, 1);

        writer.Join(TimeSpan.FromSeconds(2));
        foreach (var reader in readers)
        {
            reader.Join(TimeSpan.FromSeconds(2));
        }

        var verdict = overruns == 0 && faults == 0 ? "Pass" : "Fail";
        var report = new
        {
            kind = "engine-race",
            seconds = duration,
            chainSwaps = Interlocked.Read(ref swaps),
            blocksProcessed = Interlocked.Read(ref blocks),
            indexOverruns = Interlocked.Read(ref overruns),
            otherFaults = Interlocked.Read(ref faults),
            firstFailure,
            verdict,
        };

        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath) ?? ".");
        File.WriteAllText(outputPath, json);

        Console.WriteLine(json);

        // A failure here is a genuine one: the pair was observed out of step, which in the product
        // means a block that comes out silent for no reason the user can act on.
        return verdict == "Pass" ? 0 : 1;
    }
}
