using System.Diagnostics;
using System.IO;

namespace WenAudioBus.Platform;

/// <summary>
/// A quit channel that exists only when the process is started with a named argument.
/// </summary>
/// <remarks>
/// <para>
/// The product is a tray application with <see cref="System.Windows.ShutdownMode.OnExplicitShutdown"/>:
/// the only way out is the tray menu's own item. That is right for a user — closing the panel is
/// not quitting — but it means the promise "Exit removes the process and its icon" cannot be
/// observed from outside at all, so the only automated thing left would be killing the process,
/// which proves nothing about a clean exit.
/// </para>
/// <para>
/// This is that exit, reachable only when <c>--allow-remote-quit</c> is on the command line. It is
/// not on by default and nothing in the product turns it on: a copy started the way a user starts
/// it has no way to be told to quit, so nothing gains a remote kill switch. The verifier starts its
/// own throwaway copy with the argument, asks it to leave, and watches what it leaves behind.
/// </para>
/// </remarks>
internal static class RemoteQuit
{
    /// <summary>The argument that arms the channel. Nothing else does.</summary>
    public const string Argument = "--allow-remote-quit";

    private const string EventName = @"Local\WENAudioBus.TestQuit";

    /// <summary>True when the command line asked for the channel.</summary>
    public static bool Requested(string[] args)
        => args.Any(a => string.Equals(a, Argument, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Starts listening, and returns the listener to dispose on exit. <paramref name="quit"/> is
    /// invoked on a background thread, so the caller is responsible for marshalling.
    /// </summary>
    public static IDisposable? Arm(Action quit)
    {
        try
        {
            var handle = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);

            // A thread-pool wait rather than a thread of its own: the product's thread inventory is
            // part of its low-power design and is checked, and a dedicated thread parked on an
            // event that only ever fires in a test run would be a thread the product does not need.
            var registration = ThreadPool.RegisterWaitForSingleObject(
                handle,
                (_, timedOut) =>
                {
                    if (!timedOut)
                    {
                        quit();
                    }
                },
                state: null,
                millisecondsTimeOutInterval: Timeout.Infinite,
                executeOnlyOnce: true);

            return new Armed(handle, registration);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            Debug.WriteLine($"the test quit channel could not be armed: {ex.Message}");
            return null;
        }
    }

    /// <summary>Holds the handle and its wait registration so both can be released cleanly.</summary>
    private sealed class Armed : IDisposable
    {
        private readonly EventWaitHandle _handle;
        private RegisteredWaitHandle? _registration;

        public Armed(EventWaitHandle handle, RegisteredWaitHandle registration)
        {
            _handle = handle;
            _registration = registration;
        }

        public void Dispose()
        {
            _registration?.Unregister(waitObject: null);
            _registration = null;
            _handle.Dispose();
        }
    }

    /// <summary>Asks an armed instance to quit. Used by the verifier; false when none is listening.</summary>
    public static bool Request()
    {
        try
        {
            using var handle = EventWaitHandle.OpenExisting(EventName);
            return handle.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            return false;
        }
    }
}
