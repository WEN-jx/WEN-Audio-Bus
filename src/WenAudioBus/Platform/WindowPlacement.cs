using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace WenAudioBus.Platform;

/// <summary>
/// Places a window next to the notification area without ever letting it leave
/// the monitor's working area.
/// </summary>
/// <remarks>
/// <para>
/// Everything here works in physical pixels and is applied with
/// <c>SetWindowPos</c>, because that is the only coordinate space that stays
/// correct when the monitors run at different display scales.
/// </para>
/// <para>
/// The monitor is chosen from the cursor position, which is where the
/// notification area is when the tray icon is clicked. Multi-monitor setups
/// therefore place the panel on the monitor that actually owns the tray.
/// </para>
/// </remarks>
internal static class WindowPlacement
{
    private const uint MonitorDefaultToNearest = 2;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoOwnerZOrder = 0x0200;

    /// <summary>Effective DPI of the monitor under the given point (96 when unknown).</summary>
    public static double GetScaleForCursor()
    {
        if (!GetCursorPos(out var cursor))
        {
            return 1.0;
        }

        var monitor = MonitorFromPoint(cursor, MonitorDefaultToNearest);
        return GetMonitorDpi(monitor) / 96.0;
    }

    /// <summary>
    /// Moves <paramref name="window"/> to sit just above and beside the cursor,
    /// clamped inside the working area of the monitor the cursor is on.
    /// </summary>
    public static void PlaceNearCursor(Window window, int marginX = 12, int marginY = 12)
    {
        if (!GetCursorPos(out var cursor))
        {
            return;
        }

        var monitor = MonitorFromPoint(cursor, MonitorDefaultToNearest);

        var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info))
        {
            return;
        }

        var scale = GetMonitorDpi(monitor) / 96.0;

        // The window's logical size is fixed for the compact panel; convert it to
        // physical pixels for the monitor it is about to land on.
        var width = Math.Max(1, (int)Math.Round(window.Width * scale));
        var height = Math.Max(1, (int)Math.Round(window.Height * scale));

        var work = info.rcWork;

        var x = cursor.X - width + marginX * 2;
        var y = cursor.Y - height - marginY;

        // Clamp into the working area: the panel must never end up off-screen or
        // underneath the taskbar.
        var maxX = Math.Max(work.left, work.right - width);
        var maxY = Math.Max(work.top, work.bottom - height);

        x = Math.Clamp(x, work.left, maxX);
        y = Math.Clamp(y, work.top, maxY);

        // Tell WPF where the window belongs before it is shown, so there is no
        // first-frame flash at the default position.
        window.Left = x / scale;
        window.Top = y / scale;

        // Then place it in physical pixels, which is exact even when the monitors
        // run at different display scales.
        var handle = new WindowInteropHelper(window).EnsureHandle();

        SetWindowPos(handle, IntPtr.Zero, x, y, width, height,
            SwpNoZOrder | SwpNoActivate | SwpNoOwnerZOrder);
    }

    /// <summary>True when the window's current rectangle lies inside a working area.</summary>
    public static bool IsInsideSomeWorkingArea(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out var rect))
        {
            return false;
        }

        var monitor = MonitorFromWindow(handle, MonitorDefaultToNearest);
        var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info))
        {
            return false;
        }

        var work = info.rcWork;
        return rect.left >= work.left && rect.top >= work.top
            && rect.right <= work.right && rect.bottom <= work.bottom;
    }

    private static uint GetMonitorDpi(IntPtr monitor)
    {
        try
        {
            if (GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out var dpiX, out _) == 0 && dpiX > 0)
            {
                return dpiX;
            }
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }

        return 96;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public Rect rcMonitor;
        public Rect rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr MonitorFromPoint(Point point, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);
}
