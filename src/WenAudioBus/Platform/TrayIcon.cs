using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace WenAudioBus.Platform;

/// <summary>
/// The notification-area (tray) icon, implemented directly on
/// <c>Shell_NotifyIcon</c> so that no second UI framework is pulled into the
/// product for a single icon.
/// </summary>
/// <remarks>
/// <para>
/// The shell posts its callbacks to a window handle. WEN owns a small hidden
/// top-level window (never shown) purely to receive them; it carries no UI.
/// </para>
/// <para>
/// The icon is loaded from the shipped <c>Assets\wen.ico</c> at the size the
/// shell asks for, so it stays crisp at every display scale, and the icon is
/// re-registered if Explorer restarts (the shell broadcasts "TaskbarCreated").
/// </para>
/// </remarks>
internal sealed class TrayIcon : IDisposable
{
    private const int WmApp = 0x8000;
    private const int CallbackMessage = WmApp + 1;

    private const int WmMouseMove = 0x0200;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonDown = 0x0204;
    private const int WmRButtonUp = 0x0205;

    private const uint NimAdd = 0;
    private const uint NimModify = 1;
    private const uint NimDelete = 2;

    private const uint NifMessage = 0x01;
    private const uint NifIcon = 0x02;
    private const uint NifTip = 0x04;

    private const int ImageIcon = 1;
    private const uint LrLoadFromFile = 0x0010;
    private const uint LrDefaultSize = 0x0040;
    private const int SmCxSmIcon = 49;
    private const int SmCySmIcon = 50;

    private const int WsExToolWindow = 0x00000080;

    private readonly string _tip;
    private HwndSource? _source;
    private IntPtr _handle;
    private IntPtr _icon;
    private uint _taskbarCreated;
    private bool _installed;
    private bool _disposed;

    public TrayIcon(string tip) => _tip = tip;

    /// <summary>Raised on a left click (single or double) on the tray icon.</summary>
    public event Action? LeftClick;

    /// <summary>Raised on a right click on the tray icon.</summary>
    public event Action? RightClick;

    /// <summary>
    /// Raised when a mouse button goes down on the tray icon.
    /// </summary>
    /// <remarks>
    /// Separate from the click events on purpose. The shell takes activation
    /// when the tray is pressed, which makes any open panel lose focus; a
    /// listener that hides on focus loss needs to know that the user is
    /// actually reaching for the tray rather than clicking somewhere else.
    /// </remarks>
    public event Action? PointerDown;

    /// <summary>True once the shell has accepted the icon.</summary>
    public bool IsInstalled => _installed;

    /// <summary>Window handle that receives the shell callbacks (used for menu focus).</summary>
    public IntPtr Handle => _handle;

    /// <summary>
    /// Makes our process the foreground owner. Needed before opening a menu from
    /// a tray click, otherwise the menu does not dismiss when the user clicks
    /// somewhere else.
    /// </summary>
    public void TakeForeground()
    {
        if (_handle != IntPtr.Zero)
        {
            SetForegroundWindow(_handle);
        }
    }

    /// <summary>Creates the hidden callback window and registers the icon.</summary>
    public bool Install()
    {
        if (_installed)
        {
            return true;
        }

        var parameters = new HwndSourceParameters("WEN Audio Bus Tray")
        {
            WindowStyle = 0,
            ExtendedWindowStyle = WsExToolWindow,
            Width = 0,
            Height = 0,
            PositionX = -32000,
            PositionY = -32000,
        };

        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);
        _handle = _source.Handle;

        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        _icon = LoadIcon();

        _installed = AddOrModify(NimAdd);
        return _installed;
    }

    private bool AddOrModify(uint message)
    {
        var data = new NotifyIconData
        {
            hWnd = _handle,
            uID = 1,
            uFlags = NifMessage | NifIcon | NifTip,
            uCallbackMessage = CallbackMessage,
            hIcon = _icon,
            szTip = _tip,
        };

        data.cbSize = Marshal.SizeOf<NotifyIconData>();
        return Shell_NotifyIcon(message, ref data);
    }

    private IntPtr LoadIcon()
    {
        // Preferred: the shipped multi-size .ico, asked for at the exact size the
        // shell wants, so the icon is pixel-crisp at any display scale.
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "wen.ico");
            if (File.Exists(path))
            {
                var (cx, cy) = SmallIconMetrics();
                var handle = LoadImage(IntPtr.Zero, path, ImageIcon, cx, cy, LrLoadFromFile);

                if (handle != IntPtr.Zero)
                {
                    return handle;
                }

                handle = LoadImage(IntPtr.Zero, path, ImageIcon, 0, 0, LrLoadFromFile | LrDefaultSize);
                if (handle != IntPtr.Zero)
                {
                    return handle;
                }
            }
        }
        catch (Exception)
        {
            // Fall through to the executable's embedded icon.
        }

        // Fallback: the icon embedded in our own executable.
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                ExtractIconEx(exe, 0, out var large, out var small, 1);
                if (small != IntPtr.Zero)
                {
                    if (large != IntPtr.Zero)
                    {
                        DestroyIcon(large);
                    }

                    return small;
                }

                if (large != IntPtr.Zero)
                {
                    return large;
                }
            }
        }
        catch (Exception)
        {
        }

        return IntPtr.Zero;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_disposed)
        {
            return IntPtr.Zero;
        }

        // Explorer restarted: the shell forgot every icon, so register again.
        if (_taskbarCreated != 0 && (uint)msg == _taskbarCreated)
        {
            _installed = AddOrModify(NimAdd);
            handled = true;
            return IntPtr.Zero;
        }

        if (msg != CallbackMessage)
        {
            return IntPtr.Zero;
        }

        switch ((int)lParam)
        {
            case WmLButtonDown:
            case WmRButtonDown:
                PointerDown?.Invoke();
                handled = true;
                break;

            case WmLButtonUp:
            case WmLButtonDblClk:
                LeftClick?.Invoke();
                handled = true;
                break;

            case WmRButtonUp:
                RightClick?.Invoke();
                handled = true;
                break;

            case WmMouseMove:
                break;
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_installed)
        {
            var data = new NotifyIconData { hWnd = _handle, uID = 1 };
            data.cbSize = Marshal.SizeOf<NotifyIconData>();
            Shell_NotifyIcon(NimDelete, ref data);
            _installed = false;
        }

        if (_icon != IntPtr.Zero)
        {
            DestroyIcon(_icon);
            _icon = IntPtr.Zero;
        }

        if (_source is not null)
        {
            _source.RemoveHook(WndProc);
            _source.Dispose();
            _source = null;
        }

        _handle = IntPtr.Zero;
    }

    private static (int Cx, int Cy) SmallIconMetrics()
    {
        try
        {
            uint dpi = GetDpiForSystem();
            if (dpi > 0)
            {
                int cx = GetSystemMetricsForDpi(SmCxSmIcon, dpi);
                int cy = GetSystemMetricsForDpi(SmCySmIcon, dpi);
                if (cx > 0 && cy > 0)
                {
                    return (cx, cy);
                }
            }
        }
        catch (EntryPointNotFoundException)
        {
            // Older Windows fallback below.
        }

        return (GetSystemMetrics(SmCxSmIcon), GetSystemMetrics(SmCySmIcon));
    }

    // -----------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;

        public uint dwState;
        public uint dwStateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;

        public uint uVersion;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;

        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NotifyIconData lpData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImage(IntPtr hinst, string name, int type, int cx, int cy, uint load);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint ExtractIconEx(string file, int index, out IntPtr large, out IntPtr small, uint count);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
}
