using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;

namespace WenBusVerify;

/// <summary>Result of one verification case.</summary>
internal enum Outcome
{
    Pass,
    Fail,
    Skip,
    Blocked,
}

/// <summary>
/// What a case is allowed to touch. Kept explicit so a report can never blur a
/// source inspection into a claim about running behaviour.
/// </summary>
internal enum CaseKind
{
    /// <summary>Reads repository files only. No product code is executed.</summary>
    Static,

    /// <summary>Exercises product types in-process with synthetic inputs. No audio device is touched.</summary>
    Model,

    /// <summary>Talks to the real Windows Core Audio stack.</summary>
    Runtime,
}

internal sealed record TestCase(
    string Id,
    string Name,
    CaseKind Kind,
    string Preconditions,
    string Steps,
    string Expected,
    Func<VerifyContext, CaseVerdict> Body);

internal sealed record CaseVerdict(Outcome Outcome, string Actual, string? Evidence = null)
{
    public static CaseVerdict Pass(string actual, string? evidence = null) => new(Outcome.Pass, actual, evidence);
    public static CaseVerdict Fail(string actual, string? evidence = null) => new(Outcome.Fail, actual, evidence);
    public static CaseVerdict Skip(string actual, string? evidence = null) => new(Outcome.Skip, actual, evidence);

    /// <summary>Alias of <see cref="Skip"/> for cases that a precondition made inapplicable.</summary>
    public static CaseVerdict Skipped(string actual, string? evidence = null) => new(Outcome.Skip, actual, evidence);
    public static CaseVerdict Blocked(string actual, string? evidence = null) => new(Outcome.Blocked, actual, evidence);
}

internal sealed record CaseResult(
    string Id,
    string Name,
    string Kind,
    string Preconditions,
    string Steps,
    string Expected,
    string Outcome,
    string Actual,
    string? Evidence,
    long DurationMs);

/// <summary>Shared services handed to every case.</summary>
internal sealed class VerifyContext
{
    public VerifyContext(string repoRoot, string outputDirectory, Dispatcher dispatcher, string? productExecutable = null)
    {
        RepoRoot = repoRoot;
        OutputDirectory = outputDirectory;
        Dispatcher = dispatcher;
        ProductExecutablePath = ResolveProductExecutable(repoRoot, productExecutable);
    }

    /// <summary>Absolute path to the WEN Audio Bus repository root.</summary>
    public string RepoRoot { get; }

    /// <summary>Where evidence files produced by a case are written.</summary>
    public string OutputDirectory { get; }

    /// <summary>The STA dispatcher the verifier runs on.</summary>
    public Dispatcher Dispatcher { get; }

    /// <summary>
    /// The built product executable, or null when it could not be located.
    /// </summary>
    /// <remarks>
    /// Needed by the out-of-process plugin-host cases, which start a second instance of the
    /// <b>product</b> rather than of the verifier: the point of those cases is that the product can
    /// host plugins in a child of its own, so using the verifier as the child would prove the
    /// transport and not the product. A case that cannot find it reports BLOCKED with the reason
    /// rather than passing on a substitute.
    /// </remarks>
    public string? ProductExecutablePath { get; }

    private static string? ResolveProductExecutable(string repoRoot, string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return File.Exists(explicitPath) ? explicitPath : null;
        }

        // Fallback: the newest build under the product's own bin directory. Deliberately a search
        // rather than a fixed path, because the verifier must not encode how the product was built.
        try
        {
            var binRoot = Path.Combine(repoRoot, "src", "WenAudioBus", "bin");
            if (!Directory.Exists(binRoot))
            {
                return null;
            }

            return Directory
                .EnumerateFiles(binRoot, "WENAudioBus.exe", SearchOption.AllDirectories)
                .Select(path => new FileInfo(path))
                .OrderByDescending(info => info.LastWriteTimeUtc)
                .Select(info => info.FullName)
                .FirstOrDefault();
        }
        catch (Exception)
        {
            return null;
        }
    }

    public string ProductProjectDirectory => Path.Combine(RepoRoot, "src", "WenAudioBus");

    public string SourceDirectory => Path.Combine(ProductProjectDirectory);

    /// <summary>Every .cs / .xaml file in src, excluding build output.</summary>
    public IEnumerable<string> SourceFiles()
    {
        var root = SourceDirectory;
        if (!Directory.Exists(root))
        {
            yield break;
        }

        foreach (var file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var ext = Path.GetExtension(file);
            if (ext.Equals(".cs", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".xaml", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                yield return file;
            }
        }
    }

    /// <summary>
    /// Writes a case's raw evidence next to the report.
    /// </summary>
    /// <remarks>
    /// Evidence is written even when a case passes, because "it passed" is worthless without the
    /// numbers it passed against. A case that produces evidence and then fails leaves the file
    /// behind too — that is usually the most useful artifact of a failing run.
    /// </remarks>
    public void WriteEvidence(string fileName, string content)
    {
        try
        {
            Directory.CreateDirectory(OutputDirectory);
            File.WriteAllText(Path.Combine(OutputDirectory, fileName), content);
        }
        catch (Exception)
        {
            // Evidence capture must never turn a passing case into a failing one.
        }
    }

    /// <summary>Pumps the dispatcher for a while so queued Core Audio callbacks can run.</summary>
    public void PumpFor(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Send, Dispatcher) { Interval = duration };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    /// <summary>Pumps until the predicate is true or the timeout expires. Returns true when it became true.</summary>
    public bool PumpUntil(Func<bool> predicate, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (predicate())
            {
                return true;
            }

            PumpFor(TimeSpan.FromMilliseconds(100));
        }

        return predicate();
    }
}

internal static class VerifyRunner
{
    public static IReadOnlyList<TestCase> Discover(string repoRoot)
    {
        var cases = new List<TestCase>();
        cases.AddRange(StaticChecks.All(repoRoot));
        cases.AddRange(ModelChecks.All());
        cases.AddRange(RuntimeChecks.All());
        cases.AddRange(Stage2Checks.All());
        cases.AddRange(Stage3Checks.All());
        cases.AddRange(Stage4Checks.All());
        cases.AddRange(Stage5Checks.All());
        cases.AddRange(Stage6Checks.All());
        cases.AddRange(Stage7Checks.All());
        cases.AddRange(V2DspChecks.All());
        cases.AddRange(V23PluginChecks.All());
        cases.AddRange(V23BridgeChecks.All());
        cases.AddRange(V24LatencyChecks.All());
        cases.AddRange(V25MixChecks.All());
        cases.AddRange(V26SnapshotChecks.All());
        cases.AddRange(V27UiChecks.All());
        cases.AddRange(V28PackagingChecks.All());
        cases.AddRange(V31Checks.All());
        cases.AddRange(V34Checks.All());
        cases.AddRange(V3PluginChecks.All());
        cases.AddRange(V3IndexChecks.All());
        cases.AddRange(V3MixerChecks.All());
        cases.AddRange(V3RoutingChecks.All());
        cases.AddRange(PluginLivenessChecks.All());
        cases.AddRange(AudioFormatChecks.All());
        cases.AddRange(VolumeGestureChecks.All());
        cases.AddRange(PinRecoveryChecks.All());
        cases.AddRange(V3InputChecks.All());
        cases.AddRange(V3RackUiChecks.All());
        cases.AddRange(V3PluginP0Checks.All());
        cases.AddRange(V3SessionChecks.All());
        cases.AddRange(V3SessionNarrativeChecks.All());
        cases.AddRange(V3LanguageChecks.All());
        cases.AddRange(V3ThemeChecks.All());
        cases.AddRange(V3WindowChecks.All());
        cases.AddRange(FrameDragChecks.All());
        cases.AddRange(FrameLayerChecks.All());
        cases.AddRange(FrameStripChecks.All());
        cases.AddRange(EditorTargetChecks.All());
        cases.AddRange(AudioLatencyChecks.All());
        return cases;
    }

    public static CaseResult Run(TestCase test, VerifyContext context)
    {
        var sw = Stopwatch.StartNew();
        CaseVerdict verdict;
        try
        {
            verdict = test.Body(context);
        }
        catch (Exception ex)
        {
            verdict = CaseVerdict.Fail($"unhandled {ex.GetType().Name}: {ex.Message}");
        }

        sw.Stop();

        return new CaseResult(
            test.Id,
            test.Name,
            test.Kind.ToString(),
            test.Preconditions,
            test.Steps,
            test.Expected,
            verdict.Outcome.ToString().ToUpperInvariant(),
            verdict.Actual,
            verdict.Evidence,
            sw.ElapsedMilliseconds);
    }

    public static void WriteJsonReport(string path, IReadOnlyList<CaseResult> results, string repoRoot, string head)
    {
        var payload = new
        {
            tool = "WenBusVerify",
            schema = 1,
            generatedUtc = DateTime.UtcNow.ToString("o"),
            repoRoot,
            productHead = head,
            summary = new
            {
                total = results.Count,
                pass = results.Count(r => r.Outcome == "PASS"),
                fail = results.Count(r => r.Outcome == "FAIL"),
                skip = results.Count(r => r.Outcome == "SKIP"),
                blocked = results.Count(r => r.Outcome == "BLOCKED"),
                byKind = results.GroupBy(r => r.Kind).ToDictionary(g => g.Key, g => new
                {
                    total = g.Count(),
                    pass = g.Count(x => x.Outcome == "PASS"),
                    fail = g.Count(x => x.Outcome == "FAIL"),
                    skip = g.Count(x => x.Outcome == "SKIP"),
                    blocked = g.Count(x => x.Outcome == "BLOCKED"),
                }),
            },
            cases = results,
        };

        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json, new UTF8Encoding(false));
    }

    public static string RenderTable(IReadOnlyList<CaseResult> results)
    {
        var sb = new StringBuilder();
        sb.AppendLine("ID              KIND     RESULT   NAME");
        sb.AppendLine("--------------  -------  -------  ------------------------------------------------------------");
        foreach (var r in results)
        {
            sb.AppendLine($"{r.Id,-14}  {r.Kind,-7}  {r.Outcome,-7}  {r.Name}");
        }

        return sb.ToString();
    }
}
