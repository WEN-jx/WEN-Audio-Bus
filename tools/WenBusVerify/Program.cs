using System.Windows.Threading;

namespace WenBusVerify;

/// <summary>
/// Dependency-free verification harness for WEN Audio Bus.
/// Exits non-zero when any case fails, so it can gate a build or a stage.
/// </summary>
internal static class Program
{
    private const string DefaultRepoRoot = @"E:\Visualstudio\WENAudioBus";
    private const string DefaultOutputDirectory = @"E:\Temp\wenbusverify";

    [STAThread]
    private static int Main(string[] args)
    {
        // Helper mode: play a silent loop for a while so the parent verifier can
        // observe a real application session being created and destroyed.
        if (args.Length > 0 && args[0].Equals("--audio-helper", StringComparison.OrdinalIgnoreCase))
        {
            var seconds = args.Length > 1 && int.TryParse(args[1], out var parsed) ? parsed : 20;
            var wav = SilentTone.CreateSilentWav(Path.Combine(Path.GetTempPath(), "wenbusverify-helper"));
            SilentTone.Start(wav);
            Thread.Sleep(TimeSpan.FromSeconds(seconds));
            SilentTone.Stop();
            return 0;
        }

        // Scan-probe mode: the one-module question the isolated scanner asks a child of itself.
        // The scanner re-launches whatever executable it is running in, so this harness has to
        // answer that call too — otherwise a scan it starts would find nothing.
        if (args.Length > 0 && args[0].Equals("--plugin-scan-module", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]))
            {
                return 2;
            }

            try
            {
                var entry = new WenAudioBus.Core.Plugins.PluginScanner().Inspect(args[1]);
                Console.Out.WriteLine(WenAudioBus.Core.Plugins.PluginScanPayload.Serialize(entry));
                Console.Out.Flush();
                return 0;
            }
            catch (Exception ex)
            {
                Console.Out.WriteLine(WenAudioBus.Core.Plugins.PluginScanPayload.Serialize(
                    new WenAudioBus.Core.Plugins.PluginScanEntry(args[1], null, $"{ex.GetType().Name}: {ex.Message}")));
                Console.Out.Flush();
                return 0;
            }
        }

        // Mock-host mode: run the mock WEN Audio Platform over a real named pipe
        // as a separate process, so the adapter can be exercised against a real
        // out-of-process peer and then watch that peer disappear.
        if (args.Length > 0 && args[0].Equals("--platform-mock", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Length < 2)
            {
                Console.Error.WriteLine("--platform-mock requires a pipe name.");
                return 2;
            }

            var mockMode = args.Length > 2 && Enum.TryParse<MockPlatformMode>(args[2], ignoreCase: true, out var parsedMode)
                ? parsedMode
                : MockPlatformMode.Healthy;
            var seconds = args.Length > 3 && int.TryParse(args[3], out var parsedSeconds) ? parsedSeconds : 60;

            using var mock = new PlatformMockHost(args[1], mockMode);
            mock.Start();
            Thread.Sleep(TimeSpan.FromSeconds(seconds));
            return 0;
        }

        // Master volume check: a real, destructive-but-restored test of the
        // machine's default output endpoint. Never part of the default case
        // list, because it changes the audible volume for a few seconds.
        if (args.Length > 0 && args[0].Equals("--master-volume-check", StringComparison.OrdinalIgnoreCase))
        {
            var checkOutput = ArgValue(args, "--out") ?? DefaultOutputDirectory;
            return MasterVolumeCheck.Run(Path.Combine(checkOutput, "master-volume-check.json"));
        }

        var repoRoot = ArgValue(args, "--repo") ?? DefaultRepoRoot;
        var outputDirectory = ArgValue(args, "--out") ?? DefaultOutputDirectory;
        var productExecutable = ArgValue(args, "--product");

        var onlyKind = ArgValue(args, "--only");
        var onlyId = ArgValue(args, "--id");
        var includeRuntime = !args.Any(a => a.Equals("--static-only", StringComparison.OrdinalIgnoreCase));

        Directory.CreateDirectory(outputDirectory);

        var dispatcher = Dispatcher.CurrentDispatcher;
        var context = new VerifyContext(repoRoot, outputDirectory, dispatcher, productExecutable);

        var cases = VerifyRunner.Discover(repoRoot)
            .Where(c => includeRuntime || c.Kind != CaseKind.Runtime)
            .Where(c => onlyKind is null || c.Kind.ToString().Equals(onlyKind, StringComparison.OrdinalIgnoreCase))
            .Where(c => onlyId is null || c.Id.Contains(onlyId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        Console.WriteLine("WEN Audio Bus Verifier");
        Console.WriteLine($"  repo   : {repoRoot}");
        Console.WriteLine($"  output : {outputDirectory}");
        Console.WriteLine($"  cases  : {cases.Count}{(includeRuntime ? string.Empty : " (runtime excluded)")}");
        Console.WriteLine();

        var results = new List<CaseResult>();
        foreach (var test in cases)
        {
            var result = VerifyRunner.Run(test, context);
            results.Add(result);

            Console.WriteLine($"[{result.Outcome,-7}] {result.Id}  {result.Name}");
            Console.WriteLine($"           actual: {result.Actual}");
            if (result.Evidence is not null)
            {
                Console.WriteLine($"           evidence: {result.Evidence}");
            }
        }

        Console.WriteLine();
        Console.Write(VerifyRunner.RenderTable(results));

        var pass = results.Count(r => r.Outcome == "PASS");
        var fail = results.Count(r => r.Outcome == "FAIL");
        var skip = results.Count(r => r.Outcome == "SKIP");
        var blocked = results.Count(r => r.Outcome == "BLOCKED");

        var reportPath = Path.Combine(outputDirectory, "verify-report.json");
        VerifyRunner.WriteJsonReport(reportPath, results, repoRoot, GitHead(repoRoot));

        Console.WriteLine();
        Console.WriteLine($"summary : pass={pass} fail={fail} skip={skip} blocked={blocked}");
        Console.WriteLine($"report  : {reportPath}");

        return fail > 0 ? 1 : 0;
    }

    private static string? ArgValue(string[] args, string name)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
            {
                return args[i][(name.Length + 1)..];
            }

            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                return args[i + 1];
            }
        }

        return null;
    }

    /// <summary>Reads HEAD straight out of .git so no process is spawned.</summary>
    private static string GitHead(string repoRoot)
    {
        try
        {
            var headPath = Path.Combine(repoRoot, ".git", "HEAD");
            if (!File.Exists(headPath))
            {
                return "unknown";
            }

            var head = File.ReadAllText(headPath).Trim();
            if (!head.StartsWith("ref:", StringComparison.Ordinal))
            {
                return head;
            }

            var reference = head[4..].Trim();
            var refPath = Path.Combine(repoRoot, ".git", reference.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(refPath) ? File.ReadAllText(refPath).Trim() : reference;
        }
        catch
        {
            return "unknown";
        }
    }
}
