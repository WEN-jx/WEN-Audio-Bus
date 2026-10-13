using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace WenAudioBus.Integration;

/// <summary>
/// A verbatim mirror of the parts of the WEN Audio Platform 1.0 public contract
/// that WEN Audio Bus is permitted to use.
/// </summary>
/// <remarks>
/// <para>
/// WEN Audio Bus takes no build or runtime dependency on the Platform assemblies:
/// it has to start, control audio and persist its own settings with no Platform
/// present at all (Product Constitution §9.3, §9.5; docs/V1/v1-scope.md §6.2).
/// The wire contract is therefore mirrored here rather than referenced.
/// </para>
/// <para>
/// Nothing in this file is invented. Every constant is copied from the frozen
/// Platform source and is re-checked against that source by the acceptance
/// harness (tools/WenBusVerify, Stage6Checks) on every run:
/// </para>
/// <list type="bullet">
///   <item><description>pipe name and frame limit — <c>src/WEN.Audio.Protocol/PipeConnection.cs</c>, <c>Framing.cs</c></description></item>
///   <item><description>method names and error codes — <c>src/WEN.Audio.Contracts/JsonRpcModel.cs</c></description></item>
///   <item><description>connection states — <c>src/WEN.Audio.Contracts/Enums.cs</c></description></item>
///   <item><description>payload shapes — <c>src/WEN.Audio.Contracts/PlatformModel.cs</c></description></item>
/// </list>
/// <para>
/// The method set is deliberately a subset of the 26 frozen methods: exactly the
/// five that require no asset capability. WEN Audio Bus owns no audio assets
/// (Product Constitution §9.2), so the asset, task and operation methods are out
/// of scope by contract — not by omission.
/// </para>
/// </remarks>
internal static class PlatformWire
{
    /// <summary>Platform <c>PipeNames.V1</c> — the only pipe the frozen protocol listens on.</summary>
    public const string PipeName = "WEN.Audio.Platform.v1";

    /// <summary>Platform <c>Framing.MaxFrameBytes</c> — one UTF-8 JSON line plus '\n'.</summary>
    public const int MaxFrameBytes = 16 * 1024 * 1024;

    /// <summary>Platform <c>SdkOptions.ClientProtocolVersion</c> default.</summary>
    public const string ClientProtocolVersion = "1.0";

    /// <summary>
    /// The five frozen method names this client may call, copied from
    /// <c>Methods</c> in JsonRpcModel.cs. All five are anonymous or
    /// token-only; none is capability-gated.
    /// </summary>
    public static class Methods
    {
        public const string Ping = "Ping";
        public const string RegisterApplication = "RegisterApplication";
        public const string GetPlatformInfo = "GetPlatformInfo";
        public const string CheckCompatibility = "CheckCompatibility";
        public const string GetApplicationCapabilities = "GetApplicationCapabilities";

        /// <summary>Every method the adapter is allowed to put on the wire.</summary>
        public static readonly string[] Allowed =
        [
            Ping,
            RegisterApplication,
            GetPlatformInfo,
            CheckCompatibility,
            GetApplicationCapabilities,
        ];
    }

    /// <summary>
    /// Error codes copied from <c>ErrorCodes</c> in JsonRpcModel.cs. Only the
    /// codes a connecting client can actually receive are mirrored.
    /// </summary>
    public static class ErrorCodes
    {
        public const int ParseError = -32700;
        public const int InvalidRequest = -32600;
        public const int MethodNotFound = -32601;
        public const int InvalidParams = -32602;
        public const int InternalError = -32603;
        public const int Unauthorized = -32001;
        public const int TokenInvalid = -32002;
        public const int CapabilityDenied = -32003;
        public const int VersionIncompatible = -32040;
        public const int MigrationInProgress = -32041;
        public const int StorageUnavailable = -32042;
        public const int RateLimited = -32050;
    }

    /// <summary>
    /// Codes that mean "try again later" rather than "you asked for something
    /// wrong" — the distinction the adapter's failure semantics rest on.
    /// </summary>
    public static bool IsTransient(int code) => code is
        ErrorCodes.InternalError or
        ErrorCodes.MigrationInProgress or
        ErrorCodes.StorageUnavailable or
        ErrorCodes.RateLimited;
}

/// <summary>
/// Platform <c>ConnectionState</c> (Enums.cs), mirrored. Names and numeric
/// values match the contract so a report can compare them directly.
/// </summary>
internal enum PlatformConnectionState
{
    Disconnected = 0,
    Connecting = 1,
    Connected = 2,
    Reconnecting = 3,
    Unavailable = 4,
}

/// <summary>Platform <c>ApplicationRegistration</c> (PlatformModel.cs) — the only request body we send.</summary>
internal sealed record PlatformRegistrationRequest
{
    public required string ApplicationId { get; init; }

    public required string DisplayName { get; init; }

    public required string Version { get; init; }

    /// <summary>String on the wire (Platform serialises enums as strings).</summary>
    public required string Kind { get; init; }

    public required IReadOnlyList<string> Capabilities { get; init; }
}

/// <summary>Platform <c>PlatformInfo</c> (PlatformModel.cs).</summary>
internal sealed record PlatformInfoDto
{
    public string? ProtocolVersion { get; init; }

    public string? ContractVersion { get; init; }

    public string? HostVersion { get; init; }

    public string? MinClientProtocolVersion { get; init; }

    public DateTimeOffset? ServerTime { get; init; }

    public int ConnectedApplications { get; init; }

    public IReadOnlyList<string> SupportedMethods { get; init; } = [];

    public string? DataDirectory { get; init; }
}

/// <summary>Platform <c>RegistrationResult</c> (PlatformModel.cs): <c>{ token, platform }</c>.</summary>
internal sealed record PlatformRegistrationResult
{
    public string? Token { get; init; }

    public PlatformInfoDto? Platform { get; init; }
}

/// <summary>Platform <c>CompatibilityResult</c> (PlatformModel.cs).</summary>
internal sealed record PlatformCompatibilityResult
{
    public bool Compatible { get; init; }

    public string? Reason { get; init; }

    public string? ProtocolVersion { get; init; }

    public string? MinClientProtocolVersion { get; init; }
}

/// <summary>Platform <c>ApplicationCapabilities</c> (PlatformModel.cs).</summary>
internal sealed record PlatformApplicationCapabilities
{
    public string? ApplicationId { get; init; }

    public string? DisplayName { get; init; }

    public string? Kind { get; init; }

    public IReadOnlyList<string> Capabilities { get; init; } = [];

    public string? Version { get; init; }
}

/// <summary>
/// One JSON-RPC 2.0 envelope, used for both directions. Mirrors the field names
/// of <c>JsonRpcRequest</c>/<c>JsonRpcResponse</c> (JsonRpcModel.cs).
/// </summary>
internal sealed record PlatformRpcEnvelope
{
    [JsonPropertyName("jsonrpc")]
    public string JsonRpc { get; init; } = "2.0";

    /// <summary>
    /// A JSON-RPC id: number or string, as the contract allows. Left as a node
    /// because the adapter only ever matches its own ids back.
    /// </summary>
    [JsonPropertyName("id")]
    public JsonNode? Id { get; init; }

    [JsonPropertyName("method")]
    public string? Method { get; init; }

    [JsonPropertyName("params")]
    public JsonObject? Params { get; init; }

    [JsonPropertyName("result")]
    public JsonNode? Result { get; init; }

    [JsonPropertyName("error")]
    public PlatformRpcError? Error { get; init; }
}

/// <summary>Platform <c>JsonRpcErrorBody</c> (JsonRpcModel.cs).</summary>
internal sealed record PlatformRpcError
{
    [JsonPropertyName("code")]
    public int Code { get; init; }

    [JsonPropertyName("message")]
    public string? Message { get; init; }
}

/// <summary>
/// Serialiser options mirroring <c>JsonDefaults.Wire</c> (JsonRpcModel.cs):
/// camelCase, enums as strings, null omitted. Mirrored, not referenced.
/// </summary>
internal static class PlatformJson
{
    public static readonly JsonSerializerOptions Wire = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };
}

/// <summary>
/// WEN Audio Bus's own identity on the Platform.
/// </summary>
/// <remarks>
/// <para>
/// This is an <b>application</b> identity, not an asset identity. WEN Audio Bus
/// controls running Windows audio sessions; it owns no audio assets. The two
/// identity systems are orthogonal and must never be mapped onto each other
/// (Product Constitution §9.2; docs/V1/v1-scope.md N-13).
/// </para>
/// <para>
/// The declared capability set is <b>empty, deliberately</b>. Every value of the
/// Platform <c>Capability</c> enum (Scan, Organize, Move, Rename, Restore, Hash,
/// Search, Preview, Tag, Publish, AssetManagement, Resolve, ImportPlace,
/// TimelineRead, TimelineWrite) names an audio-<i>asset</i> operation. WEN Audio
/// Bus performs none of them, so the honest declaration is an empty set rather
/// than a plausible-looking one.
/// </para>
/// </remarks>
internal static class PlatformIdentity
{
    /// <summary>Stable application id, in the contract's <c>wen.*</c> form.</summary>
    public const string ApplicationId = "wen.audio-bus";

    public const string DisplayName = "WEN Audio Bus";

    /// <summary>
    /// Platform <c>ApplicationKind.Tool</c> (= 6). WEN Audio Bus is a resident
    /// system-tray utility; it is not a Cleaner, a Library, a DAW, a plugin or a
    /// video editor, and it is not a third-party application.
    /// </summary>
    public const string Kind = "Tool";

    /// <summary>See the type remarks: empty is the correct declaration.</summary>
    public static IReadOnlyList<string> Capabilities => [];
}
