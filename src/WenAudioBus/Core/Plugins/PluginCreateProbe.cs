using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using WenAudioBus.Core.Dsp;

namespace WenAudioBus.Core.Plugins;

/// <summary>
/// Asks one question about one plugin before the product commits to running it: does loading and
/// processing it survive, when it is done somewhere that cannot take the product down?
/// </summary>
/// <remarks>
/// <para>
/// <b>The problem this answers.</b> Plugins are inserted in this process, because a per-block round
/// trip to a child was measured to crackle. That is the right choice for sound and the wrong choice
/// for safety: a plugin is native code, and native code that faults takes the whole product with
/// it. Measured on this machine, adding TDR Nova ended the process with 0xC0000005 inside
/// <c>Vst3ProcessorInstance.LoadAndCreate</c> — one click, product gone, no message.
/// </para>
/// <para>
/// So the create is done twice: once in a short-lived child, which is allowed to die, and then —
/// only if the child came back clean — in this process, where it stays for the audio. The child
/// answers with one line, and the answer is remembered, so a plugin the user adds twice is probed
/// once.
/// </para>
/// <para>
/// <b>What it does not promise.</b> A plugin that survives being created can still fault later, on a
/// parameter or on a particular block; no probe can see that coming. What this removes is the
/// common case — a module that cannot be created at all — and it turns it from a dead product into
/// a named refusal.
/// </para>
/// </remarks>
internal static class PluginCreateProbe
{
    /// <summary>The argument that turns a second instance into a create probe.</summary>
    public const string Argument = "--plugin-create-probe";

    /// <summary>How long one plugin is given to answer before the child is ended.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private static readonly Dictionary<(string Path, int ClassIndex), ProbeResult> Cache = [];

    private static readonly object Gate = new();

    /// <summary>True when this invocation is the probe rather than the product.</summary>
    public static bool IsProbeInvocation(string[] args) =>
        args.Length > 0 && args[0].Equals(Argument, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Runs the probe in a child of <paramref name="hostPath"/>, once per plugin, and returns what
    /// it found. Never throws and never returns null: a failure to *run* the probe is reported as a
    /// failure to *clear* the plugin, which is the honest answer — the product cannot know either
    /// way, and guessing that it is safe is the one mistake that costs a session.
    /// </summary>
    public static ProbeResult Run(string hostPath, string binaryPath, int classIndex)
    {
        var key = (binaryPath, classIndex);

        lock (Gate)
        {
            if (Cache.TryGetValue(key, out var remembered))
            {
                return remembered;
            }
        }

        var result = RunCore(hostPath, binaryPath, classIndex);

        lock (Gate)
        {
            Cache[key] = result;
        }

        return result;
    }

    private static ProbeResult RunCore(string hostPath, string binaryPath, int classIndex)
    {
        if (string.IsNullOrWhiteSpace(hostPath) || !File.Exists(hostPath))
        {
            return ProbeResult.Refused("找不到可用来试加载的宿主程序");
        }

        var start = new ProcessStartInfo(hostPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        start.ArgumentList.Add(Argument);
        start.ArgumentList.Add(binaryPath);
        start.ArgumentList.Add(classIndex.ToString(CultureInfo.InvariantCulture));

        try
        {
            using var child = Process.Start(start);
            if (child is null)
            {
                return ProbeResult.Refused("试加载进程没有启动");
            }

            var output = new StringBuilder();
            var error = new StringBuilder();

            child.OutputDataReceived += (_, e) =>
            {
                if (e.Data is not null)
                {
                    output.AppendLine(e.Data);
                }
            };

            child.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not null)
                {
                    error.AppendLine(e.Data);
                }
            };

            child.BeginOutputReadLine();
            child.BeginErrorReadLine();

            if (!child.WaitForExit((int)Timeout.TotalMilliseconds))
            {
                try
                {
                    child.Kill(entireProcessTree: true);
                }
                catch
                {
                }

                return ProbeResult.Refused($"试加载超时（超过 {Timeout.TotalSeconds:0} 秒）");
            }

            child.WaitForExit();

            var line = FirstMeaningfulLine(output.ToString());

            // A non-zero exit with no usable answer means the module took the child with it. That is
            // the exact case this probe exists to catch, and the answer has to be a refusal: the
            // same fault in this process would be the end of the session.
            if (child.ExitCode != 0)
            {
                // A child that died prints whatever the runtime printed on the way out, which for a
                // native fault is a stack trace nobody needs in a status line. The first two lines
                // are the answer — "Fatal error." and the code — and the rest is noise.
                var detail = Summary(error.ToString()) is { Length: > 0 } summary
                    ? summary
                    : line.Length > 0 ? Summary(line) : string.Empty;
                return ProbeResult.Faulted(child.ExitCode, detail);
            }

            if (line.Length == 0)
            {
                return ProbeResult.Refused("试加载进程没有返回结果");
            }

            return line.StartsWith("create: ok", StringComparison.OrdinalIgnoreCase)
                ? ProbeResult.Cleared(line)
                : ProbeResult.Refused(line);
        }
        catch (Exception ex)
        {
            return ProbeResult.Refused($"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>The first two non-empty lines of a crash report, on one line.</summary>
    private static string Summary(string text)
    {
        var lines = text
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(static raw => raw.Trim())
            .Where(static raw => raw.Length > 0)
            .Take(2)
            .ToList();

        return lines.Count == 0 ? string.Empty : string.Join(" · ", lines);
    }

    private static string FirstMeaningfulLine(string text)
    {
        foreach (var raw in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.Length > 0)
            {
                return line;
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// The child's half: create the plugin, configure it, run one block, print the answer, exit.
    /// </summary>
    /// <remarks>
    /// It exits rather than returning, because the exit code is part of the answer: a module that
    /// faults cannot print anything, and the parent needs to be able to tell "refused" from "died".
    /// </remarks>
    public static int RunAsChild(string[] args)
    {
        if (args.Length < 3)
        {
            Console.Out.WriteLine("create: failed  reason: usage: --plugin-create-probe <module> <classIndex>");
            Console.Out.Flush();
            return 2;
        }

        var path = args[1];
        if (!int.TryParse(args[2], out int classIndex))
        {
            Console.Out.WriteLine("create: failed  reason: bad class index");
            Console.Out.Flush();
            return 2;
        }

        try
        {
            var descriptor = Vst3ModuleReader.TryRead(path, path, null, out var readFailure);
            if (descriptor is null)
            {
                Console.Out.WriteLine($"create: failed  reason: {readFailure ?? "the module could not be read"}");
                Console.Out.Flush();
                return 0;
            }

            var chosen = descriptor.Classes.FirstOrDefault(c => c.ClassIndex == classIndex);
            if (chosen is null)
            {
                Console.Out.WriteLine($"create: failed  reason: no class {classIndex} "
                    + $"of {descriptor.Classes.Count} in this module");
                Console.Out.Flush();
                return 0;
            }

            var instance = Vst3ProcessorInstance.TryCreate(descriptor, chosen, out var createFailure);
            if (instance is null)
            {
                Console.Out.WriteLine($"create: failed  reason: {createFailure ?? "the instance could not be created"}");
                Console.Out.Flush();
                return 0;
            }

            try
            {
                var format = DspFormat.Create(48000, 2, 1024);

                if (!instance.Configure(format))
                {
                    Console.Out.WriteLine($"create: failed  reason: "
                        + $"{instance.ConfigureFailure ?? "the plugin refused this format"}");
                    Console.Out.Flush();
                    return 0;
                }

                var input = new float[1024 * 2];
                var output = new float[1024 * 2];
                for (int i = 0; i < input.Length; i++)
                {
                    input[i] = 0.1f;
                }

                var outcome = instance.Process(input, output, 1024, 2);

                Console.Out.WriteLine("create: ok  status: " + outcome.Status
                    + $"  latency: {instance.LatencySamples}"
                    + $"  tail: {instance.TailSamples}"
                    + (string.IsNullOrEmpty(outcome.Detail) ? string.Empty : "  detail: " + outcome.Detail));
                Console.Out.Flush();
                return 0;
            }
            finally
            {
                instance.Destroy();
            }
        }
        catch (Exception ex)
        {
            Console.Out.WriteLine($"create: failed  reason: {ex.GetType().Name}: {ex.Message}");
            Console.Out.Flush();
            return 0;
        }
    }

    /// <summary>Forgets every remembered answer. Tests only.</summary>
    internal static void ClearCache()
    {
        lock (Gate)
        {
            Cache.Clear();
        }
    }
}

/// <summary>What the pre-flight probe found out about one plugin.</summary>
internal sealed record ProbeResult(bool Usable, bool Crashed, string Text)
{
    public static ProbeResult Cleared(string text) => new(true, false, text);

    public static ProbeResult Refused(string reason) => new(false, false, reason);

    public static ProbeResult Faulted(int exitCode, string detail) =>
        new(false, true, $"{(detail.Length > 0 ? detail + " · " : string.Empty)}exit code {exitCode}");
}
