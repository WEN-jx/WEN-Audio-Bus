using System.Diagnostics;
using System.IO;

namespace WenAudioBus.Core.Plugins.Bridge;

/// <summary>
/// Owns one bridge child process and the kernel objects that connect to it.
/// </summary>
/// <remarks>
/// <para>
/// <b>What "isolation" means here, concretely.</b> The child is a separate process of the same
/// executable, so it has its own address space, its own handle table and its own crash domain. A
/// plugin that corrupts memory or calls <c>abort</c> inside the child takes down the child; the
/// product sees an unanswered exchange, records a fault and keeps running. That is the whole
/// point of the exercise, and it is why the audio wait is bounded rather than infinite.
/// </para>
/// <para>
/// <b>Why the child is not killed on the audio thread.</b> Fault handling on the audio thread
/// records the fault and returns; ending the child process is left to the control plane. Killing a
/// process is a kernel call with unbounded latency and has no business running between two blocks.
/// </para>
/// </remarks>
internal sealed class PluginHostBridgeProcess : IDisposable
{
    private readonly string _objectName;
    private Process? _child;
    private bool _disposed;

    private PluginHostBridgeProcess(
        string objectName,
        Process child,
        PluginBridgeMemory memory,
        PluginBridgeEvents events,
        int childProcessId)
    {
        _objectName = objectName;
        _child = child;
        Memory = memory;
        Events = events;
        ChildProcessId = childProcessId;
    }

    /// <summary>The shared regions.</summary>
    public PluginBridgeMemory Memory { get; }

    /// <summary>The pacing events.</summary>
    public PluginBridgeEvents Events { get; }

    /// <summary>The child's process id, for diagnostics.</summary>
    public int ChildProcessId { get; }

    /// <summary>The kernel object name this bridge was created under.</summary>
    public string ObjectName => _objectName;

    /// <summary>Whether the child is still running.</summary>
    /// <remarks>
    /// Cheap enough for the audio thread: it is a handle wait with a zero timeout, not a query.
    /// </remarks>
    public bool IsAlive
    {
        get
        {
            var child = _child;
            if (child is null)
            {
                return false;
            }

            try
            {
                return !child.HasExited;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Starts a child and completes the handshake, or throws with the reason it could not.
    /// </summary>
    /// <param name="executablePath">The product executable; the child is a second instance of it.</param>
    public static PluginHostBridgeProcess Start(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);

        if (!File.Exists(executablePath))
        {
            throw new PluginBridgeException($"bridge executable not found: {executablePath}");
        }

        var objectName = PluginBridgeProtocol.ObjectNamePrefix + "." + Guid.NewGuid().ToString("N");

        // The regions are created by the parent, before the child exists. Doing it the other way
        // round would mean the parent has to wait for the child to be ready before it can even
        // create the objects it will use to notice the child is not ready.
        var memory = PluginBridgeMemory.Create(objectName);
        PluginBridgeEvents? events = null;
        Process? child = null;

        try
        {
            events = PluginBridgeEvents.Open(objectName);

            var start = new ProcessStartInfo(executablePath, $"{PluginBridgeProtocol.RoleArgument} {objectName}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(executablePath) ?? string.Empty,
            };

            child = Process.Start(start)
                ?? throw new PluginBridgeException("the bridge process could not be started");

            // The child signals the ack event once, when it has finished reading its command line
            // and is ready for work. A child that dies during startup never signals, so this wait
            // is also the startup failure detector.
            if (!events.WaitForAck(PluginBridgeProtocol.StartupTimeoutMs))
            {
                var exited = SafeHasExited(child);
                throw new PluginBridgeException(
                    exited
                        ? $"the bridge process ended during startup (exit code {SafeExitCode(child)})"
                        : $"the bridge process did not report ready within "
                          + $"{PluginBridgeProtocol.StartupTimeoutMs} ms");
            }

            int version = memory.Read(PluginBridgeField.Version);
            if (version != PluginBridgeProtocol.Version)
            {
                throw new PluginBridgeException(
                    $"bridge wire version {version} does not match the expected "
                    + $"{PluginBridgeProtocol.Version}");
            }

            int reportedPid = memory.Read(PluginBridgeField.ChildProcessId);

            return new PluginHostBridgeProcess(objectName, child, memory, events, reportedPid);
        }
        catch
        {
            // A failed start must leave nothing behind: no child, no kernel object names in use.
            if (child is not null)
            {
                try
                {
                    if (!SafeHasExited(child))
                    {
                        child.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    // Best effort. The process will be reaped by the OS when it exits.
                }

                child.Dispose();
            }

            events?.Dispose();
            memory.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Ends the child if it is still running.
    /// </summary>
    /// <remarks>
    /// Control plane only. Called from disposal and from explicit recovery, never from the audio
    /// path.
    /// </remarks>
    public void Kill()
    {
        var child = _child;
        if (child is null)
        {
            return;
        }

        try
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                child.WaitForExit(2000);
            }
        }
        catch (Exception)
        {
            // The child may have exited between the check and the kill. Either way it is gone,
            // which is what was wanted.
        }
    }

    /// <summary>Records the child's exit code, or -1 when it cannot be read.</summary>
    public int ExitCode() => _child is null ? -1 : SafeExitCode(_child);

    private static bool SafeHasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (Exception)
        {
            return true;
        }
    }

    private static int SafeExitCode(Process process)
    {
        try
        {
            return process.ExitCode;
        }
        catch (Exception)
        {
            return -1;
        }
    }

    /// <summary>Ends the child and releases the kernel objects.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        Kill();

        _child?.Dispose();
        _child = null;

        // The child has been ended, so nothing else can be reading these. Disposing them releases
        // the names, which is what lets the next bridge use a clean namespace.
        Events.Dispose();
        Memory.Dispose();
    }
}
