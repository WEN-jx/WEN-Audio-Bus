using System.Text.Json;
using System.Text.RegularExpressions;
using WenAudioBus.Core;

namespace WenBusVerify;

/// <summary>
/// V2-8 - packaging and release.
/// </summary>
/// <remarks>
/// <para>
/// The interesting part of this stage is not code, it is the promise the package makes: per-user,
/// no administrator, no driver, no service, HKCU only, and the user's data directory is never
/// touched. Those promises are only worth something if they are checked against the scripts that
/// actually run, so every static case here reads the shipped PowerShell and asserts a marker that
/// would disappear if the promise were broken.
/// </para>
/// <para>
/// The end-to-end evidence is produced by <c>packaging/Verify-Release.ps1</c>, which installs a
/// namespaced copy, launches it, uninstalls it, and writes <c>V2-8-e2e.json</c>. The model cases
/// below read that file rather than repeating the run: a case that claims "install works" without
/// a recorded install is exactly the kind of claim this suite exists to prevent. When the JSON is
/// absent the case is BLOCKED, never PASS.
/// </para>
/// </remarks>
internal static class V28PackagingChecks
{
    private const string E2eFileName = "V2-8-e2e.json";

    /// <summary>Where <c>Verify-Release.ps1</c> writes its evidence by default.</summary>
    private const string E2eDefaultPath = @"E:\Temp\wenbusverify\v2s8\V2-8-e2e.json";

    public static IEnumerable<TestCase> All()
    {
        // ================= Static =================

        yield return new TestCase(
            "V2-8-STA-001",
            "Every source of truth states the same release version",
            CaseKind.Static,
            "WenAudioBus.csproj, ProductInfo.cs, app.manifest, packaging/*.ps1 and README.txt present.",
            "Read each source and extract the version it states.",
            $"All of them state {ReleaseIdentity.Version} (and {ReleaseIdentity.FileVersion} where four parts are expected).",
            ctx =>
            {
                var sources = new (string Label, string? Text, string Pattern)[]
                {
                    ("WenAudioBus.csproj", Repo(ctx, "src", "WenAudioBus", "WenAudioBus.csproj"),
                        @"<Version>([^<]+)</Version>"),
                    ("csproj AssemblyVersion", Repo(ctx, "src", "WenAudioBus", "WenAudioBus.csproj"),
                        @"<AssemblyVersion>([^<]+)</AssemblyVersion>"),
                    ("csproj FileVersion", Repo(ctx, "src", "WenAudioBus", "WenAudioBus.csproj"),
                        @"<FileVersion>([^<]+)</FileVersion>"),
                    ("csproj InformationalVersion", Repo(ctx, "src", "WenAudioBus", "WenAudioBus.csproj"),
                        @"<InformationalVersion>([^<]+)</InformationalVersion>"),
                    ("ProductInfo.cs", Repo(ctx, "src", "WenAudioBus", "Core", "ProductInfo.cs"),
                        "Version = \"([^\"]+)\""),
                    ("app.manifest", Repo(ctx, "src", "WenAudioBus", "app.manifest"),
                        @"assemblyIdentity version=""([^""]+)"""),
                    ("Install.ps1", Repo(ctx, "packaging", "Install.ps1"),
                        @"\$Version\s+=\s+'([^']+)'"),
                    ("Build-Release.ps1", Repo(ctx, "packaging", "Build-Release.ps1"),
                        @"\$Version\s+=\s+'([^']+)'"),
                    ("README.txt", Repo(ctx, "packaging", "README.txt"),
                        @"WEN Audio Bus ([0-9]+\.[0-9]+\.[0-9]+)"),
                };

                var found = new List<string>();
                var problems = new List<string>();

                foreach (var source in sources)
                {
                    if (source.Text is null)
                    {
                        problems.Add($"{source.Label}: file not found");
                        continue;
                    }

                    var match = Regex.Match(source.Text, source.Pattern);
                    if (!match.Success)
                    {
                        problems.Add($"{source.Label}: no version found");
                        continue;
                    }

                    var value = match.Groups[1].Value;
                    found.Add($"{source.Label}={value}");

                    var isFourPart = value.Count(c => c == '.') == 3;
                    var expected = isFourPart ? ReleaseIdentity.FileVersion : ReleaseIdentity.Version;
                    if (!string.Equals(value, expected, StringComparison.Ordinal))
                    {
                        problems.Add($"{source.Label}: '{value}' != '{expected}'");
                    }
                }

                // The product constant the UI and the Platform registration read.
                if (!string.Equals(ProductInfo.Version, ReleaseIdentity.Version, StringComparison.Ordinal))
                {
                    problems.Add($"ProductInfo.Version '{ProductInfo.Version}' != '{ReleaseIdentity.Version}'");
                }

                if (!string.Equals(ProductInfo.Stage, ReleaseIdentity.Stage, StringComparison.Ordinal))
                {
                    problems.Add($"ProductInfo.Stage '{ProductInfo.Stage}' != '{ReleaseIdentity.Stage}'");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"{sources.Length} sources agree on {ReleaseIdentity.Version}; "
                        + $"ProductInfo {ProductInfo.Version}/{ProductInfo.Stage}",
                        string.Join("; ", found))
                    : CaseVerdict.Fail(string.Join(" | ", problems), string.Join("; ", found));
            });

        yield return new TestCase(
            "V2-8-STA-002",
            "The release build writes checksums for the folder and for the zip",
            CaseKind.Static,
            "packaging/Build-Release.ps1 present.",
            "Read the build script and look for the hashing steps and their order.",
            "A SHA256SUMS.txt is written inside the package before zipping, and another one next to the zip covers the archive and every packaged file.",
            ctx =>
            {
                var script = Repo(ctx, "packaging", "Build-Release.ps1");
                if (script is null)
                {
                    return CaseVerdict.Fail("packaging/Build-Release.ps1 not found");
                }

                var missing = new[]
                {
                    "Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256",
                    "SHA256SUMS.txt",
                    "$outerSums = Join-Path $OutputRoot 'SHA256SUMS.txt'",
                    "$stageSums = Join-Path $stage 'SHA256SUMS.txt'",
                }.Where(marker => !script.Contains(marker, StringComparison.Ordinal)).ToList();

                if (missing.Count > 0)
                {
                    return CaseVerdict.Fail("missing marker(s): " + string.Join(" | ", missing));
                }

                // The folder checksums have to exist before the archive is made, otherwise the
                // archive contains a package that cannot be verified in place.
                var stageAt = script.IndexOf("$stageSums = Join-Path $stage", StringComparison.Ordinal);
                var zipAt = script.IndexOf("CreateFromDirectory", StringComparison.Ordinal);

                if (stageAt < 0 || zipAt < 0 || stageAt > zipAt)
                {
                    return CaseVerdict.Fail(
                        $"the package checksums are written after the archive (stage {stageAt}, zip {zipAt})");
                }

                return CaseVerdict.Pass(
                    "SHA256SUMS.txt written inside the package before zipping, and again next to the zip");
            });

        yield return new TestCase(
            "V2-8-STA-003",
            "The installer only refuses when the folder it replaces is in use",
            CaseKind.Static,
            "packaging/Install.ps1 and Uninstall.ps1 present.",
            "Read the running-copy guard in both scripts.",
            "Both compare each process's path with the target executable instead of refusing on any process with the product's name.",
            ctx =>
            {
                var problems = new List<string>();

                foreach (var name in new[] { "Install.ps1", "Uninstall.ps1" })
                {
                    var script = Repo(ctx, "packaging", name);
                    if (script is null)
                    {
                        problems.Add($"{name}: not found");
                        continue;
                    }

                    foreach (var marker in new[] { "$targetExe", "$process.Path", "Get-Process -Name 'WENAudioBus'" })
                    {
                        if (!script.Contains(marker, StringComparison.Ordinal))
                        {
                            problems.Add($"{name}: missing '{marker}'");
                        }
                    }

                    // The old shape - refuse as soon as any process with the name exists - must be gone.
                    if (Regex.IsMatch(script, @"if\s*\(\s*\$running\.Count\s+-gt\s+0\s*\)"))
                    {
                        problems.Add($"{name}: still refuses on any process with the product name");
                    }
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        "both scripts compare the process path with the target executable, and still refuse when it cannot be read")
                    : CaseVerdict.Fail(string.Join(" | ", problems));
            });

        yield return new TestCase(
            "V2-8-STA-004",
            "The isolated-namespace switch exists, is validated, and changes no safety boundary",
            CaseKind.Static,
            "packaging/Install.ps1 and Uninstall.ps1 present.",
            "Read the -TestNamespace handling and the executable lines of both scripts.",
            "Both accept it, both validate it against a strict pattern, and neither gains HKLM, elevation, a driver or a service.",
            ctx =>
            {
                var problems = new List<string>();

                foreach (var name in new[] { "Install.ps1", "Uninstall.ps1" })
                {
                    var script = Repo(ctx, "packaging", name);
                    if (script is null)
                    {
                        problems.Add($"{name}: not found");
                        continue;
                    }

                    foreach (var marker in new[]
                             {
                                 "[string] $TestNamespace",
                                 "^[A-Za-z0-9-]{1,24}$",
                                 "$UninstallKeyBase",
                             })
                    {
                        if (!script.Contains(marker, StringComparison.Ordinal))
                        {
                            problems.Add($"{name}: missing '{marker}'");
                        }
                    }

                    var code = PowerShellCode(script);
                    var forbidden = new[] { "HKLM", "RunAs", "New-Service", "sc.exe", "pnputil", "devcon" };
                    foreach (var word in forbidden.Where(w => code.Contains(w, StringComparison.OrdinalIgnoreCase)))
                    {
                        problems.Add($"{name}: machine-wide operation '{word}'");
                    }
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        "-TestNamespace accepted and pattern-checked in both scripts; no HKLM, no elevation, no driver, no service")
                    : CaseVerdict.Fail(string.Join(" | ", problems));
            });

        yield return new TestCase(
            "V2-8-STA-005",
            "The V2 delivery documents exist",
            CaseKind.Static,
            "docs/release present.",
            "List the required 2.0.0 documents and the index.",
            "Release notes, user guide, install/upgrade/uninstall, known limits, device guide and the index are all present.",
            ctx =>
            {
                var required = new[]
                {
                    "V2-Release-Notes.md",
                    "V2-用户使用说明.md",
                    "V2-安装升级卸载与数据保护.md",
                    "V2-已知限制.md",
                    "V2-虚拟音频设备接入指引.md",
                    "README.md",
                };

                var missing = required
                    .Where(name => !File.Exists(Path.Combine(ctx.RepoRoot, "docs", "release", name)))
                    .ToList();

                return missing.Count == 0
                    ? CaseVerdict.Pass($"{required.Length} V2 documents present")
                    : CaseVerdict.Fail("missing: " + string.Join(", ", missing));
            });

        yield return new TestCase(
            "V2-8-STA-006",
            "The release package carries no test artefact",
            CaseKind.Static,
            "packaging/Build-Release.ps1 present.",
            "Read what the build script copies into the package.",
            "Only the installer, the uninstaller, the readme, the documents and the published payload; the verification harness and the verifier project are never copied.",
            ctx =>
            {
                var script = Repo(ctx, "packaging", "Build-Release.ps1");
                if (script is null)
                {
                    return CaseVerdict.Fail("packaging/Build-Release.ps1 not found");
                }

                var forbidden = new[] { "Verify-Release.ps1", "WenBusVerify", "bin\\Debug", "bin/Debug" };
                var found = forbidden
                    .Where(word => script.Contains(word, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (found.Count > 0)
                {
                    return CaseVerdict.Fail("the build script references: " + string.Join(", ", found));
                }

                // The payload must come from a self-contained Release publish.
                foreach (var marker in new[] { "--self-contained true", "$Configuration = 'Release'" })
                {
                    if (!script.Contains(marker, StringComparison.Ordinal))
                    {
                        return CaseVerdict.Fail($"missing publish marker '{marker}'");
                    }
                }

                return CaseVerdict.Pass(
                    "no harness and no Debug output is packaged; the payload is a self-contained Release publish");
            });

        yield return new TestCase(
            "V2-8-STA-007",
            "The release documents state the limits instead of hiding them",
            CaseKind.Static,
            "docs/release/V2-已知限制.md and V2-Release-Notes.md present.",
            "Read both documents and look for the honest statements.",
            "The known limits name the unavailability of audible processing, carry NOT VERIFIED items and the unsigned state; the release notes do not claim a signature.",
            ctx =>
            {
                var limits = Repo(ctx, "docs", "release", "V2-已知限制.md");
                var notes = Repo(ctx, "docs", "release", "V2-Release-Notes.md");

                if (limits is null || notes is null)
                {
                    return CaseVerdict.Fail("the V2 release documents are missing");
                }

                var problems = new List<string>();

                foreach (var marker in new[] { "NOT VERIFIED", "听不到", "未签名", "不安装、不启用、不卸载任何**驱动**" })
                {
                    if (!limits.Contains(marker, StringComparison.Ordinal))
                    {
                        problems.Add($"V2-已知限制.md does not mention '{marker}'");
                    }
                }

                if (!notes.Contains("未签名", StringComparison.Ordinal))
                {
                    problems.Add("V2-Release-Notes.md does not state the unsigned state");
                }

                // Nothing may claim the package is signed or verified by a publisher.
                foreach (var claim in new[] { "已签名", "签名已验证", "code signed by" })
                {
                    if (notes.Contains(claim, StringComparison.Ordinal) || limits.Contains(claim, StringComparison.Ordinal))
                    {
                        problems.Add($"a document claims '{claim}'");
                    }
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        "limits and release notes state the unsigned build, the unverified items and the audible-processing gap")
                    : CaseVerdict.Fail(string.Join(" | ", problems));
            });

        // ================= Model: the recorded end-to-end run =================

        yield return new TestCase(
            "V2-8-MOD-001",
            "The recorded end-to-end run passed every step",
            CaseKind.Model,
            "packaging/Verify-Release.ps1 has been run on this machine.",
            "Read V2-8-e2e.json and look at the outcome of each step.",
            "Every step is PASS and the summary reports no failure.",
            ctx => ReadE2e(ctx, document =>
            {
                var steps = document.RootElement.GetProperty("steps");
                var failures = new List<string>();
                int pass = 0, other = 0;

                foreach (var step in steps.EnumerateArray())
                {
                    var id = step.GetProperty("id").GetString() ?? "?";
                    var outcome = step.GetProperty("outcome").GetString() ?? "?";
                    if (string.Equals(outcome, "PASS", StringComparison.Ordinal))
                    {
                        pass++;
                    }
                    else
                    {
                        other++;
                        failures.Add($"{id}={outcome}");
                    }
                }

                if (steps.GetArrayLength() == 0)
                {
                    return CaseVerdict.Fail("the evidence file has no steps");
                }

                return other == 0
                    ? CaseVerdict.Pass($"{pass} step(s), all PASS")
                    : CaseVerdict.Fail($"{other} step(s) not PASS: " + string.Join(", ", failures));
            }));

        yield return new TestCase(
            "V2-8-MOD-002",
            "The recorded run covers every promised step and agrees with this build",
            CaseKind.Model,
            "packaging/Verify-Release.ps1 has been run against the current package.",
            "Read V2-8-e2e.json, compare its version and its step list with the expected ones.",
            "E2E-01 … E2E-18 are all present, the recorded version is the release version, and the run was not elevated.",
            ctx => ReadE2e(ctx, document =>
            {
                var problems = new List<string>();

                var expected = Enumerable.Range(1, 18).Select(i => $"E2E-{i:00}").ToList();
                var present = document.RootElement.GetProperty("steps").EnumerateArray()
                    .Select(step => step.GetProperty("id").GetString() ?? string.Empty)
                    .ToList();

                var missing = expected.Where(id => !present.Contains(id, StringComparer.Ordinal)).ToList();
                if (missing.Count > 0)
                {
                    problems.Add("missing step(s): " + string.Join(", ", missing));
                }

                // "E2E-17" runs a second install; the first one must still be there.
                if (present.Distinct(StringComparer.Ordinal).Count() != present.Count)
                {
                    problems.Add("a step was recorded twice");
                }

                var version = document.RootElement.GetProperty("version").GetString();
                if (!string.Equals(version, ReleaseIdentity.Version, StringComparison.Ordinal))
                {
                    problems.Add($"recorded version '{version}' != '{ReleaseIdentity.Version}'");
                }

                var host = document.RootElement.GetProperty("host");
                var elevated = host.GetProperty("elevated").GetBoolean();
                if (elevated)
                {
                    problems.Add("the run was elevated, so 'no administrator needed' is not proven");
                }

                var desktop = host.GetProperty("desktop").GetString();
                if (string.IsNullOrWhiteSpace(desktop))
                {
                    problems.Add("the run did not record the shell's desktop folder");
                }

                var package = document.RootElement.GetProperty("package");
                var payloadFiles = package.GetProperty("payloadFiles").GetInt32();
                if (payloadFiles <= 0)
                {
                    problems.Add("the recorded payload is empty");
                }

                return problems.Count == 0
                    ? CaseVerdict.Pass(
                        $"{present.Count} step(s) covering E2E-01…E2E-18, version {version}, "
                        + $"not elevated, {payloadFiles} payload files, desktop '{desktop}'")
                    : CaseVerdict.Fail(string.Join(" | ", problems));
            }));
    }

    // ---------------------------------------------------------------------
    // helpers
    // ---------------------------------------------------------------------

    /// <summary>
    /// Loads the recorded end-to-end evidence, or reports BLOCKED with the reason it is missing.
    /// </summary>
    private static CaseVerdict ReadE2e(VerifyContext ctx, Func<JsonDocument, CaseVerdict> inspect)
    {
        var candidates = new[]
        {
            Path.Combine(ctx.OutputDirectory, E2eFileName),
            E2eDefaultPath,
        };

        var path = candidates.FirstOrDefault(File.Exists);
        if (path is null)
        {
            return CaseVerdict.Blocked(
                "no recorded run: " + string.Join(" / ", candidates),
                "Run packaging/Verify-Release.ps1 -PackageDir <built package> first.");
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var verdict = inspect(document);

            // The path is worth carrying on every verdict: the report has to point at the evidence.
            return verdict with { Actual = $"{verdict.Actual} [{path}]" };
        }
        catch (Exception error)
        {
            return CaseVerdict.Fail($"the evidence file could not be read: {error.Message}");
        }
    }

    private static string? Repo(VerifyContext ctx, params string[] parts)
    {
        var path = Path.Combine(new[] { ctx.RepoRoot }.Concat(parts).ToArray());
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    /// <summary>
    /// The executable lines of a PowerShell script, with comments stripped, so a comment that
    /// names a forbidden operation is never mistaken for the operation itself.
    /// </summary>
    private static string PowerShellCode(string text)
    {
        var withoutBlocks = Regex.Replace(text, "<#.*?#>", string.Empty, RegexOptions.Singleline);
        var lines = withoutBlocks
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith("#", StringComparison.Ordinal));
        return string.Join("\n", lines);
    }
}
