using System.Text;
using WenAudioBus.Core.Dsp;

namespace WenBusVerify;

/// <summary>
/// Answers two questions about a gain, with numbers: does a fader leave a step, and does a restore
/// gain leave one when it should?
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a harness and not an ear.</b> A click is a discontinuity, and a discontinuity can be
/// counted. The previous code scaled a whole block by one number, so the last sample before the
/// join and the first after it differ by the whole change.
/// </para>
/// <para>
/// <b>Why the two gains are answered differently.</b> A fader's change is the user's and nothing
/// cancels it, so it must be spread over time — the ramp below turns a step of the whole change
/// into a step of one change-length per block. A restore gain is the reciprocal of the divisor,
/// and the capture level changes by the same factor at the same moment, so the product only stays
/// still if the gain moves in one step. Ramping that one would leave the capture's own jump
/// uncancelled for as long as the ramp lasts — the bang this exercise is about.
/// </para>
/// </remarks>
internal static class GainRampProbe
{
    private const int Frames = 960;
    private const int Channels = 2;
    private const int RampFrames = 960;

    /// <summary>The signal, flat, so every change in the output belongs to the gain.</summary>
    private const float Signal = 0.25f;

    /// <summary>What a capture looks like while WEN's pin holds the session at 1e-4.</summary>
    private const float PinnedScale = 0.0001f;

    public static int Run(string outputPath)
    {
        Console.WriteLine("=== 推子：整块替换 vs 逐帧过渡 ===");

        double steppedJump = SteppedFader(1.0f, 0.2512f);
        double rampedJump = RampedFader(1.0f, 0.2512f);

        Console.WriteLine($"推子 −12 dB    整块替换 最大相邻跳变 {steppedJump:0.000000}");
        Console.WriteLine($"               逐帧过渡 最大相邻跳变 {rampedJump:0.000000}");
        Console.WriteLine($"               改善 {steppedJump / Math.Max(rampedJump, 1e-12):0.0}×");

        Console.WriteLine();
        Console.WriteLine("=== 补偿增益：除数跟上了 vs 没跟上 ===");

        double matched = RestoreDeviation(divisorFollows: true);
        double lagged = RestoreDeviation(divisorFollows: false);

        Console.WriteLine($"除数同步       输出最大偏差 {matched:0.000000}   （理想 0，听不到任何东西）");
        Console.WriteLine($"除数滞后一块   输出最大偏差 {lagged:0.000000}   （信号 {Signal}，即超出 {lagged / Signal:0.0}×）");

        bool faderOk = rampedJump < steppedJump / 20.0;
        bool matchedOk = matched < 1e-6;
        bool lagIsAudible = lagged > Signal * 4;

        Console.WriteLine();
        Console.WriteLine($"结论：推子被平滑 {faderOk} · 除数同步后无偏差 {matchedOk} · 滞后确实会爆 {lagIsAudible}");
        Console.WriteLine("      所以修的是除数送达的时机，不是给补偿增益加斜坡。");

        var report = new StringBuilder();
        report.AppendLine($"frames={Frames} channels={Channels}");
        report.AppendLine($"fader stepped={steppedJump:R} ramped={rampedJump:R}");
        report.AppendLine($"restore matched={matched:R} lagged={lagged:R}");

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        File.WriteAllText(outputPath, report.ToString());

        return faderOk && matchedOk && lagIsAudible ? 0 : 1;
    }

    /// <summary>The old behaviour: one number for the whole block.</summary>
    private static double SteppedFader(float from, float to)
    {
        var first = Block(Signal);
        var second = Block(Signal);

        Scale(first, from);
        Scale(second, to);

        return Jump(first, second);
    }

    /// <summary>The new behaviour: the change is spread across the block.</summary>
    private static double RampedFader(float from, float to)
    {
        var first = Block(Signal);
        var second = Block(Signal);

        var ramp = new GainRamp();
        ramp.Apply(first, Frames, Channels, from, RampFrames);
        ramp.Apply(second, Frames, Channels, to, RampFrames);

        return Jump(first, second);
    }

    /// <summary>
    /// The restore case: the application took its session volume back, so the capture is scaled by
    /// 1 instead of 1e-4. Whether the output moves depends only on whether the divisor arrived.
    /// </summary>
    private static double RestoreDeviation(bool divisorFollows)
    {
        // Before: the pin held. Capture is the signal times the pin; the gain is its reciprocal.
        var before = Block(Signal * PinnedScale);
        Scale(before, 1f / PinnedScale);

        // After: the application's own level. The capture is the signal, unscaled.
        var after = Block(Signal);
        Scale(after, divisorFollows ? 1f : 1f / PinnedScale);

        double worst = 0;

        for (int i = 0; i < before.Length; i++)
        {
            worst = Math.Max(worst, Math.Abs(before[i] - Signal));
        }

        for (int i = 0; i < after.Length; i++)
        {
            worst = Math.Max(worst, Math.Abs(after[i] - Signal));
        }

        return worst;
    }

    private static float[] Block(float value)
    {
        var buffer = new float[Frames * Channels];
        Array.Fill(buffer, value);
        return buffer;
    }

    private static void Scale(float[] buffer, float gain)
    {
        for (int i = 0; i < buffer.Length; i++)
        {
            buffer[i] *= gain;
        }
    }

    /// <summary>The largest step between two samples that are adjacent in time.</summary>
    private static double Jump(float[] first, float[] second)
    {
        double worst = 0;

        // The join: the last frame of the previous block against the first of this one.
        for (int channel = 0; channel < Channels; channel++)
        {
            double join = Math.Abs(second[channel] - first[first.Length - Channels + channel]);
            if (join > worst)
            {
                worst = join;
            }
        }

        // Inside the block, frame by frame, so a ramp that is only smooth at the join is caught.
        for (int frame = 1; frame < Frames; frame++)
        {
            int index = frame * Channels;
            double inside = Math.Abs(second[index] - second[index - Channels]);
            if (inside > worst)
            {
                worst = inside;
            }
        }

        return worst;
    }
}
