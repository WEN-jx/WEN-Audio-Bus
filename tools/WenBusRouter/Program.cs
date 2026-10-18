using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace WenBusRouter;

internal sealed class Endpoint
{
    public string Id = "";
    public string Name = "";
    public EDataFlow Flow;
    public DeviceState State;
    public bool IsDefault;
    public IMMDevice Device = null!;
}

internal static class Endpoints
{
    public static IMMDeviceEnumerator CreateEnumerator()
    {
        var type = Type.GetTypeFromCLSID(AudioConst.CLSID_MMDeviceEnumerator)
                   ?? throw new InvalidOperationException("MMDeviceEnumerator CLSID not resolvable");
        return (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
    }

    public static string IdOf(IMMDevice dev)
    {
        if (dev.GetId(out IntPtr p) != 0 || p == IntPtr.Zero) return "";
        try { return Marshal.PtrToStringUni(p) ?? ""; }
        finally { Marshal.FreeCoTaskMem(p); }
    }

    public static string NameOf(IMMDevice dev)
    {
        try
        {
            if (dev.OpenPropertyStore(AudioConst.STGM_READ, out var ps) != 0 || ps == null)
                return "(no name)";
            try
            {
                var key = AudioConst.PKEY_Device_FriendlyName;
                if (ps.GetValue(ref key, out var pv) != 0) return "(no name)";
                if (pv.vt == 31 && pv.p != IntPtr.Zero)
                    return Marshal.PtrToStringUni(pv.p) ?? "(no name)";
                return "(no name)";
            }
            finally { Marshal.ReleaseComObject(ps); }
        }
        catch (Exception)
        {
            // Property stores of phantom (NOTPRESENT) endpoints can fail; a missing
            // friendly name must never abort enumeration.
            return "(no name)";
        }
    }

    public static List<Endpoint> All(EDataFlow flow)
    {
        IMMDeviceEnumerator en;
        try { en = CreateEnumerator(); }
        catch (Exception ex) { Log.Write($"  STEP create-enumerator {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}"); throw; }

        string defaultId = "";
        try
        {
            int defHr = en.GetDefaultAudioEndpoint(flow, ERole.Console, out var def);
            if (defHr == 0 && def != null)
            {
                defaultId = IdOf(def);
                Marshal.ReleaseComObject(def);
            }
            else Log.Write($"  GetDefaultAudioEndpoint({flow}) -> 0x{defHr:X8}");
        }
        catch (Exception ex) { Log.Write($"  STEP default-endpoint {flow} {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}"); }

        int hr;
        IMMDeviceCollection coll;
        try { hr = en.EnumAudioEndpoints(flow, DeviceState.All, out coll); }
        catch (Exception ex) { Log.Write($"  STEP enum-all {flow} {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}"); hr = ex.HResult; coll = null!; }
        if (hr != 0)
        {
            Log.Write($"  EnumAudioEndpoints({flow}, All) -> 0x{hr:X8}; retrying with ACTIVE only");
            try { hr = en.EnumAudioEndpoints(flow, DeviceState.Active, out coll); }
            catch (Exception ex) { Log.Write($"  STEP enum-active {flow} {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}"); hr = ex.HResult; coll = null!; }
        }
        if (hr != 0) throw new COMException($"EnumAudioEndpoints failed 0x{hr:X8}", hr);

        coll.GetCount(out uint count);
        var list = new List<Endpoint>((int)count);
        for (uint i = 0; i < count; i++)
        {
            if (coll.Item(i, out var dev) != 0) continue;
            dev.GetState(out uint st);
            var state = (DeviceState)st;
            string id = IdOf(dev);
            var ep = new Endpoint
            {
                Device = dev,
                Id = id,
                Flow = flow,
                State = state,
                IsDefault = id.Length > 0 && id == defaultId
            };
            // Only touch the property store of live endpoints: phantom devices can
            // return failing HRESULTs from GetValue and are never selectable anyway.
            ep.Name = (state & DeviceState.Active) != 0 ? NameOf(dev) : "(inactive)";
            list.Add(ep);
        }
        Marshal.ReleaseComObject(coll);
        return list;
    }

    public static Endpoint Find(EDataFlow flow, string needle, bool activeOnly = true)
    {
        var all = All(flow);
        var matches = all.Where(e =>
            (e.State & DeviceState.Active) != 0 || !activeOnly)
            .Where(e => e.Name.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matches.Count == 1) return matches[0];

        var sb = new StringBuilder();
        string flowName = flow == EDataFlow.Render ? "render" : "capture";
        if (matches.Count == 0)
            sb.AppendLine($"no {flowName} endpoint matches '{needle}'");
        else
            sb.AppendLine($"{matches.Count} endpoints match '{needle}' — be more specific:");
        foreach (var e in all)
        {
            string state = (e.State & DeviceState.Active) != 0 ? "ACTIVE" : e.State.ToString();
            sb.AppendLine($"  [{state}] {e.Name}  ({e.Id})");
        }
        throw new InvalidOperationException(sb.ToString());
    }
}

internal sealed class SharedStream : IDisposable
{
    public IAudioClient Client = null!;
    public DeviceFormat Format = null!;
    public IntPtr EventHandle;
    public uint BufferFrames;
    public long DefaultPeriod;
    public long MinPeriod;
    public IAudioCaptureClient? Capture;
    public IAudioRenderClient? Render;

    /// <summary>Read-only format probe: never opens or starts a stream.</summary>
    public static (DeviceFormat Format, long DefaultPeriod) ProbeFormat(IMMDevice dev, string label)
    {
        Guid iid = AudioConst.IID_IAudioClient;
        int hr = dev.Activate(ref iid, AudioConst.CLSCTX_ALL, IntPtr.Zero, out IntPtr pClient);
        if (hr != 0) throw new COMException($"{label}: Activate 0x{hr:X8}", hr);
        var client = (IAudioClient)Marshal.GetObjectForIUnknown(pClient);
        Marshal.Release(pClient);
        try
        {
            hr = client.GetMixFormat(out IntPtr pFmt);
            if (hr != 0) throw new COMException($"{label}: GetMixFormat 0x{hr:X8}", hr);
            var fmt = DeviceFormat.FromPtr(pFmt);
            Marshal.FreeCoTaskMem(pFmt);
            client.GetDevicePeriod(out long def, out _);
            return (fmt, def);
        }
        finally { Marshal.ReleaseComObject(client); }
    }

    public static SharedStream Open(IMMDevice dev, bool capture, int bufferMs, string label)
    {
        var s = new SharedStream();

        Guid iid = AudioConst.IID_IAudioClient;
        int hr = dev.Activate(ref iid, AudioConst.CLSCTX_ALL, IntPtr.Zero, out IntPtr pClient);
        if (hr != 0) throw new COMException($"{label}: Activate(IAudioClient) 0x{hr:X8}", hr);
        s.Client = (IAudioClient)Marshal.GetObjectForIUnknown(pClient);
        Marshal.Release(pClient);

        hr = s.Client.GetMixFormat(out IntPtr pFmt);
        if (hr != 0) throw new COMException($"{label}: GetMixFormat 0x{hr:X8}", hr);
        s.Format = DeviceFormat.FromPtr(pFmt);
        Marshal.FreeCoTaskMem(pFmt);

        s.Client.GetDevicePeriod(out s.DefaultPeriod, out s.MinPeriod);

        long duration = Math.Max((long)bufferMs * 10000L, s.DefaultPeriod);
        uint flags = AudioConst.AUDCLNT_STREAMFLAGS_EVENTCALLBACK;
        hr = s.Client.Initialize(0 /* AUDCLNT_SHAREMODE_SHARED */, flags, duration, 0, s.Format.Raw, IntPtr.Zero);
        if (hr != 0)
            throw new COMException(
                $"{label}: Initialize(shared, {s.Format.Describe()}, {bufferMs} ms) 0x{hr:X8} — " +
                "endpoint refused shared-mode stream", hr);

        s.Client.GetBufferSize(out s.BufferFrames);
        s.EventHandle = Native.CreateEventW(IntPtr.Zero, false, false, IntPtr.Zero);
        if (s.EventHandle == IntPtr.Zero) throw new InvalidOperationException($"{label}: CreateEvent failed");
        s.Client.SetEventHandle(s.EventHandle);

        if (capture)
        {
            Guid gi = AudioConst.IID_IAudioCaptureClient;
            hr = s.Client.GetService(ref gi, out IntPtr pCap);
            if (hr != 0) throw new COMException($"{label}: GetService(Capture) 0x{hr:X8}", hr);
            s.Capture = (IAudioCaptureClient)Marshal.GetObjectForIUnknown(pCap);
            Marshal.Release(pCap);
        }
        else
        {
            Guid gi = AudioConst.IID_IAudioRenderClient;
            hr = s.Client.GetService(ref gi, out IntPtr pRnd);
            if (hr != 0) throw new COMException($"{label}: GetService(Render) 0x{hr:X8}", hr);
            s.Render = (IAudioRenderClient)Marshal.GetObjectForIUnknown(pRnd);
            Marshal.Release(pRnd);
        }

        hr = s.Client.Start();
        if (hr != 0) throw new COMException($"{label}: Start 0x{hr:X8}", hr);
        return s;
    }

    private bool _disposed;

    public void Dispose()
    {
        // Idempotent on purpose: the cold-switch path disposes the outgoing stream on the
        // producer thread, and the outer scope still owns it. Releasing a COM object twice
        // throws, so the guard is load-bearing, not cosmetic.
        if (_disposed) return;
        _disposed = true;

        try { Client?.Stop(); } catch { }
        if (EventHandle != IntPtr.Zero) Native.CloseHandle(EventHandle);
        if (Capture != null) Marshal.ReleaseComObject(Capture);
        if (Render != null) Marshal.ReleaseComObject(Render);
        if (Client != null) Marshal.ReleaseComObject(Client);
        Format?.Free();
    }
}

internal static class Log
{
    private static StreamWriter? _file;
    private static readonly object Gate = new();

    public static void Open(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _file = new StreamWriter(path, append: false, Encoding.UTF8) { AutoFlush = true };
    }

    public static void Write(string line)
    {
        string stamped = $"{DateTime.Now:HH:mm:ss.fff} {line}";
        Console.WriteLine(stamped);
        lock (Gate) _file?.WriteLine(stamped);
    }

    public static void Close()
    {
        lock (Gate) { _file?.Dispose(); _file = null; }
    }
}

internal static class Program
{
    internal static volatile bool _stop;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; _stop = true; };

        var opts = ParseArgs(args);
        string mode =
            opts.TryGetValue("mode", out var m) ? m :
            opts.ContainsKey("tone") ? "tone" :
            opts.ContainsKey("record") ? "record" :
            opts.ContainsKey("run") ? "run" :
            opts.ContainsKey("switchtest") ? "switchtest" :
            opts.ContainsKey("selftest") ? "selftest" :
            opts.ContainsKey("warm-selftest") ? "warm-selftest" :
            opts.ContainsKey("warm-soak") ? "warm-soak" :
            "list";
        Log.Open(opts.TryGetValue("log", out var lp) ? lp : null);

        try
        {
            switch (mode)
            {
                case "list": RunList(); return 0;
                case "tone": RunTone(opts); return 0;
                case "record": RunRecord(opts); return 0;
                case "run": RunRouter(opts); return 0;
                case "switchtest": return SwitchTest.Run(opts);
                case "selftest": RunSelfTest(opts); return 0;
                case "warm-selftest": return WarmSelftest.Run(opts);
                case "warm-soak": return WarmSoak.Run(opts);
                default:
                    Log.Write($"unknown mode '{mode}'");
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Log.Write($"FATAL {ex.GetType().Name}: {ex.Message}");
            Log.Close();
            return 2;
        }
        finally
        {
            Log.Close();
        }
    }

    private static Dictionary<string, string> ParseArgs(string[] args)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) continue;
            string key = args[i][2..];
            string val = (i + 1 < args.Length && !args[i + 1].StartsWith("--")) ? args[++i] : "true";
            d[key] = val;
        }
        return d;
    }

    private static int IntOpt(Dictionary<string, string> o, string k, int def) =>
        o.TryGetValue(k, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var r) ? r : def;

    private static double DblOpt(Dictionary<string, string> o, string k, double def) =>
        o.TryGetValue(k, out var v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var r) ? r : def;

    private static string ReqOpt(Dictionary<string, string> o, string k) =>
        o.TryGetValue(k, out var v) && v != "true" ? v : throw new InvalidOperationException($"missing --{k}");

    // The switch prototype lives in its own file but shares these parsers.
    internal static int IntOptPublic(Dictionary<string, string> o, string k, int def) => IntOpt(o, k, def);
    internal static double DblOptPublic(Dictionary<string, string> o, string k, double def) => DblOpt(o, k, def);
    internal static string ReqOptPublic(Dictionary<string, string> o, string k) => ReqOpt(o, k);

    // ---------------------------------------------------------------- list

    private static void RunList()
    {
        Log.Write("=== WEN Audio Bus Router — endpoint inventory ===");
        foreach (var flow in new[] { EDataFlow.Render, EDataFlow.Capture })
        {
            Log.Write($"--- {(flow == EDataFlow.Render ? "RENDER" : "CAPTURE")} ---");
            List<Endpoint> list;
            try { list = Endpoints.All(flow); }
            catch (Exception ex) { Log.Write($"  enumerate failed: {ex}"); continue; }

            foreach (var e in list)
            {
                bool active = (e.State & DeviceState.Active) != 0;
                if (!active) continue;
                string fmt;
                try
                {
                    var probe = SharedStream.ProbeFormat(e.Device, e.Name);
                    fmt = probe.Format.Describe() + $" / default period {probe.DefaultPeriod / 10000.0:0.0} ms";
                }
                catch (Exception ex) { fmt = "probe failed: " + ex.Message; }
                Log.Write($"  [ACTIVE{(e.IsDefault ? ",DEFAULT" : "")}] {e.Name}");
                Log.Write($"      id   : {e.Id}");
                Log.Write($"      fmt  : {fmt}");
            }
        }
    }

    // ---------------------------------------------------------------- tone

    private static void RunTone(Dictionary<string, string> o)
    {
        string sinkNeedle = ReqOpt(o, "sink");
        double freq = DblOpt(o, "freq", 440);
        int seconds = IntOpt(o, "seconds", 8);
        double gainDb = DblOpt(o, "gain-db", -20);
        int bufferMs = IntOpt(o, "buffer-ms", 50);

        var sink = Endpoints.Find(EDataFlow.Render, sinkNeedle);
        Log.Write($"TONE sink='{sink.Name}' {(sink.IsDefault ? "(default)" : "")} id={sink.Id}");

        using var s = SharedStream.Open(sink.Device, capture: false, bufferMs, "sink");
        Log.Write($"TONE opened: {s.Format.Describe()} buffer={s.BufferFrames} fr period={s.DefaultPeriod / 10000.0:0.0} ms");

        double amp = Math.Pow(10, gainDb / 20.0);
        double phase = 0;
        double step = 2 * Math.PI * freq / s.Format.SampleRate;
        int ch = s.Format.Channels;

        var block = new float[0];
        var scratch16 = new short[0];
        long rendered = 0;
        var sw = Stopwatch.StartNew();

        while (!_stop && sw.Elapsed.TotalSeconds < seconds)
        {
            uint wait = Native.WaitForSingleObject(s.EventHandle, 500);
            if (wait != 0) continue;

            s.Client.GetCurrentPadding(out uint padding);
            uint avail = s.BufferFrames - padding;
            if (avail == 0) continue;

            int n = (int)avail;
            int need = n * ch;
            if (block.Length < need) { block = new float[need]; scratch16 = new short[need]; }

            for (int i = 0; i < n; i++)
            {
                float v = (float)(Math.Sin(phase) * amp);
                for (int c = 0; c < ch; c++) block[i * ch + c] = v;
                phase += step;
                if (phase > 2 * Math.PI) phase -= 2 * Math.PI;
            }

            s.Render!.GetBuffer(avail, out IntPtr p);
            SampleConvert.FromFloat(block, p, n, s.Format, scratch16);
            s.Render.ReleaseBuffer(avail, 0);
            rendered += n;
        }

        sw.Stop();
        Log.Write($"TONE done: {rendered} frames in {sw.Elapsed.TotalSeconds:0.00}s " +
                  $"= {(rendered / s.Format.SampleRate) / sw.Elapsed.TotalSeconds:0.000}x realtime");
    }

    // ---------------------------------------------------------------- record

    private static void RunRecord(Dictionary<string, string> o)
    {
        string srcNeedle = ReqOpt(o, "source");
        int seconds = IntOpt(o, "seconds", 8);
        int bufferMs = IntOpt(o, "buffer-ms", 50);
        string wavPath = o.TryGetValue("wav", out var wp) && wp != "true" ? wp : "";

        var src = Endpoints.Find(EDataFlow.Capture, srcNeedle);
        Log.Write($"RECORD source='{src.Name}' {(src.IsDefault ? "(default)" : "")} id={src.Id}");

        using var s = SharedStream.Open(src.Device, capture: true, bufferMs, "source");
        Log.Write($"RECORD opened: {s.Format.Describe()} buffer={s.BufferFrames} fr period={s.DefaultPeriod / 10000.0:0.0} ms");

        int ch = s.Format.Channels;
        var buf = new float[0];
        var scratch16 = new short[0];
        var scratch32 = new int[0];
        var mono = new List<float>();
        WavWriter? wav = wavPath.Length > 0 ? new WavWriter(wavPath, s.Format.SampleRate, ch) : null;

        long captured = 0;
        var sw = Stopwatch.StartNew();
        double lastReport = 0;

        while (!_stop && sw.Elapsed.TotalSeconds < seconds)
        {
            uint wait = Native.WaitForSingleObject(s.EventHandle, 500);
            if (wait != 0) continue;

            s.Capture!.GetNextPacketSize(out uint packet);
            while (packet > 0)
            {
                int hr = s.Capture.GetBuffer(out IntPtr p, out uint frames, out uint flags,
                                             out _, out _);
                if (hr != 0) break;

                int need = (int)frames * ch;
                if (buf.Length < need) { buf = new float[need]; scratch16 = new short[need]; scratch32 = new int[need]; }

                if ((flags & AudioConst.BUFFERFLAGS_SILENT) != 0)
                    Array.Clear(buf, 0, need);
                else
                    SampleConvert.ToFloat(p, (int)frames, s.Format, buf, scratch16, scratch32);

                wav?.Write(buf, (int)frames);
                for (int i = 0; i < frames; i++)
                {
                    float sum = 0;
                    for (int c = 0; c < ch; c++) sum += buf[i * ch + c];
                    mono.Add(sum / ch);
                }

                s.Capture.ReleaseBuffer(frames);
                captured += frames;
                s.Capture.GetNextPacketSize(out packet);
            }

            if (sw.Elapsed.TotalSeconds - lastReport >= 1.0)
            {
                lastReport = sw.Elapsed.TotalSeconds;
                Log.Write($"RECORD t={lastReport:0}s frames={captured} buffered={mono.Count}");
            }
        }

        sw.Stop();
        wav?.Dispose();

        double rms = Goertzel.Rms(CollectionsMarshal.AsSpan(mono));
        double tone = Goertzel.ToneDbFs(CollectionsMarshal.AsSpan(mono), s.Format.SampleRate, 440);
        Log.Write($"RECORD done: {captured} frames / {captured / (double)s.Format.SampleRate:0.000}s captured " +
                  $"in {sw.Elapsed.TotalSeconds:0.00}s wall");
        Log.Write($"RECORD rms={rms:0.000000} ({20 * Math.Log10(Math.Max(rms, 1e-9)):0.0} dBFS) " +
                  $"goertzel440={tone:0.0} dBFS");
        if (wavPath.Length > 0) Log.Write($"RECORD wav={wavPath}");
    }

    // ---------------------------------------------------------------- router

    private static void RunRouter(Dictionary<string, string> o)
    {
        string srcNeedle = ReqOpt(o, "source");
        string sinkNeedle = ReqOpt(o, "sink");
        int seconds = IntOpt(o, "seconds", 15);
        int bufferMs = IntOpt(o, "buffer-ms", 50);
        double gainDb = DblOpt(o, "gain-db", 0);
        string dumpPath = o.TryGetValue("dump-wav", out var dp) && dp != "true" ? dp : "";

        var src = Endpoints.Find(EDataFlow.Capture, srcNeedle);
        var sink = Endpoints.Find(EDataFlow.Render, sinkNeedle);
        Log.Write($"ROUTER source='{src.Name}' -> sink='{sink.Name}'");

        using var cap = SharedStream.Open(src.Device, capture: true, bufferMs, "source");
        using var ren = SharedStream.Open(sink.Device, capture: false, bufferMs, "sink");

        Log.Write($"ROUTER capture: {cap.Format.Describe()} buffer={cap.BufferFrames}");
        Log.Write($"ROUTER render : {ren.Format.Describe()} buffer={ren.BufferFrames}");

        int dstCh = ren.Format.Channels;
        int srcCh = cap.Format.Channels;
        int srcRate = cap.Format.SampleRate;
        int dstRate = ren.Format.SampleRate;
        bool sameFormat = cap.Format.SameAs(ren.Format);

        Log.Write($"ROUTER format path: {(sameFormat ? "direct copy (identical formats)" : $"convert {srcCh}ch@{srcRate} -> {dstCh}ch@{dstRate}")}");

        var ring = new FloatRing(dstRate / 4, dstCh);   // 250 ms
        var resampler = new LinearResampler(dstCh, srcRate, dstRate);
        double gain = Math.Pow(10, gainDb / 20.0);

        long capturedFrames = 0, producedFrames = 0, renderedFrames = 0;
        long droppedFrames = 0, underrunFrames = 0, underrunEvents = 0;
        double sumIn = 0, sumOut = 0;
        long countedIn = 0, countedOut = 0;
        int maxRing = 0;

        WavWriter? dump = dumpPath.Length > 0 ? new WavWriter(dumpPath, dstRate, dstCh) : null;
        var dumpGate = new object();

        var capThread = new Thread(() =>
        {
            var raw = new float[0];
            var mapped = new float[0];
            var resampled = new float[0];
            var scratch16 = new short[0];
            var scratch32 = new int[0];

            while (!_stop)
            {
                if (Native.WaitForSingleObject(cap.EventHandle, 200) != 0) continue;
                cap.Capture!.GetNextPacketSize(out uint packet);
                while (packet > 0 && !_stop)
                {
                    int hr = cap.Capture.GetBuffer(out IntPtr p, out uint frames, out uint flags, out _, out _);
                    if (hr != 0) break;

                    int n = (int)frames;
                    int needRaw = n * srcCh;
                    if (raw.Length < needRaw)
                    {
                        raw = new float[needRaw];
                        scratch16 = new short[needRaw];
                        scratch32 = new int[needRaw];
                    }

                    if ((flags & AudioConst.BUFFERFLAGS_SILENT) != 0) Array.Clear(raw, 0, needRaw);
                    else SampleConvert.ToFloat(p, n, cap.Format, raw, scratch16, scratch32);
                    cap.Capture.ReleaseBuffer(frames);

                    capturedFrames += n;

                    int needMap = n * dstCh;
                    if (mapped.Length < needMap) mapped = new float[needMap];
                    SampleConvert.MapChannels(raw, n, srcCh, mapped, dstCh);

                    int outFrames = resampler.Process(mapped, n, ref resampled);
                    if (gain != 1.0)
                        for (int i = 0; i < outFrames * dstCh; i++) resampled[i] *= (float)gain;

                    int written = ring.Write(resampled, outFrames);
                    producedFrames += outFrames;
                    if (written < outFrames) droppedFrames += outFrames - written;

                    for (int i = 0; i < n * srcCh; i++) { sumIn += raw[i] * raw[i]; countedIn++; }

                    cap.Capture.GetNextPacketSize(out packet);
                }
            }
        }) { IsBackground = true, Name = "router-capture" };

        var renThread = new Thread(() =>
        {
            var block = new float[0];
            var scratch16 = new short[0];

            while (!_stop)
            {
                if (Native.WaitForSingleObject(ren.EventHandle, 200) != 0) continue;

                ren.Client.GetCurrentPadding(out uint padding);
                uint avail = ren.BufferFrames - padding;
                if (avail == 0) continue;

                int n = (int)avail;
                int need = n * dstCh;
                if (block.Length < need) { block = new float[need]; scratch16 = new short[need]; }

                int got = ring.Read(block, n);
                if (got < n)
                {
                    Array.Clear(block, got * dstCh, (n - got) * dstCh);
                    underrunFrames += n - got;
                    underrunEvents++;
                }

                int occupancy = ring.Count;
                if (occupancy > maxRing) maxRing = occupancy;

                ren.Render!.GetBuffer(avail, out IntPtr p);
                SampleConvert.FromFloat(block, p, n, ren.Format, scratch16);
                ren.Render.ReleaseBuffer(avail, 0);
                renderedFrames += n;

                for (int i = 0; i < need; i++) { sumOut += block[i] * block[i]; countedOut++; }

                if (dump != null) { lock (dumpGate) dump.Write(block, n); }
            }
        }) { IsBackground = true, Name = "router-render" };

        var sw = Stopwatch.StartNew();
        capThread.Start();
        renThread.Start();

        double last = 0;
        while (!_stop && sw.Elapsed.TotalSeconds < seconds)
        {
            Thread.Sleep(1000);
            double t = sw.Elapsed.TotalSeconds;
            if (t - last >= 1.0)
            {
                last = t;
                Log.Write($"ROUTER t={t:0}s cap={capturedFrames} prod={producedFrames} rend={renderedFrames} " +
                          $"ring={ring.Count}/{ring.Capacity} under={underrunEvents}({underrunFrames}fr) drop={droppedFrames}");
            }
        }

        sw.Stop();
        _stop = true;
        Thread.Sleep(300);

        lock (dumpGate) dump?.Dispose();

        double elapsed = sw.Elapsed.TotalSeconds;
        double rmsIn = countedIn > 0 ? Math.Sqrt(sumIn / countedIn) : 0;
        double rmsOut = countedOut > 0 ? Math.Sqrt(sumOut / countedOut) : 0;

        double capLatency = cap.BufferFrames / (double)srcRate;
        double renLatency = ren.BufferFrames / (double)dstRate;
        double ringLatency = maxRing / (double)dstRate;
        double budget = capLatency + renLatency + ringLatency;

        Log.Write("=== ROUTER SUMMARY ===");
        Log.Write($"elapsed            : {elapsed:0.000} s");
        Log.Write($"captured frames    : {capturedFrames} ({capturedFrames / (double)srcRate:0.000} s @ {srcRate})");
        Log.Write($"produced frames    : {producedFrames} ({producedFrames / (double)dstRate:0.000} s @ {dstRate})");
        Log.Write($"rendered frames    : {renderedFrames} ({renderedFrames / (double)dstRate:0.000} s @ {dstRate})");
        Log.Write($"rendered / wall    : {renderedFrames / (double)dstRate / elapsed:0.000000}x  (1.000000 = perfect)");
        Log.Write($"underruns          : {underrunEvents} events / {underrunFrames} frames " +
                  $"({underrunFrames / (double)dstRate * 1000:0.0} ms)");
        Log.Write($"dropped (ring full): {droppedFrames} frames ({droppedFrames / (double)dstRate * 1000:0.0} ms)");
        Log.Write($"rms in / out       : {rmsIn:0.000000} / {rmsOut:0.000000}");
        Log.Write($"latency estimate   : capture {capLatency * 1000:0.0} + ring {ringLatency * 1000:0.0} + render {renLatency * 1000:0.0} " +
                  $"= {budget * 1000:0.0} ms");
        Log.Write($"peak ring occupancy: {maxRing}/{ring.Capacity} frames");
        Log.Write($"cpu (process)      : {Process.GetCurrentProcess().TotalProcessorTime.TotalMilliseconds / elapsed:0.0} ms/s");
        if (dumpPath.Length > 0) Log.Write($"dump wav           : {dumpPath}");
    }

    // ---------------------------------------------------------------- selftest

    /// <summary>
    /// Exercises the channel mapper and the fractional resampler on REAL captured audio.
    /// All endpoints on this machine are 48 kHz / 2 ch / float32, so the live path never
    /// enters the conversion branches; this test is the only way to prove them.
    /// </summary>
    private static void RunSelfTest(Dictionary<string, string> o)
    {
        string srcNeedle = o.TryGetValue("source", out var sv) && sv != "true" ? sv : "Loopback (MOTU";
        int seconds = IntOpt(o, "seconds", 3);
        double freq = DblOpt(o, "freq", 440);

        var src = Endpoints.Find(EDataFlow.Capture, srcNeedle);
        using var cap = SharedStream.Open(src.Device, capture: true, 50, "source");
        int ch = cap.Format.Channels;
        int rate = cap.Format.SampleRate;
        Log.Write($"SELFTEST source='{src.Name}' {cap.Format.Describe()}");

        var all = new List<float>();
        var buf = new float[0];
        var s16 = new short[0];
        var s32 = new int[0];
        var sw = Stopwatch.StartNew();
        while (!_stop && sw.Elapsed.TotalSeconds < seconds)
        {
            if (Native.WaitForSingleObject(cap.EventHandle, 200) != 0) continue;
            cap.Capture!.GetNextPacketSize(out uint packet);
            while (packet > 0)
            {
                if (cap.Capture.GetBuffer(out IntPtr p, out uint frames, out uint flags, out _, out _) != 0) break;
                int need = (int)frames * ch;
                if (buf.Length < need) { buf = new float[need]; s16 = new short[need]; s32 = new int[need]; }
                if ((flags & AudioConst.BUFFERFLAGS_SILENT) != 0) Array.Clear(buf, 0, need);
                else SampleConvert.ToFloat(p, (int)frames, cap.Format, buf, s16, s32);
                for (int i = 0; i < need; i++) all.Add(buf[i]);
                cap.Capture.ReleaseBuffer(frames);
                cap.Capture.GetNextPacketSize(out packet);
            }
        }

        var data = all.ToArray();
        int framesTotal = data.Length / ch;
        Log.Write($"SELFTEST captured {framesTotal} frames ({framesTotal / (double)rate:0.000} s)");

        static float[] Mono(float[] interleaved, int frames, int channels)
        {
            var m = new float[frames];
            for (int i = 0; i < frames; i++)
            {
                float s = 0;
                for (int c = 0; c < channels; c++) s += interleaved[i * channels + c];
                m[i] = s / channels;
            }
            return m;
        }

        // Measure over an integer-cycle window (whole seconds) so windowing leakage
        // cannot masquerade as a conversion error.
        double Measure(float[] mono, int from)
        {
            int len = Math.Min(rate, mono.Length - from);
            if (len < rate / 2) return -200;
            var seg = new float[len];
            Array.Copy(mono, from, seg, 0, len);
            return Goertzel.ToneDbFs(seg, rate, freq);
        }

        var mono = Mono(data, framesTotal, ch);
        double reference = Measure(mono, rate / 2);
        Log.Write($"SELFTEST reference     : {freq:0} Hz = {reference:0.0} dBFS  (1 s integer-cycle window)");

        // 1) channel map: ch -> 1 -> ch
        var one = new float[framesTotal];
        SampleConvert.MapChannels(data, framesTotal, ch, one, 1);
        var back = new float[framesTotal * ch];
        SampleConvert.MapChannels(one, framesTotal, 1, back, ch);
        var monoMap = Mono(back, framesTotal, ch);
        double mapped = Measure(monoMap, rate / 2);
        Log.Write($"SELFTEST ch map {ch}->1->{ch}: {freq:0} Hz = {mapped:0.0} dBFS  (delta {mapped - reference:+0.00;-0.00} dB)");

        // 2) resample round trip: rate -> 44100 -> rate
        var down = Array.Empty<float>();
        int n1 = new LinearResampler(ch, rate, 44100).Process(data, framesTotal, ref down);
        var up = Array.Empty<float>();
        int n2 = new LinearResampler(ch, 44100, rate).Process(down, n1, ref up);
        var monoRt = Mono(up, n2, ch);
        double rt = Measure(monoRt, rate / 2);
        Log.Write($"SELFTEST resample {rate}->44100->{rate}: {framesTotal}->{n1}->{n2} frames");
        Log.Write($"SELFTEST round trip    : {freq:0} Hz = {rt:0.0} dBFS  (delta {rt - reference:+0.00;-0.00} dB)");
        Log.Write("SELFTEST done");
    }
}
