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
                "--chain" => Chain(model, dispatcher, filter, module, seconds, outDir),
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
        Console.WriteLine("usage: WenChainLab [--live | --chain --module <name> | --revert] "
            + "[--name exe] [--seconds N] [--out dir]");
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
