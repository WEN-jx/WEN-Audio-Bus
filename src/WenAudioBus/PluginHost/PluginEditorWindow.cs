using System.IO;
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

    // WM_SIZE is delivered to the static window procedure, so the instance that owns a handle has
    // to be findable from it. The map is small (one entry per open editor) and guarded.
    private static readonly Dictionary<IntPtr, PluginEditorWindow> Windows = new();

    private IntPtr _handle;
    private IntPtr _parent;
    private bool _disposed;
    private int _clientWidth;
    private int _clientHeight;

    /// <summary>
    /// Called with the new client size whenever the user resizes the window.
    /// </summary>
    /// <remarks>
    /// The plugin is the only party that can redraw itself at a new size, so the window does not
    /// guess: it reports the size and the editor host calls <c>IPlugView::onSize</c>.
    /// </remarks>
    public Action<int, int>? ClientSizeChanged { get; set; }

    /// <summary>The window handle a plugin's view attaches to.</summary>
    public IntPtr Handle => _handle;

    /// <summary>Whether the window exists.</summary>
    public bool IsCreated => _handle != IntPtr.Zero;

    /// <summary>
    /// Creates the host window with a client area of exactly <paramref name="width"/> by
    /// <paramref name="height"/>.
    /// </summary>
    /// <param name="width">Client width in pixels.</param>
    /// <param name="height">Client height in pixels.</param>
    /// <param name="parent">
    /// The window to become a child of, or zero for a top-level window. A parent from the product's
    /// own process turns the editor into an embedded pane: the plugin keeps drawing into this
    /// process, but its window is a child of the product's surface, so it scrolls, clips and dies
    /// with the UI that owns it instead of floating over the desktop.
    /// </param>
    /// <remarks>
    /// The size a VST3 view reports through <c>getSize</c> is its <b>canvas</b>, and the canvas is
    /// the client area, not the window. Sizing the window itself to the canvas is what hides the
    /// right and bottom edge of every editor behind the frame - the plugin draws a full picture
    /// into a window that is smaller than the picture.
    /// </remarks>
    public bool TryCreate(int width, int height, IntPtr parent = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_handle != IntPtr.Zero)
        {
            return true;
        }

        EnsureClassRegistered();

        const uint WsOverlappedWindow = 0x00CF0000;
        const uint WsChild = 0x40000000;
        const uint WsVisible = 0x10000000;
        const uint WsClipChildren = 0x02000000;
        const uint WsClipSiblings = 0x04000000;
        const int CwUseDefault = unchecked((int)0x80000000);

        _parent = parent;
        _clientWidth = Math.Max(1, width);
        _clientHeight = Math.Max(1, height);

        bool embedded = parent != IntPtr.Zero;
        uint style = embedded
            ? WsChild | WsVisible | WsClipChildren | WsClipSiblings
            : WsOverlappedWindow;

        // A child window has no frame, so its outer size is its client size.
        var (outerWidth, outerHeight) = embedded
            ? (_clientWidth, _clientHeight)
            : OuterSize(style, _clientWidth, _clientHeight);

        _handle = CreateWindowEx(
            0,
            WindowClassName,
            "Plugin Editor",
            style,
            CwUseDefault,
            CwUseDefault,
            outerWidth,
            outerHeight,
            embedded ? parent : IntPtr.Zero,
            IntPtr.Zero,
            GetModuleHandle(null),
            IntPtr.Zero);

        if (_handle == IntPtr.Zero)
        {
            return false;
        }

        lock (Windows)
        {
            Windows[_handle] = this;
        }

        if (!embedded)
        {
            CenterOnWorkArea(outerWidth, outerHeight);
        }

        return true;
    }

    /// <summary>Resizes the window so its client area is exactly the plugin's canvas.</summary>
    public void ResizeClient(int width, int height)
    {
        if (_handle == IntPtr.Zero || width <= 0 || height <= 0)
        {
            return;
        }

        _clientWidth = width;
        _clientHeight = height;

        var (outerWidth, outerHeight) = OuterSize((uint)Style, width, height);

        const uint SwpNoZOrder = 0x0004;
        const uint SwpNoActivate = 0x0010;

        SetWindowPos(_handle, IntPtr.Zero, 0, 0, outerWidth, outerHeight, SwpNoZOrder | SwpNoActivate);
    }

    /// <summary>Makes the window resizable by the user, or fixed to the plugin's canvas.</summary>
    public void SetResizable(bool resizable)
    {
        // An embedded pane has no frame to drag; its size is the product's layout's business.
        if (_handle == IntPtr.Zero || _parent != IntPtr.Zero)
        {
            return;
        }

        const int GwlStyle = -16;
        const int WsThickFrame = 0x00040000;
        const int WsMaximizeBox = 0x00020000;

        int style = GetWindowLong(_handle, GwlStyle);
        int wanted = resizable
            ? style | WsThickFrame | WsMaximizeBox
            : style & ~(WsThickFrame | WsMaximizeBox);

        if (wanted == style)
        {
            return;
        }

        SetWindowLong(_handle, GwlStyle, wanted);
        ResizeClient(_clientWidth, _clientHeight);

        // A style change only takes effect for the frame after the window has been shown again.
        const uint SwpNoMove = 0x0002;
        const uint SwpNoSize = 0x0001;
        const uint SwpNoZOrder = 0x0004;
        const uint SwpFrameChanged = 0x0020;
        const uint SwpNoActivate = 0x0010;

        SetWindowPos(
            _handle, IntPtr.Zero, 0, 0, 0, 0,
            SwpNoMove | SwpNoSize | SwpNoZOrder | SwpFrameChanged | SwpNoActivate);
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

    private int Style => GetWindowLong(_handle, -16);

    private static (int Width, int Height) OuterSize(uint style, int clientWidth, int clientHeight)
    {
        var rect = new Rect { Left = 0, Top = 0, Right = clientWidth, Bottom = clientHeight };
        if (!AdjustWindowRectEx(ref rect, style, false, 0))
        {
            return (clientWidth, clientHeight);
        }

        return (rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    private void CenterOnWorkArea(int width, int height)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        IntPtr monitor = MonitorFromWindow(_handle, 2);
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
        {
            return;
        }

        int x = info.Work.Left + Math.Max(0, (info.Work.Right - info.Work.Left - width) / 2);
        int y = info.Work.Top + Math.Max(0, (info.Work.Bottom - info.Work.Top - height) / 2);

        const uint SwpNoZOrder = 0x0004;
        const uint SwpNoActivate = 0x0010;

        SetWindowPos(_handle, IntPtr.Zero, x, y, width, height, SwpNoZOrder | SwpNoActivate);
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
        try
        {
            return HandleMessage(hwnd, message, wParam, lParam);
        }
        catch (Exception ex)
        {
            // A managed exception that escapes a window procedure terminates the process with
            // 0xC000041D, and the parent only sees "the bridge is not running". The editor's own
            // failure is worth a log line, not the whole plugin host.
            NoteWindowFailure(ex);

            try
            {
                return DefWindowProc(hwnd, message, wParam, lParam);
            }
            catch (Exception)
            {
                return IntPtr.Zero;
            }
        }
    }

    private static void NoteWindowFailure(Exception ex)
    {
        try
        {
            var path = Path.Combine(Path.GetTempPath(), "wen-editor-window.log");
            File.AppendAllText(
                path,
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {ex.GetType().Name}: {ex.Message}{Environment.NewLine}");
        }
        catch (Exception)
        {
            // Logging is best effort; it must never be the reason a window fails.
        }
    }

    private static IntPtr HandleMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        const uint WmClose = 0x0010;
        const uint WmDestroy = 0x0002;
        const uint WmSize = 0x0005;

        if (message == WmSize)
        {
            // Let the frame do its own layout first, then tell the plugin how much room it has.
            IntPtr sized = DefWindowProc(hwnd, message, wParam, lParam);

            PluginEditorWindow? window;
            lock (Windows)
            {
                Windows.TryGetValue(hwnd, out window);
            }

            long packed = lParam.ToInt64();
            int width = (int)(packed & 0xFFFF);
            int height = (int)((packed >> 16) & 0xFFFF);

            if (window is not null && width > 0 && height > 0)
            {
                window.OnClientSized(width, height);
            }

            return sized;
        }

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

    private void OnClientSized(int width, int height)
    {
        _clientWidth = width;
        _clientHeight = height;
        ClientSizeChanged?.Invoke(width, height);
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
            lock (Windows)
            {
                Windows.Remove(_handle);
            }

            DestroyWindow(_handle);
            _handle = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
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

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AdjustWindowRectEx(ref Rect rect, uint style, bool menu, uint extendedStyle);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);
}
