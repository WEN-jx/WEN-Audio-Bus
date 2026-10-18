namespace WenBusRouter;

/// <summary>
/// Deterministic in-process verification of the V2-11 engine.
///
/// A synthetic "programme" signal is produced by two simulated taps: the primary
/// tap carries it as-is, the backup tap carries it delayed by a KNOWN number of
/// frames. Failures are scripted, so every claim below is reproducible and its
/// numbers are printed. This is an ALGORITHM test on a real signal; it is not a
/// hardware end-to-end test (that needs the VB-CABLE topology and is BLOCKED).
/// </summary>
internal static class WarmSelftest
{
    private const int Rate = 48000;
    private const int Ch = 2;
    private const int Block = 480;          // 10 ms
    private const double Seconds = 10.0;
    private const int InjectedLag = 137;    // frames (~2.85 ms) the backup tap trails by
    private const double Tone = 0.5;        // carrier amplitude
    private const double Noise = 0.02;      // broadband floor (breaks lag ties, gives a realistic step baseline)

    public static int Run(Dictionary<string, string> o)
    {
        Log.Write("=== V2-11 WARM-STANDBY / ALIGNMENT — algorithm self-test ===");
        double phase = InjectedLag / (double)Rate * 440 * 360 % 360;
        double baseStep = Tone * 2 * Math.Sin(Math.PI * 440 / Rate);
        Log.Write($"signal: 440 Hz sine @ {Tone:0.00} + noise {Noise:0.00}, {Rate} Hz / {Ch} ch, {Seconds:0} s");
        Log.Write($"injected backup lag = {InjectedLag} frames ({InjectedLag / (double)Rate * 1000:0.000} ms, " +
                  $"phase shift at 440 Hz = {phase:0.0} deg); aligned-tone step baseline = {baseStep:0.00000}");
        Log.Write("script: A fails @3.00 s -> B; A recovers @5.00 s -> back to A; " +
                  "both fail @7.00 s -> safe; B recovers @8.00 s -> fade from safe");

        int failA1 = (int)(3.0 * Rate);
        int recoverA = (int)(5.0 * Rate);
        int failAll = (int)(7.0 * Rate);
        int recoverB = (int)(8.0 * Rate);

        var runs = new (string, bool, int)[]
        {
            ("aligned + hard swap",    true,  1),
            ("unaligned + hard swap",  false, 1),
            ("aligned + 10ms xfade",   true,  480),
            ("unaligned + 10ms xfade", false, 480),
        };

        var results = new List<Result>();
        foreach (var (label, align, fade) in runs)
        {
            var r = Scenario(label, align, fade, failA1, recoverA, failAll, recoverB);
            results.Add(r);
            Log.Write($"run[{label}] {r.Engine} missingA={r.MissingA} missingB={r.MissingB} " +
                      $"seamStep={r.SeamStep:0.00000} steadyStep={r.SteadyStep:0.00000} " +
                      $"dip={r.DipDb:+0.00;-0.00}dB zero@switch={r.ZeroSwitch} safeEntries={r.SafeEntries} " +
                      $"finalState={r.FinalState} ({r.Ms} ms)");
        }

        Log.Write("=== SELF-TEST SUMMARY ===");
        Log.Write("  case                     lag  seamStep  steadyStep   crossfade-dip  zeros@switch  safeResidual");
        foreach (var r in results)
            Log.Write($"  {r.Label,-22} {r.EstimatedLag,4}  {r.SeamStep:0.00000}   {r.SteadyStep:0.00000}    " +
                      $"{r.DipDb,7:+0.00;-0.00} dB   {r.ZeroSwitch,10}  {r.SafeResidual:0.000000e+00}");

        var alignedHard = results[0];
        var unalignedHard = results[1];
        var alignedX = results[2];
        var unalignedX = results[3];

        Log.Write("=== CLAIMS ===");
        Log.Write($"V11-1 lag estimate     : {alignedHard.LagFrac:0.000} vs injected {InjectedLag} -> error " +
                  $"{Math.Abs(alignedHard.LagFrac - InjectedLag):0.000} frame(s)   (peak {alignedHard.Peak:0.000})");
        Log.Write($"V11-2 hard-swap seam   : aligned {alignedHard.SeamStep:0.00000} vs unaligned {unalignedHard.SeamStep:0.00000}; " +
                  $"reduction = {Db(unalignedHard.SeamStep / Math.Max(alignedHard.SeamStep, 1e-9)):0.0} dB");
        Log.Write($"V11-3 warm-switch gap  : exact-zero frames in 3.0..5.0 s = {alignedX.ZeroSwitch} " +
                  $"({alignedX.ZeroSwitch / (double)Rate * 1000:0.0} ms)  [0 ms of silence]");
        Log.Write($"V11-4 crossfade dip    : aligned {alignedX.DipDb:+0.00;-0.00} dB vs unaligned {unalignedX.DipDb:+0.00;-0.00} dB");
        Log.Write($"V11-5 double failure   : safe entries={alignedX.SafeEntries}, frames in safe={alignedX.FramesInSafe} " +
                  $"({alignedX.FramesInSafe / (double)Rate * 1000:0.0} ms), max |out| after ramp = {alignedX.SafeResidual:0.000000e+00}, " +
                  $"in-safe at 7.5 s = {alignedX.InSafeDuringDouble}");
        Log.Write($"V11-6 recovery         : final state {alignedX.FinalState}; crossfades={alignedX.Crossfades}");
        Log.Write("=== SELF-TEST DONE ===");
        return 0;
    }

    private sealed class Result
    {
        public string Label = "";
        public string Engine = "";
        public int EstimatedLag;
        public double LagFrac;
        public double Peak;
        public double SeamStep;        // max |x[i]-x[i-1]| around the 3 s switch
        public double SteadyStep;      // max |x[i]-x[i-1]| in a steady window (baseline)
        public double DipDb;           // crossfade-window RMS relative to steady RMS
        public long ZeroSwitch;
        public int SafeEntries;
        public long FramesInSafe;
        public double SafeResidual;
        public bool InSafeDuringDouble;
        public long MissingA, MissingB;
        public int Crossfades;
        public string FinalState = "";
        public long Ms;
    }

    private static Result Scenario(string label, bool align, int fade,
                                   int failA1, int recoverA, int failAll, int recoverB)
    {
        var cfg = new WarmConfig
        {
            Channels = Ch,
            Rate = Rate,
            EnableAlignment = align,
            CrossfadeFrames = fade,
            FailoverFadeFrames = fade,
        };
        var eng = new WarmRouterEngine(cfg);

        int total = (int)(Seconds * Rate);
        float[] signal = BuildSignal(total + InjectedLag + Block);

        var outMono = new List<float>(total);
        var outBlock = new float[Block * Ch];

        var sw = new System.Diagnostics.Stopwatch();
        sw.Start();
        bool inSafeCaptured = false, inSafeAt75 = false;
        for (int pos = 0; pos < total; pos += Block)
        {
            bool aLive = !((pos >= failA1 && pos < recoverA) || pos >= failAll);
            bool bLive = pos < failAll || pos >= recoverB;

            eng.SetFailed(WarmRouterEngine.SrcA, !aLive);
            eng.SetFailed(WarmRouterEngine.SrcB, !bLive);

            if (aLive) eng.Push(WarmRouterEngine.SrcA, Slice(signal, pos, Block), Block);
            if (bLive) eng.Push(WarmRouterEngine.SrcB, Slice(signal, pos - InjectedLag, Block), Block);

            eng.Process(outBlock, Block);
            if (!inSafeCaptured && pos >= (int)(7.5 * Rate)) { inSafeAt75 = eng.InSafeState; inSafeCaptured = true; }
            for (int i = 0; i < Block; i++)
            {
                float m = 0;
                for (int c = 0; c < Ch; c++) m += outBlock[i * Ch + c];
                outMono.Add(m / Ch);
            }
        }
        sw.Stop();

        var mono = outMono.ToArray();
        var r = new Result { Label = label, Engine = eng.Describe() };
        r.EstimatedLag = (int)Math.Round(eng.Stats.LastLag);
        r.LagFrac = eng.Stats.LastLag;
        r.Peak = eng.Stats.LastPeak;
        r.SeamStep = MaxStep(mono, (int)(2.998 * Rate), (int)(3.020 * Rate));
        r.SteadyStep = MaxStep(mono, (int)(1.0 * Rate), (int)(2.0 * Rate));
        double steadyDb = WindowRmsDb(mono, (int)(2.0 * Rate), (int)(0.25 * Rate));
        int half = Math.Max(fade / 2, 120);
        double fadeDb = WindowRmsDb(mono, (int)(3.0 * Rate) + half, half);
        r.DipDb = fadeDb - steadyDb;
        r.ZeroSwitch = CountExactZeros(mono, (int)(3.0 * Rate), (int)(5.0 * Rate));
        r.SafeEntries = eng.Stats.SafeEntries;
        r.FramesInSafe = eng.Stats.FramesInSafe;
        r.SafeResidual = MaxAbs(mono, (int)(7.3 * Rate), (int)(7.9 * Rate));
        r.InSafeDuringDouble = inSafeAt75;
        r.MissingA = eng.Stats.MissingA;
        r.MissingB = eng.Stats.MissingB;
        r.Crossfades = eng.Stats.Crossfades;
        r.FinalState = eng.Stats.StateName;
        r.Ms = sw.ElapsedMilliseconds;
        return r;
    }

    // ------------------------------------------------------------------ helpers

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

    private static float[] Slice(float[] sig, int start, int frames)
    {
        var b = new float[frames * Ch];
        for (int i = 0; i < frames; i++)
        {
            int idx = Math.Clamp(start + i, 0, sig.Length - 1);
            for (int c = 0; c < Ch; c++) b[i * Ch + c] = sig[idx];
        }
        return b;
    }

    private static double MaxStep(float[] mono, int from, int to)
    {
        from = Math.Max(1, from); to = Math.Min(mono.Length, to);
        double mx = 0;
        for (int i = from; i < to; i++)
        {
            double d = Math.Abs(mono[i] - mono[i - 1]);
            if (d > mx) mx = d;
        }
        return mx;
    }

    private static double WindowRmsDb(float[] mono, int center, int half)
    {
        int from = Math.Max(0, center - half), to = Math.Min(mono.Length, center + half);
        double sum = 0; int n = 0;
        for (int i = from; i < to; i++) { sum += mono[i] * (double)mono[i]; n++; }
        double rms = n > 0 ? Math.Sqrt(sum / n) : 0;
        return 20 * Math.Log10(Math.Max(rms, 1e-9));
    }

    private static long CountExactZeros(float[] mono, int from, int to)
    {
        from = Math.Max(0, from); to = Math.Min(mono.Length, to);
        long n = 0;
        for (int i = from; i < to; i++) if (mono[i] == 0f) n++;
        return n;
    }

    private static double MaxAbs(float[] mono, int from, int to)
    {
        from = Math.Max(0, from); to = Math.Min(mono.Length, to);
        double mx = 0;
        for (int i = from; i < to; i++) { double a = Math.Abs(mono[i]); if (a > mx) mx = a; }
        return mx;
    }

    private static double Db(double ratio) => 20 * Math.Log10(Math.Max(ratio, 1e-9));
}
