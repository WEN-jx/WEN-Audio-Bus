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
    /// <summary>
    /// The time one module gets. Factory-only reading measured 20 s as enough; the probe now also
    /// instantiates every audio class to ask for its editor, and a shell that publishes a dozen
    /// plugins legitimately needs longer. A module that overruns is killed — its factory line is
    /// salvaged and only its tags are lost — so the cost of a generous bound is one slower first
    /// scan, not a wrong catalog.
    /// </summary>
    private static readonly TimeSpan PerModuleTimeout = TimeSpan.FromSeconds(35);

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
    /// Where remembered results are kept. Null means every module is read every time, which is
    /// the behaviour this type had before and the behaviour a caller gets by not setting this.
    /// </summary>
    public PluginIndexStore? Index { get; set; }

    /// <summary>
    /// How old a remembered <i>failure</i> may be before the module is asked again.
    /// </summary>
    /// <remarks>
    /// A success is worth remembering indefinitely: the module answered, and nothing about leaving
    /// it alone can change that. A failure is different — it may have been a one-off crash, a
    /// child that lost a race, or a plugin that has since been repaired without its binary
    /// changing in any way the fingerprint can see. Remembering it forever would turn one bad
    /// moment into a permanent absence, and the user would have to know to press rescan to find
    /// out. A week is long enough that a genuinely broken module is not retried on every launch,
    /// and short enough that a repaired one comes back on its own.
    /// </remarks>
    public static readonly TimeSpan FailureRetryAfter = TimeSpan.FromDays(7);

    /// <summary>
    /// Read every module even when the index already knows it.
    /// </summary>
    /// <remarks>
    /// The question the index cannot answer is "did somebody replace this file without changing
    /// its length or its timestamp". Pressing rescan is how a user asks it, and the answer is
    /// written back over whatever was remembered.
    /// </remarks>
    public bool ForceRescan { get; set; }

    /// <summary>How many modules of the last scan were answered from the index.</summary>
    public int LastScanFromIndex { get; private set; }

    /// <summary>How many modules of the last scan were actually read.</summary>
    public int LastScanProbed { get; private set; }

    /// <summary>
    /// Which modules the last scan had to read. A module that appears here on every run is a
    /// fingerprint that never holds still, which is worth knowing rather than assuming.
    /// </summary>
    public IReadOnlyList<string> LastProbedPaths => _probedPaths;

    private readonly List<string> _probedPaths = [];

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
        var remembered = new PluginIndexEntry?[candidates.Count];

        // What the index already knows, keyed by candidate. Loaded once rather than per module:
        // the folder walk is the part that has to happen every time, and the answers are already
        // on disk.
        var known = new Dictionary<string, PluginIndexEntry>(StringComparer.OrdinalIgnoreCase);
        if (Index is not null && !ForceRescan)
        {
            var loaded = Index.Load();
            if (loaded.State == PluginIndexState.Loaded)
            {
                foreach (var entry in loaded.Index.Entries)
                {
                    known[entry.Path] = entry;
                }
            }
        }

        int finished = 0;
        int fromIndex = 0;

        lock (_probedPaths)
        {
            _probedPaths.Clear();
        }

        Parallel.For(
            0,
            candidates.Count,
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallel },
            index =>
            {
                var candidate = candidates[index];
                var fingerprint = PluginIndexStore.FingerprintOf(candidate);

                if (!ForceRescan
                    && !string.Equals(fingerprint, "missing", StringComparison.Ordinal)
                    && known.TryGetValue(candidate, out var cached)
                    && string.Equals(cached.Fingerprint, fingerprint, StringComparison.Ordinal)
                    && (cached.Module is not null || FailureIsStillFresh(cached)))
                {
                    entries[index] = FromIndex(cached);
                    remembered[index] = cached;
                    Interlocked.Increment(ref fromIndex);
                }
                else
                {
                    var entry = Inspect(candidate);
                    entries[index] = entry;
                    remembered[index] = ToIndex(candidate, fingerprint, entry);

                    lock (_probedPaths)
                    {
                        _probedPaths.Add(candidate);
                    }
                }

                // Reported after the module is done, so the number is "modules read", not
                // "modules started" - a progress line that outruns the work is a lie.
                int done = Interlocked.Increment(ref finished);
                Progress?.Invoke($"{done}/{candidates.Count}  {System.IO.Path.GetFileName(candidate)}");
            });

        LastScanFromIndex = fromIndex;
        LastScanProbed = candidates.Count - fromIndex;

        // Written only for the candidates that exist now. A module that has been uninstalled
        // leaves nothing behind, so the index cannot grow without bound on a machine where
        // plugins come and go.
        Index?.Save(remembered.Where(entry => entry is not null).Select(entry => entry!));

        return entries;
    }

    /// <summary>Whether a remembered failure is recent enough to be believed.</summary>
    private static bool FailureIsStillFresh(PluginIndexEntry cached)
    {
        if (cached.ScannedUtc <= 0)
        {
            return false;
        }

        var scanned = new DateTimeOffset(cached.ScannedUtc, TimeSpan.Zero);
        return DateTimeOffset.UtcNow - scanned < FailureRetryAfter;
    }

    /// <summary>Rebuilds a scan entry from what the index remembered.</summary>
    private static PluginScanEntry FromIndex(PluginIndexEntry remembered)
    {
        var module = remembered.Module;

        if (module is null)
        {
            return new PluginScanEntry(
                remembered.Path, null, remembered.Failure ?? "the module could not be read");
        }

        var classes = module.Classes
            .Select(c => new PluginClass(
                c.Name,
                c.Category,
                c.ClassIndex,
                c.ClassId,
                c.Kind,
                c.HasView,
                c.SubCategories ?? string.Empty))
            .ToList();

        var descriptor = new PluginDescriptor(
            module.BinaryPath,
            module.BundlePath,
            module.Vendor,
            module.VendorUrl,
            module.VendorEmail,
            module.FactoryFlags,
            classes);

        return new PluginScanEntry(remembered.Path, descriptor, null);
    }

    /// <summary>Records what a scan just found, failures included.</summary>
    private static PluginIndexEntry ToIndex(string candidate, string fingerprint, PluginScanEntry entry)
    {
        var descriptor = entry.Descriptor;

        var module = descriptor is null
            ? null
            : new PluginIndexModule(
                descriptor.BinaryPath,
                descriptor.BundlePath,
                descriptor.Vendor,
                descriptor.VendorUrl,
                descriptor.VendorEmail,
                descriptor.FactoryFlags,
                descriptor.Classes
                    .Select(c => new PluginIndexClass(
                        c.Name,
                        c.Category,
                        c.ClassIndex,
                        c.ClassId,
                        c.Kind,
                        c.HasView,
                        string.IsNullOrEmpty(c.SubCategories) ? null : c.SubCategories))
                    .ToList());

        return new PluginIndexEntry(
            candidate, fingerprint, module, entry.Failure, DateTimeOffset.UtcNow.UtcTicks);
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

            bool timedOut = false;

            if (!process.WaitForExit((int)PerModuleTimeout.TotalMilliseconds))
            {
                TryKill(process);
                timedOut = true;
            }

            var stdout = output.GetAwaiter().GetResult();
            var stderr = error.GetAwaiter().GetResult();

            // The probe prints its factory line first and only then starts asking plugins for
            // editor views, so a module that hangs or faults while answering that second question
            // has already delivered its catalog entry. Salvaging it here is the difference between
            // "this plugin has no tags yet" and "this plugin vanished from the list".
            //
            // A module is free to print its own chatter to stdout, so the payload line is found by
            // trying to read it rather than by trusting its position.
            var lines = stdout
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            PluginScanEntry? entry = null;
            string? parseError = null;
            int payloadLine = -1;

            for (int i = 0; i < lines.Length; i++)
            {
                if (PluginScanPayload.TryParse(lines[i], candidate, out var parsed, out var why))
                {
                    entry = parsed;
                    payloadLine = i;
                    break;
                }

                parseError ??= why;
            }

            if (entry is null)
            {
                if (timedOut)
                {
                    return new PluginScanEntry(
                        candidate,
                        null,
                        $"the module did not answer within {PerModuleTimeout.TotalSeconds:0} s and was isolated");
                }

                // A probe that died without printing a single readable line: the exit code is the
                // only thing it left, and "crashed" and "refused" are different sentences on
                // purpose — one is the module's doing, the other is ours.
                if (process.ExitCode != 0)
                {
                    return NoAnswerEntry(candidate, process.ExitCode, stderr);
                }

                Trace?.Invoke($"{candidate}: {parseError}");
                return new PluginScanEntry(candidate, null, parseError ?? "the probe returned nothing readable");
            }

            string? viewLine = null;
            for (int i = payloadLine + 1; i < lines.Length; i++)
            {
                if (PluginScanViewPayload.TryParse(lines[i]) is { Count: > 0 })
                {
                    viewLine = lines[i];
                    break;
                }
            }

            return MergeViewAnswers(entry, viewLine);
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

    /// <summary>The entry for a probe that died before printing anything.</summary>
    private PluginScanEntry NoAnswerEntry(string candidate, int exitCode, string stderr)
    {
        var code = (uint)exitCode;
        Trace?.Invoke($"{candidate}: probe exited 0x{code:X8} {stderr}".Trim());
        return new PluginScanEntry(
            candidate,
            null,
            $"the module crashed the scanner (0x{code:X8}); it is isolated");
    }

    /// <summary>Folds the probe's second line — the view answers — into the classes it described.</summary>
    private static PluginScanEntry MergeViewAnswers(PluginScanEntry entry, string? viewLine)
    {
        if (entry.Descriptor is not { } descriptor)
        {
            return entry;
        }

        var answers = PluginScanViewPayload.TryParse(viewLine);
        if (answers is null || answers.Count == 0)
        {
            return entry;
        }

        var byIndex = answers
            .GroupBy(a => a.ClassIndex)
            .ToDictionary(g => g.Key, g => g.First().HasView);

        var classes = descriptor.Classes
            .Select(c => byIndex.TryGetValue(c.ClassIndex, out var hasView)
                ? c with { HasView = hasView }
                : c)
            .ToList();

        return entry with { Descriptor = descriptor with { Classes = classes } };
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

