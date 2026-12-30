using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace WenBusVerify;

/// <summary>
/// Dependency-free verification harness for WEN Audio Bus.
/// Exits non-zero when any case fails, so it can gate a build or a stage.
/// </summary>
internal static class Program
{
    [DllImport("user32.dll")]
    private static extern uint MsgWaitForMultipleObjects(
        uint count, IntPtr handles, bool waitAll, uint milliseconds, uint wakeMask);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool PeekMessage(
        out MSG message, IntPtr window, uint filterMin, uint filterMax, uint remove);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG message);

    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static extern bool DispatchMessage(ref MSG message);

    private const uint QS_ALLINPUT = 0x04FF;
    private const uint PM_REMOVE = 0x0001;

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr Window;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int PointX;
        public int PointY;
    }

    /// <summary>The product project, which only the checkout under test has.</summary>
    private const string RepoMarker = @"src\WenAudioBus\WenAudioBus.csproj";

    private const string DefaultOutputDirectory = @"E:\Temp\wenbusverify";

    [STAThread]
    private static int Main(string[] args)
    {
        // Helper mode: play a silent loop for a while so the parent verifier can
        // observe a real application session being created and destroyed.
        if (args.Length > 0 && args[0].Equals("--audio-helper", StringComparison.OrdinalIgnoreCase))
        {
            var tone = args.Length > 1 && args[1].Equals("--tone", StringComparison.OrdinalIgnoreCase);
            var secondsArg = tone ? 2 : 1;
            var seconds = args.Length > secondsArg && int.TryParse(args[secondsArg], out var parsed)
                ? parsed
                : 20;
            var wav = SilentTone.CreateSilentWav(
                Path.Combine(Path.GetTempPath(), "wenbusverify-helper"),
                tone ? 440 : 0);
            SilentTone.Start(wav);

            // A message loop is not optional here. winmm plays an asynchronous sound by posting
            // to the calling thread's queue, so a thread that only sleeps produces no sound and no
            // session - which made every "the application is playing" measurement quietly measure
            // nothing. Pumping the queue is what turns it into a real audio source.
            var deadline = Environment.TickCount64 + (seconds * 1000L);
            while (Environment.TickCount64 < deadline)
            {
                if (MsgWaitForMultipleObjects(0, IntPtr.Zero, false, 200, QS_ALLINPUT) == 0)
                {
                    while (PeekMessage(out var message, IntPtr.Zero, 0, 0, PM_REMOVE))
                    {
                        TranslateMessage(ref message);
                        DispatchMessage(ref message);
                    }
                }
            }

            SilentTone.Stop();
            return 0;
        }

        // Render mode: draw the full mixer into a PNG so a layout can be inspected, not inferred.
        if (args.Length > 0 && args[0].Equals("--render-ui", StringComparison.OrdinalIgnoreCase))
        {
            var path = args.Length > 1 ? args[1] : Path.Combine(DefaultOutputDirectory, "mixer.png");
            var wide = args.Length > 2 && int.TryParse(args[2], out var parsedWidth) ? parsedWidth : 1280;
            var tall = args.Length > 3 && int.TryParse(args[3], out var parsedHeight) ? parsedHeight : 720;

            var kind = args.Length > 4 ? args[4] : "mixer";

            // A sixth argument scales the render: a strip is forty pixels tall, and reading one from
            // a 1200-pixel picture is guesswork. 2 draws it at twice the resolution.
            var scale = args.Length > 5 && double.TryParse(args[5], out var parsedScale) ? parsedScale : 1.0;

            var themeName = ArgValue(args, "--theme") ?? (args.Length > 6 ? args[6] : "Dark");
            var theme = Enum.TryParse<WenAudioBus.Core.Theming.AppTheme>(themeName, ignoreCase: true, out var parsedTheme)
                ? parsedTheme
                : WenAudioBus.Core.Theming.AppTheme.Dark;

            return UiSnapshot.Run(path, wide, tall, kind, scale, theme);
        }

        // Engine-race mode: swap the chain while several threads process blocks. The audio path
        // holds no lock, so this is the only arrangement in which an out-of-step stage array and
        // fault map can be observed instead of assumed absent.
        if (args.Length > 0 && args[0].Equals("--engine-race", StringComparison.OrdinalIgnoreCase))
        {
            var raceSeconds = args.Length > 1 && double.TryParse(args[1], out var parsedRaceSeconds)
                ? parsedRaceSeconds
                : 3.0;
            return EngineRaceProbe.Run(raceSeconds, Path.Combine(DefaultOutputDirectory, "engine-race.json"));
        }

        // Gain-ramp mode: does a fader leave a step, and does a restore gain need one at all. Two
        // questions with different answers, measured on the same blocks the audio thread uses.
        if (args.Length > 0 && args[0].Equals("--gain-ramp", StringComparison.OrdinalIgnoreCase))
        {
            return GainRampProbe.Run(Path.Combine(DefaultOutputDirectory, "gain-ramp.txt"));
        }

        // Scope-probe mode: draw the input waveform with and without a meter, and count its trace.
        if (args.Length > 0 && args[0].Equals("--scope-probe", StringComparison.OrdinalIgnoreCase))
        {
            return ScopeProbe.Run(args.Length > 1 ? args[1] : Path.Combine(DefaultOutputDirectory, "scope.png"));
        }

        // Meter-probe mode: what each capture device reports right now, read-only.
        if (args.Length > 0 && args[0].Equals("--meter-probe", StringComparison.OrdinalIgnoreCase))
        {
            return MeterProbe.Run();
        }

        // Glyph-probe mode: draw the icon-font candidates, so the set is chosen by looking at it.
        if (args.Length > 0 && args[0].Equals("--glyph-probe", StringComparison.OrdinalIgnoreCase))
        {
            return GlyphProbe.Run(args.Length > 1 ? args[1] : Path.Combine(DefaultOutputDirectory, "glyphs.png"));
        }

        // Session-probe mode: what Windows is handing out on this machine right now, read-only.
        // The takeover decision - whether an application can be carried at all - is decided by
        // whether its session volume can be written. That is a fact about the machine, and it is
        // worth being able to read without asking anyone to click anything.
        if (args.Length > 0 && args[0].Equals("--session-probe", StringComparison.OrdinalIgnoreCase))
        {
            return SessionProbe.Run();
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

        var repoRoot = ResolveRepoRoot(ArgValue(args, "--repo"));
        if (repoRoot is null)
        {
            return 2;
        }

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

    /// <summary>
    /// Decides which checkout this run is about, and refuses to guess.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This used to fall back to a hard-coded path recorded on an earlier machine. Whenever that
    /// path happened to still exist, the entire suite was pointed at a different copy of the
    /// product and could report a clean run against code nobody was editing - which is worse than a
    /// harness that will not start, because it looks like evidence.
    /// </para>
    /// <para>
    /// So an explicit <c>--repo</c> is honoured but validated, and without one the root is found by
    /// walking up from this binary to the folder holding both the solution and the product project.
    /// If neither route yields a checkout, the run stops with an explanation. A report about the
    /// wrong tree is not a partial success; it is a wrong answer.
    /// </para>
    /// </remarks>
    private static string? ResolveRepoRoot(string? requested)
    {
        if (requested is not null)
        {
            var full = Path.GetFullPath(requested);
            if (LooksLikeRepoRoot(full))
            {
                return full;
            }

            Console.Error.WriteLine($"--repo is not a WEN Audio Bus checkout: {full}");
            Console.Error.WriteLine($"  expected {RepoMarker} and a *.slnx beside it.");
            return null;
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (LooksLikeRepoRoot(directory.FullName))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        Console.Error.WriteLine("Could not locate the checkout from the verifier's own location:");
        Console.Error.WriteLine($"  {AppContext.BaseDirectory}");
        Console.Error.WriteLine($"  Pass --repo <path> to the folder containing {RepoMarker}.");
        return null;
    }

    /// <summary>
    /// Both halves of the marker, not just the solution file: a stray <c>.sln</c> in a parent
    /// directory such as <c>Documents</c> would otherwise capture the walk and verify a folder that
    /// merely contains the checkout.
    /// </summary>
    private static bool LooksLikeRepoRoot(string directory) =>
        Directory.Exists(directory)
        && File.Exists(Path.Combine(directory, RepoMarker))
        && (Directory.GetFiles(directory, "*.slnx").Length > 0
            || Directory.GetFiles(directory, "*.sln").Length > 0);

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
