using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace WenAudioBus.Integration;

/// <summary>
/// Outcome of one JSON-RPC call. A failure is data, not an exception, so a
/// caller cannot accidentally treat a failed call as a successful one.
/// </summary>
internal readonly record struct PlatformReply(JsonNode? Result, int Code, string? Message)
{
    /// <summary>
    /// True only when the host answered without an <c>error</c> member. A
    /// successful call may legitimately carry a null result.
    /// </summary>
    public bool IsSuccess => Message is null;

    public static PlatformReply Success(JsonNode? result) => new(result, 0, null);

    public static PlatformReply Failure(int code, string message) => new(null, code, message);

    public override string ToString() => IsSuccess ? "ok" : $"error {Code}: {Message}";
}

/// <summary>
/// One connection to a WEN Audio Platform host over the frozen Named Pipe /
/// JSON-RPC 2.0 transport: one UTF-8 JSON object per line, terminated by '\n',
/// capped at <see cref="PlatformWire.MaxFrameBytes"/>.
/// </summary>
/// <remarks>
/// <para>
/// This is a client for the contract, not a new protocol. The framing, the
/// envelope shape and the id-matching rule all come from the Platform source
/// (Framing.cs, PipeTransport.cs) and are re-checked against it by the harness.
/// </para>
/// <para>
/// Every failure path returns a <see cref="PlatformReply"/> instead of throwing
/// into the caller: the Bus has to keep controlling audio whether or not a
/// Platform host is listening (Product Constitution §9.3).
/// </para>
/// </remarks>
internal sealed class PlatformConnection : IDisposable
{
    private readonly NamedPipeClientStream _stream;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly Dictionary<long, TaskCompletionSource<PlatformReply>> _pending = [];
    private readonly object _pendingGate = new();

    private Task? _readLoop;
    private long _nextId;
    private int _framesRead;
    private int _framesWritten;
    private volatile bool _closed;

    public PlatformConnection(string pipeName)
    {
        PipeName = pipeName;
        _stream = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
    }

    public string PipeName { get; }

    public bool IsConnected => !_closed && SafeIsConnected();

    /// <summary>Frames actually read off the pipe. Evidence, not decoration.</summary>
    public int FramesRead => Volatile.Read(ref _framesRead);

    /// <summary>Frames actually written to the pipe.</summary>
    public int FramesWritten => Volatile.Read(ref _framesWritten);

    /// <summary>
    /// Raised once when the pipe drops for a reason we did not ask for — the
    /// host exited, crashed or went idle. Never raised by <see cref="Close"/>.
    /// </summary>
    public event Action<string>? Lost;

    /// <summary>Connects, then starts the read loop. Returns null on success, else a reason.</summary>
    public async Task<string?> OpenAsync(int timeoutMs, CancellationToken ct)
    {
        try
        {
            await _stream.ConnectAsync(timeoutMs, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Close();
            return $"no Platform host answered on pipe '{PipeName}' within {timeoutMs} ms";
        }
        catch (OperationCanceledException)
        {
            Close();
            return "connect was cancelled";
        }
        catch (Exception ex)
        {
            Close();
            return $"pipe connect failed: {ex.GetType().Name}: {ex.Message}";
        }

        _readLoop = Task.Run(ReadLoopAsync, CancellationToken.None);
        return null;
    }

    /// <summary>
    /// Sends one request and waits for the matching response. Never throws: a
    /// timeout, a send failure and a host-side error all come back as a failed
    /// <see cref="PlatformReply"/> with the platform's own code where there is one.
    /// </summary>
    public async Task<PlatformReply> CallAsync(string method, JsonObject? parameters, int timeoutMs, CancellationToken ct)
    {
        if (_closed)
        {
            return PlatformReply.Failure(PlatformWire.ErrorCodes.InternalError, "connection is closed");
        }

        var id = Interlocked.Increment(ref _nextId);
        var waiter = new TaskCompletionSource<PlatformReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pendingGate)
        {
            _pending[id] = waiter;
        }

        var envelope = new PlatformRpcEnvelope
        {
            Id = JsonValue.Create(id),
            Method = method,
            Params = parameters,
        };

        try
        {
            await SendAsync(JsonSerializer.Serialize(envelope, PlatformJson.Wire), ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Forget(id);
            return PlatformReply.Failure(
                PlatformWire.ErrorCodes.InternalError, $"'{method}' could not be sent: {ex.GetType().Name}: {ex.Message}");
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            return await waiter.Task.WaitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Forget(id);
            return PlatformReply.Failure(
                PlatformWire.ErrorCodes.InternalError, $"'{method}' did not answer within {timeoutMs} ms");
        }
        catch (OperationCanceledException)
        {
            Forget(id);
            return PlatformReply.Failure(PlatformWire.ErrorCodes.InternalError, $"'{method}' was cancelled");
        }
        catch (Exception ex)
        {
            Forget(id);
            return PlatformReply.Failure(
                PlatformWire.ErrorCodes.InternalError, $"'{method}' failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Closes the pipe deliberately. Does not raise <see cref="Lost"/>.</summary>
    public void Close()
    {
        _closed = true;
        try
        {
            _stream.Dispose();
        }
        catch
        {
            // Disposing an already-broken pipe is not an error worth reporting.
        }

        FailPending("platform connection closed");
    }

    public void Dispose()
    {
        Close();

        try
        {
            _writeLock.Dispose();
        }
        catch
        {
            // A send still in flight may hold the semaphore; leaking it is harmless.
        }
    }

    // ------------------------------------------------------------------

    private void Forget(long id)
    {
        lock (_pendingGate)
        {
            _pending.Remove(id);
        }
    }

    private void FailPending(string message)
    {
        List<TaskCompletionSource<PlatformReply>> waiters;
        lock (_pendingGate)
        {
            waiters = [.. _pending.Values];
            _pending.Clear();
        }

        foreach (var waiter in waiters)
        {
            waiter.TrySetResult(PlatformReply.Failure(PlatformWire.ErrorCodes.InternalError, message));
        }
    }

    private async Task SendAsync(string json, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        if (bytes.Length + 1 > PlatformWire.MaxFrameBytes)
        {
            throw new InvalidDataException($"frame exceeds {PlatformWire.MaxFrameBytes} bytes");
        }

        var frame = new byte[bytes.Length + 1];
        bytes.CopyTo(frame, 0);
        frame[^1] = (byte)'\n';

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(frame, ct).ConfigureAwait(false);
            await _stream.FlushAsync(ct).ConfigureAwait(false);
            Interlocked.Increment(ref _framesWritten);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        var buffer = new MemoryStream();
        var chunk = new byte[8192];
        string? reason = null;

        try
        {
            while (true)
            {
                var read = await _stream.ReadAsync(chunk).ConfigureAwait(false);
                if (read == 0)
                {
                    reason = "the Platform host closed the pipe";
                    break;
                }

                ReadOnlySpan<byte> remaining = chunk.AsSpan(0, read);
                while (!remaining.IsEmpty)
                {
                    int newline = remaining.IndexOf((byte)'\n');
                    if (newline < 0)
                    {
                        if (buffer.Length + remaining.Length > PlatformWire.MaxFrameBytes)
                        {
                            reason = $"frame exceeded {PlatformWire.MaxFrameBytes} bytes";
                            break;
                        }

                        buffer.Write(remaining);
                        break;
                    }

                    ReadOnlySpan<byte> segment = remaining[..newline];
                    remaining = remaining[(newline + 1)..];

                    if (buffer.Length + segment.Length > PlatformWire.MaxFrameBytes)
                    {
                        reason = $"frame exceeded {PlatformWire.MaxFrameBytes} bytes";
                        break;
                    }

                    if (buffer.Length == 0 && segment.IsEmpty)
                    {
                        continue;
                    }

                    string line;
                    if (buffer.Length == 0)
                    {
                        line = Encoding.UTF8.GetString(segment);
                    }
                    else
                    {
                        buffer.Write(segment);
                        line = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
                        buffer.SetLength(0);
                    }

                    Interlocked.Increment(ref _framesRead);
                    HandleFrame(line);
                }

                if (reason is not null)
                {
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            reason = $"{ex.GetType().Name}: {ex.Message}";
        }
        finally
        {
            buffer.Dispose();
            var deliberate = _closed;
            FailPending("platform connection closed");

            if (!deliberate)
            {
                Lost?.Invoke(reason ?? "the Platform host went away");
            }
        }
    }

    private void HandleFrame(string line)
    {
        PlatformRpcEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<PlatformRpcEnvelope>(line, PlatformJson.Wire);
        }
        catch (JsonException)
        {
            // A frame we cannot parse is dropped; the contract resynchronises on
            // the next newline, so there is nothing else to do with it.
            return;
        }

        if (envelope?.Id is null)
        {
            // Notification. This adapter subscribes to no events, so there is
            // nothing to route it to.
            return;
        }

        long id;
        try
        {
            id = envelope.Id.GetValue<long>();
        }
        catch (Exception)
        {
            return;
        }

        TaskCompletionSource<PlatformReply>? waiter;
        lock (_pendingGate)
        {
            if (!_pending.Remove(id, out waiter))
            {
                return;
            }
        }

        if (envelope.Error is { } error)
        {
            waiter.TrySetResult(PlatformReply.Failure(error.Code, error.Message ?? "platform error"));
        }
        else
        {
            waiter.TrySetResult(PlatformReply.Success(envelope.Result));
        }
    }

    private bool SafeIsConnected()
    {
        try
        {
            return _stream.IsConnected;
        }
        catch
        {
            return false;
        }
    }
}
