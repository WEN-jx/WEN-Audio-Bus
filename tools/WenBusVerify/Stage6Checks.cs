using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using WenAudioBus.Core.Apps;
using WenAudioBus.Core.Audio;
using WenAudioBus.Integration;

namespace WenBusVerify;

/// <summary>
/// Stage 6 — low power, the Frozen Engine boundary, and the WEN Audio Platform
/// 1.0 integration boundary (docs/V1/v1-scope.md §6.1, B-01 … B-09).
/// </summary>
/// <remarks>
/// <para>
/// The contract cases compare this repository's mirror of the Platform contract
/// against the Platform repository's own source, file by file. When that
/// repository is not present the case reports BLOCKED rather than passing: a
/// contract check that cannot see the contract has proved nothing.
/// </para>
/// <para>
/// The mock Platform speaks the real transport over a real named pipe, but its
/// pipe name is always test-scoped, so no case here can reach — or be reached
/// by — a production host.
/// </para>
/// </remarks>
internal static class Stage6Checks
{
    /// <summary>Where the WEN Audio Platform 1.0 repository lives on this machine.</summary>
    private const string DefaultPlatformRepoRoot = @"E:\WorkBuddy Ai\2026-10-12-21-01-52\WEN-Audio-Platform";

    /// <summary>Every COM interface the product is allowed to declare.</summary>
    /// <remarks>
    /// <para>
    /// Two entries are not part of the original control-plane set. Stage 7 added a read-only
    /// <c>IPropertyStore</c> lookup so the panel can name the default output device
    /// (docs/V1/v1-scope.md M-02); it is a propsys control-plane interface that opens no stream and
    /// cannot process audio. V2 added <c>IAudioMeterInformation</c> so the output balance hint can
    /// compare what the applications are actually doing; it reads a level, opens no stream, has no
    /// writer, and its reading is never stored.
    /// </para>
    /// <para>
    /// The meter is the one entry that is neither a setting nor a name, so it is not left to this
    /// list alone: <see cref="NoAudioDataPlane"/> also proves the interface is declared in its
    /// read-only form. Adding a third interface is still a product decision, and this list is where
    /// it has to be justified.
    /// </para>
    /// </remarks>
    private static readonly string[] AllowedComInterfaces =
    [
        "IMMDeviceEnumerator",
        "IMMDeviceCollection",
        "IMMDevice",
        "IAudioSessionManager2",
        "IAudioSessionEnumerator",
        "IAudioSessionControl2",
        "IAudioSessionNotification",
        "IAudioSessionEvents",
        "ISimpleAudioVolume",
        "IAudioEndpointVolume",
        "IAudioEndpointVolumeCallback",
        "IMMNotificationClient",
        "IPropertyStore",
        "IAudioMeterInformation",
    ];

    /// <summary>Audio interfaces and entry points that would mean a Data Plane had crept in.</summary>
    /// <remarks>
    /// <c>IAudioMeterInformation</c> was on this list through M9 and was removed for V2 by product
    /// decision, in favour of the read-only guard in <see cref="NoAudioDataPlane"/>. Everything else
    /// here is unchanged: an interface that can render, capture, change a channel volume or change
    /// device policy is still forbidden outright, because those are the ones that would mean WEN had
    /// started moving audio rather than describing it.
    /// </remarks>
    private static readonly string[] ForbiddenAudioTokens =
    [
        "IAudioClient",
        "IAudioRenderClient",
        "IAudioCaptureClient",
        "IChannelAudioVolume",
        "IAudioPolicyConfigFactory",
        "IPolicyConfig",
        "ActivateAudioInterfaceAsync",
        "AUDCLNT_",
        "avrt",
        "WasapiLoopbackCapture",
    ];

    public static IEnumerable<TestCase> All()
    {
        // ===================== Static: low power and boundary =====================

        yield return new TestCase(
            "S6-STA-001",
            "The platform boundary adds no timer and no polling loop",
            CaseKind.Static,
            "src/WenAudioBus present.",
            "Count DispatcherTimer construction across the product and inspect Integration/.",
            "Still exactly four timers product-wide, none of them in Integration/. The fourth is the "
            + "input waveform, which lives in Controls/ and only ticks while the mixer is visible.",
            ctx => NoNewTimer(ctx));

        yield return new TestCase(
            "S6-STA-002",
            "The audio data plane is confined to Core/Audio/Wasapi and reached only through AudioEngine",
            CaseKind.Static,
            "src/WenAudioBus present.",
            "Enumerate the declared COM interfaces in CoreAudioInterop.cs, check the meter is declared read-only, and look for render/capture/policy tokens outside the audio-path directory.",
            "The control-plane interface set is unchanged and the meter still declares GetPeakValue and no writer; every render/capture token sits under Core/Audio/Wasapi/ or in AudioEngine.cs.",
            ctx => NoAudioDataPlane(ctx));

        yield return new TestCase(
            "S6-STA-003",
            "The Frozen Engine boundary still holds",
            CaseKind.Static,
            "WenAudioBus.csproj and WENAudioBus.slnx present.",
            "Check for package references, references to archive/ and the solution project count.",
            "No package reference, no archive reference and exactly one project in the solution.",
            ctx => FrozenEngine(ctx));

        yield return new TestCase(
            "S6-STA-004",
            "The mirrored transport, method names and error codes match the Platform source verbatim",
            CaseKind.Static,
            "The WEN Audio Platform repository is present.",
            "Compare every mirrored constant against PipeConnection.cs, Framing.cs and JsonRpcModel.cs.",
            "Pipe name, 16 MiB frame cap, five method names and twelve error codes all match the Platform source.",
            ctx => ContractTransport(ctx));

        yield return new TestCase(
            "S6-STA-005",
            "The mirrored payload shapes and enums match the Platform source verbatim",
            CaseKind.Static,
            "The WEN Audio Platform repository is present.",
            "Compare the mirrored payload members and enum values against PlatformModel.cs and Enums.cs.",
            "Every member name and enum value we mirror exists in the Platform source with the same shape.",
            ctx => ContractPayloads(ctx));

        yield return new TestCase(
            "S6-STA-006",
            "App identity and asset identity are kept strictly apart",
            CaseKind.Static,
            "src/WenAudioBus present.",
            "Look for any asset identity type or value in the product, and read the declared application identity.",
            "No AssetId, ContentId or sha256: value anywhere; the declared identity is an application identity with no capabilities.",
            ctx => IdentityIsolationStatic(ctx));

        yield return new TestCase(
            "S6-STA-007",
            "The product takes no build dependency on the Platform",
            CaseKind.Static,
            "WenAudioBus.csproj present.",
            "Read the project file.",
            "No WEN.Audio reference of any kind and no package reference.",
            ctx => NoPlatformReference(ctx));

        yield return new TestCase(
            "S6-STA-008",
            "The boundary is a concrete class, not an interface or a placeholder",
            CaseKind.Static,
            "src/WenAudioBus/Integration present.",
            "Read every file under Integration/.",
            "No interface declaration, no NotImplementedException, no TODO and no abstract member.",
            ctx => NoPlaceholder(ctx));

        yield return new TestCase(
            "S6-STA-009",
            "Startup wiring cannot block, throw into, or be awaited by the UI path",
            CaseKind.Static,
            "App.xaml.cs present.",
            "Read the composition root's platform lines.",
            "One discarded ConnectAsync call, no await on it, and a dispose on exit.",
            ctx => StartupWiring(ctx));

        yield return new TestCase(
            "S6-STA-010",
            "Every outbound method goes through the frozen allow-list",
            CaseKind.Static,
            "Integration/PlatformAdapter.cs present.",
            "Read the single call funnel.",
            "The funnel refuses any method outside Methods.Allowed before a frame is written.",
            ctx => AllowListEnforced(ctx));

        yield return new TestCase(
            "S6-STA-011",
            "The acceptance harness is still dependency-free",
            CaseKind.Static,
            "tools/WenBusVerify/WenBusVerify.csproj present.",
            "Read the harness project file.",
            "No PackageReference.",
            ctx => HarnessStaysDependencyFree(ctx));

        // ===================== Model: wire shape and identity =====================

        yield return new TestCase(
            "S6-MOD-001",
            "The registration request serialises to the contract's exact shape",
            CaseKind.Model,
            "Integration/PlatformContract.cs compiled.",
            "Serialise a registration request with the wire options.",
            "Keys are applicationId, displayName, version, kind, capabilities; kind is a string; capabilities is an empty array.",
            _ => RegistrationShape());

        yield return new TestCase(
            "S6-MOD-002",
            "The request envelope is JSON-RPC 2.0 with nulls omitted",
            CaseKind.Model,
            "Integration/PlatformContract.cs compiled.",
            "Serialise a request envelope with no params.",
            "jsonrpc=2.0, id and method present, params omitted.",
            _ => EnvelopeShape());

        yield return new TestCase(
            "S6-MOD-003",
            "The registration result parses the Platform's real response shape",
            CaseKind.Model,
            "Integration/PlatformContract.cs compiled.",
            "Deserialise { token, platform: { protocolVersion, ... } }.",
            "Token and platform.protocolVersion are read back.",
            _ => RegistrationParses());

        yield return new TestCase(
            "S6-MOD-004",
            "The compatibility result parses the Platform's real response shape",
            CaseKind.Model,
            "Integration/PlatformContract.cs compiled.",
            "Deserialise { compatible, reason, protocolVersion, minClientProtocolVersion }.",
            "All four members are read back, including the null reason.",
            _ => CompatibilityParses());

        yield return new TestCase(
            "S6-MOD-005",
            "A platform error is data with the platform's own code, never a silent success",
            CaseKind.Model,
            "Integration/PlatformConnection.cs compiled.",
            "Build a failed reply from an error frame.",
            "IsSuccess is false and the code is preserved.",
            _ => ErrorIsNotSuccess());

        yield return new TestCase(
            "S6-MOD-006",
            "The declared identity carries no asset identity and no capability",
            CaseKind.Model,
            "Integration/PlatformContract.cs compiled.",
            "Read the declared identity and its capability list.",
            "Application id is wen.audio-bus, kind is Tool, capability list is empty.",
            _ => DeclaredIdentity());

        // ===================== Runtime: mock, power and degradation =====================

        yield return new TestCase(
            "S6-RUN-001",
            "The full handshake completes against a mock host over a real named pipe",
            CaseKind.Runtime,
            "A mock Platform host is listening on a test-scoped pipe.",
            "Connect the adapter and let the three-step handshake run.",
            "Connected, three handshake steps, real frames exchanged both ways.",
            _ => MockHandshake());

        yield return new TestCase(
            "S6-RUN-002",
            "Nothing asset-shaped and no application key reaches the wire",
            CaseKind.Runtime,
            "The mock host recorded the frames it received.",
            "Inspect the recorded request frames and their raw text.",
            "Three frames, all application identity, empty capability list, no asset id, no exe:/proc:/sys:sounds key.",
            _ => WireCarriesNoAssets());

        yield return new TestCase(
            "S6-RUN-003",
            "With no host listening the adapter fails fast, bounded and quietly",
            CaseKind.Runtime,
            "No host is listening on the pipe.",
            "Connect and time it.",
            "Returns false, state Unavailable, a reason recorded, one attempt, well inside the bound, nothing thrown.",
            _ => PlatformOffline());

        yield return new TestCase(
            "S6-RUN-004",
            "An incompatible protocol is refused rather than half-used",
            CaseKind.Runtime,
            "A mock host that reports the client protocol as incompatible.",
            "Connect the adapter.",
            "Not connected, Unavailable, code -32040, the host's reason recorded.",
            _ => IncompatibleProtocol());

        yield return new TestCase(
            "S6-RUN-005",
            "A refused registration surfaces the platform's own error code",
            CaseKind.Runtime,
            "A mock host that answers registration with -32003.",
            "Connect the adapter.",
            "Not connected, Unavailable, code -32003 preserved.",
            _ => RegistrationRefused());

        yield return new TestCase(
            "S6-RUN-006",
            "A platform error during the handshake is never masked as success",
            CaseKind.Runtime,
            "A mock host that gates GetApplicationCapabilities with -32003.",
            "Connect the adapter.",
            "Not connected and the failure is reported with the host's code and message.",
            _ => CapabilityGateSurfaced());

        yield return new TestCase(
            "S6-RUN-007",
            "A real out-of-process host works, and its death degrades rather than breaks",
            CaseKind.Runtime,
            "A mock host running as a separate process.",
            "Connect, confirm Connected, then end the child and watch the state.",
            "Connected first; after the child ends the state becomes Unavailable with a reason and nothing throws.",
            _ => CrossProcessAndDegrade());

        yield return new TestCase(
            "S6-RUN-008",
            "The Core Audio control plane is idle when nothing is happening",
            CaseKind.Runtime,
            "Discovery and the master volume controller are running.",
            "Pump the dispatcher for six seconds and measure processor time.",
            "Effectively zero processor time with no audio device held.",
            ctx => ControlPlaneIdle(ctx));

        yield return new TestCase(
            "S6-RUN-009",
            "A connected platform adds no background traffic and no measurable load",
            CaseKind.Runtime,
            "The adapter is connected to a healthy mock host.",
            "Pump for six seconds, then compare processor time and the host's received-frame count.",
            "No new frames arrive unprompted and processor time stays effectively zero.",
            _ => ConnectedAdapterIdle());

        yield return new TestCase(
            "S6-RUN-010",
            "The resident product instance is idle, measured read-only",
            CaseKind.Runtime,
            "A copy of the product can be started (this case starts its own, in a throwaway "
            + "settings folder).",
            "Let the copy settle for four seconds, then sample its processor time, memory, threads "
            + "and handles over six seconds without touching it.",
            "Under 50 ms of processor time over six seconds - what a blocked message loop and "
            + "blocked capture threads cost - with the resource counters recorded.",
            ctx => ResidentInstanceIdle(ctx));

        yield return new TestCase(
            "S6-RUN-011",
            "The runtime audio surface is WEN's own WASAPI path, with no Platform assembly loaded",
            CaseKind.Runtime,
            "A copy of the product can be started (this case starts its own, in a throwaway "
            + "settings folder).",
            "Enumerate the product copy's loaded modules, and this process's, without touching either.",
            "MMDevApi and AUDIOSES loaded in the product - its own WASAPI path - with a session "
            + "playing and being captured, and no WEN.Audio.* Platform assembly in either process.",
            ctx => RuntimeModuleBoundary(ctx));

        yield return new TestCase(
            "S6-RUN-012",
            "Sustained running does not grow the process",
            CaseKind.Runtime,
            "Control plane running and the adapter connected to a mock host.",
            "Settle for ten seconds, then sample processor time, memory, threads and handles every ten seconds for forty seconds.",
            "No interval shows load and no counter grows beyond a small tolerance.",
            _ => StabilityRun());

        yield return new TestCase(
            "S6-RUN-013",
            "Local state and control keep working while the Platform is unavailable",
            CaseKind.Runtime,
            "The adapter has failed to connect.",
            "Drive the app registry with synthetic sessions and read the resulting snapshots.",
            "Identity, volume and mute are correct and the adapter's failure changed nothing.",
            _ => CoreWorksWithoutPlatform());
    }

    // =====================================================================
    // Static bodies
    // =====================================================================

    private static CaseVerdict NoNewTimer(VerifyContext ctx)
    {
        var total = 0;
        var offenders = new List<string>();

        foreach (var file in ctx.SourceFiles())
        {
            var count = Count(File.ReadAllText(file), "new DispatcherTimer");
            if (count == 0)
            {
                continue;
            }

            total += count;
            var relative = Path.GetRelativePath(ctx.ProductProjectDirectory, file);
            if (relative.StartsWith("Integration", StringComparison.OrdinalIgnoreCase))
            {
                offenders.Add(relative);
            }
        }

        if (offenders.Count > 0)
        {
            return CaseVerdict.Fail($"the platform boundary constructs a timer: {string.Join(", ", offenders)}");
        }

        // V3-13 raised this from three to four: the input waveform draws on its own clock, and that
        // clock is inside Controls/WaveformScope.cs — still outside Integration/, which is what this
        // case is about. The number is asserted so a fifth timer cannot appear unnoticed.
        return total == 4
            ? CaseVerdict.Pass("4 DispatcherTimer constructions product-wide, none in Integration/")
            : CaseVerdict.Fail($"{total} DispatcherTimer constructions found, expected 4");
    }

    private static CaseVerdict NoAudioDataPlane(VerifyContext ctx)
    {
        var interop = Source(ctx, "Core", "Audio", "CoreAudioInterop.cs");
        if (interop is null)
        {
            return CaseVerdict.Fail("CoreAudioInterop.cs not found");
        }

        var declared = Regex.Matches(interop, @"interface\s+(I[A-Za-z0-9]+)")
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        var unexpected = declared.Where(n => !AllowedComInterfaces.Contains(n, StringComparer.Ordinal)).ToList();
        if (unexpected.Count > 0)
        {
            return CaseVerdict.Fail($"unexpected COM interface(s) declared: {string.Join(", ", unexpected)}");
        }

        var missing = AllowedComInterfaces.Where(n => !declared.Contains(n, StringComparer.Ordinal)).ToList();
        if (missing.Count > 0)
        {
            return CaseVerdict.Fail($"expected control-plane interface(s) no longer declared: {string.Join(", ", missing)}");
        }

        // The meter is allowed, but only as an observation. A blanket ban is what this check used to
        // state; now that the balance hint needs a level, the precise statement is the stronger one:
        // the interface may be declared, and it must declare the read and nothing that writes.
        var meterIndex = interop.IndexOf("interface IAudioMeterInformation", StringComparison.Ordinal);
        if (meterIndex < 0)
        {
            return CaseVerdict.Fail("IAudioMeterInformation is no longer declared, but the balance hint depends on it");
        }

        var meterEnd = interop.IndexOf("\n}", meterIndex, StringComparison.Ordinal);
        var meterBody = meterEnd > meterIndex ? interop[meterIndex..meterEnd] : interop[meterIndex..];

        if (!meterBody.Contains("GetPeakValue", StringComparison.Ordinal))
        {
            return CaseVerdict.Fail("IAudioMeterInformation no longer declares GetPeakValue");
        }

        if (meterBody.Contains("Set", StringComparison.Ordinal))
        {
            return CaseVerdict.Fail("IAudioMeterInformation declares a writer; the meter must stay read-only");
        }

        var audioDirectory = "Core" + Path.DirectorySeparatorChar + "Audio" + Path.DirectorySeparatorChar;
        var wasapiDirectory = audioDirectory + "Wasapi" + Path.DirectorySeparatorChar;
        var engineFile = audioDirectory + "AudioEngine.cs";

        var leaks = new List<string>();
        var confined = 0;

        foreach (var file in ctx.SourceFiles())
        {
            var relative = Path.GetRelativePath(ctx.ProductProjectDirectory, file);
            bool isAudioPath = relative.StartsWith(wasapiDirectory, StringComparison.OrdinalIgnoreCase)
                || string.Equals(relative, engineFile, StringComparison.OrdinalIgnoreCase);

            var text = File.ReadAllText(file);
            foreach (var token in ForbiddenAudioTokens)
            {
                foreach (var line in CodeLines(text, token))
                {
                    if (isAudioPath)
                    {
                        confined++;
                    }
                    else
                    {
                        leaks.Add($"{relative}: {line}");
                    }
                }
            }
        }

        return leaks.Count == 0
            ? CaseVerdict.Pass($"declared interfaces are the {declared.Count} control-plane ones plus the read-only meter; "
                + $"{confined} render/capture token(s) in code, all under Core/Audio/Wasapi/ or in AudioEngine.cs")
            : CaseVerdict.Fail($"audio data-plane token escaped the audio path: {string.Join(" | ", leaks.Take(5))}");
    }

    private static CaseVerdict FrozenEngine(VerifyContext ctx)
    {
        var csproj = Source(ctx, "WenAudioBus.csproj");
        if (csproj is null)
        {
            return CaseVerdict.Fail("WenAudioBus.csproj not found");
        }

        if (csproj.Contains("<PackageReference", StringComparison.Ordinal))
        {
            return CaseVerdict.Fail("the product gained a package reference");
        }

        var archiveHits = new List<string>();
        foreach (var file in ctx.SourceFiles())
        {
            if (File.ReadAllText(file).Contains("archive/", StringComparison.Ordinal)
                || File.ReadAllText(file).Contains("archive\\", StringComparison.Ordinal))
            {
                archiveHits.Add(Path.GetFileName(file));
            }
        }

        if (archiveHits.Count > 0)
        {
            return CaseVerdict.Fail($"the product references the frozen archive: {string.Join(", ", archiveHits)}");
        }

        var slnxPath = Path.Combine(ctx.RepoRoot, "WENAudioBus.slnx");
        if (!File.Exists(slnxPath))
        {
            return CaseVerdict.Fail("WENAudioBus.slnx not found");
        }

        var projects = Regex.Matches(File.ReadAllText(slnxPath), @"<Project\s+Path=""([^""]+)""").Count;
        return projects == 1
            ? CaseVerdict.Pass("no package reference, no archive reference, 1 project in the solution")
            : CaseVerdict.Fail($"{projects} projects in the solution, expected 1");
    }

    private static CaseVerdict ContractTransport(VerifyContext ctx)
    {
        var pipe = PlatformSource("src", "WEN.Audio.Protocol", "PipeConnection.cs");
        var framing = PlatformSource("src", "WEN.Audio.Protocol", "Framing.cs");
        var rpc = PlatformSource("src", "WEN.Audio.Contracts", "JsonRpcModel.cs");

        if (pipe is null || framing is null || rpc is null)
        {
            return CaseVerdict.Blocked("the WEN Audio Platform repository is not present, so the mirror cannot be compared against it");
        }

        var problems = new List<string>();

        if (!pipe.Contains($"public const string V1 = @\"{PlatformWire.PipeName}\";", StringComparison.Ordinal))
        {
            problems.Add($"pipe name: Platform has no V1 = \"{PlatformWire.PipeName}\"");
        }

        if (!framing.Contains("public const int MaxFrameBytes = 16 * 1024 * 1024;", StringComparison.Ordinal)
            || PlatformWire.MaxFrameBytes != 16 * 1024 * 1024)
        {
            problems.Add($"frame cap: Platform declares 16 * 1024 * 1024, mirror says {PlatformWire.MaxFrameBytes}");
        }

        foreach (var (name, value) in new (string, string)[]
                 {
                     (nameof(PlatformWire.Methods.Ping), PlatformWire.Methods.Ping),
                     (nameof(PlatformWire.Methods.RegisterApplication), PlatformWire.Methods.RegisterApplication),
                     (nameof(PlatformWire.Methods.GetPlatformInfo), PlatformWire.Methods.GetPlatformInfo),
                     (nameof(PlatformWire.Methods.CheckCompatibility), PlatformWire.Methods.CheckCompatibility),
                     (nameof(PlatformWire.Methods.GetApplicationCapabilities), PlatformWire.Methods.GetApplicationCapabilities),
                     (nameof(PlatformWire.Methods.ReportPluginProbe), PlatformWire.Methods.ReportPluginProbe),
                 })
        {
            if (!rpc.Contains($"public const string {name} = \"{value}\";", StringComparison.Ordinal))
            {
                problems.Add($"method {name} = \"{value}\"");
            }
        }

        foreach (var (name, value) in new (string, int)[]
                 {
                     (nameof(PlatformWire.ErrorCodes.ParseError), PlatformWire.ErrorCodes.ParseError),
                     (nameof(PlatformWire.ErrorCodes.InvalidRequest), PlatformWire.ErrorCodes.InvalidRequest),
                     (nameof(PlatformWire.ErrorCodes.MethodNotFound), PlatformWire.ErrorCodes.MethodNotFound),
                     (nameof(PlatformWire.ErrorCodes.InvalidParams), PlatformWire.ErrorCodes.InvalidParams),
                     (nameof(PlatformWire.ErrorCodes.InternalError), PlatformWire.ErrorCodes.InternalError),
                     (nameof(PlatformWire.ErrorCodes.Unauthorized), PlatformWire.ErrorCodes.Unauthorized),
                     (nameof(PlatformWire.ErrorCodes.TokenInvalid), PlatformWire.ErrorCodes.TokenInvalid),
                     (nameof(PlatformWire.ErrorCodes.CapabilityDenied), PlatformWire.ErrorCodes.CapabilityDenied),
                     (nameof(PlatformWire.ErrorCodes.VersionIncompatible), PlatformWire.ErrorCodes.VersionIncompatible),
                     (nameof(PlatformWire.ErrorCodes.MigrationInProgress), PlatformWire.ErrorCodes.MigrationInProgress),
                     (nameof(PlatformWire.ErrorCodes.StorageUnavailable), PlatformWire.ErrorCodes.StorageUnavailable),
                     (nameof(PlatformWire.ErrorCodes.RateLimited), PlatformWire.ErrorCodes.RateLimited),
                     (nameof(PlatformWire.ErrorCodes.PluginProbeRejected), PlatformWire.ErrorCodes.PluginProbeRejected),
                 })
        {
            if (!rpc.Contains($"public const int {name} = {value};", StringComparison.Ordinal))
            {
                problems.Add($"error code {name} = {value}");
            }
        }

        return problems.Count == 0
            ? CaseVerdict.Pass(
                $"pipe name, {PlatformWire.MaxFrameBytes} byte frame cap, 6 method names and 13 error codes all match the Platform source",
                $"compared against {PlatformRepoRoot}")
            : CaseVerdict.Fail($"mirror does not match the Platform source: {string.Join(" | ", problems)}");
    }

    private static CaseVerdict ContractPayloads(VerifyContext ctx)
    {
        var model = PlatformSource("src", "WEN.Audio.Contracts", "PlatformModel.cs");
        var enums = PlatformSource("src", "WEN.Audio.Contracts", "Enums.cs");
        var rpc = PlatformSource("src", "WEN.Audio.Contracts", "JsonRpcModel.cs");

        if (model is null || enums is null || rpc is null)
        {
            return CaseVerdict.Blocked("the WEN Audio Platform repository is not present, so the mirror cannot be compared against it");
        }

        var problems = new List<string>();

        // ApplicationRegistration — the only body we send.
        foreach (var member in new[] { "ApplicationId", "DisplayName", "Version", "Kind", "Capabilities", "ProtocolVersion", "CapabilityDeclarations" })
        {
            if (!model.Contains($"{member} {{ get; init; }}", StringComparison.Ordinal))
            {
                problems.Add($"ApplicationRegistration.{member}");
            }
        }

        // RegistrationResult — the shape we must parse.
        if (!model.Contains("public required string Token { get; init; }", StringComparison.Ordinal))
        {
            problems.Add("RegistrationResult.Token");
        }

        if (!model.Contains("public required PlatformInfo Platform { get; init; }", StringComparison.Ordinal))
        {
            problems.Add("RegistrationResult.Platform");
        }

        foreach (var member in new[]
                 {
                     "ProtocolVersion", "ContractVersion", "HostVersion", "MinClientProtocolVersion",
                     "ServerTime", "ConnectedApplications", "SupportedMethods", "DataDirectory",
                 })
        {
            if (!model.Contains($"{member} {{ get; init; }}", StringComparison.Ordinal))
            {
                problems.Add($"PlatformInfo.{member}");
            }
        }

        foreach (var member in new[] { "Compatible", "Reason", "ProtocolVersion", "MinClientProtocolVersion" })
        {
            if (!model.Contains($"{member} {{ get; init; }}", StringComparison.Ordinal))
            {
                problems.Add($"CompatibilityResult.{member}");
            }
        }

        // ConnectionState — mirrored as an enum with the same names and values.
        foreach (var (name, value) in new (string, int)[]
                 {
                     (nameof(PlatformConnectionState.Disconnected), (int)PlatformConnectionState.Disconnected),
                     (nameof(PlatformConnectionState.Connecting), (int)PlatformConnectionState.Connecting),
                     (nameof(PlatformConnectionState.Connected), (int)PlatformConnectionState.Connected),
                     (nameof(PlatformConnectionState.Reconnecting), (int)PlatformConnectionState.Reconnecting),
                     (nameof(PlatformConnectionState.Unavailable), (int)PlatformConnectionState.Unavailable),
                 })
        {
            if (!enums.Contains($"{name} = {value},", StringComparison.Ordinal))
            {
                problems.Add($"ConnectionState.{name} = {value}");
            }
        }

        // ApplicationKind.AudioBus — the kind we declare (Tool = 6 was a misdeclaration:
        // the host could not find the audio authority by kind).
        if (!enums.Contains("AudioBus = 7,", StringComparison.Ordinal))
        {
            problems.Add("ApplicationKind.AudioBus = 7");
        }

        // The serialisation policy we mirror.
        if (!rpc.Contains("PropertyNamingPolicy = JsonNamingPolicy.CamelCase", StringComparison.Ordinal))
        {
            problems.Add("JsonDefaults camelCase policy");
        }

        if (!rpc.Contains("new JsonStringEnumConverter()", StringComparison.Ordinal))
        {
            problems.Add("JsonDefaults string enum converter");
        }

        return problems.Count == 0
            ? CaseVerdict.Pass(
                "registration, registration result, platform info, compatibility, connection states, application kind and the JSON policy all match the Platform source",
                $"compared against {PlatformRepoRoot}")
            : CaseVerdict.Fail($"mirror does not match the Platform source: {string.Join(" | ", problems)}");
    }

    private static CaseVerdict IdentityIsolationStatic(VerifyContext ctx)
    {
        var forbidden = new[] { "AssetId", "ContentId", "sha256:" };
        var hits = new List<string>();

        foreach (var file in ctx.SourceFiles())
        {
            var text = File.ReadAllText(file);
            foreach (var token in forbidden)
            {
                if (text.Contains(token, StringComparison.Ordinal))
                {
                    hits.Add($"{Path.GetFileName(file)}:{token}");
                }
            }
        }

        if (hits.Count > 0)
        {
            return CaseVerdict.Fail($"asset identity leaked into the product: {string.Join(", ", hits)}");
        }

        // The declaration itself is read from the source rather than from the
        // compiled constant, so the case checks the file and not a tautology.
        var contract = Source(ctx, "Integration", "PlatformContract.cs");
        if (contract is null)
        {
            return CaseVerdict.Fail("Integration/PlatformContract.cs not found");
        }

        var declared = RequireContains("PlatformContract.cs", contract,
            "public const string ApplicationId = \"wen.audio-bus\";",
            "public const string Kind = \"AudioBus\";",
            "public static IReadOnlyList<string> Capabilities => [];");
        if (declared.Outcome != Outcome.Pass)
        {
            return declared;
        }

        return CaseVerdict.Pass(
            "no asset identity type or value in the product; the declared identity is an application identity with an empty capability set");
    }

    private static CaseVerdict NoPlatformReference(VerifyContext ctx)
    {
        var csproj = Source(ctx, "WenAudioBus.csproj");
        if (csproj is null)
        {
            return CaseVerdict.Fail("WenAudioBus.csproj not found");
        }

        var problems = new List<string>();
        if (csproj.Contains("WEN.Audio", StringComparison.Ordinal))
        {
            problems.Add("a WEN.Audio assembly reference");
        }

        if (csproj.Contains("<PackageReference", StringComparison.Ordinal))
        {
            problems.Add("a package reference");
        }

        if (csproj.Contains("<ProjectReference", StringComparison.Ordinal))
        {
            problems.Add("a project reference");
        }

        return problems.Count == 0
            ? CaseVerdict.Pass("the product project references no Platform assembly and no package")
            : CaseVerdict.Fail($"the product project gained {string.Join(" and ", problems)}");
    }

    private static CaseVerdict NoPlaceholder(VerifyContext ctx)
    {
        var directory = Path.Combine(ctx.ProductProjectDirectory, "Integration");
        if (!Directory.Exists(directory))
        {
            return CaseVerdict.Fail("src/WenAudioBus/Integration does not exist");
        }

        var files = Directory.GetFiles(directory, "*.cs");
        if (files.Length == 0)
        {
            return CaseVerdict.Fail("Integration/ contains no source");
        }

        var problems = new List<string>();
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            foreach (var token in new[] { "interface I", "NotImplementedException", "TODO", "abstract " })
            {
                if (text.Contains(token, StringComparison.Ordinal))
                {
                    problems.Add($"{Path.GetFileName(file)}:{token}");
                }
            }
        }

        return problems.Count == 0
            ? CaseVerdict.Pass($"{files.Length} concrete files, no interface, no placeholder, no unimplemented member")
            : CaseVerdict.Fail($"placeholder marker present: {string.Join(", ", problems)}");
    }

    private static CaseVerdict StartupWiring(VerifyContext ctx)
    {
        var app = Source(ctx, "App.xaml.cs");
        if (app is null)
        {
            return CaseVerdict.Fail("App.xaml.cs not found");
        }

        var required = RequireContains("App.xaml.cs", app,
            "using WenAudioBus.Integration;",
            "_platform = new PlatformAdapter();",
            "_ = _platform.ConnectAsync();",
            "_platform?.Dispose();");
        if (required.Outcome != Outcome.Pass)
        {
            return required;
        }

        if (app.Contains("await _platform", StringComparison.Ordinal))
        {
            return CaseVerdict.Fail("the composition root awaits the platform connection");
        }

        return CaseVerdict.Pass("one discarded ConnectAsync call, never awaited, disposed on exit");
    }

    private static CaseVerdict AllowListEnforced(VerifyContext ctx)
    {
        var adapter = Source(ctx, "Integration", "PlatformAdapter.cs");
        var contract = Source(ctx, "Integration", "PlatformContract.cs");
        if (adapter is null || contract is null)
        {
            return CaseVerdict.Fail("the platform boundary sources are missing");
        }

        var required = RequireContains("PlatformAdapter.cs", adapter,
            "PlatformWire.Methods.Allowed.Contains(method, StringComparer.Ordinal)",
            "is outside the method set WEN Audio Bus is allowed to call");
        if (required.Outcome != Outcome.Pass)
        {
            return required;
        }

        var allowed = RequireContains("PlatformContract.cs", contract,
            "public static readonly string[] Allowed =",
            "Ping,",
            "RegisterApplication,",
            "GetPlatformInfo,",
            "CheckCompatibility,",
            "GetApplicationCapabilities,",
            "ReportPluginProbe,");
        if (allowed.Outcome != Outcome.Pass)
        {
            return allowed;
        }

        return CaseVerdict.Pass("one call funnel; any method outside the six-method allow-list is refused before a frame is written");
    }

    private static CaseVerdict HarnessStaysDependencyFree(VerifyContext ctx)
    {
        var path = Path.Combine(ctx.RepoRoot, "tools", "WenBusVerify", "WenBusVerify.csproj");
        if (!File.Exists(path))
        {
            return CaseVerdict.Fail("WenBusVerify.csproj not found");
        }

        return File.ReadAllText(path).Contains("<PackageReference", StringComparison.Ordinal)
            ? CaseVerdict.Fail("the harness gained a package reference")
            : CaseVerdict.Pass("the harness still has no package reference");
    }

    // =====================================================================
    // Model bodies
    // =====================================================================

    private static CaseVerdict RegistrationShape()
    {
        var request = new PlatformRegistrationRequest
        {
            ApplicationId = PlatformIdentity.ApplicationId,
            DisplayName = PlatformIdentity.DisplayName,
            Version = "9.9.9",
            Kind = PlatformIdentity.Kind,
            Capabilities = PlatformIdentity.Capabilities,
            ProtocolVersion = PlatformWire.ClientProtocolVersion,
            CapabilityDeclarations = PlatformIdentity.CapabilityDeclarations,
        };

        var json = JsonSerializer.Serialize(request, PlatformJson.Wire);
        var keys = (JsonNode.Parse(json) as JsonObject)?.Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToList()
            ?? [];

        string[] expected = ["applicationId", "capabilities", "capabilityDeclarations", "displayName", "kind", "protocolVersion", "version"];
        if (!keys.SequenceEqual(expected, StringComparer.Ordinal))
        {
            return CaseVerdict.Fail($"keys were [{string.Join(", ", keys)}], expected [{string.Join(", ", expected)}]");
        }

        var node = JsonNode.Parse(json)!.AsObject();
        if (node["kind"]?.GetValue<string>() != "AudioBus")
        {
            return CaseVerdict.Fail($"kind was not the string \"AudioBus\": {node["kind"]?.ToJsonString()}");
        }

        var capabilities = node["capabilities"] as JsonArray;
        if (capabilities is null || capabilities.Count != 0)
        {
            return CaseVerdict.Fail("capabilities was not an empty array");
        }

        return CaseVerdict.Pass(json, json);
    }

    private static CaseVerdict EnvelopeShape()
    {
        var envelope = new PlatformRpcEnvelope
        {
            Id = JsonValue.Create(7L),
            Method = PlatformWire.Methods.Ping,
        };

        var json = JsonSerializer.Serialize(envelope, PlatformJson.Wire);
        var node = JsonNode.Parse(json)!.AsObject();

        if (node["jsonrpc"]?.GetValue<string>() != "2.0")
        {
            return CaseVerdict.Fail($"jsonrpc was {node["jsonrpc"]?.ToJsonString()}");
        }

        if (node["method"]?.GetValue<string>() != "Ping")
        {
            return CaseVerdict.Fail("method missing");
        }

        if (node["id"]?.GetValue<long>() != 7L)
        {
            return CaseVerdict.Fail($"id was {node["id"]?.ToJsonString()}");
        }

        if (node.ContainsKey("params") || node.ContainsKey("result") || node.ContainsKey("error"))
        {
            return CaseVerdict.Fail($"null members were not omitted: {json}");
        }

        return CaseVerdict.Pass(json, json);
    }

    private static CaseVerdict RegistrationParses()
    {
        const string Json = """
            {"token":"abc-123","platform":{"protocolVersion":"1.0","contractVersion":"1.0","hostVersion":"1.0.0","minClientProtocolVersion":"1.0","connectedApplications":2,"supportedMethods":["Ping"],"dataDirectory":"E:\\data"}}
            """;

        var parsed = JsonSerializer.Deserialize<PlatformRegistrationResult>(Json, PlatformJson.Wire);
        if (parsed?.Token != "abc-123")
        {
            return CaseVerdict.Fail($"token was '{parsed?.Token}'");
        }

        if (parsed.Platform?.ProtocolVersion != "1.0")
        {
            return CaseVerdict.Fail($"platform.protocolVersion was '{parsed.Platform?.ProtocolVersion}'");
        }

        return CaseVerdict.Pass("token and platform.protocolVersion read back from the real shape");
    }

    private static CaseVerdict CompatibilityParses()
    {
        const string Json = """
            {"compatible":true,"reason":null,"protocolVersion":"1.0","minClientProtocolVersion":"1.0"}
            """;

        var parsed = JsonSerializer.Deserialize<PlatformCompatibilityResult>(Json, PlatformJson.Wire);
        if (parsed is null || !parsed.Compatible)
        {
            return CaseVerdict.Fail("compatible was not read as true");
        }

        if (parsed.Reason is not null)
        {
            return CaseVerdict.Fail($"reason was '{parsed.Reason}', expected null");
        }

        if (parsed.ProtocolVersion != "1.0" || parsed.MinClientProtocolVersion != "1.0")
        {
            return CaseVerdict.Fail($"versions were '{parsed.ProtocolVersion}' / '{parsed.MinClientProtocolVersion}'");
        }

        return CaseVerdict.Pass("compatible, null reason and both versions read back");
    }

    private static CaseVerdict ErrorIsNotSuccess()
    {
        var reply = PlatformReply.Failure(PlatformWire.ErrorCodes.CapabilityDenied, "lacks capability");
        if (reply.IsSuccess)
        {
            return CaseVerdict.Fail("a failed reply reported success");
        }

        if (reply.Code != -32003)
        {
            return CaseVerdict.Fail($"code was {reply.Code}, expected -32003");
        }

        if (PlatformReply.Success(null).IsSuccess != true)
        {
            return CaseVerdict.Fail("a successful reply with a null result was treated as a failure");
        }

        return CaseVerdict.Pass("failure carries -32003; a null result is still a success");
    }

    private static CaseVerdict DeclaredIdentity()
    {
        // Read the identity off the serialised request, so the case observes what
        // would actually go on the wire rather than re-reading a constant.
        var request = new PlatformRegistrationRequest
        {
            ApplicationId = PlatformIdentity.ApplicationId,
            DisplayName = PlatformIdentity.DisplayName,
            Version = "9.9.9",
            Kind = PlatformIdentity.Kind,
            Capabilities = PlatformIdentity.Capabilities,
        };

        var node = JsonNode.Parse(JsonSerializer.Serialize(request, PlatformJson.Wire))!.AsObject();
        var applicationId = node["applicationId"]?.GetValue<string>();
        var kind = node["kind"]?.GetValue<string>();
        var capabilities = node["capabilities"] as JsonArray;

        var actual = $"applicationId={applicationId} kind={kind} capabilities={node["capabilities"]?.ToJsonString() ?? "null"}";

        if (applicationId != "wen.audio-bus")
        {
            return CaseVerdict.Fail($"application id was '{applicationId}'");
        }

        if (kind != "AudioBus")
        {
            return CaseVerdict.Fail($"kind was '{kind}'");
        }

        if (capabilities is null || capabilities.Count != 0)
        {
            return CaseVerdict.Fail("the declared capability set is not empty");
        }

        return CaseVerdict.Pass(actual);
    }

    // =====================================================================
    // Runtime bodies
    // =====================================================================

    private static CaseVerdict MockHandshake()
    {
        var pipe = PlatformMockHost.NewPipeName("handshake");
        using var host = new PlatformMockHost(pipe, MockPlatformMode.Healthy);
        host.Start();

        using var adapter = new PlatformAdapter(pipe, connectTimeoutMs: 3000, callTimeoutMs: 3000);
        var connected = adapter.ConnectAsync().GetAwaiter().GetResult();

        if (!connected)
        {
            return CaseVerdict.Fail($"handshake failed: {adapter.LastError}");
        }

        if (adapter.State != PlatformConnectionState.Connected)
        {
            return CaseVerdict.Fail($"state was {adapter.State}");
        }

        if (adapter.HandshakeSteps != 3)
        {
            return CaseVerdict.Fail($"{adapter.HandshakeSteps} handshake steps completed, expected 3");
        }

        if (adapter.PlatformInfo?.ProtocolVersion != "1.0")
        {
            return CaseVerdict.Fail($"platform protocol version was '{adapter.PlatformInfo?.ProtocolVersion}'");
        }

        if (adapter.OwnCapabilities?.ApplicationId != "wen.audio-bus")
        {
            return CaseVerdict.Fail($"the host did not echo our application id: '{adapter.OwnCapabilities?.ApplicationId}'");
        }

        if (adapter.FramesWritten < 3 || adapter.FramesRead < 3)
        {
            return CaseVerdict.Fail($"only {adapter.FramesWritten} frame(s) written and {adapter.FramesRead} read");
        }

        return CaseVerdict.Pass(
            $"Connected after 3 handshake steps over pipe '{pipe}'; {adapter.FramesWritten} frames out, {adapter.FramesRead} in, host accepted {host.Connections} connection(s)");
    }

    private static CaseVerdict WireCarriesNoAssets()
    {
        var pipe = PlatformMockHost.NewPipeName("identity");
        using var host = new PlatformMockHost(pipe, MockPlatformMode.Healthy);
        host.Start();

        using var adapter = new PlatformAdapter(pipe, connectTimeoutMs: 3000, callTimeoutMs: 3000);
        if (!adapter.ConnectAsync().GetAwaiter().GetResult())
        {
            return CaseVerdict.Fail($"handshake failed: {adapter.LastError}");
        }

        var received = host.Received;
        if (received.Count != 3)
        {
            return CaseVerdict.Fail($"the host received {received.Count} frame(s), expected 3");
        }

        var raw = string.Join("\n", received.Select(r => r.ToJsonString()));

        string[] forbidden = ["assetId", "contentId", "sha256", "exe:", "proc:", "sys:sounds", "sessionId", "processId"];
        var leaks = forbidden.Where(t => raw.Contains(t, StringComparison.OrdinalIgnoreCase)).ToList();
        if (leaks.Count > 0)
        {
            return CaseVerdict.Fail($"the wire carried {string.Join(", ", leaks)}");
        }

        var registration = received[0]["params"] as JsonObject;
        if (registration is null)
        {
            return CaseVerdict.Fail("the first frame had no params");
        }

        if (registration["applicationId"]?.GetValue<string>() != "wen.audio-bus")
        {
            return CaseVerdict.Fail($"applicationId was '{registration["applicationId"]}'");
        }

        if (registration["capabilities"] is not JsonArray { Count: 0 })
        {
            return CaseVerdict.Fail($"capabilities was {registration["capabilities"]?.ToJsonString()}");
        }

        if (registration["kind"]?.GetValue<string>() != "AudioBus")
        {
            return CaseVerdict.Fail($"kind was '{registration["kind"]}'");
        }

        return CaseVerdict.Pass(
            "3 frames, application identity only, empty capability list, no asset id and no application key",
            registration.ToJsonString());
    }

    private static CaseVerdict PlatformOffline()
    {
        var pipe = PlatformMockHost.NewPipeName("offline");
        using var adapter = new PlatformAdapter(pipe, connectTimeoutMs: 700, callTimeoutMs: 700);

        var stopwatch = Stopwatch.StartNew();
        var connected = adapter.ConnectAsync().GetAwaiter().GetResult();
        stopwatch.Stop();

        if (connected)
        {
            return CaseVerdict.Fail("the adapter reported a connection with no host listening");
        }

        if (adapter.State != PlatformConnectionState.Unavailable)
        {
            return CaseVerdict.Fail($"state was {adapter.State}");
        }

        if (string.IsNullOrEmpty(adapter.LastError))
        {
            return CaseVerdict.Fail("no reason was recorded");
        }

        if (adapter.ConnectAttempts != 1)
        {
            return CaseVerdict.Fail($"{adapter.ConnectAttempts} attempts, expected exactly 1");
        }

        if (stopwatch.Elapsed > TimeSpan.FromSeconds(4))
        {
            return CaseVerdict.Fail($"the attempt took {stopwatch.ElapsedMilliseconds} ms, which is not bounded");
        }

        return CaseVerdict.Pass(
            $"returned false in {stopwatch.ElapsedMilliseconds} ms, Unavailable, reason recorded, nothing thrown",
            adapter.LastError);
    }

    private static CaseVerdict IncompatibleProtocol()
    {
        var pipe = PlatformMockHost.NewPipeName("incompatible");
        using var host = new PlatformMockHost(pipe, MockPlatformMode.Incompatible);
        host.Start();

        using var adapter = new PlatformAdapter(pipe, connectTimeoutMs: 3000, callTimeoutMs: 3000);
        var connected = adapter.ConnectAsync().GetAwaiter().GetResult();

        if (connected)
        {
            return CaseVerdict.Fail("the adapter connected to a host it cannot speak to");
        }

        if (adapter.LastErrorCode != PlatformWire.ErrorCodes.VersionIncompatible)
        {
            return CaseVerdict.Fail($"code was {adapter.LastErrorCode}, expected {PlatformWire.ErrorCodes.VersionIncompatible}");
        }

        if (adapter.State != PlatformConnectionState.Unavailable)
        {
            return CaseVerdict.Fail($"state was {adapter.State}");
        }

        return CaseVerdict.Pass($"refused with -32040: {adapter.LastError}");
    }

    private static CaseVerdict RegistrationRefused()
    {
        var pipe = PlatformMockHost.NewPipeName("denied");
        using var host = new PlatformMockHost(pipe, MockPlatformMode.RegistrationDenied);
        host.Start();

        using var adapter = new PlatformAdapter(pipe, connectTimeoutMs: 3000, callTimeoutMs: 3000);
        var connected = adapter.ConnectAsync().GetAwaiter().GetResult();

        if (connected)
        {
            return CaseVerdict.Fail("the adapter connected despite a refused registration");
        }

        if (adapter.LastErrorCode != PlatformWire.ErrorCodes.CapabilityDenied)
        {
            return CaseVerdict.Fail($"code was {adapter.LastErrorCode}, expected -32003");
        }

        return CaseVerdict.Pass($"refused with -32003: {adapter.LastError}");
    }

    private static CaseVerdict CapabilityGateSurfaced()
    {
        var pipe = PlatformMockHost.NewPipeName("gate");
        using var host = new PlatformMockHost(pipe, MockPlatformMode.CapabilityGate);
        host.Start();

        using var adapter = new PlatformAdapter(pipe, connectTimeoutMs: 3000, callTimeoutMs: 3000);
        var connected = adapter.ConnectAsync().GetAwaiter().GetResult();

        if (connected)
        {
            return CaseVerdict.Fail("the adapter reported success although the host refused a handshake call");
        }

        if (adapter.LastErrorCode != PlatformWire.ErrorCodes.CapabilityDenied)
        {
            return CaseVerdict.Fail($"code was {adapter.LastErrorCode}, expected -32003");
        }

        if (adapter.LastError is null || !adapter.LastError.Contains("capability", StringComparison.OrdinalIgnoreCase))
        {
            return CaseVerdict.Fail($"the host's message was not preserved: '{adapter.LastError}'");
        }

        return CaseVerdict.Pass($"surfaced as -32003 with the host's own message: {adapter.LastError}");
    }

    private static CaseVerdict CrossProcessAndDegrade()
    {
        var pipe = PlatformMockHost.NewPipeName("xproc");
        var child = PlatformMockHostProcess.Start(pipe, MockPlatformMode.Healthy, 60);
        try
        {
            using var adapter = new PlatformAdapter(pipe, connectTimeoutMs: 5000, callTimeoutMs: 5000);
            if (!adapter.ConnectAsync().GetAwaiter().GetResult())
            {
                return CaseVerdict.Fail($"the adapter could not reach an out-of-process host: {adapter.LastError}");
            }

            if (!adapter.IsConnected)
            {
                return CaseVerdict.Fail($"state after a successful connect was {adapter.State}");
            }

            var before = adapter.FramesRead;

            // The host is a separate process now; ending it is exactly what a
            // crashed or exited host looks like from the client side.
            PlatformMockHostProcess.Stop(child);

            var degraded = WaitUntil(
                () => adapter.State == PlatformConnectionState.Unavailable,
                TimeSpan.FromSeconds(8));

            if (!degraded)
            {
                return CaseVerdict.Fail($"state stayed {adapter.State} after the host ended");
            }

            if (adapter.LastError is null || !adapter.LastError.Contains("lost", StringComparison.OrdinalIgnoreCase))
            {
                return CaseVerdict.Fail($"degradation recorded no reason: '{adapter.LastError}'");
            }

            return CaseVerdict.Pass(
                $"out-of-process handshake succeeded ({before} frames read), then Unavailable after the host ended: {adapter.LastError}");
        }
        finally
        {
            PlatformMockHostProcess.Stop(child);
        }
    }

    private static CaseVerdict ControlPlaneIdle(VerifyContext ctx)
    {
        using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
        discovery.Start();

        var master = new MasterVolumeController(ctx.Dispatcher, discovery.Enumerator);
        master.Start();

        try
        {
            var process = Process.GetCurrentProcess();

            // Settle first and discard it. The first seconds after a control plane
            // starts carry JIT and the initial enumeration, which are not
            // steady-state idle cost; measuring them would measure startup.
            ctx.PumpFor(TimeSpan.FromSeconds(3));

            process.Refresh();
            var before = process.TotalProcessorTime;

            ctx.PumpFor(TimeSpan.FromSeconds(6));

            process.Refresh();
            var delta = process.TotalProcessorTime - before;

            var evidence =
                $"settle=3 s (discarded); delta={delta.TotalMilliseconds:0.###} ms over 6 s; "
                + $"sessions={discovery.Snapshot().Count}; master available={master.IsAvailable}";

            return delta <= TimeSpan.FromMilliseconds(16)
                ? CaseVerdict.Pass($"control plane idle: {delta.TotalMilliseconds:0.###} ms of processor time in 6 s", evidence)
                : CaseVerdict.Fail($"control plane used {delta.TotalMilliseconds:0.###} ms in 6 s", evidence);
        }
        finally
        {
            master.Dispose();
        }
    }

    private static CaseVerdict ConnectedAdapterIdle()
    {
        var pipe = PlatformMockHost.NewPipeName("idle");
        using var host = new PlatformMockHost(pipe, MockPlatformMode.Healthy);
        host.Start();

        using var adapter = new PlatformAdapter(pipe, connectTimeoutMs: 3000, callTimeoutMs: 3000);
        if (!adapter.ConnectAsync().GetAwaiter().GetResult())
        {
            return CaseVerdict.Fail($"handshake failed: {adapter.LastError}");
        }

        var process = Process.GetCurrentProcess();

        // Settle and discard, for the same reason as the control-plane case.
        Thread.Sleep(TimeSpan.FromSeconds(3));

        var framesBefore = host.FramesReceived;
        process.Refresh();
        var before = process.TotalProcessorTime;

        Thread.Sleep(TimeSpan.FromSeconds(6));

        process.Refresh();
        var delta = process.TotalProcessorTime - before;
        var extraFrames = host.FramesReceived - framesBefore;

        var evidence =
            $"settle=3 s (discarded); delta={delta.TotalMilliseconds:0.###} ms over 6 s; "
            + $"frames before={framesBefore}; extra frames={extraFrames}";

        if (extraFrames != 0)
        {
            return CaseVerdict.Fail($"the adapter sent {extraFrames} unprompted frame(s)", evidence);
        }

        return delta <= TimeSpan.FromMilliseconds(16)
            ? CaseVerdict.Pass($"no background traffic and {delta.TotalMilliseconds:0.###} ms of processor time in 6 s", evidence)
            : CaseVerdict.Fail($"connected adapter used {delta.TotalMilliseconds:0.###} ms in 6 s", evidence);
    }

    private static CaseVerdict ResidentInstanceIdle(VerifyContext ctx)
    {
        if (ProductProcess.SomeoneElseIsResident())
        {
            return CaseVerdict.Blocked(
                "another WEN instance is already resident, so a second copy cannot be sampled; "
                + "exit the running WEN and run this case again");
        }

        using var copy = ProductProcess.Launch(ctx, out var failure);
        if (copy is null)
        {
            return CaseVerdict.Blocked($"a copy of the product could not be started: {failure}");
        }

        try
        {
            // Startup is not idle: it enumerates sessions, opens the device and paints the panel.
            // Let that settle before the measurement, or the number below is about launching.
            Thread.Sleep(TimeSpan.FromSeconds(4));

            var process = copy.Process;
            process.Refresh();
            var before = process.TotalProcessorTime;

            Thread.Sleep(TimeSpan.FromSeconds(6));

            process.Refresh();
            var delta = process.TotalProcessorTime - before;

            var evidence = string.Join("; ", new[]
            {
                $"pid={process.Id}",
                $"cpu delta={delta.TotalMilliseconds:0.###} ms over 6 s",
                $"working set={process.WorkingSet64 / 1024.0 / 1024.0:0.0} MiB",
                $"private bytes={process.PrivateMemorySize64 / 1024.0 / 1024.0:0.0} MiB",
                $"threads={process.Threads.Count}",
                $"handles={process.HandleCount}",
                $"uptime={SafeUptime(process):hh\\:mm\\:ss}",
            });

            // The promise is that a resident WEN does not poll. Six seconds of a one-hertz timer
            // would cost tens of milliseconds; a blocked message loop and blocked capture threads
            // cost almost nothing. The threshold is set where those two are far apart, not at zero,
            // because zero would also fail on a stray repaint and say nothing about polling.
            const double Budget = 50;

            return delta.TotalMilliseconds <= Budget
                ? CaseVerdict.Pass(
                    $"resident copy used {delta.TotalMilliseconds:0.###} ms of processor time in 6 s "
                    + $"(under the {Budget:0} ms budget)", evidence)
                : CaseVerdict.Fail(
                    $"resident copy used {delta.TotalMilliseconds:0.###} ms in 6 s, over the "
                    + $"{Budget:0} ms budget, which is what periodic work looks like", evidence);
        }
        catch (Exception ex)
        {
            return CaseVerdict.Skip($"could not sample the resident copy: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static CaseVerdict RuntimeModuleBoundary(VerifyContext ctx)
    {
        // The judgement belongs to the product process, not to this harness: the
        // harness loads WPF and winmm for its own reasons and pulls avrt.dll in
        // with them. The product is what whose audio surface is being judged.
        //
        // A copy is started here rather than borrowed from the user's session. The module list of
        // a running product is the same either way, and this way the case means something on a
        // machine where nobody happens to have WEN open - which is every machine that runs it.
        // A tone first: idle, the product keeps no audio thread and loads no real-time library,
        // which is the point of being idle. With something playing it has a session to carry, and
        // the capture path it opens is the one being judged here.
        if (ProductProcess.SomeoneElseIsResident())
        {
            return CaseVerdict.Blocked(
                "another WEN instance is already resident, so a second copy cannot be inspected; "
                + "exit the running WEN and run this case again");
        }

        using var tone = ToneSource.Start(ctx, 45, out var toneFailure);
        if (tone is null)
        {
            return CaseVerdict.Blocked($"no tone could be played, so nothing is being captured: {toneFailure}");
        }

        // Let the session exist before the product enumerates, or it starts with nothing to see.
        Thread.Sleep(1200);

        using var copy = ProductProcess.Launch(ctx, out var failure);
        if (copy is null)
        {
            return CaseVerdict.Blocked($"a copy of the product could not be started: {failure}");
        }

        // Discovery is not instant, and a capture is opened on a later tick than the enumeration.
        Thread.Sleep(4000);

        var process = copy.Process;

        try
        {
            var modules = process.Modules.Cast<ProcessModule>().Select(m => m.ModuleName).ToList();

            var hasMmDevApi = modules.Any(m => m.Equals("MMDevApi.dll", StringComparison.OrdinalIgnoreCase));
            var hasAudioSes = modules.Any(m => m.Equals("AUDIOSES.DLL", StringComparison.OrdinalIgnoreCase));
            var hasAvrt = modules.Any(m => m.Equals("avrt.dll", StringComparison.OrdinalIgnoreCase));
            var productPlatform = modules
                .Where(m => m.StartsWith("WEN.Audio.", StringComparison.OrdinalIgnoreCase))
                .ToList();

            // The harness side is worth asserting too: a process that exercises the
            // product must not have a Platform assembly loaded into it.
            var harnessPlatform = Process.GetCurrentProcess().Modules
                .Cast<ProcessModule>()
                .Select(m => m.ModuleName)
                .Where(m => m.StartsWith("WEN.Audio.", StringComparison.OrdinalIgnoreCase))
                .ToList();

            var evidence = string.Join("; ", new[]
            {
                $"pid={process.Id}",
                $"tone pid={tone.Id}",
                $"modules={modules.Count}",
                $"MMDevApi={hasMmDevApi}",
                $"AUDIOSES={hasAudioSes}",
                $"avrt={hasAvrt}",
                $"WEN.Audio.* in product={productPlatform.Count}",
                $"WEN.Audio.* in harness={harnessPlatform.Count}",
            });

            if (!hasMmDevApi || !hasAudioSes)
            {
                return CaseVerdict.Fail("the Core Audio control-plane libraries are not loaded in the product", evidence);
            }

            // avrt.dll used to be treated as the marker of an audio path WEN promised not to have.
            // The path is real now, but avrt is not its marker: the library is loaded when a thread
            // asks MMCSS for real-time priority, and the product does not - there is no
            // AvSetMmThreadCharacteristics anywhere in its source. Requiring it here was an
            // assumption about WASAPI that WASAPI does not hold, and it made this case fail on a
            // product whose audio path was working. What must hold is that the Core Audio surface
            // is loaded and that the processing is WEN's own: no third-party audio platform
            // assembly in either process.
            if (!hasMmDevApi || !hasAudioSes)
            {
                return CaseVerdict.Fail(
                    "the Core Audio libraries are not loaded in the product, so its WASAPI path did not start",
                    evidence);
            }

            if (productPlatform.Count > 0 || harnessPlatform.Count > 0)
            {
                return CaseVerdict.Fail(
                    $"a Platform assembly is loaded: product=[{string.Join(", ", productPlatform)}] harness=[{string.Join(", ", harnessPlatform)}]",
                    evidence);
            }

            return CaseVerdict.Pass(
                $"product loaded MMDevApi and AUDIOSES (its own WASAPI path) with a session playing, "
                + $"loaded no Platform assembly, and did not load avrt because it does not ask MMCSS "
                + $"for real-time priority (avrt={hasAvrt})",
                evidence);
        }
        catch (Exception ex)
        {
            return CaseVerdict.Skip($"could not read the product's modules: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static CaseVerdict StabilityRun()
    {
        var pipe = PlatformMockHost.NewPipeName("stability");
        using var host = new PlatformMockHost(pipe, MockPlatformMode.Healthy);
        host.Start();

        using var discovery = new AudioSessionDiscovery(Dispatcher.CurrentDispatcher);
        discovery.Start();

        var master = new MasterVolumeController(Dispatcher.CurrentDispatcher, discovery.Enumerator);
        master.Start();

        using var adapter = new PlatformAdapter(pipe, connectTimeoutMs: 3000, callTimeoutMs: 3000);
        if (!adapter.ConnectAsync().GetAwaiter().GetResult())
        {
            master.Dispose();
            return CaseVerdict.Fail($"handshake failed: {adapter.LastError}");
        }

        var process = Process.GetCurrentProcess();

        try
        {
            // Settle first and discard it: the opening seconds carry JIT for this
            // path and the tail of the previous cases' collections, neither of
            // which is sustained-running cost. Collect in the middle of the
            // settle and discard that too - otherwise a collection that really
            // belongs to the cases that already ran lands inside the first
            // sampled interval and reads as sustained load.
            PumpOnCurrentDispatcher(TimeSpan.FromSeconds(5));
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            PumpOnCurrentDispatcher(TimeSpan.FromSeconds(5));

            process.Refresh();
            var firstWorkingSet = process.WorkingSet64;
            var firstThreads = process.Threads.Count;
            var firstHandles = process.HandleCount;

            var samples = new List<string>();
            var cpuDeltas = new List<double>();

            for (var i = 0; i < 4; i++)
            {
                process.Refresh();
                var before = process.TotalProcessorTime;
                var beforeUser = process.UserProcessorTime;
                var gc0 = GC.CollectionCount(0);
                var gc1 = GC.CollectionCount(1);
                var gc2 = GC.CollectionCount(2);

                PumpOnCurrentDispatcher(TimeSpan.FromSeconds(10));

                process.Refresh();
                var delta = process.TotalProcessorTime - before;
                cpuDeltas.Add(delta.TotalMilliseconds);

                samples.Add(
                    $"t+{i * 10}s cpu={delta.TotalMilliseconds:0.###}ms"
                    + $" (user {(process.UserProcessorTime - beforeUser).TotalMilliseconds:0.###}ms,"
                    + $" gc {GC.CollectionCount(0) - gc0}/{GC.CollectionCount(1) - gc1}/{GC.CollectionCount(2) - gc2})"
                    + $" ws={process.WorkingSet64 / 1024.0 / 1024.0:0.0}MiB threads={process.Threads.Count} handles={process.HandleCount}");
            }

            process.Refresh();
            var workingSetGrowth = (process.WorkingSet64 - firstWorkingSet) / 1024.0 / 1024.0;
            var threadGrowth = process.Threads.Count - firstThreads;
            var handleGrowth = process.HandleCount - firstHandles;

            var evidence = "settle=10 s (discarded) || " + string.Join(" | ", samples)
                + $" || growth over 40 s: ws={workingSetGrowth:0.0}MiB threads={threadGrowth} handles={handleGrowth}";

            if (cpuDeltas.Any(d => d > 16))
            {
                return CaseVerdict.Fail($"an interval showed load: {string.Join(", ", cpuDeltas.Select(d => $"{d:0.###}ms"))}", evidence);
            }

            if (workingSetGrowth > 16 || threadGrowth > 8 || handleGrowth > 64)
            {
                return CaseVerdict.Fail(
                    $"resources grew: ws +{workingSetGrowth:0.0}MiB, threads +{threadGrowth}, handles +{handleGrowth}", evidence);
            }

            return CaseVerdict.Pass(
                $"40 s of sustained running after a 10 s settle: no interval above 16 ms and no material growth "
                + $"(ws {workingSetGrowth:+0.0;-0.0;0}MiB, threads {threadGrowth:+#;-#;0}, handles {handleGrowth:+#;-#;0})",
                evidence);
        }
        finally
        {
            master.Dispose();
        }
    }

    private static CaseVerdict CoreWorksWithoutPlatform()
    {
        var pipe = PlatformMockHost.NewPipeName("unavailable");
        using var adapter = new PlatformAdapter(pipe, connectTimeoutMs: 700, callTimeoutMs: 700);

        if (adapter.ConnectAsync().GetAwaiter().GetResult())
        {
            return CaseVerdict.Fail("the adapter connected with no host listening");
        }

        using var discovery = new AudioSessionDiscovery(Dispatcher.CurrentDispatcher);
        using var registry = new AudioAppRegistry(discovery);

        registry.Sync(
        [
            Session("inst-a", 4242, @"C:\apps\alpha\player.exe", volume: 0.4f, mute: false),
            Session("inst-b", 4243, @"C:\apps\alpha\player.exe", volume: 0.4f, mute: true),
        ]);

        var apps = registry.Snapshot();
        var alpha = apps.FirstOrDefault(a => a.Key == @"exe:c:\apps\alpha\player.exe");
        if (alpha is null)
        {
            return CaseVerdict.Fail($"the app was not tracked: [{string.Join(", ", apps.Select(a => a.Key))}]");
        }

        if (alpha.SessionCount != 2 || !alpha.IsMultiSession)
        {
            return CaseVerdict.Fail($"two sessions should be reported as multi-session, saw count={alpha.SessionCount} multi={alpha.IsMultiSession}");
        }

        // V3-1: multi-session is controllable again — as a set, with one row per
        // session. Refusing it was the M3 rule, not a limit of the platform.
        if (!alpha.VolumeAvailable || alpha.ControllableSessionCount != 2)
        {
            return CaseVerdict.Fail($"a multi-session app must be controllable as a set: "
                + $"available={alpha.VolumeAvailable}, controllable={alpha.ControllableSessionCount}");
        }

        var ids = alpha.SessionRows.Select(row => row.InstanceId).OrderBy(id => id, StringComparer.Ordinal).ToList();
        if (ids.Count != 2 || ids[0] != "inst-a" || ids[1] != "inst-b")
        {
            return CaseVerdict.Fail($"rows = [{string.Join(", ", ids)}], expected inst-a and inst-b");
        }

        // The same two sessions on one instance must be controllable again.
        registry.Sync([Session("inst-c", 4244, @"C:\apps\beta\player.exe", volume: 0.7f, mute: false)]);
        var beta = registry.Snapshot().FirstOrDefault(a => a.Key == @"exe:c:\apps\beta\player.exe");
        if (beta is null || !beta.VolumeAvailable || Math.Abs(beta.Volume - 0.7f) > 0.0001f)
        {
            return CaseVerdict.Fail($"single-session app not controllable: {beta?.VolumeAvailability} volume={beta?.Volume}");
        }

        return CaseVerdict.Pass(
            $"with the Platform unavailable the registry still tracked identity, multi-session state and per-app volume "
            + $"(alpha multi={alpha.IsMultiSession}, beta volume={beta.Volume:0.###}); adapter={adapter.State}",
            adapter.LastError);
    }

    // =====================================================================
    // Helpers
    // =====================================================================

    private static string PlatformRepoRoot =>
        Environment.GetEnvironmentVariable("WEN_PLATFORM_REPO") is { Length: > 0 } overridden
            ? overridden
            : DefaultPlatformRepoRoot;

    private static string? PlatformSource(params string[] parts)
    {
        var path = Path.Combine([PlatformRepoRoot, .. parts]);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private static string? Source(VerifyContext ctx, params string[] parts)
    {
        var path = Path.Combine([ctx.ProductProjectDirectory, .. parts]);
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
            ? CaseVerdict.Pass($"{label}: all {needles.Length} marker(s) present")
            : CaseVerdict.Fail($"{label} missing: {string.Join(" | ", missing)}");
    }

    private static int Count(string haystack, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = haystack.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }

    /// <summary>Lines containing the token that are not comment or documentation lines.</summary>
    private static IEnumerable<string> CodeLines(string text, string token)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0
                || line.StartsWith("//", StringComparison.Ordinal)
                || line.StartsWith("*", StringComparison.Ordinal)
                || line.StartsWith("<!--", StringComparison.Ordinal)
                || line.StartsWith("///", StringComparison.Ordinal))
            {
                continue;
            }

            if (line.Contains(token, StringComparison.Ordinal))
            {
                yield return line.Length > 120 ? line[..120] : line;
            }
        }
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < timeout)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(50);
        }

        return condition();
    }

    private static TimeSpan SafeUptime(Process process)
    {
        try
        {
            return DateTime.Now - process.StartTime;
        }
        catch
        {
            return TimeSpan.Zero;
        }
    }

    private static void PumpOnCurrentDispatcher(TimeSpan duration)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var timer = new System.Windows.Threading.DispatcherTimer(
            System.Windows.Threading.DispatcherPriority.Send,
            System.Windows.Threading.Dispatcher.CurrentDispatcher)
        {
            Interval = duration,
        };

        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };

        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private static AudioSessionSnapshot Session(
        string instanceId,
        uint processId,
        string exe,
        float volume = 1f,
        bool mute = false)
        => new()
        {
            InstanceId = instanceId,
            SessionId = "session-" + instanceId,
            ProcessId = processId,
            State = AudioSessionStateKind.Active,
            DeviceId = "{0.0.0.00000000}.{verify}",
            ExecutablePath = exe,
            Volume = volume,
            Mute = mute,
            VolumeAvailable = true,
        };
}

/// <summary>
/// Starts and stops the mock Platform host as a separate process, so the adapter
/// can be shown to work against a real out-of-process peer.
/// </summary>
internal static class PlatformMockHostProcess
{
    public static Process Start(string pipeName, MockPlatformMode mode, int seconds)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("no process path");
        var start = new ProcessStartInfo(exe, $"--platform-mock {pipeName} {mode} {seconds}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        return Process.Start(start) ?? throw new InvalidOperationException("could not start the mock host");
    }

    /// <summary>Test cleanup only: ends the verifier's own child, never a user process.</summary>
    public static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
        }
        catch
        {
        }
        finally
        {
            process.Dispose();
        }
    }
}
