using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using WenAudioBus.Core;

namespace WenAudioBus.Integration;

/// <summary>
/// The WEN Audio Platform integration boundary for WEN Audio Bus
/// (docs/V1/v1-scope.md §6.1, B-01 … B-09).
/// </summary>
/// <remarks>
/// <para>
/// This is the only type in the product that knows the Platform exists. No Core
/// Audio code, no view model and no setting references it; the composition root
/// constructs it once and forgets about it. There is no interface, no container
/// and no event bus here on purpose (Product Constitution §9.5): a concrete
/// class with a state field is the whole boundary.
/// </para>
/// <para>
/// <b>Independence is structural, not promised.</b> <see cref="ConnectAsync"/>
/// never throws, never retries, never starts a host process and never blocks the
/// caller's thread. When there is no Platform — the normal case for V1 — it
/// settles into <see cref="PlatformConnectionState.Unavailable"/> and stops.
/// Everything the Bus actually does (tray, panels, per-app volume, per-app mute,
/// master volume, local snapshot) is untouched by any of it.
/// </para>
/// <para>
/// <b>What the Bus may call is fixed by contract.</b> Every method name goes
/// through <see cref="PlatformWire.Methods.Allowed"/>; anything else is refused
/// before a frame is written. WEN Audio Bus has no asset capability to declare,
/// so the asset, task and operation families are out of scope — see
/// <see cref="PlatformIdentity"/>.
/// </para>
/// </remarks>
internal sealed class PlatformAdapter : IDisposable
{
    private readonly int _connectTimeoutMs;
    private readonly int _callTimeoutMs;

    private PlatformConnection? _connection;
    private string? _token;
    private volatile bool _disposed;
    private int _connecting;
    private volatile bool _handshakeDropped;
    private volatile PlatformConnectionState _state = PlatformConnectionState.Disconnected;

    public PlatformAdapter(string? pipeName = null, int connectTimeoutMs = 1500, int callTimeoutMs = 3000)
    {
        PipeName = string.IsNullOrWhiteSpace(pipeName) ? PlatformWire.PipeName : pipeName;
        _connectTimeoutMs = connectTimeoutMs;
        _callTimeoutMs = callTimeoutMs;
    }

    /// <summary>Pipe this adapter talks to. The real host uses <see cref="PlatformWire.PipeName"/>.</summary>
    public string PipeName { get; }

    public PlatformConnectionState State
    {
        get => _state;
        private set => _state = value;
    }

    /// <summary>Human-readable reason for the current non-connected state; null while connected.</summary>
    public string? LastError { get; private set; }

    /// <summary>Platform error code behind <see cref="LastError"/>, when the Platform supplied one.</summary>
    public int? LastErrorCode { get; private set; }

    public PlatformInfoDto? PlatformInfo { get; private set; }

    /// <summary>What the Platform reports about this application, straight from the host.</summary>
    public IReadOnlyList<PlatformApplicationCapabilities> PlatformCapabilities { get; private set; } = [];

    /// <summary>This application's own row in <see cref="PlatformCapabilities"/>, if the host echoed it.</summary>
    public PlatformApplicationCapabilities? OwnCapabilities =>
        PlatformCapabilities.FirstOrDefault(c =>
            string.Equals(c.ApplicationId, PlatformIdentity.ApplicationId, StringComparison.Ordinal));

    /// <summary>How many times a connect has been attempted. Expected to be exactly 1 in V1.</summary>
    public int ConnectAttempts { get; private set; }

    /// <summary>Handshake steps that actually completed on the last successful connect (0 … 3).</summary>
    public int HandshakeSteps { get; private set; }

    /// <summary>Frames actually exchanged on the current connection. Zero unless a host answered.</summary>
    public int FramesWritten => _connection?.FramesWritten ?? 0;

    public int FramesRead => _connection?.FramesRead ?? 0;

    public bool IsConnected => State == PlatformConnectionState.Connected;

    /// <summary>
    /// Performs the whole handshake: connect, register, check compatibility,
    /// confirm the declared identity. Returns true only when all of it worked.
    /// </summary>
    /// <remarks>
    /// Bounded by construction — one connect attempt, one call timeout each, no
    /// retry and no background loop afterwards. Safe to discard the returned task.
    /// </remarks>
    public async Task<bool> ConnectAsync(CancellationToken ct = default)
    {
        if (_disposed || Interlocked.CompareExchange(ref _connecting, 1, 0) != 0)
        {
            return false;
        }

        try
        {
            if (_disposed)
            {
                return false;
            }

            ConnectAttempts++;
            LastError = null;
            LastErrorCode = null;
            _handshakeDropped = false;
            State = PlatformConnectionState.Connecting;

            var connection = new PlatformConnection(PipeName);
            connection.Lost += OnConnectionLost;

            var openError = await connection.OpenAsync(_connectTimeoutMs, ct).ConfigureAwait(false);
            if (openError is not null || _disposed)
            {
                connection.Lost -= OnConnectionLost;
                connection.Dispose();
                if (!_disposed)
                {
                    Fail(null, openError ?? "adapter disposed during connect");
                }
                return false;
            }

            _connection = connection;
            HandshakeSteps = 0;

            // Step 1 — register. The identity we present is the Bus's own application
            // identity; no asset identity is involved or invented.
            var registration = new PlatformRegistrationRequest
            {
                ApplicationId = PlatformIdentity.ApplicationId,
                DisplayName = PlatformIdentity.DisplayName,
                Version = ProductInfo.Version,
                Kind = PlatformIdentity.Kind,
                Capabilities = PlatformIdentity.Capabilities,
                ProtocolVersion = PlatformWire.ClientProtocolVersion,
                CapabilityDeclarations = PlatformIdentity.CapabilityDeclarations,
            };

            var registered = await CallAsync(PlatformWire.Methods.RegisterApplication, ToParams(registration), ct)
                .ConfigureAwait(false);
            if (!registered.IsSuccess)
            {
                return Abandon(registered.Code, registered.Message);
            }

            var result = Deserialize<PlatformRegistrationResult>(registered.Result);
            if (string.IsNullOrEmpty(result?.Token))
            {
                return Abandon(PlatformWire.ErrorCodes.InvalidParams, "registration returned no token");
            }

            // The token is kept for the one capability-gated call we make later
            // (ReportPluginProbe); the handshake calls above do not need it.
            _token = result.Token;
            PlatformInfo = result.Platform;
            HandshakeSteps = 1;

            // Step 2 — compatibility. A host we cannot speak to is worse than no host.
            var compatibility = await CallAsync(
                    PlatformWire.Methods.CheckCompatibility,
                    new JsonObject { ["clientProtocolVersion"] = PlatformWire.ClientProtocolVersion },
                    ct)
                .ConfigureAwait(false);
            if (!compatibility.IsSuccess)
            {
                return Abandon(compatibility.Code, compatibility.Message);
            }

            var compatible = Deserialize<PlatformCompatibilityResult>(compatibility.Result);
            if (compatible is null || !compatible.Compatible)
            {
                return Abandon(
                    PlatformWire.ErrorCodes.VersionIncompatible,
                    compatible?.Reason ?? "the host reported the client protocol version as incompatible");
            }

            HandshakeSteps = 2;

            // Step 3 — ask the host what it thinks we are. This is the check that the
            // declared identity was actually accepted rather than merely sent.
            var capabilities = await CallAsync(
                    PlatformWire.Methods.GetApplicationCapabilities,
                    TokenParams(result.Token),
                    ct)
                .ConfigureAwait(false);
            if (!capabilities.IsSuccess)
            {
                return Abandon(capabilities.Code, capabilities.Message);
            }

            if (_disposed)
            {
                return Abandon(PlatformWire.ErrorCodes.InternalError, "adapter disposed during handshake");
            }

            if (_handshakeDropped || !connection.IsConnected)
            {
                return Abandon(PlatformWire.ErrorCodes.InternalError, "platform connection dropped during handshake");
            }

            PlatformCapabilities = DeserializeList<PlatformApplicationCapabilities>(capabilities.Result);
            HandshakeSteps = 3;

            State = PlatformConnectionState.Connected;
            LastError = null;
            LastErrorCode = null;
            return true;
        }
        finally
        {
            Interlocked.Exchange(ref _connecting, 0);
        }
    }

    /// <summary>
    /// A real ongoing call, used to show the boundary is not merely a handshake.
    /// Returns the reply as data; a failure never becomes an exception.
    /// </summary>
    public async Task<PlatformReply> TryGetPlatformInfoAsync(CancellationToken ct = default)
    {
        if (!IsConnected)
        {
            return PlatformReply.Failure(PlatformWire.ErrorCodes.InternalError, "not connected");
        }

        var reply = await CallAsync(PlatformWire.Methods.GetPlatformInfo, null, ct).ConfigureAwait(false);
        if (reply.IsSuccess)
        {
            var info = Deserialize<PlatformInfoDto>(reply.Result);
            if (info is not null)
            {
                PlatformInfo = info;
            }
        }

        return reply;
    }

    /// <summary>A plain liveness call on the anonymous surface.</summary>
    public async Task<PlatformReply> TryPingAsync(CancellationToken ct = default)
    {
        if (!IsConnected)
        {
            return PlatformReply.Failure(PlatformWire.ErrorCodes.InternalError, "not connected");
        }

        return await CallAsync(PlatformWire.Methods.Ping, null, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Reports one isolated plugin probe result to the Platform capability catalog.
    /// </summary>
    /// <remarks>
    /// Never throws and never blocks a caller: a missing host, an expired token or a
    /// refusal all come back as a failed <see cref="PlatformReply"/>. The Bus keeps
    /// working without a platform — this is telemetry into the catalog, not a
    /// dependency of the audio path.
    /// </remarks>
    public async Task<PlatformReply> TryReportPluginProbeAsync(
        PluginProbePayload payload, CancellationToken ct = default)
    {
        if (!IsConnected || string.IsNullOrEmpty(_token))
        {
            return PlatformReply.Failure(PlatformWire.ErrorCodes.InternalError, "not connected");
        }

        var parameters = ToParams(payload);
        parameters["token"] = _token;

        return await CallAsync(PlatformWire.Methods.ReportPluginProbe, parameters, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Closes the connection on purpose. State becomes <c>Disconnected</c>.</summary>
    public void Disconnect()
    {
        var connection = _connection;
        _connection = null;

        if (connection is not null)
        {
            connection.Lost -= OnConnectionLost;
            connection.Dispose();
        }

        _token = null;
        State = PlatformConnectionState.Disconnected;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Disconnect();
        PlatformInfo = null;
        PlatformCapabilities = [];
    }

    // ------------------------------------------------------------------

    /// <summary>
    /// Single funnel for outbound calls. Refuses any method outside the frozen
    /// allow-list, so no caller can invent a method name by accident.
    /// </summary>
    private async Task<PlatformReply> CallAsync(string method, JsonObject? parameters, CancellationToken ct)
    {
        if (!PlatformWire.Methods.Allowed.Contains(method, StringComparer.Ordinal))
        {
            return PlatformReply.Failure(
                PlatformWire.ErrorCodes.MethodNotFound,
                $"'{method}' is outside the method set WEN Audio Bus is allowed to call");
        }

        var connection = _connection;
        if (connection is null)
        {
            return PlatformReply.Failure(PlatformWire.ErrorCodes.InternalError, "not connected");
        }

        return await connection.CallAsync(method, parameters, _callTimeoutMs, ct).ConfigureAwait(false);
    }

    private void OnConnectionLost(string reason)
    {
        if (_disposed)
        {
            return;
        }

        if (State == PlatformConnectionState.Connecting)
        {
            _handshakeDropped = true;
            return;
        }

        if (State != PlatformConnectionState.Connected)
        {
            return;
        }

        // Degrade, do not retry and do not pretend. The Bus keeps working.
        _token = null;
        State = PlatformConnectionState.Unavailable;
        LastError = "platform connection lost: " + reason;
        LastErrorCode = null;
    }

    private bool Abandon(int code, string? message)
    {
        var connection = _connection;
        _connection = null;

        if (connection is not null)
        {
            connection.Lost -= OnConnectionLost;
            connection.Dispose();
        }

        _token = null;
        PlatformInfo = null;
        PlatformCapabilities = [];
        Fail(code, message ?? "the Platform handshake did not complete");
        return false;
    }

    private void Fail(int? code, string message)
    {
        State = PlatformConnectionState.Unavailable;
        LastError = message;
        LastErrorCode = code;
    }

    private static JsonObject ToParams(object payload) =>
        JsonNode.Parse(JsonSerializer.Serialize(payload, PlatformJson.Wire))!.AsObject();

    private static JsonObject TokenParams(string token) => new() { ["token"] = token };

    private static T? Deserialize<T>(JsonNode? node)
    {
        if (node is null)
        {
            return default;
        }

        try
        {
            return node.Deserialize<T>(PlatformJson.Wire);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static IReadOnlyList<T> DeserializeList<T>(JsonNode? node)
    {
        if (node is null)
        {
            return [];
        }

        try
        {
            return node.Deserialize<List<T>>(PlatformJson.Wire) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
