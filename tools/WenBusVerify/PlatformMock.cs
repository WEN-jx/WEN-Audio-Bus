using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace WenBusVerify;

/// <summary>
/// Failure modes the mock Platform can be told to exhibit. "Always succeeds" is
/// deliberately not one of them — every mode below is a way a real host can go
/// wrong, and each one has to be handled without pretending it worked.
/// </summary>
internal enum MockPlatformMode
{
    /// <summary>Answers the whole handshake honestly.</summary>
    Healthy,

    /// <summary>Answers, but reports the client protocol version as incompatible.</summary>
    Incompatible,

    /// <summary>Refuses registration with -32003 CAPABILITY_DENIED.</summary>
    RegistrationDenied,

    /// <summary>Accepts the pipe and never answers anything (proves timeouts).</summary>
    Silent,

    /// <summary>Completes the handshake, then drops the pipe (proves degradation).</summary>
    DropAfterHandshake,

    /// <summary>Completes the handshake, then refuses later calls with -32003.</summary>
    CapabilityGate,
}

/// <summary>
/// A mock WEN Audio Platform host that speaks the real transport: a real
/// <see cref="NamedPipeServerStream"/>, the real framing (one UTF-8 JSON object
/// per line, '\n' terminated, 16 MiB cap), the real JSON-RPC 2.0 envelope and
/// the real method names, payload shapes and error codes.
/// </summary>
/// <remarks>
/// <para>
/// This is the local contract-verification environment required by
/// docs/V1/v1-scope.md §6.1 (B-09). It is a test double, not a product artifact,
/// which is why it lives in the harness rather than in src/.
/// </para>
/// <para>
/// The pipe name is always test-scoped and never the production
/// <c>WEN.Audio.Platform.v1</c>, so a run can never reach a real host — or be
/// reached by one.
/// </para>
/// </remarks>
internal sealed class PlatformMockHost : IDisposable
{
    /// <summary>Fixed stand-in for the 256-bit token the real registry issues.</summary>
    public const string Token = "mock-token-AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    private readonly string _pipeName;
    private readonly MockPlatformMode _mode;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<JsonObject> _received = [];
    private readonly object _gate = new();

    private Task? _loop;
    private JsonObject? _declared;
    private int _connections;
    private int _frames;
    private volatile bool _disposed;

    public PlatformMockHost(string pipeName, MockPlatformMode mode)
    {
        _pipeName = pipeName;
        _mode = mode;
    }

    public string PipeName => _pipeName;

    public MockPlatformMode Mode => _mode;

    public int Connections => Volatile.Read(ref _connections);

    public int FramesReceived => Volatile.Read(ref _frames);

    /// <summary>Every request frame the mock actually parsed, in arrival order.</summary>
    public IReadOnlyList<JsonObject> Received
    {
        get
        {
            lock (_gate)
            {
                return [.. _received];
            }
        }
    }

    /// <summary>What the client declared in RegisterApplication, verbatim.</summary>
    public JsonObject? Declared
    {
        get
        {
            lock (_gate)
            {
                return _declared?.DeepClone() as JsonObject;
            }
        }
    }

    /// <summary>A pipe name that can never collide with the production pipe.</summary>
    public static string NewPipeName(string tag) =>
        $"WenBusVerify.PlatformMock.{tag}.{Guid.NewGuid():N}";

    public void Start() => _loop ??= Task.Run(AcceptLoopAsync, CancellationToken.None);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _cts.Cancel();
        }
        catch
        {
        }

        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(3));
        }
        catch
        {
        }

        _cts.Dispose();
    }

    // ------------------------------------------------------------------

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            NamedPipeServerStream? stream = null;
            try
            {
                stream = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);
                await stream.WaitForConnectionAsync(_cts.Token);
            }
            catch (OperationCanceledException)
            {
                stream?.Dispose();
                break;
            }
            catch (Exception)
            {
                stream?.Dispose();
                await QuietDelay(TimeSpan.FromMilliseconds(50));
                continue;
            }

            Interlocked.Increment(ref _connections);
            _ = Task.Run(() => ServeAsync(stream), CancellationToken.None);
        }
    }

    private async Task ServeAsync(NamedPipeServerStream stream)
    {
        var writeLock = new SemaphoreSlim(1, 1);
        var buffer = new MemoryStream();
        var chunk = new byte[8192];

        try
        {
            while (stream.IsConnected && !_cts.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(chunk, _cts.Token);
                if (read == 0)
                {
                    break;
                }

                for (var i = 0; i < read; i++)
                {
                    if (chunk[i] != (byte)'\n')
                    {
                        buffer.WriteByte(chunk[i]);
                        continue;
                    }

                    if (buffer.Length == 0)
                    {
                        continue;
                    }

                    var line = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
                    buffer.SetLength(0);
                    Interlocked.Increment(ref _frames);

                    if (!await DispatchAsync(stream, writeLock, line))
                    {
                        return;
                    }
                }
            }
        }
        catch
        {
            // Client went away or the mock is shutting down.
        }
        finally
        {
            buffer.Dispose();
            writeLock.Dispose();
            try
            {
                stream.Dispose();
            }
            catch
            {
            }
        }
    }

    /// <summary>Returns false when the connection should be dropped.</summary>
    private async Task<bool> DispatchAsync(Stream stream, SemaphoreSlim writeLock, string line)
    {
        JsonObject? request;
        try
        {
            request = JsonNode.Parse(line) as JsonObject;
        }
        catch
        {
            return true;
        }

        if (request is null)
        {
            return true;
        }

        lock (_gate)
        {
            _received.Add((JsonObject)request.DeepClone());
        }

        var id = request["id"];
        var method = request["method"]?.GetValue<string>();

        if (_mode == MockPlatformMode.Silent)
        {
            // Accept, record, and never answer. A real host that is wedged looks
            // exactly like this from the client side.
            await QuietDelay(TimeSpan.FromSeconds(30));
            return false;
        }

        switch (method)
        {
            case "Ping":
                await RespondAsync(stream, writeLock, id, new JsonObject
                {
                    ["ok"] = true,
                    ["serverTime"] = DateTimeOffset.UtcNow.ToString("o"),
                });
                return true;

            case "GetPlatformInfo":
                await RespondAsync(stream, writeLock, id, PlatformInfoNode());
                return true;

            case "CheckCompatibility":
            {
                var client = request["params"]?["clientProtocolVersion"]?.GetValue<string>();

                // Mirror the host's real rule (PlatformServices.CheckCompatibility:
                // same major as the minimum client version, and not older than it).
                // A hardcoded pair ("1.0" or "1.5") went stale the moment this client
                // moved to 1.4, and the resulting failures looked like product bugs.
                var compatible = _mode != MockPlatformMode.Incompatible
                    && IsSupportedClientVersion(client);

                var result = new JsonObject
                {
                    ["compatible"] = compatible,
                    ["protocolVersion"] = "1.0",
                    ["minClientProtocolVersion"] = "1.0",
                };

                if (!compatible)
                {
                    result["reason"] = $"client protocol version '{client}' is not supported";
                }

                await RespondAsync(stream, writeLock, id, result);
                return true;
            }

            case "RegisterApplication":
            {
                if (_mode == MockPlatformMode.RegistrationDenied)
                {
                    await ErrorAsync(stream, writeLock, id, -32003, "application is not allowed to register");
                    return true;
                }

                lock (_gate)
                {
                    _declared = request["params"] as JsonObject is { } declared
                        ? (JsonObject)declared.DeepClone()
                        : null;
                }

                await RespondAsync(stream, writeLock, id, new JsonObject
                {
                    ["token"] = Token,
                    ["platform"] = PlatformInfoNode(),
                });
                return true;
            }

            case "GetApplicationCapabilities":
            {
                if (_mode == MockPlatformMode.CapabilityGate)
                {
                    await ErrorAsync(stream, writeLock, id, -32003, "caller lacks the required capability");
                    return true;
                }

                var declared = Declared;
                var entry = new JsonObject
                {
                    ["applicationId"] = declared?["applicationId"]?.GetValue<string>() ?? "unknown",
                    ["displayName"] = declared?["displayName"]?.GetValue<string>(),
                    ["kind"] = declared?["kind"]?.GetValue<string>(),
                    ["capabilities"] = declared?["capabilities"]?.DeepClone() ?? new JsonArray(),
                    ["version"] = declared?["version"]?.GetValue<string>(),
                };

                await RespondAsync(stream, writeLock, id, new JsonArray { entry });

                if (_mode == MockPlatformMode.DropAfterHandshake)
                {
                    // Let the frame drain, then disappear the way a crashing host
                    // does: the client sees the pipe close, not an error response.
                    await QuietDelay(TimeSpan.FromMilliseconds(250));
                    return false;
                }

                return true;
            }

            default:
                await ErrorAsync(stream, writeLock, id, -32601, $"Unknown method '{method}'.");
                return true;
        }
    }

    private JsonObject PlatformInfoNode() => new()
    {
        ["protocolVersion"] = "1.0",
        ["contractVersion"] = "1.0",
        ["hostVersion"] = "1.0.0-mock",
        ["minClientProtocolVersion"] = "1.0",
        ["serverTime"] = DateTimeOffset.UtcNow.ToString("o"),
        ["connectedApplications"] = Connections,
        ["supportedMethods"] = new JsonArray("Ping", "RegisterApplication", "GetPlatformInfo", "CheckCompatibility"),
        ["dataDirectory"] = string.Empty,
    };

    private static Task RespondAsync(Stream stream, SemaphoreSlim writeLock, JsonNode? id, JsonNode result)
    {
        var envelope = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id?.DeepClone(),
            ["result"] = result,
        };
        return WriteAsync(stream, writeLock, envelope);
    }

    private static Task ErrorAsync(Stream stream, SemaphoreSlim writeLock, JsonNode? id, int code, string message)
    {
        var envelope = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id?.DeepClone(),
            ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
        };
        return WriteAsync(stream, writeLock, envelope);
    }

    private static async Task WriteAsync(Stream stream, SemaphoreSlim writeLock, JsonObject envelope)
    {
        var bytes = Encoding.UTF8.GetBytes(envelope.ToJsonString());
        var frame = new byte[bytes.Length + 1];
        bytes.CopyTo(frame, 0);
        frame[^1] = (byte)'\n';

        await writeLock.WaitAsync();
        try
        {
            await stream.WriteAsync(frame);
            await stream.FlushAsync();
        }
        finally
        {
            writeLock.Release();
        }
    }

    private static async Task QuietDelay(TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay);
        }
        catch
        {
        }
    }

    /// <summary>Same rule the real host applies: equal major, not older than the minimum, parseable.</summary>
    private static bool IsSupportedClientVersion(string? client)
    {
        if (!Version.TryParse(client, out var parsed))
        {
            return false;
        }

        var minimum = new Version(1, 0);
        return parsed.Major == minimum.Major && parsed >= minimum;
    }
}
