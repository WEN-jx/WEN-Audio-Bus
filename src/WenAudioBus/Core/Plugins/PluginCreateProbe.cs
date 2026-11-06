using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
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

        // A child that died without answering is a suspicion, not a verdict. Two attempts are
        // cheaper than a plugin the user cannot add: the second run either answers, which settles
        // it, or dies the same way, which is the "this module really cannot be created" case the
        // refusal is for. Measured here, the flaky ones answer on the retry.
        if (result.Crashed)
        {
            var again = RunCore(hostPath, binaryPath, classIndex);

            if (again.Usable)
            {
                result = again;
            }
        }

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

            return Verdict(FirstMeaningfulLine(output.ToString()), child.ExitCode, error.ToString());
        }
        catch (Exception ex)
        {
            return ProbeResult.Refused($"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// What a finished child's answer means: its line, its exit code, and what it printed on the
    /// way out.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The line outranks the exit code, and that order is the whole of this method.</b> The child
    /// answers first and tears itself down afterwards, so a fault on the way out happens after the
    /// question has been answered. Reading the exit code first turns it into "the plugin crashed" —
    /// and that is not hypothetical: measured on this machine, Accentize's modules answered
    /// "create: ok" and then ended with 0xC0000005 inside <c>coreclr</c> once in twelve runs, which
    /// refused a plugin that had just processed a block cleanly. One vendor's whole catalogue can
    /// look broken that way, a module at a time.
    /// </para>
    /// <para>
    /// A child that died without answering is still a refusal. That is the case this probe exists
    /// for, and the same fault in this process would be the end of the session.
    /// </para>
    /// </remarks>
    internal static ProbeResult Verdict(string line, int exitCode, string errorText)
    {
        if (line.StartsWith("create: ok", StringComparison.OrdinalIgnoreCase))
        {
            return ProbeResult.Cleared(line);
        }

        if (line.StartsWith("create: failed", StringComparison.OrdinalIgnoreCase))
        {
            return ProbeResult.Refused(line);
        }

        if (exitCode != 0)
        {
            // A child that died prints whatever the runtime printed on the way out, which for a
            // native fault is a stack trace nobody needs in a status line. The first two lines are
            // the answer — "Fatal error." and the code — and the rest is noise.
            var detail = Summary(errorText) is { Length: > 0 } summary
                ? summary
                : line.Length > 0 ? Summary(line) : string.Empty;

            // Only a native fault is called a crash. A child that ended with a small code of its own
            // — an argument it could not parse, a runtime that would not start — says nothing about
            // the plugin, and telling the user their plugin crashed would be a guess dressed as a
            // finding.
            return IsNativeFault(exitCode)
                ? ProbeResult.Faulted(exitCode, detail)
                : ProbeResult.Refused($"试加载进程以 {exitCode} 退出"
                    + (detail.Length > 0 ? $"：{detail}" : string.Empty));
        }

        return ProbeResult.Refused(line.Length > 0 ? line : "试加载进程没有返回结果");
    }

    /// <summary>
    /// Whether an exit code is the shape Windows gives a process that faulted: an NTSTATUS, which is
    /// negative as a signed integer and <c>0xC0000000</c> or above as unsigned.
    /// </summary>
    internal static bool IsNativeFault(int exitCode) => exitCode < 0 || (uint)exitCode >= 0xC0000000;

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
    /// <para>
    /// Every exit goes through <see cref="Answer"/>, which writes the line and then ends the
    /// process where it stands. The exit code is still part of the answer — a module that faults
    /// before it can print has nothing to say — but the answer is written first, and nothing runs
    /// after it.
    /// </para>
    /// <para>
    /// <b>Why nothing may run after the answer.</b> The one thing this probe must never get wrong is
    /// turning a plugin that worked into a refusal. What happens after the line is written cannot
    /// change the verdict, so it must be able to fault without being read as one — and it does
    /// fault: Accentize's modules ended with 0xC0000005 inside <c>coreclr</c> roughly once in twelve
    /// runs, on the way out of <see cref="Vst3ProcessorInstance.Destroy"/> or in the runtime's own
    /// shutdown, after the block had processed cleanly. Leaving through the kernel, with no managed
    /// unwind and no DLL detach, removes that whole class of ending.
    /// </para>
    /// </remarks>
    public static int RunAsChild(string[] args)
    {
        if (args.Length < 3)
        {
            return Answer("create: failed  reason: usage: --plugin-create-probe <module> <classIndex>");
        }

        var path = args[1];
        if (!int.TryParse(args[2], out int classIndex))
        {
            return Answer("create: failed  reason: bad class index");
        }

        try
        {
            var descriptor = Vst3ModuleReader.TryRead(path, path, null, out var readFailure);
            if (descriptor is null)
            {
                return Answer($"create: failed  reason: {readFailure ?? "the module could not be read"}");
            }

            var chosen = descriptor.Classes.FirstOrDefault(c => c.ClassIndex == classIndex);
            if (chosen is null)
            {
                return Answer($"create: failed  reason: no class {classIndex} "
                    + $"of {descriptor.Classes.Count} in this module");
            }

            var instance = Vst3ProcessorInstance.TryCreate(descriptor, chosen, out var createFailure);
            if (instance is null)
            {
                return Answer($"create: failed  reason: {createFailure ?? "the instance could not be created"}");
            }

            try
            {
                var format = DspFormat.Create(48000, 2, 1024);

                if (!instance.Configure(format))
                {
                    return Answer($"create: failed  reason: "
                        + $"{instance.ConfigureFailure ?? "the plugin refused this format"}");
                }

                var input = new float[1024 * 2];
                var output = new float[1024 * 2];
                for (int i = 0; i < input.Length; i++)
                {
                    input[i] = 0.1f;
                }

                var outcome = instance.Process(input, output, 1024, 2);

                return Answer("create: ok  status: " + outcome.Status
                    + $"  latency: {instance.LatencySamples}"
                    + $"  tail: {instance.TailSamples}"
                    + (string.IsNullOrEmpty(outcome.Detail) ? string.Empty : "  detail: " + outcome.Detail));
            }
            finally
            {
                instance.Destroy();
            }
        }
        catch (Exception ex)
        {
            return Answer($"create: failed  reason: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Writes the one line the parent is waiting for and ends the process where it stands.
    /// </summary>
    /// <remarks>
    /// Terminating rather than returning is deliberate: a plugin instance is still alive at this
    /// point, and both <see cref="Vst3ProcessorInstance.Destroy"/> and the runtime's shutdown run
    /// code the plugin owns. Measured here, that code faults once in a dozen runs on Accentize's
    /// modules — after the answer, which is why the answer has to be the last thing that happens.
    /// The process is a throwaway child with nothing to save, so an abrupt end costs nothing and
    /// removes the fault from the verdict.
    /// </remarks>
    private static int Answer(string line)
    {
        Console.Out.WriteLine(line);
        Console.Out.Flush();

        NativeProcess.Terminate(NativeProcess.Current(), 0);

        // Only reached if terminating failed, in which case the caller's Environment.Exit is the
        // fallback and the line is already on the pipe either way.
        return 0;
    }

    /// <summary>The two kernel calls that end the child without unwinding anything.</summary>
    private static class NativeProcess
    {
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(IntPtr process, uint exitCode);

        public static IntPtr Current() => GetCurrentProcess();

        public static void Terminate(IntPtr process, uint exitCode)
        {
            try
            {
                TerminateProcess(process, exitCode);
            }
            catch
            {
                // A missing kernel32 cannot happen on this platform; a refusal to terminate is
                // handled by the caller's fallback.
            }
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
