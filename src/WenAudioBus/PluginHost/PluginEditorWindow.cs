using System.Runtime.InteropServices;

namespace WenAudioBus.PluginHost;

/// <summary>
/// A real Win32 window that a plugin can be attached to.
/// </summary>
/// <remarks>
/// <para>
/// A VST3 <c>IPlugView</c> attaches to an <c>HWND</c>, not to a WPF element. There is no
/// supported way to hand a plugin a WPF visual, so the editor has to live in its own window that
/// WPF positions — which is also what every other Windows host does.
/// </para>
/// <para>
/// The class is registered once per process and the window is created hidden: a plugin's editor
/// is allowed to be expensive, and creating it as a side effect of loading would make the load
/// path pay for something the user may never open.
/// </para>
/// </remarks>
internal sealed class PluginEditorWindow : IDisposable
{
    private const string WindowClassName = "WenAudioBusPluginEditorHost";

    private static readonly object ClassGate = new();
    private static bool _classRegistered;

    private IntPtr _handle;
    private bool _disposed;

    /// <summary>The window handle a plugin's view attaches to.</summary>
    public IntPtr Handle => _handle;

    /// <summary>Whether the window exists.</summary>
    public bool IsCreated => _handle != IntPtr.Zero;

    /// <summary>Creates the host window. Returns false when Win32 refuses.</summary>
    public bool TryCreate(int width, int height)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_handle != IntPtr.Zero)
        {
            return true;
        }

        EnsureClassRegistered();

        const uint WsOverlappedWindow = 0x00CF0000;
        const int CwUseDefault = unchecked((int)0x80000000);

        _handle = CreateWindowEx(
            0,
            WindowClassName,
            "Plugin Editor",
            WsOverlappedWindow,
            CwUseDefault,
            CwUseDefault,
            Math.Max(1, width),
            Math.Max(1, height),
            IntPtr.Zero,
            IntPtr.Zero,
            GetModuleHandle(null),
            IntPtr.Zero);

        return _handle != IntPtr.Zero;
    }

    /// <summary>Resizes the window to the plugin's declared editor size.</summary>
    public void Resize(int width, int height)
    {
        if (_handle == IntPtr.Zero || width <= 0 || height <= 0)
        {
            return;
        }

        const uint SwpNoZOrder = 0x0004;
        const uint SwpNoActivate = 0x0010;

        SetWindowPos(_handle, IntPtr.Zero, 0, 0, width, height, SwpNoZOrder | SwpNoActivate);
    }

    /// <summary>Shows or hides the window.</summary>
    public void SetVisible(bool visible)
    {
        if (_handle == IntPtr.Zero)
        {
            return;
        }

        const int SwHide = 0;
        const int SwShowNormal = 1;

        ShowWindow(_handle, visible ? SwShowNormal : SwHide);
    }

    private static void EnsureClassRegistered()
    {
        lock (ClassGate)
        {
            if (_classRegistered)
            {
                return;
            }

            var windowClass = new WindowClass
            {
                Style = 0,
                WindowProc = _windowProcPointer,
                Instance = GetModuleHandle(null),
                ClassName = WindowClassName,
            };

            RegisterClass(ref windowClass);
            _classRegistered = true;
        }
    }

    // The window procedure must not be collected while Win32 holds its address, so the delegate
    // is stored in a static field and its function pointer is computed once.
    private static readonly WindowProcFn WindowProcDelegate = DefaultWindowProc;

    private static readonly IntPtr _windowProcPointer =
        Marshal.GetFunctionPointerForDelegate(WindowProcDelegate);

    private static IntPtr DefaultWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        const uint WmClose = 0x0010;
        const uint WmDestroy = 0x0002;

        if (message == WmClose)
        {
            // Closing the editor hides it. The plugin view is removed by its owner, which is the
            // only party that knows whether the editor should survive a hide.
            ShowWindow(hwnd, 0);
            return IntPtr.Zero;
        }

        if (message == WmDestroy)
        {
            return IntPtr.Zero;
        }

        return DefWindowProc(hwnd, message, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_handle != IntPtr.Zero)
        {
            DestroyWindow(_handle);
            _handle = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style;
        public IntPtr WindowProc;
        public int ClassExtra;
        public int WindowExtra;
        public IntPtr Instance;
        public IntPtr Icon;
        public IntPtr Cursor;
        public IntPtr Background;
        public string? MenuName;
        public string ClassName;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WindowProcFn(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "RegisterClassW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClass(ref WindowClass windowClass);

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        uint extendedStyle, string className, string windowName, uint style,
        int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);
}
