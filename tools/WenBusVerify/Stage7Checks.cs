using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using WenAudioBus.Core;
using WenAudioBus.Core.Audio;
using WenAudioBus.Core.Settings;
using WenAudioBus.ViewModels;

namespace WenBusVerify;

/// <summary>
/// Stage 7 — V1 sealing: the release version, the compact panel's device strip,
/// the per-user installer's safety properties, the delivery documents, and the
/// runtime evidence that the installed build really carries the release version.
/// </summary>
/// <remarks>
/// The cases here read the repository, exercise product types in-process, or
/// talk to the real endpoint — never the network and never the user's settings
/// directory. Anything that needs a real install is done by the packaging
/// scripts and recorded in the stage report instead.
/// </remarks>
internal static class Stage7Checks
{
    private const string ReleaseVersion = ReleaseIdentity.Version;

    public static IEnumerable<TestCase> All()
    {
        // ================= Static: release identity =================

        yield return new TestCase(
            "S7-STA-001",
            $"The release version {ReleaseIdentity.Version} is stated by every source of truth",
            CaseKind.Static,
            "WenAudioBus.csproj, ProductInfo.cs and packaging/ present.",
            "Read the four csproj version properties, ProductInfo and the packaging scripts.",
            $"Version, AssemblyVersion, FileVersion and InformationalVersion are {ReleaseIdentity.Version}; ProductInfo says {ReleaseIdentity.Version} / {ReleaseIdentity.Stage}; the installer stamps {ReleaseIdentity.Version}.",
            ctx =>
            {
                var csproj = Source(ctx, "WenAudioBus.csproj");
                if (csproj is null)
                {
                    return CaseVerdict.Fail("WenAudioBus.csproj not found");
                }

                var expected = new[]
                {
                    $"<Version>{ReleaseIdentity.Version}</Version>",
                    $"<AssemblyVersion>{ReleaseIdentity.FileVersion}</AssemblyVersion>",
                    $"<FileVersion>{ReleaseIdentity.FileVersion}</FileVersion>",
                    $"<InformationalVersion>{ReleaseIdentity.Version}</InformationalVersion>",
                };

                var missing = expected.Where(e => !csproj.Contains(e, StringComparison.Ordinal)).ToList();
                if (missing.Count > 0)
                {
                    return CaseVerdict.Fail("csproj is missing: " + string.Join(" | ", missing));
                }

                var info = Source(ctx, "Core", "ProductInfo.cs");
                if (info is null)
                {
                    return CaseVerdict.Fail("ProductInfo.cs not found");
                }

                var checks = RequireContains(
                    "ProductInfo.cs",
                    info,
                    $"Version = \"{ReleaseIdentity.Version}\"",
                    $"Stage = \"{ReleaseIdentity.Stage}\"");

                if (checks.Outcome != Outcome.Pass)
                {
                    return checks;
                }

                var installer = RepoText(ctx, "packaging", "Install.ps1");
                if (installer is null)
                {
                    return CaseVerdict.Fail("packaging/Install.ps1 not found");
                }

                var stamp = RequireContains("Install.ps1", installer, "$Version       = '" + ReleaseIdentity.Version + "'");
                if (stamp.Outcome != Outcome.Pass)
                {
                    return stamp;
                }

                return CaseVerdict.Pass(
                    $"csproj {ReleaseIdentity.Version} / {ReleaseIdentity.FileVersion}, "
                    + $"ProductInfo {ReleaseIdentity.Version} ({ReleaseIdentity.Stage}), "
                    + $"installer stamps {ReleaseIdentity.Version}");
            });

        // ================= Static: compact panel =================

        yield return new TestCase(
            "S7-STA-002",
            "Compact panel shows the default output device and its connection state",
            CaseKind.Static,
            "Views/CompactWindow.xaml present.",
            "Read the compact panel and look for the master row bindings.",
            "The panel binds the master row's device name and state (docs/V1/v1-scope.md M-02).",
            ctx => RequireContains(
                "CompactWindow.xaml",
                Source(ctx, "Views", "CompactWindow.xaml"),
                "DataContext=\"{Binding MasterRow}\"",
                "{Binding DeviceName}",
                "{Binding DeviceStateText"));

        yield return new TestCase(
            "S7-STA-003",
            "Compact panel carries the master volume and master mute",
            CaseKind.Static,
            "Views/CompactWindow.xaml present.",
            "Read the compact panel and look for the master slider and mute toggle.",
            "The panel offers a master volume slider and a master mute, bound to the master row.",
            ctx => RequireContains(
                "CompactWindow.xaml",
                Source(ctx, "Views", "CompactWindow.xaml"),
                "Style=\"{StaticResource MasterVolumeSlider}\"",
                "{Binding Mute, Mode=TwoWay}",
                "{Binding VolumeAvailable}"));

        yield return new TestCase(
            "S7-STA-004",
            "The device name is read through the official property store, read-only",
            CaseKind.Static,
            "CoreAudioInterop.cs and MasterVolumeController.cs present.",
            "Check the property-store interface, the friendly-name key and the access flags.",
            "IPropertyStore is declared, PKEY_Device_FriendlyName is used, the store is opened STGM_READ and never written.",
            ctx =>
            {
                var interop = Source(ctx, "Core", "Audio", "CoreAudioInterop.cs");
                var master = Source(ctx, "Core", "Audio", "MasterVolumeController.cs");
                if (interop is null || master is null)
                {
                    return CaseVerdict.Fail("interop or master controller not found");
                }

                var checks = RequireContains(
                    "CoreAudioInterop.cs",
                    interop,
                    "internal interface IPropertyStore",
                    "void OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties);",
                    "A45C254E-DF1C-4EFD-8020-67D146A850E0");

                if (checks.Outcome != Outcome.Pass)
                {
                    return checks;
                }

                var usage = RequireContains(
                    "MasterVolumeController.cs",
                    master,
                    "device.OpenPropertyStore(Stgm.Read, out store)",
                    "PropVariantType.LpwStr");

                if (usage.Outcome != Outcome.Pass)
                {
                    return usage;
                }

                // The store is opened read-only and nothing ever calls the write
                // half of the interface.
                if (master.Contains("SetValue(", StringComparison.Ordinal)
                    || master.Contains("Commit(", StringComparison.Ordinal))
                {
                    return CaseVerdict.Fail("the property store is written to, not only read");
                }

                if (interop.Contains("STGM_READWRITE", StringComparison.Ordinal))
                {
                    return CaseVerdict.Fail("a writable storage mode is declared");
                }

                return CaseVerdict.Pass(
                    "IPropertyStore declared; friendly name read with STGM_READ; no write path");
            });

        // ================= Static: installer =================

        yield return new TestCase(
            "S7-STA-005",
            "The installer is per-user and never elevates or writes machine-wide state",
            CaseKind.Static,
            "packaging/Install.ps1 present.",
            "Check the install root, the registry hive and the absence of elevation or service creation.",
            "Installs under LOCALAPPDATA, registers under HKCU, creates both shortcuts inside the current user's profile, and never touches HKLM, RunAs, a service or a driver.",
            ctx =>
            {
                var script = RepoText(ctx, "packaging", "Install.ps1");
                if (script is null)
                {
                    return CaseVerdict.Fail("packaging/Install.ps1 not found");
                }

                var checks = RequireContains(
                    "Install.ps1",
                    script,
                    "$env:LOCALAPPDATA",
                    "HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\WENAudioBus",
                    "[Environment]::GetFolderPath('Programs')",
                    "[Environment]::GetFolderPath('Desktop')");

                if (checks.Outcome != Outcome.Pass)
                {
                    return checks;
                }

                // Scan executable lines only. The script's header comment legitimately
                // *names* the machine-wide hive it refuses to use; naming is not using.
                var code = PowerShellCode(script);
                var forbidden = new[] { "HKLM", "RunAs", "New-Service", "sc.exe", "pnputil", "devcon" };
                var found = forbidden.Where(f => code.Contains(f, StringComparison.OrdinalIgnoreCase)).ToList();
                if (found.Count > 0)
                {
                    return CaseVerdict.Fail("machine-wide operation present: " + string.Join(", ", found));
                }

                return CaseVerdict.Pass(
                    "LOCALAPPDATA install root, HKCU registration, both shortcuts in the user profile, no HKLM / elevation / service / driver");
            });

        yield return new TestCase(
            "S7-STA-006",
            "The uninstaller removes only what the installer created",
            CaseKind.Static,
            "packaging/Uninstall.ps1 present.",
            "Check what the uninstaller deletes and confirm the data directory is never a target.",
            "It deletes the program folder, both of this product's shortcuts and the HKCU entry; it never deletes the data directory and never deletes a shortcut that is not ours.",
            ctx =>
            {
                var script = RepoText(ctx, "packaging", "Uninstall.ps1");
                if (script is null)
                {
                    return CaseVerdict.Fail("packaging/Uninstall.ps1 not found");
                }

                var checks = RequireContains(
                    "Uninstall.ps1",
                    script,
                    "Remove-Item -LiteralPath $InstallDir -Recurse -Force",
                    "Remove-Item -LiteralPath $UninstallKey -Recurse -Force",
                    "$DataDirectory = 'E:\\WEN Audio Bus Data'",
                    "[Environment]::GetFolderPath('Desktop')");

                if (checks.Outcome != Outcome.Pass)
                {
                    return checks;
                }

                if (script.Contains("Remove-Item -LiteralPath $DataDirectory", StringComparison.Ordinal))
                {
                    return CaseVerdict.Fail("the uninstaller deletes the user's data directory");
                }

                // The desktop shortcut must be removed only when it belongs to this
                // product; a shortcut the user put there under the same name stays.
                var guard = new[] { "$isOurs", "Split-Path -Leaf $target" };
                var missing = guard.Where(m => !script.Contains(m, StringComparison.Ordinal)).ToList();
                if (missing.Count > 0)
                {
                    return CaseVerdict.Fail(
                        "the desktop shortcut is not guarded by an ownership check: " + string.Join(", ", missing));
                }

                return CaseVerdict.Pass(
                    "program folder + both owned shortcuts + HKCU entry removed; data directory only named, never deleted");
            });

        yield return new TestCase(
            "S7-STA-007",
            "The release build is Release x64, self-contained and never Debug",
            CaseKind.Static,
            "packaging/Build-Release.ps1 present.",
            "Read the publish command the packaging script runs.",
            "Publishes Release, win-x64, self-contained; no Debug configuration is ever published.",
            ctx =>
            {
                var script = RepoText(ctx, "packaging", "Build-Release.ps1");
                if (script is null)
                {
                    return CaseVerdict.Fail("packaging/Build-Release.ps1 not found");
                }

                var checks = RequireContains(
                    "Build-Release.ps1",
                    script,
                    "$Configuration = 'Release'",
                    "$Runtime     = 'win-x64'",
                    "--self-contained true");

                if (checks.Outcome != Outcome.Pass)
                {
                    return checks;
                }

                if (Regex.IsMatch(script, @"-c\s+Debug", RegexOptions.IgnoreCase))
                {
                    return CaseVerdict.Fail("the packaging script publishes Debug");
                }

                return CaseVerdict.Pass(
                    "publish -c Release -r win-x64 --self-contained true; no Debug path");
            });

        yield return new TestCase(
            "S7-STA-008",
            "The installer payload is auditable: no download, no hidden execution",
            CaseKind.Static,
            "packaging/Install.ps1 present.",
            "Search the installer for network access or execution of anything outside the payload.",
            "No download command and no execution of anything but the product itself.",
            ctx =>
            {
                var script = RepoText(ctx, "packaging", "Install.ps1");
                if (script is null)
                {
                    return CaseVerdict.Fail("packaging/Install.ps1 not found");
                }

                var forbidden = new[]
                {
                    "Invoke-WebRequest", "Invoke-RestMethod", "Start-BitsTransfer",
                    "curl ", "wget ", "DownloadFile", "DownloadString",
                };

                var found = forbidden.Where(f => script.Contains(f, StringComparison.OrdinalIgnoreCase)).ToList();
                if (found.Count > 0)
                {
                    return CaseVerdict.Fail("network access in the installer: " + string.Join(", ", found));
                }

                // The only process the installer may start is the product, and
                // only when the caller asked for it.
                var starts = Regex.Matches(script, @"Start-Process\s+-FilePath\s+(\S+)")
                    .Select(m => m.Groups[1].Value)
                    .ToList();

                if (starts.Any(s => !s.Contains("installedExe", StringComparison.Ordinal)))
                {
                    return CaseVerdict.Fail("the installer starts something other than the product: "
                        + string.Join(", ", starts));
                }

                return CaseVerdict.Pass(
                    "no network access; the only Start-Process target is the installed executable");
            });

        // ================= Static: delivery documents =================

        yield return new TestCase(
            "S7-STA-009",
            "The V1 delivery documents exist",
            CaseKind.Static,
            "docs/release present.",
            "List the required delivery documents and check each one exists.",
            "Release notes, user guide, install/upgrade/uninstall, recovery, known limits and the V2 list are all present.",
            ctx =>
            {
                var required = new[]
                {
                    "V1-Release-Notes.md",
                    "V1-用户使用说明.md",
                    "V1-安装升级卸载与数据保护.md",
                    "V1-已知限制.md",
                    "V1-V2候选清单.md",
                    "V1-测试与验收汇总.md",
                };

                var missing = required
                    .Where(name => !File.Exists(Path.Combine(ctx.RepoRoot, "docs", "release", name)))
                    .ToList();

                return missing.Count == 0
                    ? CaseVerdict.Pass($"{required.Length} delivery documents present")
                    : CaseVerdict.Fail("missing: " + string.Join(", ", missing));
            });

        yield return new TestCase(
            "S7-STA-010",
            "The M-01 to M-14 acceptance table covers every sealing item",
            CaseKind.Static,
            "docs/release/V1-测试与验收汇总.md present.",
            "Read the acceptance table and check that all fourteen items are listed.",
            "M-01 through M-14 each appear with an outcome.",
            ctx =>
            {
                var path = Path.Combine(ctx.RepoRoot, "docs", "release", "V1-测试与验收汇总.md");
                if (!File.Exists(path))
                {
                    return CaseVerdict.Fail("V1-测试与验收汇总.md not found");
                }

                var text = File.ReadAllText(path);
                var missing = Enumerable.Range(1, 14)
                    .Select(i => $"M-{i:00}")
                    .Where(id => !text.Contains(id, StringComparison.Ordinal))
                    .ToList();

                return missing.Count == 0
                    ? CaseVerdict.Pass("M-01 … M-14 all present in the acceptance table")
                    : CaseVerdict.Fail("missing acceptance rows: " + string.Join(", ", missing));
            });

        // ================= Model =================

        yield return new TestCase(
            "S7-MOD-001",
            "The master row names the device and reports state when there is none",
            CaseKind.Model,
            "No audio device is required.",
            "Build the master row against a controller with no enumerator and read its presentation values.",
            "A generic device label, an 'not connected' state and no fabricated percentage.",
            ctx =>
            {
                var controller = new MasterVolumeController(ctx.Dispatcher, null);
                try
                {
                    controller.Start();

                    if (controller.IsAvailable)
                    {
                        return CaseVerdict.Fail("the controller claims availability without an enumerator");
                    }

                    var row = new MasterVolumeViewModel(controller);

                    if (row.DeviceName != "默认输出设备")
                    {
                        return CaseVerdict.Fail($"unexpected device label: {row.DeviceName}");
                    }

                    if (row.DeviceStateText != "未连接")
                    {
                        return CaseVerdict.Fail($"unexpected state text: {row.DeviceStateText}");
                    }

                    if (row.VolumeText != "--")
                    {
                        return CaseVerdict.Fail($"fabricated volume text: {row.VolumeText}");
                    }

                    return CaseVerdict.Pass(
                        $"DeviceName={row.DeviceName}, DeviceStateText={row.DeviceStateText}, VolumeText={row.VolumeText}");
                }
                finally
                {
                    controller.Dispose();
                }
            });

        yield return new TestCase(
            "S7-MOD-002",
            "Product identity reports the V1 release values",
            CaseKind.Model,
            "None.",
            "Read ProductInfo.",
            $"Version {ReleaseIdentity.Version} and stage {ReleaseIdentity.Stage}.",
            _ => ProductInfo.Version == ReleaseVersion && ProductInfo.Stage == ReleaseIdentity.Stage
                ? CaseVerdict.Pass($"Version={ProductInfo.Version}, Stage={ProductInfo.Stage}")
                : CaseVerdict.Fail($"Version={ProductInfo.Version}, Stage={ProductInfo.Stage}"));

        // ================= Runtime =================

        yield return new TestCase(
            "S7-RUN-001",
            "The default output device exposes a readable friendly name",
            CaseKind.Runtime,
            "A playback device is enabled.",
            "Start discovery, bind the master volume controller and read the device name through the product path.",
            "The controller reports a non-empty device name alongside the device id.",
            ctx =>
            {
                using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
                discovery.Start();

                var master = new MasterVolumeController(ctx.Dispatcher, discovery.Enumerator);
                try
                {
                    master.Start();

                    if (!master.IsAvailable)
                    {
                        return CaseVerdict.Blocked($"no usable default endpoint: {master.LastError}");
                    }

                    if (string.IsNullOrWhiteSpace(master.DeviceName))
                    {
                        return CaseVerdict.Fail(
                            $"device name unavailable for {master.DeviceId} - the compact panel would fall back");
                    }

                    return CaseVerdict.Pass($"device name = '{master.DeviceName}' (id {master.DeviceId})");
                }
                finally
                {
                    master.Dispose();
                }
            });

        yield return new TestCase(
            "S7-RUN-002",
            $"The built product assembly carries the {ReleaseIdentity.Version} release stamp",
            CaseKind.Runtime,
            "The product assembly is loaded.",
            "Read the file and informational version of the loaded WENAudioBus assembly.",
            $"FileVersion {ReleaseIdentity.FileVersion} and informational version {ReleaseIdentity.Version}.",
            _ =>
            {
                var location = typeof(ProductInfo).Assembly.Location;
                if (string.IsNullOrEmpty(location) || !File.Exists(location))
                {
                    return CaseVerdict.Fail("the product assembly location could not be resolved");
                }

                var info = FileVersionInfo.GetVersionInfo(location);
                var fileVersion = info.FileVersion ?? string.Empty;
                var productVersion = info.ProductVersion ?? string.Empty;

                return fileVersion == ReleaseIdentity.FileVersion && productVersion == ReleaseVersion
                    ? CaseVerdict.Pass($"FileVersion={fileVersion}, ProductVersion={productVersion}")
                    : CaseVerdict.Fail($"FileVersion={fileVersion}, ProductVersion={productVersion}");
            });

        yield return new TestCase(
            "S7-RUN-003",
            "The compact panel's master row is live once the mixer starts",
            CaseKind.Runtime,
            "A playback device is enabled; a scratch settings directory is writable.",
            "Load settings from a scratch directory, start the mixer view model and read the master row.",
            "MasterRow is present and names the device; the user's own settings directory is never touched.",
            ctx =>
            {
                var scratch = Path.Combine(ctx.OutputDirectory, "s7-scratch");
                Directory.CreateDirectory(scratch);

                using var settings = SettingsStore.Load(ctx.Dispatcher, scratch);
                using var mixer = new MixerViewModel(ctx.Dispatcher, settings);
                mixer.Start();

                if (mixer.MasterRow is null)
                {
                    return CaseVerdict.Fail("the compact panel would have no master row to bind");
                }

                if (string.IsNullOrWhiteSpace(mixer.MasterRow.DeviceName))
                {
                    return CaseVerdict.Fail("the master row reports no device name");
                }

                return CaseVerdict.Pass(
                    $"master row = '{mixer.MasterRow.DeviceName}' / {mixer.MasterRow.DeviceStateText} / {mixer.MasterRow.VolumeText}");
            });
    }

    // ---------------------------------------------------------------------
    // helpers
    // ---------------------------------------------------------------------

    private static string? Source(VerifyContext ctx, params string[] parts)
    {
        var path = Path.Combine(new[] { ctx.ProductProjectDirectory }.Concat(parts).ToArray());
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private static string? RepoText(VerifyContext ctx, params string[] parts)
    {
        var path = Path.Combine(new[] { ctx.RepoRoot }.Concat(parts).ToArray());
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private static CaseVerdict RequireContains(string label, string? text, params string[] needles)
    {
        if (text is null)
        {
            return CaseVerdict.Fail($"{label} not found");
        }

        var missing = needles.Where(n => !text.Contains(n, StringComparison.Ordinal)).ToList();
        return missing.Count == 0
            ? CaseVerdict.Pass($"{label}: {needles.Length} marker(s) present")
            : CaseVerdict.Fail($"{label} is missing: {string.Join(" | ", missing)}");
    }

    /// <summary>
    /// The executable lines of a PowerShell script: block comments (&lt;# ... #&gt;)
    /// and line comments (# ...) are removed first, so a comment that names a
    /// machine-wide hive or a driver tool can never be mistaken for an operation
    /// that actually uses one.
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
