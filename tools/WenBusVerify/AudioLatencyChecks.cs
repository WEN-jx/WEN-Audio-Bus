using WenAudioBus.Core.Audio;

namespace WenBusVerify;

/// <summary>
/// How far behind the picture the sound is allowed to be, and what the host does to keep it there.
/// </summary>
/// <remarks>
/// <para>
/// The product cannot play a sample before it has been produced: the application renders it, the
/// capture hands it over, the chain processes it and the device plays it, and every one of those
/// steps is a place where audio waits. So "delay compensation" here cannot mean pulling sound
/// forward. It means keeping the waits short and stopping a wait that was earned once - a stall, a
/// device that went quiet - from being kept for the rest of the session.
/// </para>
/// <para>
/// The budget is arithmetic on constants, which is exactly why it is worth a case: a block size is
/// a line nobody reads twice, and the difference between 1024 and 512 frames is ten milliseconds of
/// lip-sync that no test of the DSP would ever notice.
/// </para>
/// </remarks>
internal static class AudioLatencyChecks
{
    private const int SampleRate = 48000;

    public static IEnumerable<TestCase> All()
    {
        yield return new TestCase(
            "V3-LAT-001",
            "A block plus the output buffer stay inside a twelfth of a second, and neither is set to nothing",
            CaseKind.Model,
            "AudioEngine.BlockFrames and AudioEngine.RenderBufferMs at 48 kHz.",
            "Add one block to the buffer the device is asked for.",
            "The sum is at most 32 ms, and each figure is still large enough to be a period rather than a gamble.",
            _ =>
            {
                double blockMs = AudioEngine.BlockFrames * 1000.0 / SampleRate;
                double total = blockMs + AudioEngine.RenderBufferMs;

                bool insideBudget = total <= 32.0;
                bool sane = AudioEngine.BlockFrames >= 256 && AudioEngine.RenderBufferMs >= 10;

                return insideBudget && sane
                    ? CaseVerdict.Pass($"block={blockMs:0.##} ms, buffer={AudioEngine.RenderBufferMs} ms, total={total:0.##} ms")
                    : CaseVerdict.Fail($"block={blockMs:0.##} ms, buffer={AudioEngine.RenderBufferMs} ms, total={total:0.##} ms, sane={sane}");
            });

        yield return new TestCase(
            "V3-LAT-002",
            "The application capture asks for three render periods first, and a deeper buffer only as a fallback",
            CaseKind.Static,
            "WasapiStreams: the loopback Initialize and CaptureStream.Pull.",
            "Read both.",
            "The loopback asks for 60 ms rather than 200, and the ring is trimmed to its tolerance only after every packet has been taken - trimming mid-drain would cut audio that had just arrived.",
            ctx =>
            {
                var streams = V3PluginChecks.Source(ctx, "Core", "Audio", "Wasapi", "WasapiStreams.cs");

                bool sixty = streams.Contains("60 * WasapiConstants.HnsPerMillisecond", StringComparison.Ordinal);

                // The 200 ms figure is allowed back in, but only after the 60 ms attempt: it is the
                // fallback for a device that refuses the short one, not the default.
                int shallow = streams.IndexOf("60 * WasapiConstants.HnsPerMillisecond", StringComparison.Ordinal);
                int deep = streams.IndexOf("200 * WasapiConstants.HnsPerMillisecond", StringComparison.Ordinal);
                bool fallbackAfter = deep < 0 || deep > shallow;

                bool bound = streams.Contains("MaxBacklogFrames", StringComparison.Ordinal);

                int pull = streams.IndexOf("private void Pull()", StringComparison.Ordinal);
                int drain = streams.IndexOf("while (DrainOnePacket())", StringComparison.Ordinal);
                int trim = streams.IndexOf("while (_count > MaxBacklogFrames)", StringComparison.Ordinal);

                bool afterDrain = pull >= 0 && drain > pull && trim > drain;

                return sixty && fallbackAfter && bound && afterDrain
                    ? CaseVerdict.Pass("60 ms first, 200 only after it is refused, trim after the drain")
                    : CaseVerdict.Fail($"sixty={sixty}, fallback-after={fallbackAfter}, bound={bound}, trim-after-drain={afterDrain}");
            });

        yield return new TestCase(
            "V3-LAT-003",
            "A device that refuses the shorter buffer gets a longer one instead of silence",
            CaseKind.Static,
            "RenderStream.Open.",
            "Read the Initialize path.",
            "The stated duration is tried first, and a refusal is retried once at double before the stream is declared unopenable.",
            ctx =>
            {
                var streams = V3PluginChecks.Source(ctx, "Core", "Audio", "Wasapi", "WasapiStreams.cs");

                int open = streams.IndexOf("render Initialize failed", StringComparison.Ordinal);
                if (open < 0)
                {
                    return CaseVerdict.Fail("the render Initialize failure branch was not found");
                }

                int retry = streams.LastIndexOf("bufferMilliseconds * 2 * WasapiConstants.HnsPerMillisecond", open, StringComparison.Ordinal);

                return retry > 0 && retry < open
                    ? CaseVerdict.Pass("the double-length retry runs before the failure is reported")
                    : CaseVerdict.Fail("no retry at double length before the failure");
            });
    }
}
