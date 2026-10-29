using System.Diagnostics;
using WenAudioBus.Platform;

namespace WenBusVerify;

/// <summary>
/// A throw-away copy of the product, started and stopped by the verifier.
/// </summary>
/// <remarks>
/// <para>
/// Four promises can only be judged against a process that is actually running: that a second
/// launch is not treated as the primary one, that closing the panel leaves the process alive, that
/// Exit takes the process down, and that the audio surface really is WEN's own WASAPI path. All
/// four used to be reported as blocked because the alternative was to drive the user's own resident
/// copy, which the work order protects.
/// </para>
/// <para>
/// This starts a separate copy instead, with its own data folder in the scratch area, so the user's
/// session file is not read and not written. It is armed with the test quit channel for the same
/// reason: the only other way to end it from here is to kill it, and a killed process says nothing
/// about whether Exit cleans up.
/// </para>
/// <para>
/// <b>What a user would see.</b> The panel appears for a few seconds, because the product is a tray
/// application and starts the way it always starts. Nothing else changes: no device is switched, no
/// session volume is touched, no registry value is written, and the scratch folder is deleted
/// afterwards.
/// </para>
/// </remarks>
internal sealed class ProductProcess : IDisposable
{
    private const string PrimarySignalName = @"Local\WENAudioBus.Activate";

    private readonly Process _process;
    private readonly string _dataDirectory;
    private bool _disposed;

    private ProductProcess(Process process, string dataDirectory)
    {
        _process = process;
        _dataDirectory = dataDirectory;
    }

    public int Id => _process.Id;

    public Process Process => _process;

    public bool HasExited
    {
        get
        {
            try
            {
                return _process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }
    }

    /// <summary>
    /// True when some copy of the product already owns the single-instance mutex.
    /// </summary>
    /// <remarks>
    /// WEN is a resident tray program, so this is not an error: someone may simply be using it,
    /// which is the product working as intended. It matters because every case here starts its own
    /// copy, and a second copy hands the request to the first and exits immediately - so the copy
    /// the harness is watching is gone before it can be observed. Reporting that as a product
    /// failure would be wrong, and reporting it as a pass would be worse; these cases have to say
    /// they cannot run while another instance is up.
    /// </remarks>
    public static bool SomeoneElseIsResident()
    {
        try
        {
            using var handle = EventWaitHandle.OpenExisting(PrimarySignalName);
            return true;
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Starts a copy and waits until it owns the single-instance mutex, which is the moment it is
    /// resident and every later observation is meaningful.
    /// </summary>
    public static ProductProcess? Launch(VerifyContext ctx, out string? failure)
    {
        failure = null;

        var executable = FindExecutable(ctx);
        if (executable is null)
        {
            failure = "the product executable was not found; build Release before running this case";
            return null;
        }

        var directory = Path.Combine(
            Path.GetTempPath(), "wenbusverify", "instance-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(directory);

        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };

        start.ArgumentList.Add(RemoteQuit.Argument);
        start.Environment["WEN_AUDIO_BUS_DATA"] = directory;

        Process? process = null;
        try
        {
            process = Process.Start(start);
            if (process is null)
            {
                failure = "the process could not be started";
                return null;
            }

            var candidate = new ProductProcess(process, directory);

            if (!candidate.WaitUntilResident(TimeSpan.FromSeconds(40)))
            {
                var tail = candidate.HasExited
                    ? $"the copy exited with code {SafeExitCode(process)}"
                    : "the copy never took the single-instance mutex";
                candidate.Dispose();
                failure = tail;
                return null;
            }

            return candidate;
        }
        catch (Exception ex)
        {
            failure = $"{ex.GetType().Name}: {ex.Message}";
            try
            {
                process?.Kill(entireProcessTree: true);
            }
            catch (Exception)
            {
                // Nothing left to do about a process that would not start.
            }

            return null;
        }
    }

    /// <summary>
    /// Waits for the activation event the primary instance creates. Opening it is read-only: the
    /// verifier must not take the mutex itself, or it would become the resident instance and the
    /// product would start as a second copy.
    /// </summary>
    public bool WaitUntilResident(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (DateTime.UtcNow < deadline)
        {
            if (HasExited)
            {
                return false;
            }

            try
            {
                if (EventWaitHandle.TryOpenExisting(PrimarySignalName, out var handle))
                {
                    handle.Dispose();
                    return true;
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                // Try again on the next turn.
            }

            Thread.Sleep(100);
        }

        return false;
    }

    /// <summary>
    /// Asks the copy to show its panel, which is what a tray click does.
    /// </summary>
    /// <remarks>
    /// The product starts resident and hidden: a tray application with no window until the user
    /// wants one. So there is nothing to close until something asks for the panel, and this is the
    /// same event the product raises on a tray click - not a shortcut around it.
    /// </remarks>
    public bool RequestShow()
    {
        try
        {
            using var handle = EventWaitHandle.OpenExisting(PrimarySignalName);
            return handle.Set();
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            return false;
        }
    }

    /// <summary>Waits until the copy has a visible top-level window, which is its panel.</summary>
    public bool WaitForWindow(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (DateTime.UtcNow < deadline)
        {
            if (HasExited)
            {
                return false;
            }

            if (WindowHandle != IntPtr.Zero)
            {
                return true;
            }

            Thread.Sleep(100);
        }

        return false;
    }

    /// <summary>
    /// The first visible top-level window belonging to the copy, or zero.
    /// </summary>
    /// <remarks>
    /// Not <see cref="Process.MainWindowHandle"/>: the panel is a small tool window shown without
    /// a taskbar button, and the framework's idea of a "main window" excludes it, so that property
    /// reports zero for a product that is plainly on screen.
    /// </remarks>
    public IntPtr WindowHandle
        => HasExited ? IntPtr.Zero : FindVisibleWindow((uint)_process.Id);

    /// <summary>True when that window is still on screen.</summary>
    public bool WindowIsVisible
    {
        get
        {
            var handle = WindowHandle;
            return handle != IntPtr.Zero && IsWindowVisible(handle);
        }
    }

    /// <summary>Closes the visible window the way the user's close button does.</summary>
    public bool ClosePanel()
    {
        var handle = WindowHandle;
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        const uint WmClose = 0x0010;
        return PostMessage(handle, WmClose, IntPtr.Zero, IntPtr.Zero);
    }

    private static IntPtr FindVisibleWindow(uint processId)
    {
        var found = IntPtr.Zero;

        EnumWindows((handle, _) =>
        {
            GetWindowThreadProcessId(handle, out var owner);
            if (owner != processId || !IsWindowVisible(handle))
            {
                return true;
            }

            found = handle;
            return false;
        }, IntPtr.Zero);

        return found;
    }

    /// <summary>
    /// How many top-level windows the copy owns, visible or not, and how many of those are visible.
    /// Only used to say something useful when a panel that should exist does not.
    /// </summary>
    public string TopLevelWindowCount()
    {
        var total = 0;
        var visible = 0;
        var id = (uint)_process.Id;

        EnumWindows((handle, _) =>
        {
            GetWindowThreadProcessId(handle, out var owner);
            if (owner == id)
            {
                total++;
                if (IsWindowVisible(handle))
                {
                    visible++;
                }
            }

            return true;
        }, IntPtr.Zero);

        return $"{total} top-level window(s), {visible} visible";
    }

    private delegate bool EnumWindowsProc(IntPtr handle, IntPtr parameter);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    /// <summary>Asks the copy to leave through its own exit path.</summary>
    public bool RequestQuit() => RemoteQuit.Request();

    public bool WaitForExit(TimeSpan timeout)
    {
        try
        {
            return _process.WaitForExit((int)timeout.TotalMilliseconds);
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    /// <summary>True when the process window is gone from the desktop as well as from the list.</summary>
    public static bool NoProcessIsLeft(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return process.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            if (!HasExited)
            {
                // The quit channel first: a clean exit is what the case was watching for, and a
                // straight kill here would hide a hang behind a passing test.
                RemoteQuit.Request();
                if (!WaitForExit(TimeSpan.FromSeconds(6)))
                {
                    _process.Kill(entireProcessTree: true);
                    _process.WaitForExit(3000);
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already gone.
        }

        _process.Dispose();

        try
        {
            Directory.Delete(_dataDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A scratch folder left behind is not a verdict.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }
    }

    /// <summary>
    /// Finds the built product, preferring the configuration this verifier was built in.
    /// </summary>
    private static string? FindExecutable(VerifyContext ctx)
    {
        var project = ctx.ProductProjectDirectory;

        var candidates = new List<string>();

        foreach (var configuration in new[] { "Release", "Debug" })
        {
            candidates.Add(Path.Combine(project, "bin", configuration, "net10.0-windows", "WENAudioBus.exe"));
            candidates.Add(Path.Combine(
                project, "bin", configuration, "net10.0-windows", "win-x64", "WENAudioBus.exe"));
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    private static string SafeExitCode(Process process)
    {
        try
        {
            return process.ExitCode.ToString();
        }
        catch (InvalidOperationException)
        {
            return "?";
        }
    }
}
