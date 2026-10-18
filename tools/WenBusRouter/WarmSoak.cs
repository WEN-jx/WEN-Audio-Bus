namespace WenBusRouter;

/// <summary>
/// V2-11 drift / soak regression (algorithm level, no devices).
///
/// Two taps carry the same programme; the backup tap's sample clock runs at a
/// small relative offset (ppm), so the true alignment drifts continuously across
/// zero. Every <c>period</c> seconds the primary is interrupted for <c>blip</c>
/// seconds, forcing a real fail-over to the backup and then a recovery back —
/// i.e. continuous switching. The harness measures, per event, the cross-fade
/// level dip and the worst sample step, and checks the engine tracks the drift.
/// </summary>
internal static class WarmSoak
{
    private const int Rate = 48000;
    private const int Ch = 2;
    private const int Block = 480;      // 10 ms
    private const double Tone = 0.5;
    private const double Noise = 0.02;
    private const int BaseLag = 137;

    public static int Run(Dictionary<string, string> o)
    {
        int minutes = Program.IntOptPublic(o, "minutes", 5);
        double ppm = Program.DblOptPublic(o, "ppm", 20);
        double period = Program.DblOptPublic(o, "period", 20);
        double blip = Program.DblOptPublic(o, "blip", 2);

        Log.Write("=== V2-11 DRIFT / SOAK (algorithm) ===");
        Log.Write($"duration={minutes} min, backup clock offset={ppm:0.###} ppm (~{ppm * 1e-6 * Rate:0.000} samples/s), " +
                  $"interrupt every {period:0.#} s for {blip:0.#} s, base lag={BaseLag} frames");

        int total = (int)(minutes * 60.0 * Rate);
        int driftSpan = (int)(total * ppm * 1e-6) + 256;
        float[] signal = BuildSignal(total + BaseLag + driftSpan + Block + 16);

        var cfg = new WarmConfig { Channels = Ch, Rate = Rate };
        var eng = new WarmRouterEngine(cfg);

        int nBlocks = total / Block;
        var rmsDb = new double[nBlocks];
        var maxStep = new double[nBlocks];
        var outBlock = new float[Block * Ch];
        float prev = 0f;

        int events = 0;
        var sw = new System.Diagnostics.Stopwatch();
        sw.Start();

        for (int b = 0; b < nBlocks; b++)
        {
            int pos = b * Block;
            double t = pos / (double)Rate;
            // primary interrupted during [k*period + 1, k*period + 1 + blip)
            double phase = (t - 1.0) % period;                 // first event at 1 s
            bool inBlip = t >= 1.0 && phase >= 0 && phase < blip;
            bool aLive = !inBlip;

            eng.SetFailed(WarmRouterEngine.SrcA, !aLive);
            if (aLive) eng.Push(WarmRouterEngine.SrcA, Slice(signal, pos), Block);

            double bidx = pos - BaseLag + pos * ppm * 1e-6;
            eng.Push(WarmRouterEngine.SrcB, SliceInterp(signal, bidx, Block), Block);

            eng.Process(outBlock, Block);

            double r2 = 0, ms = 0;
            for (int i = 0; i < Block; i++)
            {
                float m = 0; for (int c = 0; c < Ch; c++) m += outBlock[i * Ch + c];
                m /= Ch;
                r2 += m * (double)m;
                if (b > 0 || i > 0) { double d = Math.Abs(m - prev); if (d > ms) ms = d; }
                prev = m;
            }
            rmsDb[b] = 20 * Math.Log10(Math.Max(Math.Sqrt(r2 / Block), 1e-9));
            maxStep[b] = ms;
        }
        sw.Stop();

        // steady reference = median block RMS over the settled region
        var sorted = (double[])rmsDb.Clone();
        Array.Sort(sorted);
        double steadyDb = sorted[sorted.Length / 2];

        // baseline step (all blocks that are not within 3 blocks of an event)
        double baselineStep = 0;
        for (int b = 1; b < nBlocks; b++)
        {
            double t = b * Block / (double)Rate;
            double phase = (t - 1.0) % period;
            bool near = t >= 1.0 && (phase < blip + 1.0 || phase > period - 1.0);
            if (!near && maxStep[b] > baselineStep) baselineStep = maxStep[b];
        }

        double worstFadeDip = 0, worstSwitchStep = 0;
        for (double te = 1.0; te < minutes * 60.0; te += period)
        {
            events++;
            int bf = (int)(te * Rate) / Block;                 // fail-over moment
            int br = (int)((te + blip) * Rate) / Block + 50;    // recovery moment (after dwell)
            worstFadeDip = Math.Min(worstFadeDip, DipWindow(rmsDb, steadyDb, bf));
            worstFadeDip = Math.Min(worstFadeDip, DipWindow(rmsDb, steadyDb, br));
            worstSwitchStep = Math.Max(worstSwitchStep, StepWindow(maxStep, bf));
            worstSwitchStep = Math.Max(worstSwitchStep, StepWindow(maxStep, br));
        }

        double trueFinalLag = BaseLag - total * ppm * 1e-6;
        Log.Write($"blocks={nBlocks} events={events} missingA={eng.Stats.MissingA} missingB={eng.Stats.MissingB} " +
                  $"crossfades={eng.Stats.Crossfades} rejectedEstimates={eng.Stats.RejectedEstimates} ({sw.ElapsedMilliseconds} ms)");
        Log.Write($"alignment : final applied alignA={eng.AppliedAlignA:0.0} alignB={eng.AppliedAlignB:0.0}; " +
                  $"true final lag={trueFinalLag:0.0} (swing {trueFinalLag - BaseLag:0.0} samples)");
        Log.Write($"fade dip  : worst {worstFadeDip:+0.00;-0.00} dB  (0 dB = level preserved)");
        Log.Write($"switch step: worst {worstSwitchStep:0.00000}  vs baseline {baselineStep:0.00000}");
        Log.Write("=== SOAK DONE ===");
        return 0;
    }

    private static double DipWindow(double[] rmsDb, double steady, int center)
    {
        double worst = 0;
        for (int b = center - 2; b <= center + 3; b++)
            if (b >= 0 && b < rmsDb.Length) worst = Math.Min(worst, rmsDb[b] - steady);
        return worst;
    }

    private static double StepWindow(double[] maxStep, int center)
    {
        double worst = 0;
        for (int b = center - 2; b <= center + 3; b++)
            if (b >= 0 && b < maxStep.Length) worst = Math.Max(worst, maxStep[b]);
        return worst;
    }

    private static float[] BuildSignal(int n)
    {
        var s = new float[n];
        var rnd = new Random(20261019);
        double step = 2 * Math.PI * 440.0 / Rate;
        double ph = 0;
        for (int i = 0; i < n; i++)
        {
            s[i] = (float)(Tone * Math.Sin(ph) + Noise * (rnd.NextDouble() * 2 - 1));
            ph += step; if (ph > 2 * Math.PI) ph -= 2 * Math.PI;
        }
        return s;
    }

    private static float[] Slice(float[] sig, long start)
    {
        var b = new float[Block * Ch];
        for (int i = 0; i < Block; i++)
        {
            int idx = (int)Math.Clamp(start + i, 0, sig.Length - 1);
            for (int c = 0; c < Ch; c++) b[i * Ch + c] = sig[idx];
        }
        return b;
    }

    private static float[] SliceInterp(float[] sig, double start, int frames)
    {
        var b = new float[frames * Ch];
        for (int i = 0; i < frames; i++)
        {
            double idx = start + i;
            float v;
            if (idx <= 0) v = 0f;
            else
            {
                int i0 = (int)Math.Floor(idx);
                if (i0 >= sig.Length - 1) v = sig[^1];
                else { double f = idx - i0; v = (float)(sig[i0] * (1 - f) + sig[i0 + 1] * f); }
            }
            for (int c = 0; c < Ch; c++) b[i * Ch + c] = v;
        }
        return b;
    }
}
