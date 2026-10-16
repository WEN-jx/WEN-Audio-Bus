namespace WenAudioBus.Core.Plugins.Bridge;

/// <summary>
/// The four kernel events that pace the bridge.
/// </summary>
/// <remarks>
/// <para>
/// Two channels, each with a "work is ready" event and a "work is done" event: one channel for
/// commands, one for audio blocks. Keeping them separate is what stops a long control command
/// from being mistaken for a slow audio block.
/// </para>
/// <para>
/// All four are auto-reset. A manual-reset event would stay signalled after the child had consumed
/// it, and the next wait would return immediately on a block that had already been processed — a
/// silent double-processing rather than a visible error.
/// </para>
/// </remarks>
internal sealed class PluginBridgeEvents : IDisposable
{
    private readonly EventWaitHandle _command;
    private readonly EventWaitHandle _ack;
    private readonly EventWaitHandle _audioIn;
    private readonly EventWaitHandle _audioOut;

    /// <summary>The set the child's service loop waits on: index 0 is a command, index 1 is audio.</summary>
    private readonly WaitHandle[] _serviceWait;

    private bool _disposed;

    private PluginBridgeEvents(
        EventWaitHandle command,
        EventWaitHandle ack,
        EventWaitHandle audioIn,
        EventWaitHandle audioOut)
    {
        _command = command;
        _ack = ack;
        _audioIn = audioIn;
        _audioOut = audioOut;
        _serviceWait = [_command, _audioIn];
    }

    /// <summary>Index in <see cref="WaitForService"/> that means "a command arrived".</summary>
    public const int CommandIndex = 0;

    /// <summary>Index in <see cref="WaitForService"/> that means "an audio block arrived".</summary>
    public const int AudioIndex = 1;

    /// <summary>
    /// Creates or opens the four events.
    /// </summary>
    /// <remarks>
    /// Both sides use the same call. Whichever gets there first creates the objects; the other
    /// opens them. There is no separate "creator" path to get wrong, and no window in which one
    /// side believes it created something the other cannot see.
    /// </remarks>
    public static PluginBridgeEvents Open(string objectName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(objectName);

        EventWaitHandle? command = null;
        EventWaitHandle? ack = null;
        EventWaitHandle? audioIn = null;
        EventWaitHandle? audioOut = null;

        try
        {
            command = new EventWaitHandle(false, EventResetMode.AutoReset, objectName + ".cmd");
            ack = new EventWaitHandle(false, EventResetMode.AutoReset, objectName + ".ack");
            audioIn = new EventWaitHandle(false, EventResetMode.AutoReset, objectName + ".ain");
            audioOut = new EventWaitHandle(false, EventResetMode.AutoReset, objectName + ".aout");
            return new PluginBridgeEvents(command, ack, audioIn, audioOut);
        }
        catch
        {
            command?.Dispose();
            ack?.Dispose();
            audioIn?.Dispose();
            audioOut?.Dispose();
            throw;
        }
    }

    // ---- Parent side ----

    /// <summary>Tells the child a command is waiting in shared memory.</summary>
    public void SignalCommand() => _command.Set();

    /// <summary>Waits for the child to finish the command it was given.</summary>
    public bool WaitForAck(int timeoutMs) => _ack.WaitOne(timeoutMs);

    /// <summary>Tells the child a block is waiting in the inbound audio region.</summary>
    public void SignalAudioIn() => _audioIn.Set();

    /// <summary>Waits for the child to finish the block it was given.</summary>
    public bool WaitForAudioOut(int timeoutMs) => _audioOut.WaitOne(timeoutMs);

    // ---- Child side ----

    /// <summary>
    /// Blocks until either a command or an audio block arrives, or the timeout expires.
    /// </summary>
    /// <returns>
    /// <see cref="CommandIndex"/>, <see cref="AudioIndex"/>, or <see cref="WaitHandle.WaitTimeout"/>.
    /// </returns>
    /// <remarks>
    /// One thread serves both channels, so the child needs exactly one thread rather than one per
    /// channel. The wait array is built once in the constructor: rebuilding it per turn would
    /// allocate on every pass through the loop.
    /// </remarks>
    public int WaitForService(int timeoutMs) => WaitHandle.WaitAny(_serviceWait, timeoutMs);

    /// <summary>Reports that the command has been answered.</summary>
    public void SignalAck() => _ack.Set();

    /// <summary>Reports that the block has been processed.</summary>
    public void SignalAudioOut() => _audioOut.Set();

    /// <summary>Releases the four handles.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _audioOut.Dispose();
        _audioIn.Dispose();
        _ack.Dispose();
        _command.Dispose();
    }
}
