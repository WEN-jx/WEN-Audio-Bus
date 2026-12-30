using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace WenAudioBus.Platform;

/// <summary>
/// Keeps a window on the desktop layer: below every other top-level window, above the wallpaper.
/// </summary>
/// <remarks>
/// <para>
/// The frame is furniture. Furniture that floats over the editor, the browser and everything else
/// is not furniture, it is a window that will not go away - so the frame belongs at the bottom of
/// the z-order, where it is seen when the desktop is seen and covered when something is opened on
/// top of it.
/// </para>
/// <para>
/// <c>Topmost = false</c> alone does not do this. That only means "not pinned above"; the window
/// still rises to the front when it is activated - clicked, or shown again - and stays there until
/// something else is activated, which for a widget means it spends most of its life in front.
/// The z-order has to be refused rather than merely not requested.
/// </para>
/// <para>
/// So the window's own <c>WM_WINDOWPOSCHANGING</c> is answered with <c>HWND_BOTTOM</c> whenever
/// something tries to insert it anywhere else. Windows applies the rewrite inside the call that was
/// going to raise the window, so the window never appears in front for a frame: no flicker, no
/// timer racing the raise, and no polling of the foreground window. <c>HWND_BOTTOM</c> is above the
/// wallpaper and below every application, because the shell holds the desktop at the very bottom
/// itself.
/// </para>
/// <para>
/// Moves that ask for <c>SWP_NOZORDER</c> are left alone. Those are the ones that only change the
/// rectangle - a drag, a resize, a placement restore - and rewriting them would turn a position
/// change into a z-order change that the caller never asked for.
/// </para>
/// </remarks>
internal static class DesktopLayer
{
    private const int WmWindowPosChanging = 0x0046;

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    /// <summary>The insert-after value that means "under every other top-level window".</summary>
    public static readonly IntPtr Bottom = new(1);

    /// <summary>Handles this process has already hooked. All calls are from the UI thread.</summary>
    private static readonly HashSet<IntPtr> Hooked = new();

    /// <summary>
    /// Puts the window on the desktop layer and keeps it there for the rest of its life.
    /// </summary>
    /// <remarks>
    /// Idempotent: the frame is shown and hidden many times over a session and each show asks
    /// again, so the hook is installed once per handle and the window is pushed down every time.
    /// </remarks>
    public static void StayAtBottom(Window window)
    {
        var handle = new WindowInteropHelper(window).EnsureHandle();

        if (handle == IntPtr.Zero)
        {
            return;
        }

        if (Hooked.Add(handle))
        {
            var source = HwndSource.FromHwnd(handle);
            source?.AddHook(OnWindowPosChanging);
            window.Closed += (_, _) =>
            {
                Hooked.Remove(handle);
                HwndSource.FromHwnd(handle)?.RemoveHook(OnWindowPosChanging);
            };
        }

        SendToBottom(handle);
    }

    /// <summary>Pushes an existing handle below every other top-level window, without moving it.</summary>
    public static void SendToBottom(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;

        if (handle != IntPtr.Zero)
        {
            SendToBottom(handle);
        }
    }

    /// <summary>
    /// The insert-after value a window-position change should end up with.
    /// </summary>
    /// <remarks>
    /// Separated from the hook so the rule can be asked directly: a request that only moves the
    /// rectangle keeps whatever it asked for, and every other request ends at the bottom.
    /// </remarks>
    public static IntPtr ZOrderAfter(IntPtr insertAfter, uint flags) =>
        (flags & SwpNoZOrder) != 0 ? insertAfter : Bottom;

    private static void SendToBottom(IntPtr handle) =>
        SetWindowPos(handle, Bottom, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);

    private static IntPtr OnWindowPosChanging(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WmWindowPosChanging)
        {
            return IntPtr.Zero;
        }

        var position = Marshal.PtrToStructure<WindowPosition>(lParam);
        var after = ZOrderAfter(position.InsertAfter, position.Flags);

        if (after == position.InsertAfter)
        {
            return IntPtr.Zero;
        }

        position.InsertAfter = after;
        Marshal.StructureToPtr(position, lParam, false);

        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPosition
    {
        public IntPtr Handle;
        public IntPtr InsertAfter;
        public int X;
        public int Y;
        public int Width;
        public int Height;
        public uint Flags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
}
