using System.Diagnostics;
using System.IO;
using System.Text;

namespace WenAudioBus.Core.Plugins;

/// <summary>
/// Scans the VST3 folders without running a single line of plugin code in this process.
/// </summary>
/// <remarks>
/// <para>
/// The folder walk happens here; each candidate is then handed to a child of this executable
/// (<see cref="PluginScanPayload.Argument"/>), which loads the module, reads its factory, prints
/// one line and exits. A module that crashes takes the child, not the product, and is recorded as
/// a failed entry with the exit code.
/// </para>
/// <para>
/// <b>Why this exists at all.</b> The in-process scanner is not safe against real plugins: on this
/// machine ten WaveShell modules raise an access violation inside <c>GetPluginFactory</c>. The old
/// comment claiming "no module is instantiated, so a plugin that crashes on load cannot affect
/// this step" was wrong 鈥?loading a module to read its factory is already running its code.
/// </para>
/// <para>
/// The child is given a timeout. A module that hangs instead of crashing would otherwise stall the
/// scan forever; the child is ours, started a moment ago for this one question, so ending it is
/// not the same act as ending one of the user's applications.
/// </para>
/// </remarks>
internal sealed class IsolatedPluginScanner
{
    private static readonly TimeSpan PerModuleTimeout = TimeSpan.FromSeconds(20);

    private readonly PluginScanner _enumerator = new();
    private readonly string _hostPath;

    /// <param name="hostPath">The executable to re-launch. Defaults to this process's own image.</param>
    /// <param name="trace">Optional diagnostic sink.</param>
    public IsolatedPluginScanner(string? hostPath = null, Action<string>? trace = null)
    {
        _hostPath = hostPath ?? Environment.ProcessPath ?? string.Empty;
        Trace = trace;
    }

    /// <summary>Optional diagnostic sink for folder-level problems.</summary>
    public Action<string>? Trace { get; }

    /// <summary>Progress text for the UI, raised once per candidate.</summary>
    public Action<string>? Progress { get; set; }

    /// <summary>
    /// How many modules are read at once.
    /// </summary>
    /// <remarks>
    /// Each module is a child process of this executable, so the limit is really "how many WPF
    /// processes is it acceptable to start at once". Three is measured, not guessed: the scan is
    /// latency-bound (process start plus the plugin's own initialisation), and three takes a
    /// seventy-module scan from about two minutes to well under one without holding more than
    /// three children at a time. One child per module would start seventy at once and is not a
    /// behaviour this product wants on a user's machine.
    /// </remarks>
    private const int MaxParallel = 3;

    /// <summary>Reads every candidate under <paramref name="roots"/>, up to three children at a time.</summary>
    public IReadOnlyList<PluginScanEntry> Scan(IEnumerable<string> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);

        var candidates = _enumerator.EnumerateCandidates(roots).ToList();
        var entries = new PluginScanEntry[candidates.Count];
        int finished = 0;

        Parallel.For(
            0,
            candidates.Count,
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallel },
            index =>
            {
                var candidate = candidates[index];
                entries[index] = Inspect(candidate);

                // Reported after the module is done, so the number is "modules read", not
                // "modules started" - a progress line that outruns the work is a lie.
                int done = Interlocked.Increment(ref finished);
                Progress?.Invoke($"{done}/{candidates.Count}  {System.IO.Path.GetFileName(candidate)}");
            });

        return entries;
    }

    /// <summary>Reads one module in a child process.</summary>
    public PluginScanEntry Inspect(string candidate)
    {
        if (string.IsNullOrWhiteSpace(_hostPath) || !File.Exists(_hostPath))
        {
            return new PluginScanEntry(candidate, null, "the probe executable could not be located");
        }

        var start = new ProcessStartInfo(_hostPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add(PluginScanPayload.Argument);
        start.ArgumentList.Add(candidate);

        Process? process = null;
        try
        {
            process = Process.Start(start);
            if (process is null)
            {
                return new PluginScanEntry(candidate, null, "the probe could not be started");
            }

            // Read before waiting: a probe that fills the pipe would otherwise deadlock.
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit((int)PerModuleTimeout.TotalMilliseconds))
            {
                TryKill(process);
                return new PluginScanEntry(
                    candidate,
                    null,
                    $"the module did not answer within {PerModuleTimeout.TotalSeconds:0} s and was isolated");
            }

            var stdout = output.GetAwaiter().GetResult();
            var stderr = error.GetAwaiter().GetResult();

            if (process.ExitCode != 0)
            {
                var code = (uint)process.ExitCode;
                Trace?.Invoke($"{candidate}: probe exited 0x{code:X8} {stderr}".Trim());
                return new PluginScanEntry(
                    candidate,
                    null,
                    $"the module crashed the scanner (0x{code:X8}); it is isolated");
            }

            var line = stdout
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .LastOrDefault();

            if (!PluginScanPayload.TryParse(line, candidate, out var entry, out var parseError))
            {
                Trace?.Invoke($"{candidate}: {parseError}");
                return new PluginScanEntry(candidate, null, parseError);
            }

            return entry;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Trace?.Invoke($"{candidate}: probe failed: {ex.GetType().Name}: {ex.Message}");
            return new PluginScanEntry(candidate, null, $"the probe failed: {ex.GetType().Name}");
        }
        finally
        {
            process?.Dispose();
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(2000);
        }
        catch (Exception)
        {
            // The child is already gone, or the handle is closing. Either way nothing is owed.
        }
    }
}

