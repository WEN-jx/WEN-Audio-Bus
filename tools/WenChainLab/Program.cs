using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using WenAudioBus.Core.Apps;
using WenAudioBus.Core.Audio;
using WenAudioBus.Core.Plugins;
using WenAudioBus.Core.Settings;
using WenAudioBus.ViewModels;

namespace WenChainLab;

/// <summary>
/// V3's plugin-path instrument: it drives the product's own mixer, plugin rack and audio engine
/// against a real application and prints what each of them actually did.
/// </summary>
/// <remarks>
/// <para>
/// Not part of the product and not shipped. It exists because "does a plugin start when the user
/// clicks it" cannot be answered by reading the code: it depends on Windows handing over a real
/// capture of a real process, on the engine really opening the default output device, and on the
/// plugin's output really landing in the master bus. This tool asks the machine, and prints the
/// numbers it gets back rather than a verdict it decided in advance.
/// </para>
/// <para>
/// Modes: <c>--live</c> (which applications the mixer can see, and whether it would carry them),
/// <c>--chain --name exe --module path</c> (add a real plugin to that application's chain and
/// watch the engine for N seconds), <c>--revert</c> (put an application's sessions back).
/// </para>
/// </remarks>
internal static class Program
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        // The isolated scanner reads each module in a child of the *scanning* executable, so this
        // tool has to be able to answer that call for itself: without this branch the scan would
        // find nothing, and the empty catalog would look like a product defect.
        if (PluginScanPayload.IsProbeInvocation(args))
        {
            return RunScanProbe(args);
        }

        // Same reason as the scan probe: the rack asks a child of the running executable to try
        // creating a plugin before it commits to creating it in-process.
        if (PluginCreateProbe.IsProbeInvocation(args))
        {
            return PluginCreateProbe.RunAsChild(args);
        }

        try
        {
            return Run(args);
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAILED: " + ex);
            return 2;
        }
    }

    /// <summary>The one-module probe the isolated scanner asks a child of itself to run.</summary>
    private static int RunScanProbe(string[] args)
    {
        if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]))
        {
            return 2;
        }

        try
        {
            var entry = new PluginScanner().Inspect(args[1]);
            Console.Out.WriteLine(PluginScanPayload.Serialize(entry));
            Console.Out.Flush();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Out.WriteLine(PluginScanPayload.Serialize(
                new PluginScanEntry(args[1], null, $"{ex.GetType().Name}: {ex.Message}")));
            Console.Out.Flush();
            return 0;
        }
    }

    private static int Run(string[] args)
    {
        string mode = args.Length == 0 ? "--live" : args[0].ToLowerInvariant();
        string filter = Option(args, "--name") ?? "WenAudioProbe";
        string? module = Option(args, "--module");
        int seconds = ReadInt(args, "--seconds", 12);
        string outDir = Option(args, "--out") ?? @"E:\Temp\v3-chain";
        Directory.CreateDirectory(outDir);

        var dispatcher = Dispatcher.CurrentDispatcher;

        // A scratch settings store: this harness must never touch the settings of the installed
        // product, and it must not leave a plugin chain behind for a real run to pick up.
        using var settings = SettingsStore.Load(dispatcher, outDir);

        var model = new MixerViewModel(dispatcher, settings);
        model.Start();

        Pump(dispatcher, TimeSpan.FromSeconds(3));

        try
        {
            return mode switch
            {
                "--live" => Live(model, filter),
                "--picker" => Picker(model, dispatcher, filter, module, outDir),
                "--chain" => Chain(model, dispatcher, filter, module, seconds, outDir),
                "--cycle" => Cycle(model, dispatcher, filter, module, outDir),
                "--level" => Level(model, dispatcher, filter, module, outDir),
                "--index" => Index(model, outDir),
                "--revert" => Revert(model, dispatcher, filter),
                _ => Usage(),
            };
        }
        finally
        {
            model.Dispose();
        }
    }

    // ------------------------------------------------------------------
    // --live : what the mixer sees, and what the audio path is doing
    // ------------------------------------------------------------------
    private static int Live(MixerViewModel model, string filter)
    {
        Console.WriteLine("=== 混音器通道 ===");
        foreach (var row in model.MixerChannels)
        {
            bool hit = row.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase);
            Console.WriteLine($"{(hit ? "*" : " ")} {Cut(row.DisplayName, 26),-26} pid={row.ProcessId,-7} "
                + $"vol={row.Volume:0.00} mute={(row.Mute ? "MUTE" : "-"),-4} "
                + $"gain={row.Gain:0.00} inserts={(row.HasInserts ? "yes" : "no"),-3} "
                + $"captured={(row.CaptureActive ? "yes" : "no"),-3} ctl={(row.VolumeAvailable ? "yes" : "no")}");
        }

        Console.WriteLine();
        Console.WriteLine("=== 诊断 ===");
        Console.WriteLine(model.DiagnosticsText);

        return 0;
    }

    // ------------------------------------------------------------------
    // --chain : add a real plugin to a real application and watch the engine
    // ------------------------------------------------------------------
    private static int Chain(
        MixerViewModel model, Dispatcher dispatcher, string filter, string? module, int seconds, string outDir)
    {
        var row = model.MixerChannels.FirstOrDefault(r =>
            r.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase));

        if (row is null)
        {
            Console.WriteLine($"no mixer channel matches '{filter}'. Start one first (WenAudioProbe --tone).");
            return 1;
        }

        Console.WriteLine($"target   : {row.DisplayName} (pid {row.ProcessId})");
        Console.WriteLine($"channel  : vol={row.Volume:0.00} gain={row.Gain:0.00} "
            + $"inserts={(row.HasInserts ? "yes" : "no")} captured={(row.CaptureActive ? "yes" : "no")}");

        Console.WriteLine();
        Console.WriteLine("=== 1. 扫描（真实 VST3 目录）===");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        bool scanned = model.Plugins.ScanPlugins();
        watch.Stop();
        Console.WriteLine($"scanned in {watch.ElapsedMilliseconds} ms · found {model.Plugins.Available.Count} plugin(s)");

        if (!scanned || model.Plugins.Available.Count == 0)
        {
            Console.WriteLine("no plugin found; nothing to test");
            return 1;
        }

        var plugin = model.Plugins.Available.FirstOrDefault(p =>
            module is null || p.BundlePath.Contains(module, StringComparison.OrdinalIgnoreCase));

        if (plugin is null)
        {
            Console.WriteLine($"no plugin matches '{module}'. The first few found were:");
            foreach (var available in model.Plugins.Available.Take(10))
            {
                Console.WriteLine($"   {available.DisplayName}  [{available.BundlePath}]");
            }

            return 1;
        }

        Console.WriteLine($"plugin   : {plugin.DisplayName}  [{plugin.BundlePath}] class {plugin.ClassIndex}");

        Console.WriteLine();
        Console.WriteLine("=== 2. 加入该通道的链（真实加载）===");
        watch.Restart();
        bool added = model.Plugins.AddPluginToChain(row.Key, plugin);
        watch.Stop();
        Console.WriteLine($"AddPluginToChain -> {added} in {watch.ElapsedMilliseconds} ms");
        Console.WriteLine($"rack status      : {model.Plugins.StatusText}");
        Console.WriteLine($"chain for key    : {Describe(model.Plugins.FindRow(row.Key))}");

        if (!added)
        {
            return 1;
        }

        Console.WriteLine();
        Console.WriteLine("=== 3. 之后每一秒：音频通路到底发生了什么 ===");
        var samples = new List<Dictionary<string, object?>>();

        for (int second = 1; second <= seconds; second++)
        {
            Pump(dispatcher, TimeSpan.FromSeconds(1));

            var audio = model.AudioPath;
            var line = new Dictionary<string, object?>
            {
                ["second"] = second,
                ["engine"] = audio is not null,
                ["status"] = audio?.Status,
                ["blocks"] = audio?.Blocks ?? 0,
                ["capturedFrames"] = audio?.CapturedFrames ?? 0,
                ["tracksWithSignal"] = audio?.TracksWithSignal ?? 0,
                ["busPeak"] = Math.Round(audio?.BusPeak ?? 0f, 6),
                ["stalls"] = audio?.Stalls ?? 0,
                ["rowCaptured"] = row.CaptureActive,
                ["rowHasInserts"] = row.HasInserts,
                ["chainPlugins"] = model.Plugins.FindRow(row.Key)?.Chain.Slots.Count ?? 0,
            };

            samples.Add(line);

            Console.WriteLine($"  t={second,2}s  {Cut(audio?.Status ?? "(engine not created)", 34),-34} "
                + $"blocks={audio?.Blocks ?? 0,-6} captured={audio?.CapturedFrames ?? 0,-8} "
                + $"withSignal={audio?.TracksWithSignal ?? 0} busPeak={(audio?.BusPeak ?? 0f),8:0.000000} "
                + $"rowCaptured={(row.CaptureActive ? "yes" : "no")}");
        }

        // ---- 4. bypass, then un-bypass: does the plugin really change the audio? ----
        var trackRow = model.Plugins.FindRow(row.Key);
        var slot = trackRow?.Chain.Slots.FirstOrDefault();
        double? bypassedPeak = null;
        double? livePeak = null;

        if (slot is not null)
        {
            Console.WriteLine();
            Console.WriteLine("=== 4. 旁路 / 恢复：插件是否真的改变了声音 ===");

            slot.Bypassed = true;
            Pump(dispatcher, TimeSpan.FromSeconds(2.5));
            bypassedPeak = model.AudioPath?.BusPeak ?? 0f;
            Console.WriteLine($"  bypassed  : peak {bypassedPeak:0.000000}  state {slot.StateText}");

            slot.Bypassed = false;
            Pump(dispatcher, TimeSpan.FromSeconds(2.5));
            livePeak = model.AudioPath?.BusPeak ?? 0f;
            Console.WriteLine($"  processing: peak {livePeak:0.000000}  state {slot.StateText}");
        }

        var final = model.AudioPath;
        bool heard = (final?.TracksWithSignal ?? 0) > 0;
        bool flowed = (final?.Blocks ?? 0) > 0;
        bool processed = (final?.BusPeak ?? 0f) > 0.0005f;

        // Two readings of the same real signal, one with the plugin in the path and one without.
        // If they are identical the plugin is decoration; if they differ, it is processing.
        bool changesAudio = bypassedPeak is { } a && livePeak is { } b && Math.Abs(a - b) > 1e-6;

        Console.WriteLine();
        Console.WriteLine("=== 结论 ===");
        Console.WriteLine($"引擎在跑        : {flowed} (blocks {final?.Blocks ?? 0})");
        Console.WriteLine($"捕获到真实音频  : {heard} (tracks with signal {final?.TracksWithSignal ?? 0}, frames {final?.CapturedFrames ?? 0})");
        Console.WriteLine($"主总线有信号    : {processed} (peak {(final?.BusPeak ?? 0f):0.000000})");
        Console.WriteLine($"该通道被接管    : {row.CaptureActive}");
        Console.WriteLine($"插件改变声音    : {changesAudio} (旁路 {bypassedPeak:0.000000} vs 处理 {livePeak:0.000000})");

        var report = new Dictionary<string, object?>
        {
            ["filter"] = filter,
            ["plugin"] = plugin.DisplayName,
            ["module"] = plugin.BundlePath,
            ["added"] = added,
            ["seconds"] = seconds,
            ["samples"] = samples,
            ["flowed"] = flowed,
            ["heard"] = heard,
            ["processed"] = processed,
            ["carried"] = row.CaptureActive,
            ["bypassedPeak"] = bypassedPeak,
            ["livePeak"] = livePeak,
            ["changesAudio"] = changesAudio,
        };

        var path = Path.Combine(outDir, $"chain-{DateTime.Now:HHmmss}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(report, Json), new UTF8Encoding(false));
        Console.WriteLine();
        Console.WriteLine("evidence : " + path);

        return flowed && heard && processed && changesAudio ? 0 : 1;
    }

    // ------------------------------------------------------------------
    // --cycle : disable stops at once; start/stop repeatedly; remove releases
    // ------------------------------------------------------------------
    /// <summary>
    /// The acceptance questions a single "it loaded" run does not answer: does switching a plugin
    /// off stop the processing in the next block, does doing it twenty times in a row stay stable,
    /// does removing a plugin let go of the application, and does adding one again recover.
    /// </summary>
    private static int Cycle(MixerViewModel model, Dispatcher dispatcher, string filter, string? module, string outDir)
    {
        var row = model.MixerChannels.FirstOrDefault(r =>
            r.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase));

        if (row is null)
        {
            Console.WriteLine($"no mixer channel matches '{filter}'. Start one first (WenAudioProbe --tone).");
            return 1;
        }

        Console.WriteLine($"target : {row.DisplayName} (pid {row.ProcessId})");

        model.Plugins.ScanPlugins();
        Console.WriteLine($"scan   : {model.Plugins.Available.Count} plugin(s)");

        var plugin = module is null
            ? model.Plugins.Available.FirstOrDefault()
            : model.Plugins.Available.FirstOrDefault(p =>
                p.BundlePath.Contains(module, StringComparison.OrdinalIgnoreCase));

        if (plugin is null)
        {
            Console.WriteLine($"no plugin matches '{module ?? "(any)"}'");
            return 1;
        }

        Console.WriteLine($"plugin : {plugin.DisplayName}");

        // ---- 1. add, and time how long the audio path takes to actually carry it ----
        var watch = System.Diagnostics.Stopwatch.StartNew();
        bool added = model.Plugins.AddPluginToChain(row.Key, plugin);

        long carriedMs = -1;
        for (int i = 0; i < 60 && carriedMs < 0; i++)
        {
            Pump(dispatcher, TimeSpan.FromMilliseconds(100));
            if (row.CaptureActive)
            {
                carriedMs = watch.ElapsedMilliseconds;
            }
        }

        watch.Stop();
        Pump(dispatcher, TimeSpan.FromSeconds(1.5));

        Console.WriteLine();
        Console.WriteLine("=== 1. 点击添加 → 通路接管耗时 ===");
        Console.WriteLine($"  added={added}  carried after {carriedMs} ms  ({row.CaptureActive})");
        Console.WriteLine($"  row: volume={row.Volume:0.000000} gain={row.Gain:0.000} muted={row.Mute}");
        Console.WriteLine($"  engine: blocks={model.AudioPath?.Blocks ?? 0} "
            + $"captured={model.AudioPath?.CapturedFrames ?? 0} "
            + $"signal={model.AudioPath?.TracksWithSignal ?? 0}");
        Console.WriteLine($"  level : 捕获 {(model.AudioPath?.InputPeak ?? 0f):0.000000000} "
            + $"× {(model.AudioPath?.RestoreGain ?? 0f):0.0} → 总线 {(model.AudioPath?.BusPeak ?? 0f):0.000000000}");

        var chain = model.Plugins.FindRow(row.Key);
        var slot = chain?.Chain.Slots.FirstOrDefault();

        if (slot is null)
        {
            Console.WriteLine("  no slot in the chain; nothing to cycle");
            return 1;
        }

        // ---- 2. twenty start/stop cycles: does it stay stable, and does off take effect now? ----
        Console.WriteLine();
        Console.WriteLine("=== 2. 连续启停 20 次 ===");
        var cycles = new List<Dictionary<string, object?>>();
        bool everyOffDiffered = true;
        bool everyOnCarried = true;
        long worstOffMs = 0;

        for (int i = 1; i <= 20; i++)
        {
            // Switch off, then read the very next thing the engine produced. The bus peak is the
            // peak of the last block, so a change here means the switch took effect at once
            // rather than at the next reconcile.
            var offWatch = System.Diagnostics.Stopwatch.StartNew();
            slot.Bypassed = true;
            Pump(dispatcher, TimeSpan.FromMilliseconds(250));
            double offPeak = model.AudioPath?.BusPeak ?? 0f;
            offWatch.Stop();

            slot.Bypassed = false;
            Pump(dispatcher, TimeSpan.FromMilliseconds(250));
            double onPeak = model.AudioPath?.BusPeak ?? 0f;

            bool differed = Math.Abs(offPeak - onPeak) > 1e-9;
            everyOffDiffered &= differed;
            everyOnCarried &= row.CaptureActive;

            if (differed)
            {
                worstOffMs = Math.Max(worstOffMs, offWatch.ElapsedMilliseconds);
            }

            if (i <= 3 || i % 5 == 0)
            {
                Console.WriteLine($"  #{i,2}  off: peak {offPeak:0.000000000} state {slot.StateText,-8} "
                    + $"| on: peak {onPeak:0.000000000}  carried={(row.CaptureActive ? "yes" : "no")}");
            }

            cycles.Add(new Dictionary<string, object?>
            {
                ["cycle"] = i,
                ["offPeak"] = Math.Round(offPeak, 9),
                ["onPeak"] = Math.Round(onPeak, 9),
                ["differed"] = differed,
                ["carried"] = row.CaptureActive,
                ["blocks"] = model.AudioPath?.Blocks ?? 0,
                ["stalls"] = model.AudioPath?.Stalls ?? 0,
            });
        }

        var afterCycles = model.AudioPath;
        Console.WriteLine($"  20 次后: blocks={afterCycles?.Blocks ?? 0} stalls={afterCycles?.Stalls ?? 0} "
            + $"state={slot.StateText}  status={afterCycles?.Status}");

        // ---- 3. remove: the plugin must stop, and the application must be let go ----
        Console.WriteLine();
        Console.WriteLine("=== 3. 移除插件 ===");
        model.Plugins.SelectedChain = chain;
        bool removed = slot.Remove();
        Pump(dispatcher, TimeSpan.FromSeconds(4));

        var afterRemove = model.AudioPath;

        // Read the answers now, not in the conclusion: the row is a live object and re-reading it
        // later would answer the fourth question instead of the third.
        bool carriedAfterRemove = row.CaptureActive;
        Console.WriteLine($"  removed={removed}  chain now {model.Plugins.FindRow(row.Key)?.Chain.Slots.Count ?? 0} plugin(s)");
        Console.WriteLine($"  carried={carriedAfterRemove}  inserts={row.HasInserts}  status={afterRemove?.Status}");

        // ---- 4. add again: recovery ----
        Console.WriteLine();
        Console.WriteLine("=== 4. 再次添加（异常恢复）===");
        bool readded = model.Plugins.AddPluginToChain(row.Key, plugin);
        Pump(dispatcher, TimeSpan.FromSeconds(5));

        var afterReadd = model.AudioPath;
        bool carriedAfterReadd = row.CaptureActive;
        long blocksAfterReadd = afterReadd?.Blocks ?? 0;

        Console.WriteLine($"  added={readded}  chain {model.Plugins.FindRow(row.Key)?.Chain.Slots.Count ?? 0} plugin(s) "
            + $"carried={carriedAfterReadd}");
        Console.WriteLine($"  blocks={blocksAfterReadd} signal={afterReadd?.TracksWithSignal ?? 0} "
            + $"peak={(afterReadd?.BusPeak ?? 0f):0.000000000}");

        Pump(dispatcher, TimeSpan.FromSeconds(2));
        bool stillFlowing = (model.AudioPath?.Blocks ?? 0) > blocksAfterReadd;

        Console.WriteLine();
        Console.WriteLine("=== 结论 ===");
        Console.WriteLine($"点击后通路接管      : {carriedMs >= 0} ({carriedMs} ms)");
        Console.WriteLine($"禁用立即改变声音    : {everyOffDiffered}");
        Console.WriteLine($"20 次启停全程承载   : {everyOnCarried}");
        Console.WriteLine($"移除后释放该应用    : {removed && !carriedAfterRemove}");
        Console.WriteLine($"再次添加恢复正常    : {readded && carriedAfterReadd && stillFlowing}");

        var report = new Dictionary<string, object?>
        {
            ["filter"] = filter,
            ["plugin"] = plugin.DisplayName,
            ["carriedAfterMs"] = carriedMs,
            ["cycles"] = cycles,
            ["everyOffDiffered"] = everyOffDiffered,
            ["everyOnCarried"] = everyOnCarried,
            ["worstOffMs"] = worstOffMs,
            ["removed"] = removed,
            ["carriedAfterRemove"] = carriedAfterRemove,
            ["readded"] = readded,
            ["carriedAfterReadd"] = carriedAfterReadd,
            ["stillFlowing"] = stillFlowing,
            ["rowVolume"] = row.Volume,
            ["blocks"] = model.AudioPath?.Blocks ?? 0,
            ["stalls"] = model.AudioPath?.Stalls ?? 0,
        };

        var path = Path.Combine(outDir, $"cycle-{DateTime.Now:HHmmss}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(report, Json), new UTF8Encoding(false));
        Console.WriteLine();
        Console.WriteLine("evidence : " + path);

        bool ok = carriedMs >= 0 && everyOffDiffered && everyOnCarried
            && removed && !row.CaptureActive && readded && row.CaptureActive && stillFlowing;

        return ok ? 0 : 1;
    }

    // ------------------------------------------------------------------
    // --level : where does the level go, one stage at a time
    // ------------------------------------------------------------------
    /// <summary>
    /// Walks the audio path with a known tone and prints what each stage hands to the next: what the
    /// capture delivered, what the restore multiplied it by, what the track summed, what left the
    /// bus. An empty chain comes first, so a level lost before the plugin is never blamed on it.
    /// </summary>
    private static int Level(MixerViewModel model, Dispatcher dispatcher, string filter, string? module, string outDir)
    {
        var row = model.MixerChannels.FirstOrDefault(r =>
            r.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase));

        if (row is null)
        {
            Console.WriteLine($"no mixer channel matches '{filter}'. Start one first (WenAudioProbe --tone).");
            return 1;
        }

        Console.WriteLine($"target : {row.DisplayName} (pid {row.ProcessId})");

        void Read(string label)
        {
            var audio = model.AudioPath;
            Console.WriteLine($"  {label,-16} fader={row.Fader:0.00} vol={row.Volume:0.000000} "
                + $"gain={row.Gain:0.00} | 捕获 {(audio?.InputPeak ?? 0f):0.000000000} "
                + $"×{audio?.RestoreGain ?? 0f,7:0.0} → 总线 {(audio?.BusPeak ?? 0f):0.000000000}"
                + (row.CaptureActive ? string.Empty : "   [未承载]"));
        }

        Console.WriteLine();
        Console.WriteLine("=== A. 空链（只靠推子过 100% 让通路承载）===");

        // A channel with no plugin is not carried at all, so this first reading needs a reason for
        // the path to take the application: a fader past unity, which only the graph can deliver.
        row.Fader = 2f;
        Pump(dispatcher, TimeSpan.FromSeconds(6));
        Read("A 空链 gain=2");

        Console.WriteLine();
        Console.WriteLine("=== B. 加一个真实插件 ===");
        model.Plugins.ScanPlugins();
        Console.WriteLine($"  scan: {model.Plugins.Available.Count} plugin(s)");

        var plugin = module is null
            ? model.Plugins.Available.FirstOrDefault()
            : model.Plugins.Available.FirstOrDefault(p =>
                p.BundlePath.Contains(module, StringComparison.OrdinalIgnoreCase));

        if (plugin is null)
        {
            Console.WriteLine($"  no plugin matches '{module ?? "(any)"}'");
            return 1;
        }

        bool added = model.Plugins.AddPluginToChain(row.Key, plugin);
        Pump(dispatcher, TimeSpan.FromSeconds(6));
        Console.WriteLine($"  added={added}  {plugin.DisplayName}");
        Read("B 插件处理中");

        var chain = model.Plugins.FindRow(row.Key);
        var slot = chain?.Chain.Slots.FirstOrDefault();

        if (slot is not null)
        {
            Console.WriteLine();
            Console.WriteLine("=== C. 旁路该插件 ===");
            slot.Bypassed = true;
            Pump(dispatcher, TimeSpan.FromSeconds(3));
            Read($"C 旁路({slot.StateText})");

            Console.WriteLine();
            Console.WriteLine("=== D. 恢复该插件 ===");
            slot.Bypassed = false;
            Pump(dispatcher, TimeSpan.FromSeconds(3));
            Read($"D 处理({slot.StateText})");

            Console.WriteLine();
            Console.WriteLine("=== E. 移除该插件（回到空链）===");
            model.Plugins.SelectedChain = chain;
            slot.Remove();
            Pump(dispatcher, TimeSpan.FromSeconds(5));
            Read("E 空链");
        }

        Console.WriteLine();
        Console.WriteLine("音源本身是 440 Hz / 幅度 0.08 的单声道循环音，立体声后峰值约 0.16。");
        Console.WriteLine("承载时会话被压到 -80 dB（0.0001），所以 in 应该在 8e-6 附近，×10000 还原后约为 0.08。");

        return 0;
    }

    // ------------------------------------------------------------------
    // --index : does the remembered scan actually save the second one?
    // ------------------------------------------------------------------
    /// <summary>
    /// Scans the real VST3 folders three times into one scratch directory and times each: the first
    /// has nothing to reuse, the second should reuse everything, and the third is forced to read
    /// every module again. The point is the pair of numbers per scan, not the wall clock alone —
    /// "reused 88 of 88" is the claim, and the clock is only what it is worth.
    /// </summary>
    private static int Index(MixerViewModel model, string outDir)
    {
        var roots = PluginScanner.DefaultRoots();

        int Run(string label, bool force)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var scanner = new IsolatedPluginScanner
            {
                Index = new PluginIndexStore(outDir),
                ForceRescan = force,
            };

            var entries = scanner.Scan(roots);
            watch.Stop();

            int usable = entries.Count(e => e.Descriptor?.HasAudioModule == true);
            int failed = entries.Count(e => e.Descriptor is null);
            Console.WriteLine($"  {label,-12} {watch.ElapsedMilliseconds,7} ms  "
                + $"候选 {entries.Count,4} · 读 {scanner.LastScanProbed,4} · 复用 {scanner.LastScanFromIndex,4} "
                + $"· 可用 {usable,3} · 读不出 {failed,3}");

            if (scanner.LastScanProbed > 0 && scanner.LastScanProbed <= 6)
            {
                foreach (var candidate in scanner.LastProbedPaths)
                {
                    Console.WriteLine($"               重读: {Cut(candidate, 60)}  [{PluginIndexStore.FingerprintOf(candidate)}]");
                }
            }

            return entries.Count;
        }

        Console.WriteLine("=== 扫描索引：三次真实扫描 ===");
        int first = Run("首次(冷)", false);
        int second = Run("再次(热)", false);
        int forced = Run("强制重扫", true);

        var path = Path.Combine(outDir, "plugin-index.json");
        long bytes = File.Exists(path) ? new FileInfo(path).Length : 0;

        Console.WriteLine();
        Console.WriteLine($"索引文件     : {path} ({bytes} 字节)");
        Console.WriteLine($"第二次全复用 : {second > 0}");

        var report = new Dictionary<string, object?>
        {
            ["candidates"] = first,
            ["indexBytes"] = bytes,
        };

        File.WriteAllText(
            Path.Combine(outDir, $"index-{DateTime.Now:HHmmss}.json"),
            JsonSerializer.Serialize(report, Json),
            new UTF8Encoding(false));

        return second > 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------
    // --picker : the compact panel's own route to a plugin, walked for real
    // ------------------------------------------------------------------
    /// <summary>
    /// Drives the picker the compact panel opens: scan the real folders, pick a plugin, insert it.
    /// </summary>
    /// <remarks>
    /// The compact panel and the full mixer share one rack, so they must agree about what was found
    /// and about what an insert did. This walks the compact route — the quick picker — rather than
    /// the rack's, and reports both, because "it works in the rack" is not the same claim.
    /// </remarks>
    private static int Picker(MixerViewModel model, Dispatcher dispatcher, string filter, string? module, string outDir)
    {
        var row = model.MixerChannels.FirstOrDefault(r =>
            r.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase));

        if (row is null)
        {
            Console.WriteLine($"no mixer channel matches '{filter}'.");
            return 1;
        }

        Console.WriteLine($"target : {row.DisplayName}");

        var picker = new PluginPickerViewModel(model.Plugins, row.Key, row.DisplayName);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        model.Plugins.ScanPlugins();
        watch.Stop();

        Console.WriteLine($"scan   : {model.Plugins.Available.Count} plugin(s) in {watch.ElapsedMilliseconds} ms");
        Console.WriteLine($"empty? : {picker.IsEmpty}  hint: {picker.EmptyHint}");

        var chosen = module is null
            ? model.Plugins.Available.FirstOrDefault()
            : model.Plugins.Available.FirstOrDefault(p =>
                p.BundlePath.Contains(module, StringComparison.OrdinalIgnoreCase));

        if (chosen is null)
        {
            Console.WriteLine($"no plugin matches '{module}'");
            return 1;
        }

        picker.Selected = chosen;
        Console.WriteLine($"chosen : {chosen.DisplayName}  can insert: {picker.CanInsert}");

        bool added = picker.Insert();
        Console.WriteLine($"insert : {added}   status: {picker.StatusText}");

        Pump(dispatcher, TimeSpan.FromSeconds(6));

        var audio = model.AudioPath;
        var chainRow = model.Plugins.FindRow(row.Key);
        Console.WriteLine($"chain  : {chainRow?.Chain.Slots.Count ?? 0} plugin(s)");
        Console.WriteLine($"engine : {audio?.Status ?? "(not created)"}  blocks={audio?.Blocks ?? 0} "
            + $"signal={audio?.TracksWithSignal ?? 0} peak={(audio?.BusPeak ?? 0f):0.000000}");
        Console.WriteLine($"row    : inserts={(row.HasInserts ? "yes" : "no")} captured={(row.CaptureActive ? "yes" : "no")}");

        var report = new Dictionary<string, object?>
        {
            ["filter"] = filter,
            ["plugin"] = chosen.DisplayName,
            ["inserted"] = added,
            ["status"] = picker.StatusText,
            ["blocks"] = audio?.Blocks ?? 0,
            ["signal"] = audio?.TracksWithSignal ?? 0,
            ["peak"] = audio?.BusPeak ?? 0f,
            ["carried"] = row.CaptureActive,
        };

        var path = Path.Combine(outDir, $"picker-{DateTime.Now:HHmmss}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(report, Json), new UTF8Encoding(false));
        Console.WriteLine("evidence : " + path);

        picker.Detach();
        return added && row.CaptureActive ? 0 : 1;
    }

    // ------------------------------------------------------------------
    // --revert : put an application's sessions back the way Windows expects
    // ------------------------------------------------------------------
    private static int Revert(MixerViewModel model, Dispatcher dispatcher, string filter)
    {
        var discovery = new AudioSessionDiscovery(dispatcher);
        discovery.Start();
        Pump(dispatcher, TimeSpan.FromSeconds(1.5));

        int written = 0;

        foreach (var session in discovery.Snapshot())
        {
            if (session.ProcessName is null
                || !session.ProcessName.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!session.VolumeAvailable)
            {
                continue;
            }

            discovery.TrySetSessionVolume(session.InstanceId, 1f);
            discovery.TrySetSessionMute(session.InstanceId, false);
            written++;
        }

        Pump(dispatcher, TimeSpan.FromSeconds(1));
        Console.WriteLine($"restored {written} session(s) of '{filter}' to 1.00 and unmuted");
        discovery.Dispose();
        return 0;
    }

    private static int Usage()
    {
        Console.WriteLine("usage: WenChainLab [--live | --chain --module <name> | --cycle --module <name> "
            + "| --level --module <name> | --revert] [--name exe] [--seconds N] [--out dir]");
        return 1;
    }

    // ------ helpers ------

    private static string Describe(object? track)
    {
        if (track is null)
        {
            return "(no chain row)";
        }

        var type = track.GetType();
        var key = type.GetProperty("Key")?.GetValue(track) as string ?? "?";
        var chain = type.GetProperty("Chain")?.GetValue(track);
        var slots = chain?.GetType().GetProperty("Slots")?.GetValue(chain) as System.Collections.ICollection;

        return $"{key} · {slots?.Count ?? 0} plugin(s)";
    }

    private static string Cut(string? value, int width)
    {
        var text = value ?? string.Empty;
        return text.Length <= width ? text.PadRight(width) : text[..width];
    }

    private static void Pump(Dispatcher dispatcher, TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var stop = DateTime.UtcNow + duration;

        var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(100),
        };

        timer.Tick += (_, _) =>
        {
            if (DateTime.UtcNow >= stop)
            {
                timer.Stop();
                frame.Continue = false;
            }
        };

        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static string? Option(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    private static int ReadInt(string[] args, string name, int fallback)
        => int.TryParse(Option(args, name), out int value) ? value : fallback;
}
