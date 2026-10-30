using System.Text.RegularExpressions;

namespace WenBusVerify;

/// <summary>
/// Repository-level invariants. These read files only; no product code runs and
/// no audio device is touched, so they are always available even when the
/// running instance blocks runtime testing.
/// </summary>
internal static class StaticChecks
{
    public static IEnumerable<TestCase> All(string repoRoot)
    {
        yield return new TestCase(
            "S1-STA-001",
            "Product project has zero third-party and zero project references",
            CaseKind.Static,
            "Repository present at the recorded root.",
            "Read src/WenAudioBus/WenAudioBus.csproj and count PackageReference / ProjectReference items.",
            "Zero PackageReference and zero ProjectReference in the product project.",
            ctx => CountReferences(ctx));

        yield return new TestCase(
            "S1-STA-002",
            "Shipped solution contains exactly one project",
            CaseKind.Static,
            "WENAudioBus.slnx present.",
            "Count <Project .../> entries in WENAudioBus.slnx.",
            "Exactly one project, and it is src/WenAudioBus/WenAudioBus.csproj.",
            ctx => CountSolutionProjects(ctx));

        yield return new TestCase(
            "S1-STA-003",
            "No non-public device-routing API is declared or called",
            CaseKind.Static,
            "src/ readable.",
            "Search every src file for IPolicyConfig / IAudioPolicyConfigFactory.",
            "No occurrence outside the documented 'Deliberately absent' comment block.",
            ctx => ForbiddenApiScan(ctx));

        yield return new TestCase(
            "S1-STA-004",
            "IPC stays confined to the platform boundary (V1 boundary N-12)",
            CaseKind.Static,
            "src/ readable.",
            "Search src for NamedPipe / PipeStream / MemoryMapped / Socket / JSON-RPC / WEN.Audio.Platform and locate each hit.",
            "Every match sits under Integration/ (the Platform boundary), under "
            + "Core/Plugins/Bridge/ (the V2 plugin host's private parent/child channel), or in "
            + "Core/Audio/MasterTap.cs (V3-9's published internal master, one mapped file and "
            + "nothing else, inventoried by V3-R-STA-002); nothing else in the product is a "
            + "transport client.",
            ctx => IpcScan(ctx));

        yield return new TestCase(
            "S1-STA-005",
            "Timer and thread inventory matches the low-power design",
            CaseKind.Static,
            "src/ readable.",
            "Count DispatcherTimer constructions and 'new Thread' occurrences.",
            "Exactly 4 DispatcherTimers, and exactly 5 'new Thread': the resident single-instance "
            + "listener, the V2 bridge child's single service loop (confined to "
            + "Core/Plugins/Bridge/), the audio engine's two — the render loop and the capture "
            + "opener, both in Core/Audio/ and both named — and the input meter's reader, which is "
            + "in Core/Audio/Wasapi/ and named. The fourth timer is the input waveform, which only "
            + "runs while the mixer is on screen.",
            ctx => TimerThreadInventory(ctx));

        yield return new TestCase(
            "S1-STA-006",
            "Product version constants agree",
            CaseKind.Static,
            "ProductInfo.cs and WenAudioBus.csproj present.",
            "Compare ProductInfo.Version with the csproj <Version>.",
            "Identical version strings.",
            ctx => VersionAgreement(ctx));

        yield return new TestCase(
            "S1-STA-007",
            "Frozen archive stays out of the shipped solution",
            CaseKind.Static,
            "archive/FROZEN.md present.",
            "Check FROZEN.md exists and that the solution references no archive path.",
            "FROZEN.md present; solution references no Driver/Engine/archive project.",
            ctx => FrozenBoundary(ctx));

        yield return new TestCase(
            "S1-STA-008",
            "No third-party test framework is referenced",
            CaseKind.Static,
            "Repository readable.",
            "Search the repository for xunit / nunit / mstest / Microsoft.NET.Test references.",
            "Zero matches: the verifier is dependency-free by design.",
            ctx => NoTestFramework(ctx));

        yield return new TestCase(
            "S1-STA-009",
            "Audio streaming stays confined to the audio path (V2 boundary N-08 revised)",
            CaseKind.Static,
            "src/ readable.",
            "Search src for IAudioRenderClient / IAudioCaptureClient / IAudioClient declarations or usage.",
            "Zero occurrences outside Core/Audio/Wasapi/ and AudioEngine.cs: the Control Plane never "
            + "opens an audio stream, and the one place that does is the audio path itself.",
            ctx => NoAudioStream(ctx));
    }

    private static CaseVerdict CountReferences(VerifyContext ctx)
    {
        var path = Path.Combine(ctx.ProductProjectDirectory, "WenAudioBus.csproj");
        if (!File.Exists(path))
        {
            return CaseVerdict.Fail($"missing {path}");
        }

        var text = File.ReadAllText(path);
        var packages = Regex.Matches(text, "<PackageReference\\b").Count;
        var projects = Regex.Matches(text, "<ProjectReference\\b").Count;

        return packages == 0 && projects == 0
            ? CaseVerdict.Pass($"PackageReference={packages}, ProjectReference={projects}")
            : CaseVerdict.Fail($"PackageReference={packages}, ProjectReference={projects}");
    }

    private static CaseVerdict CountSolutionProjects(VerifyContext ctx)
    {
        var path = Path.Combine(ctx.RepoRoot, "WENAudioBus.slnx");
        if (!File.Exists(path))
        {
            return CaseVerdict.Fail($"missing {path}");
        }

        var text = File.ReadAllText(path);
        var projects = Regex.Matches(text, "<Project\\s+Path=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();

        if (projects.Count != 1)
        {
            return CaseVerdict.Fail($"project count = {projects.Count}: {string.Join(", ", projects)}");
        }

        var normalised = projects[0].Replace('\\', '/');
        return normalised.Equals("src/WenAudioBus/WenAudioBus.csproj", StringComparison.OrdinalIgnoreCase)
            ? CaseVerdict.Pass($"1 project: {normalised}")
            : CaseVerdict.Fail($"unexpected project: {normalised}");
    }

    private static CaseVerdict ForbiddenApiScan(VerifyContext ctx)
    {
        var hits = new List<string>();
        foreach (var file in ctx.SourceFiles())
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.Contains("IPolicyConfig", StringComparison.Ordinal)
                    || line.Contains("IAudioPolicyConfigFactory", StringComparison.Ordinal))
                {
                    var isComment = line.TrimStart().StartsWith("//", StringComparison.Ordinal);
                    if (!isComment)
                    {
                        hits.Add($"{Path.GetFileName(file)}:{i + 1}: {line.Trim()}");
                    }
                }
            }
        }

        return hits.Count == 0
            ? CaseVerdict.Pass("no non-comment occurrence of IPolicyConfig / IAudioPolicyConfigFactory")
            : CaseVerdict.Fail($"{hits.Count} live occurrence(s): {string.Join(" | ", hits)}");
    }

    private static CaseVerdict IpcScan(VerifyContext ctx)
    {
        string[] needles =
        [
            "NamedPipe", "PipeStream", "MemoryMapped", "JsonRpc", "JSON-RPC",
            "WEN.Audio.Platform", "System.Net.Sockets", "CreateFileW",
        ];

        var hits = new List<string>();
        var escapes = new List<string>();
        foreach (var file in ctx.SourceFiles())
        {
            var relative = Path.GetRelativePath(ctx.ProductProjectDirectory, file);
            var confined = relative.StartsWith("Integration" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

            // V2-3 adds a second, deliberately narrow location. The V2 plugin host runs in a child
            // process, because the V2-0 audit measured 12 of 67 qualified plugins (18%) taking their
            // host down — and a plugin that kills its host cannot be contained inside it. A
            // parent/child channel is therefore required by the product's own design, and it is a
            // different thing in kind from the Platform boundary: private to the product's process
            // family, carrying only the product's own audio blocks and commands, never touching the
            // Platform.
            //
            // The rule is narrowed, not relaxed. Every transport indicator must still sit in one of
            // exactly two known directories, and V2-3-BRG-001 adds the other half of the claim: the
            // bridge directory itself must contain no Platform type, no socket and no pipe, with its
            // kernel objects inventoried as one event set and one mapped file.
            var bridgeDirectory = "Core" + Path.DirectorySeparatorChar + "Plugins"
                + Path.DirectorySeparatorChar + "Bridge" + Path.DirectorySeparatorChar;
            var inBridge = relative.StartsWith(bridgeDirectory, StringComparison.OrdinalIgnoreCase);

            // V3-9 adds a third, and it is the narrowest of the three: one file, whose only
            // transport is a single mapped file carrying the internal master to a consumer the user
            // chose. It is not a client of anything — nothing calls into it and nothing calls back —
            // it is the product publishing its own output, which is a different thing in kind from
            // either directory above. The exception is one named file rather than a directory, and
            // V3-R-STA-002 inventories everything it opens, so it cannot quietly grow into a second
            // transport.
            var masterTap = "Core" + Path.DirectorySeparatorChar + "Audio"
                + Path.DirectorySeparatorChar + "MasterTap.cs";
            var isTap = string.Equals(relative, masterTap, StringComparison.OrdinalIgnoreCase);

            var text = File.ReadAllText(file);
            foreach (var needle in needles)
            {
                if (!text.Contains(needle, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                hits.Add($"{relative}:{needle}");
                if (!confined && !inBridge && !isTap)
                {
                    escapes.Add($"{relative}:{needle}");
                }
            }
        }

        // Stage 1 asserted there was no IPC at all, because V1 had no Platform
        // boundary yet. Stage 6 (M-11) adds one on the user's instruction, so the
        // invariant becomes confinement rather than absence: the audio path,
        // the settings store, the view models and the tray must not become IPC
        // clients, and the whole protocol surface must live in one directory.
        // V2-3 keeps that rule and names the one additional directory the plugin
        // host is allowed to occupy.
        return escapes.Count == 0
            ? CaseVerdict.Pass($"all {hits.Count} IPC indicator(s) confined to Integration/, "
                + "Core/Plugins/Bridge/ or Core/Audio/MasterTap.cs")
            : CaseVerdict.Fail($"{escapes.Count} IPC indicator(s) escaped both boundaries: {string.Join(" | ", escapes)}");
    }

    private static CaseVerdict TimerThreadInventory(VerifyContext ctx)
    {
        var timers = new List<string>();
        var threads = new List<string>();

        // Relative paths are kept alongside the display names so the count can be tied to a
        // location rather than merely totalled. A count on its own would accept a thread appearing
        // anywhere in the product, which is exactly the drift this check exists to prevent.
        var threadLocations = new List<string>();

        foreach (var file in ctx.SourceFiles())
        {
            if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relative = Path.GetRelativePath(ctx.ProductProjectDirectory, file);
            var lines = File.ReadAllLines(file);

            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.Contains("new DispatcherTimer", StringComparison.Ordinal))
                {
                    timers.Add($"{Path.GetFileName(file)}:{i + 1}");
                }

                if (Regex.IsMatch(line, @"new\s+Thread\s*\("))
                {
                    threads.Add($"{Path.GetFileName(file)}:{i + 1}");
                    threadLocations.Add(relative);
                }
            }
        }

        // The resident product is still exactly three timers: the low-power design is unchanged,
        // and a V2 plugin that is not in use adds nothing to it (§0.3).
        //
        // V2-3 added a second thread, and it belongs to the bridge child, not to the resident
        // product: one thread serves both the command channel and the audio channel there, because
        // two would need a gate between them and the audio thread must never wait on a gate. The
        // audio path added the third, and it is the resident product's only real-time loop: it waits
        // on the render stream's event and owns every stream, so it cannot share a thread with the
        // dispatcher.
        //
        // V3-0 added the fourth: the capture opener. Opening a process-loopback stream is an
        // asynchronous call with a five-second ceiling, and Initialize can wait on the device, so
        // doing either on the render loop stops it and the device hears a gap — at the moment the
        // user changed something, which is the worst possible moment. The opener is a second
        // *wait* in the audio path, not a second audio path: it hands finished streams to the
        // render loop and never touches the graph. It therefore lives in Core/Audio/ with the
        // render thread, and both are required to be named so a third audio thread cannot appear
        // under the cover of "the count is right".
        var bridgeDirectory = "Core" + Path.DirectorySeparatorChar + "Plugins"
            + Path.DirectorySeparatorChar + "Bridge" + Path.DirectorySeparatorChar;
        var audioDirectory = "Core" + Path.DirectorySeparatorChar + "Audio" + Path.DirectorySeparatorChar;

        var bridgeThreads = threadLocations
            .Count(location => location.StartsWith(bridgeDirectory, StringComparison.OrdinalIgnoreCase));

        var audioThreads = threadLocations
            .Count(location => location.StartsWith(audioDirectory, StringComparison.OrdinalIgnoreCase));

        var residentThreads = threadLocations.Count - bridgeThreads - audioThreads;

        var enginePath = Path.Combine(ctx.ProductProjectDirectory, "Core", "Audio", "AudioEngine.cs");
        var engineText = File.Exists(enginePath) ? File.ReadAllText(enginePath) : string.Empty;
        var namedThreads = engineText.Contains("WEN capture opener", StringComparison.Ordinal)
                           && engineText.Contains("\"WEN audio\"", StringComparison.Ordinal);

        // V3-13 added two, and both are the input waveform: a timer in the control that draws it,
        // and one reader thread per open stream. Neither exists while the mixer is hidden, which is
        // what the switch on MixerViewModel is for; the count is here so a third reader cannot
        // appear without this number changing.
        var scopeTimer = timers.Any(entry => entry.StartsWith("WaveformScope.cs", StringComparison.OrdinalIgnoreCase));

        var meterPath = Path.Combine(ctx.ProductProjectDirectory, "Core", "Audio", "Wasapi", "MeterStream.cs");
        var meterText = File.Exists(meterPath) ? File.ReadAllText(meterPath) : string.Empty;
        var meterThreadNamed = meterText.Contains("\"wen-meter\"", StringComparison.Ordinal);

        var ok = timers.Count == 4 && scopeTimer && threads.Count == 5
            && bridgeThreads == 1 && audioThreads == 3 && residentThreads == 1
            && namedThreads && meterThreadNamed;

        var actual =
            $"DispatcherTimer={timers.Count} [{string.Join(", ", timers)}]; "
            + $"new Thread={threads.Count} [{string.Join(", ", threads)}]; "
            + $"resident={residentThreads}, bridge={bridgeThreads}, audio={audioThreads}; "
            + $"engine threads named={(namedThreads ? "yes" : "no")}; "
            + $"waveform timer={scopeTimer}, meter thread named={meterThreadNamed}";

        return ok ? CaseVerdict.Pass(actual) : CaseVerdict.Fail(actual);
    }

    private static CaseVerdict VersionAgreement(VerifyContext ctx)
    {
        var infoPath = Path.Combine(ctx.ProductProjectDirectory, "Core", "ProductInfo.cs");
        var projPath = Path.Combine(ctx.ProductProjectDirectory, "WenAudioBus.csproj");
        if (!File.Exists(infoPath) || !File.Exists(projPath))
        {
            return CaseVerdict.Fail("ProductInfo.cs or WenAudioBus.csproj missing");
        }

        var infoText = File.ReadAllText(infoPath);
        var projText = File.ReadAllText(projPath);

        var infoVersion = Regex.Match(infoText, @"Version\s*=\s*""([^""]+)""").Groups[1].Value;
        var projVersion = Regex.Match(projText, @"<Version>([^<]+)</Version>").Groups[1].Value;

        return infoVersion.Length > 0 && infoVersion == projVersion
            ? CaseVerdict.Pass($"both {infoVersion}")
            : CaseVerdict.Fail($"ProductInfo={infoVersion}, csproj={projVersion}");
    }

    private static CaseVerdict FrozenBoundary(VerifyContext ctx)
    {
        var frozen = Path.Combine(ctx.RepoRoot, "archive", "FROZEN.md");
        if (!File.Exists(frozen))
        {
            return CaseVerdict.Fail("archive/FROZEN.md missing");
        }

        var slnx = Path.Combine(ctx.RepoRoot, "WENAudioBus.slnx");
        var text = File.Exists(slnx) ? File.ReadAllText(slnx) : string.Empty;
        var leaks = new[] { "archive", "Driver", "Engine" }
            .Where(k => text.Contains(k, StringComparison.OrdinalIgnoreCase))
            .ToList();

        return leaks.Count == 0
            ? CaseVerdict.Pass("FROZEN.md present; solution references no frozen asset")
            : CaseVerdict.Fail($"solution mentions: {string.Join(", ", leaks)}");
    }

    private static CaseVerdict NoTestFramework(VerifyContext ctx)
    {
        // Scope: the shipped product only. The verifier's own sources legitimately
        // mention these names in the text of this very check.
        var hits = new List<string>();
        var roots = new[] { Path.Combine(ctx.RepoRoot, "src") };
        foreach (var root in roots.Where(Directory.Exists))
        {
            foreach (var file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                    || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var ext = Path.GetExtension(file);
                if (!ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase)
                    && !ext.Equals(".cs", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var text = File.ReadAllText(file);
                foreach (var needle in new[] { "xunit", "nunit", "mstest", "Microsoft.NET.Test" })
                {
                    if (text.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    {
                        hits.Add($"{Path.GetFileName(file)}:{needle}");
                    }
                }
            }
        }

        return hits.Count == 0
            ? CaseVerdict.Pass("no third-party test framework referenced")
            : CaseVerdict.Fail(string.Join(" | ", hits));
    }

    private static CaseVerdict NoAudioStream(VerifyContext ctx)
    {
        // V2 adds an audio path, and the invariant moves from absence to confinement: the stream
        // interfaces exist, but only in the two places that implement the path, and no other part
        // of the product may name them. This is stricter than a simple allowlist because a control
        // plane file that mentions a stream interface is exactly the drift the check exists for.
        string[] needles = ["IAudioRenderClient", "IAudioCaptureClient", "IAudioClient", "WASAPI", "Loopback"];

        var allowed = new[]
        {
            "Core" + Path.DirectorySeparatorChar + "Audio" + Path.DirectorySeparatorChar + "Wasapi"
                + Path.DirectorySeparatorChar,
            "Core" + Path.DirectorySeparatorChar + "Audio" + Path.DirectorySeparatorChar + "AudioEngine.cs",

            // V3-9 names the kinds of signal the graph can carry, and one of them is a loopback.
            // That is a name in a closed enum, not a stream: this file declares no interface and
            // opens nothing, and putting it here keeps the rule intact for every other file — a
            // new file that mentions a loopback still fails.
            "Core" + Path.DirectorySeparatorChar + "Dsp" + Path.DirectorySeparatorChar + "Routing"
                + Path.DirectorySeparatorChar + "SignalKind.cs",
        };

        var hits = new List<string>();
        var inPath = new List<string>();

        foreach (var file in ctx.SourceFiles())
        {
            var relative = Path.GetRelativePath(ctx.ProductProjectDirectory, file);
            bool isAudioPath = allowed.Any(prefix =>
                prefix.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                    ? string.Equals(relative, prefix, StringComparison.OrdinalIgnoreCase)
                    : relative.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                foreach (var needle in needles)
                {
                    if (!lines[i].Contains(needle, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var isComment = lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal);
                    if (isComment)
                    {
                        continue;
                    }

                    if (isAudioPath)
                    {
                        inPath.Add($"{relative}:{i + 1}:{needle}");
                    }
                    else
                    {
                        hits.Add($"{relative}:{i + 1}:{needle}");
                    }
                }
            }
        }

        if (hits.Count > 0)
        {
            return CaseVerdict.Fail("the streaming surface escaped the audio path: " + string.Join(" | ", hits));
        }

        return inPath.Count > 0
            ? CaseVerdict.Pass($"{inPath.Count} stream reference(s), all under Core/Audio/Wasapi/ or in AudioEngine.cs")
            : CaseVerdict.Fail("the audio path declares no stream interface at all");
    }
}
