using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WenBusRouter;

/// <summary>
/// Source-switch prototype.
///
/// The question it answers: when the router stops forwarding from capture endpoint A
/// and starts forwarding from capture endpoint B, how long is the hole in the render
/// stream, and is there a click at the seam?
///
/// That is exactly the mechanism a fail-open path needs. If the DSP client (WEN)
/// disappears, the router has to keep rendering from a fallback tap without the
/// listener hearing a break. The D-2 requirement ("no silence when WEN exits") is
/// therefore a claim about the numbers this mode prints.
///
/// Modes
///   warm : B is opened and kept streaming before the switch (standby tap)
///   cold : B is opened at the instant of the switch (measures device-open latency)
///
/// Measurement note. This machine's MOTU "Loopback" capture carries a broadband noise
/// floor of about -34 dBFS even when nothing is playing (measured, see the stage
/// report), so absolute sample-to-sample steps say nothing about a seam click. The click
/// metric here is therefore a broadband burst level at 4 kHz in 10 ms windows, compared
/// against the same metric measured away from the seam. Everything is real audio on real
/// endpoints: a separate process plays a tone, this process forwards it, and the rendered
/// stream is dumped and analysed.
/// </summary>
internal static class SwitchTest
{
    public static int Run(Dictionary<string, string> o)
    {
        string aNeedle = Program.ReqOptPublic(o, "source");
        string bNeedle = Program.ReqOptPublic(o, "alt");
        string sinkNeedle = Program.ReqOptPublic(o, "sink");
        double switchAt = Program.DblOptPublic(o, "switch-at", 5.0);
        int seconds = Program.IntOptPublic(o, "seconds", 12);
        int bufferMs = Program.IntOptPublic(o, "buffer-ms", 50);
        int ringMs = Program.IntOptPublic(o, "ring-ms", 250);
        int prefillMs = Program.IntOptPublic(o, "prefill-ms", 0);
        int xfadeMs = Program.IntOptPublic(o, "xfade-ms", 0);
        double freq = Program.DblOptPublic(o, "freq", 440);
        double probeHz = Program.DblOptPublic(o, "probe-hz", 4000);
        string kind = (o.TryGetValue("kind", out var kv) && kv != "true") ? kv.ToLowerInvariant() : "warm";
        string dumpPath = (o.TryGetValue("dump-wav", out var dp) && dp != "true") ? dp : "";

        if (kind != "warm" && kind != "cold")
            throw new InvalidOperationException("--kind must be 'warm' or 'cold'");
        if (switchAt <= 1.0 || switchAt >= seconds - 1)
            throw new InvalidOperationException("--switch-at must be > 1 s and leave at least 1 s of tail");

        var srcA = Endpoints.Find(EDataFlow.Capture, aNeedle);
        var srcB = Endpoints.Find(EDataFlow.Capture, bNeedle);
        var sink = Endpoints.Find(EDataFlow.Render, sinkNeedle);

        Log.Write($"SWITCH kind={kind} A='{srcA.Name}' B='{srcB.Name}' sink='{sink.Name}'");
        Log.Write($"SWITCH plan: switch at t={switchAt:0.000}s, run {seconds}s, ring {ringMs} ms, " +
                  $"device buffer {bufferMs} ms, xfade {xfadeMs} ms, tone {freq:0} Hz, click probe {probeHz:0} Hz");

        var capA = SharedStream.Open(srcA.Device, capture: true, bufferMs, "A");
        SharedStream? capB = kind == "warm" ? SharedStream.Open(srcB.Device, capture: true, bufferMs, "B") : null;
        SharedStream? ren = null;

        try
        {
            ren = SharedStream.Open(sink.Device, capture: false, bufferMs, "sink");

            Log.Write($"SWITCH A fmt {capA.Format.Describe()} buffer={capA.BufferFrames} fr");
            if (capB != null) Log.Write($"SWITCH B fmt {capB.Format.Describe()} buffer={capB.BufferFrames} fr");
            Log.Write($"SWITCH sink fmt {ren.Format.Describe()} buffer={ren.BufferFrames} fr");

            int dstCh = ren.Format.Channels;
            int dstRate = ren.Format.SampleRate;
            var ring = new FloatRing(Math.Max(dstRate * ringMs / 1000, 1024), dstCh);

            // ---- shared state between producer / render threads -----------------
            long producedFrames = 0;
            long renderedFrames = 0;
            long underrunFrames = 0, underrunEvents = 0;
            long droppedFrames = 0, zeroRunFrames = 0;
            int maxRing = 0, minRingAfterSwitch = int.MaxValue;
            double renderWallSec = 0;

            long switchFrame = -1;
            double switchWallSec = -1;
            double renderStartSec = 0;
            double disposeMs = -1, openMs = -1;
            double tapCorr = double.NaN, tapResidual = double.NaN;
            bool switched = false;
            SharedStream active = capA;

            // rolling mono history of both taps, used to judge the relative latency between
            // the two taps before we blame the seam for a click
            var aHist = new List<float>(dstRate * 2);
            var bHist = new List<float>(dstRate * 2);

            var outMono = new List<float>(dstRate * Math.Max(seconds, 1));
            var dump = dumpPath.Length > 0 ? new WavWriter(dumpPath, dstRate, dstCh) : null;
            var dumpGate = new object();

            long fadeOutPivot = (long)(switchAt * dstRate);
            long fadeFrames = (long)xfadeMs * dstRate / 1000;
            long fadeInPivot = -1;

            // Pre-fill: the ring only holds what the capture device has delivered, so in
            // steady state its occupancy equals one device buffer no matter how large it is
            // sized. Delaying the first render block lets it accumulate real margin.
            long prefillFrames = (long)prefillMs * dstRate / 1000;
            int prefillAchieved = 0;
            bool prefilled = prefillFrames <= 0;

            var sw = Stopwatch.StartNew();

            // ---- producer: reads the active tap, writes dst-format frames to ring --
            var producer = new Thread(() =>
            {
                int srcCh = capA.Format.Channels;
                var raw = new float[0];
                var mapped = new float[0];
                var resampled = new float[0];
                var s16 = new short[0];
                var s32 = new int[0];
                var rs = new LinearResampler(dstCh, capA.Format.SampleRate, dstRate);

                var braw = new float[0];
                var bs16 = new short[0];
                var bs32 = new int[0];

                while (!Program._stop && sw.Elapsed.TotalSeconds < seconds)
                {
                    // ---------------- scheduled switch, executed on this thread
                    if (!switched && sw.Elapsed.TotalSeconds >= switchAt)
                    {
                        if (kind == "warm") CompareTaps(aHist, bHist, out tapCorr, out tapResidual);

                        double t0 = sw.Elapsed.TotalMilliseconds;
                        if (kind == "cold")
                        {
                            capA.Dispose();
                            disposeMs = sw.Elapsed.TotalMilliseconds - t0;
                            double t1 = sw.Elapsed.TotalMilliseconds;
                            var fresh = SharedStream.Open(srcB.Device, capture: true, bufferMs, "B(cold)");
                            openMs = sw.Elapsed.TotalMilliseconds - t1;
                            active = fresh;
                            srcCh = fresh.Format.Channels;
                            rs = new LinearResampler(dstCh, fresh.Format.SampleRate, dstRate);
                        }
                        else
                        {
                            active = capB!;
                            openMs = sw.Elapsed.TotalMilliseconds - t0;
                        }

                        switched = true;
                        switchFrame = producedFrames;
                        switchWallSec = sw.Elapsed.TotalSeconds;
                        fadeInPivot = producedFrames;
                        Log.Write($"SWITCH[{kind}] took over at t={switchWallSec:0.000}s " +
                                  $"open={openMs:0.0} ms ring={ring.Count}fr " +
                                  $"tapCorr={tapCorr:0.0000} residual={tapResidual:0.00000}");
                        continue;
                    }

                    // ---------------- keep the standby tap drained and recorded
                    if (kind == "warm" && !switched && capB != null)
                    {
                        DrainMono(capB, bHist, ref braw, ref bs16, ref bs32);
                        TrimHist(bHist, dstRate * 2);
                    }

                    var cur = active;
                    if (cur == null) { Thread.Sleep(1); continue; }

                    if (Native.WaitForSingleObject(cur.EventHandle, 200) != 0) continue;

                    cur.Capture!.GetNextPacketSize(out uint packet);
                    while (packet > 0 && !Program._stop)
                    {
                        int hr = cur.Capture.GetBuffer(out IntPtr p, out uint frames, out uint flags,
                                                       out _, out _);
                        if (hr != 0) break;

                        int n = (int)frames;
                        int needRaw = n * srcCh;
                        if (raw.Length < needRaw)
                        {
                            raw = new float[needRaw];
                            s16 = new short[needRaw];
                            s32 = new int[needRaw];
                        }

                        if ((flags & AudioConst.BUFFERFLAGS_SILENT) != 0) Array.Clear(raw, 0, needRaw);
                        else SampleConvert.ToFloat(p, n, cur.Format, raw, s16, s32);
                        cur.Capture.ReleaseBuffer(frames);

                        int needMap = n * dstCh;
                        if (mapped.Length < needMap) mapped = new float[needMap];
                        SampleConvert.MapChannels(raw, n, srcCh, mapped, dstCh);

                        int outFrames = rs.Process(mapped, n, ref resampled);

                        // amplitude envelope: fade A out before the seam and B in after it
                        if (fadeFrames > 0 && resampled.Length >= outFrames * dstCh)
                        {
                            for (int i = 0; i < outFrames; i++)
                            {
                                long f = producedFrames + i;
                                double g = 1.0;
                                if (!switched)
                                {
                                    long start = fadeOutPivot - fadeFrames;
                                    if (f >= start && f < fadeOutPivot)
                                        g = (fadeOutPivot - f) / (double)fadeFrames;
                                }
                                else if (fadeInPivot >= 0)
                                {
                                    long end = fadeInPivot + fadeFrames;
                                    if (f < end) g = (f - fadeInPivot) / (double)fadeFrames;
                                }
                                if (g >= 1.0) continue;
                                if (g < 0) g = 0;
                                for (int c = 0; c < dstCh; c++) resampled[i * dstCh + c] *= (float)g;
                            }
                        }

                        int written = ring.Write(resampled, outFrames);
                        producedFrames += outFrames;
                        if (written < outFrames) droppedFrames += outFrames - written;

                        if (!switched) AppendMono(aHist, raw, n, srcCh);
                        cur.Capture.GetNextPacketSize(out packet);
                    }

                    if (!switched) TrimHist(aHist, dstRate * 2);
                }
            }) { IsBackground = true, Name = "switch-producer" };

            // ---- render: drains the ring into the device, logs holes --------------
            var render = new Thread(() =>
            {
                var block = new float[0];
                var s16 = new short[0];
                int run = 0;
                var renderSw = new Stopwatch();

                while (!Program._stop && sw.Elapsed.TotalSeconds < seconds)
                {
                    // hold the first block until the ring has accumulated the requested
                    // margin; the device plays silence in the meantime, which is exactly
                    // the latency we are deliberately trading for a fail-open cushion
                    if (!prefilled)
                    {
                        if (ring.Count < prefillFrames) { Thread.Sleep(1); continue; }
                        prefilled = true;
                        prefillAchieved = ring.Count;
                        Log.Write($"SWITCH prefill reached {prefillAchieved} fr " +
                                  $"({prefillAchieved / (double)dstRate * 1000:0.0} ms) at t={sw.Elapsed.TotalSeconds:0.000}s");
                    }

                    if (Native.WaitForSingleObject(ren.EventHandle, 200) != 0) continue;

                    ren.Client.GetCurrentPadding(out uint padding);
                    uint avail = ren.BufferFrames - padding;
                    if (avail == 0) continue;

                    if (!renderSw.IsRunning) { renderSw.Start(); renderStartSec = sw.Elapsed.TotalSeconds; }

                    int n = (int)avail;
                    int need = n * dstCh;
                    if (block.Length < need) { block = new float[need]; s16 = new short[need]; }

                    int got = ring.Read(block, n);
                    if (got < n)
                    {
                        Array.Clear(block, got * dstCh, (n - got) * dstCh);
                        underrunFrames += n - got;
                        underrunEvents++;
                    }

                    int occ = ring.Count;
                    if (occ > maxRing) maxRing = occ;
                    if (switched && occ < minRingAfterSwitch) minRingAfterSwitch = occ;

                    ren.Render!.GetBuffer(avail, out IntPtr p);
                    SampleConvert.FromFloat(block, p, n, ren.Format, s16);
                    ren.Render.ReleaseBuffer(avail, 0);
                    renderedFrames += n;

                    // hard-gap detector, counted in FRAMES. Exact 0.0 in every channel can
                    // only come from the Array.Clear above (a fade touches zero for one frame).
                    for (int i = 0; i < n; i++)
                    {
                        bool zero = true;
                        for (int c = 0; c < dstCh; c++)
                            if (block[i * dstCh + c] != 0f) { zero = false; break; }
                        if (zero) { run++; if (run > zeroRunFrames) zeroRunFrames = run; }
                        else run = 0;
                    }

                    for (int i = 0; i < n; i++)
                    {
                        float s = 0;
                        for (int c = 0; c < dstCh; c++) s += block[i * dstCh + c];
                        outMono.Add(s / dstCh);
                    }

                    if (dump != null) { lock (dumpGate) dump.Write(block, n); }
                }

                if (renderSw.IsRunning) { renderSw.Stop(); renderWallSec = renderSw.Elapsed.TotalSeconds; }
            }) { IsBackground = true, Name = "switch-render" };

            producer.Start();
            render.Start();

            double last = 0;
            while (!Program._stop && sw.Elapsed.TotalSeconds < seconds)
            {
                Thread.Sleep(100);
                double t = sw.Elapsed.TotalSeconds;
                if (t - last >= 1.0)
                {
                    last = t;
                    Log.Write($"SWITCH t={t:0.0}s prod={producedFrames} rend={renderedFrames} " +
                              $"ring={ring.Count}/{ring.Capacity} under={underrunEvents}({underrunFrames}fr) " +
                              $"drop={droppedFrames}{(switched ? "" : "  [pre-switch]")}");
                }
            }

            sw.Stop();
            Program._stop = true;
            producer.Join(1500);
            render.Join(1500);

            lock (dumpGate) dump?.Dispose();

            double elapsed = sw.Elapsed.TotalSeconds;
            double rate = dstRate;
            double audioSec = renderedFrames / rate;
            double wallSec = renderWallSec > 0 ? renderWallSec : elapsed;

            // ---------------- offline analysis of the rendered stream ------------
            // The dump's time axis starts at the FIRST RENDER BLOCK, which is not the process
            // start once --prefill-ms is used. Every timestamp below is in dump time.
            var mono = CollectionsMarshal.AsSpan(outMono);
            double switchSec = switchWallSec >= 0 ? switchWallSec - renderStartSec : switchAt;
            double totalSec = mono.Length / rate;

            double refDb = MedianWindowDb(mono, dstRate, freq, 0.5, Math.Max(0.6, switchSec - 0.3));
            // Startup is excluded: the first blocks are necessarily zeros while the ring fills.
            double dipAnyMs = LongestDipMs(mono, dstRate, freq, refDb, 20.0, 0.5, totalSec);
            double dipSeamMs = LongestDipMs(mono, dstRate, freq, refDb, 20.0,
                                            Math.Max(0.5, switchSec - 0.2), Math.Min(totalSec, switchSec + 0.4));

            // The splice does not land where the switch was commanded: the ring and the device
            // buffer still hold the outgoing tap, so the incoming tap is first heard a few
            // hundred ms later. Search a window for it instead of assuming a position.
            double searchFrom = Math.Max(0.6, switchSec - 0.1);
            double searchTo = Math.Min(totalSec - 0.1, switchSec + 0.4);
            var (seamStep, seamAt, seamPct, fileStepMax) = StepProfile(mono, dstRate, searchFrom, searchTo);

            double burstSplice = BurstDb(mono, dstRate, probeHz,
                                         Math.Max(0, seamAt - 0.02), Math.Min(totalSec, seamAt + 0.05));
            double burstFar = BurstDb(mono, dstRate, probeHz, 1.0, Math.Max(1.5, switchSec - 0.5));

            Log.Write("=== SWITCH SUMMARY ===");
            Log.Write($"kind / xfade       : {kind} / {xfadeMs} ms");
            Log.Write($"loop wall          : {elapsed:0.000} s   render active: {wallSec:0.000} s");
            Log.Write($"produced / rendered: {producedFrames} / {renderedFrames} frames " +
                      $"({producedFrames / rate:0.000} s / {audioSec:0.000} s @ {dstRate})");
            Log.Write($"written / wall     : {audioSec / wallSec:0.000000}x  " +
                      $"(>1 expected: render writes ahead of playback by about one device buffer)");
            Log.Write($"prefill            : asked {prefillMs} ms, reached {prefillAchieved / rate * 1000:0.0} ms");
            Log.Write($"switch commanded   : t={switchSec:0.000}s (dump time)  produced-frame {switchFrame}");
            Log.Write(kind == "cold"
                ? $"switch cost        : dispose {disposeMs:0.0} ms + open {openMs:0.0} ms = {disposeMs + openMs:0.0} ms"
                : $"switch cost        : {openMs:0.0} ms (standby tap already streaming, pointer swap only)");
            Log.Write($"underruns          : {underrunEvents} events / {underrunFrames} frames " +
                      $"({underrunFrames / rate * 1000:0.0} ms)");
            Log.Write($"hard zero run      : {zeroRunFrames} frames ({zeroRunFrames / rate * 1000:0.0} ms)");
            Log.Write($"dropped (ring full): {droppedFrames} frames ({droppedFrames / rate * 1000:0.0} ms)");
            Log.Write($"ring after switch  : min {minRingAfterSwitch} fr " +
                      $"({(minRingAfterSwitch == int.MaxValue ? 0 : minRingAfterSwitch) / rate * 1000:0.0} ms), " +
                      $"peak {maxRing} fr ({maxRing / rate * 1000:0.0} ms) of {ring.Capacity}");
            Log.Write($"tap A vs B         : tail-aligned corr {tapCorr:0.0000}, residual {tapResidual:0.00000} " +
                      "(offset not resolved: the two streams are not sample-aligned)");
            Log.Write($"tone level pre-sw  : {refDb:0.0} dBFS (50 ms windows, median)");
            Log.Write($"tone dip anywhere  : {dipAnyMs:0.0} ms (t>=0.5s, below {refDb - 20:0.0} dBFS)");
            Log.Write($"tone dip at seam   : {dipSeamMs:0.0} ms (switch -0.2..+0.4 s) " +
                      "(a phase splice also lowers this: cross-check hard zero run)");
            Log.Write($"splice step        : {seamStep:0.00000} ({20 * Math.Log10(Math.Max(seamStep, 1e-9)):0.0} dBFS) " +
                      $"at t={seamAt:0.000}s = {seamPct:0.0}th pct of this file's 60 ms windows " +
                      $"(file max {fileStepMax:0.00000})  " +
                      $"{(seamPct >= 95 ? "<-- CLICK: top 5% of the file" : "<-- within the source's own range")}");
            Log.Write($"burst {probeHz:0} Hz at splice : {burstSplice:0.0} dBFS vs {burstFar:0.0} dBFS away " +
                      $"({burstSplice - burstFar:+0.0;-0.0} dB)  " +
                      $"{(burstSplice - burstFar < 3 ? "< 3 dB: masked by source noise, click NOT MEASURABLE here" : "excess broadband energy")}");
            Log.Write($"cpu (process)      : {Process.GetCurrentProcess().TotalProcessorTime.TotalMilliseconds / elapsed:0.0} ms/s");
            if (dumpPath.Length > 0) Log.Write($"dump wav           : {dumpPath}");

            return 0;
        }
        finally
        {
            ren?.Dispose();
            capB?.Dispose();
            capA.Dispose();
        }
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Reads every pending packet of a capture stream and appends its mono mix.</summary>
    private static void DrainMono(SharedStream s, List<float> hist,
                                  ref float[] raw, ref short[] s16, ref int[] s32)
    {
        int ch = s.Format.Channels;
        s.Capture!.GetNextPacketSize(out uint packet);
        while (packet > 0)
        {
            if (s.Capture.GetBuffer(out IntPtr p, out uint frames, out uint flags, out _, out _) != 0) break;
            int n = (int)frames;
            int need = n * ch;
            if (raw.Length < need) { raw = new float[need]; s16 = new short[need]; s32 = new int[need]; }

            if ((flags & AudioConst.BUFFERFLAGS_SILENT) != 0) Array.Clear(raw, 0, need);
            else SampleConvert.ToFloat(p, n, s.Format, raw, s16, s32);
            s.Capture.ReleaseBuffer(frames);

            AppendMono(hist, raw, n, ch);
            s.Capture.GetNextPacketSize(out packet);
        }
    }

    private static void AppendMono(List<float> hist, float[] interleaved, int frames, int ch)
    {
        for (int i = 0; i < frames; i++)
        {
            float sum = 0;
            for (int c = 0; c < ch; c++) sum += interleaved[i * ch + c];
            hist.Add(sum / ch);
        }
    }

    private static void TrimHist(List<float> hist, int keep)
    {
        if (hist.Count > keep * 2) hist.RemoveRange(0, hist.Count - keep);
    }

    /// <summary>
    /// Correlation of the two taps over their most recent common window, aligned by tail.
    /// Two capture streams opened separately on the same device are NOT sample-aligned, so a
    /// strong negative correlation here means the taps sit near antiphase and a bare pointer
    /// swap will splice a full-amplitude step.
    /// </summary>
    private static void CompareTaps(List<float> a, List<float> b, out double corr, out double residual)
    {
        corr = double.NaN; residual = double.NaN;

        int n = Math.Min(a.Count, b.Count);
        n = Math.Min(n, 24000);                       // 0.5 s @ 48 kHz
        if (n < 2400) return;

        int ao = a.Count - n, bo = b.Count - n;
        double sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0, acc = 0;
        for (int i = 0; i < n; i++)
        {
            double x = a[ao + i], y = b[bo + i];
            sa += x; sb += y; saa += x * x; sbb += y * y; sab += x * y;
            double d = x - y;
            acc += d * d;
        }
        double va = saa - sa * sa / n;
        double vb = sbb - sb * sb / n;
        corr = (va > 1e-12 && vb > 1e-12) ? (sab - sa * sb / n) / Math.Sqrt(va * vb) : double.NaN;
        residual = Math.Sqrt(acc / n);
    }

    /// <summary>
    /// Splice step profile. The source on this machine carries its own transients up to about
    /// -23 dBFS, so an absolute step threshold says nothing. What discriminates is where the
    /// seam window sits inside the file's own distribution of 60 ms maximum steps: a splice
    /// that lands in the top few percent of that distribution is a discontinuity the source
    /// did not produce by itself.
    /// </summary>
    private static (double Step, double At, double Pct, double FileMax) StepProfile(
        ReadOnlySpan<float> mono, int rate, double fromSec, double toSec)
    {
        int win = rate * 60 / 1000;
        var vals = new List<(double Step, double At)>();
        for (int off = 0; off + win < mono.Length; off += win)
        {
            double mx = 0;
            for (int i = off + 1; i < off + win; i++)
            {
                double d = Math.Abs(mono[i] - mono[i - 1]);
                if (d > mx) mx = d;
            }
            vals.Add((mx, off / (double)rate));
        }
        if (vals.Count == 0) return (double.NaN, double.NaN, double.NaN, double.NaN);

        double fileMax = vals.Max(v => v.Step);
        var seam = vals.Where(v => v.At >= fromSec && v.At <= toSec).ToList();
        if (seam.Count == 0) return (double.NaN, double.NaN, double.NaN, fileMax);
        var best = seam.OrderByDescending(v => v.Step).First();
        double pct = 100.0 * vals.Count(v => v.Step < best.Step) / vals.Count;
        return (best.Step, best.At, pct, fileMax);
    }

    /// <summary>Median tone level over 50 ms windows in [fromSec, toSec].</summary>
    private static double MedianWindowDb(ReadOnlySpan<float> mono, int rate, double freq,
                                         double fromSec, double toSec)
    {
        int win = rate / 20;                          // 50 ms — integer cycles for 440 Hz
        int from = (int)(fromSec * rate), to = (int)(toSec * rate);
        var vals = new List<double>();
        for (int off = from; off + win <= to && off + win <= mono.Length; off += win)
            vals.Add(Goertzel.ToneDbFs(mono.Slice(off, win), rate, freq));
        if (vals.Count == 0) return double.NaN;
        vals.Sort();
        return vals[vals.Count / 2];
    }

    /// <summary>Longest run of consecutive 50 ms windows whose tone level is under threshold.</summary>
    private static double LongestDipMs(ReadOnlySpan<float> mono, int rate, double freq,
                                       double refDb, double dropDb, double fromSec, double toSec)
    {
        if (double.IsNaN(refDb)) return double.NaN;
        int win = rate / 20;
        int from = Math.Max(0, (int)(fromSec * rate));
        int to = Math.Min(mono.Length, (int)(toSec * rate));
        double limit = refDb - dropDb;
        int run = 0, best = 0;
        for (int off = from; off + win <= to; off += win)
        {
            double db = Goertzel.ToneDbFs(mono.Slice(off, win), rate, freq);
            if (db < limit) { run++; if (run > best) best = run; }
            else run = 0;
        }
        return best * 1000.0 / 20.0;
    }

    /// <summary>
    /// Peak broadband level at <paramref name="probeHz"/> over 10 ms windows.
    /// A click is a step, and a step is broadband, so it raises this even though the
    /// low-frequency part of the spectrum is dominated by the machine's noise floor.
    /// </summary>
    private static double BurstDb(ReadOnlySpan<float> mono, int rate, double probeHz,
                                  double fromSec, double toSec)
    {
        int win = rate / 100;                         // 10 ms
        int from = Math.Max(0, (int)(fromSec * rate));
        int to = Math.Min(mono.Length, (int)(toSec * rate));
        double mx = double.NaN;
        for (int off = from; off + win <= to; off += win)
        {
            double db = Goertzel.ToneDbFs(mono.Slice(off, win), rate, probeHz);
            if (double.IsNaN(mx) || db > mx) mx = db;
        }
        return mx;
    }
}
