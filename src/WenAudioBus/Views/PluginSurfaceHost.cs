using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace WenAudioBus.Views;

/// <summary>
/// A WPF pane that hosts a plugin's own window, which belongs to the bridge child process.
/// </summary>
/// <remarks>
/// <para>
/// The plugin still runs out of process: this class creates an ordinary child window in the
/// product's own window hierarchy and asks the child to create the editor <b>inside it</b>. The
/// editor therefore clips, moves and dies with the pane instead of floating over the desktop, and
/// the product keeps a plain <c>HwndHost</c> as the only interop point.
/// </para>
/// <para>
/// Sizing is pushed at the plugin window rather than pulled from it: the plugin's view already
/// answers <c>WM_SIZE</c> in the child and forwards it to <c>IPlugView::onSize</c>, so a pane
/// resize is a plain <c>SetWindowPos</c> across the process boundary.
/// </para>
/// </remarks>
internal sealed class PluginSurfaceHost : HwndHost
{
    private const uint WsChild = 0x40000000;
    private const uint WsVisible = 0x10000000;
    private const uint WsClipChildren = 0x02000000;
    private const uint WsClipSiblings = 0x04000000;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    private readonly Func<IntPtr, IntPtr> _attach;
    private readonly Action _close;

    private IntPtr _surface;
    private IntPtr _editor;

    public PluginSurfaceHost(Func<IntPtr, IntPtr> attach, Action close)
    {
        _attach = attach;
        _close = close;

        HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
        VerticalAlignment = System.Windows.VerticalAlignment.Stretch;
    }

    /// <summary>Raised when the plugin offered no editor for this pane.</summary>
    public event EventHandler? AttachFailed;

    /// <summary>True when the plugin's editor is inside this pane.</summary>
    public bool IsAttached => _editor != IntPtr.Zero;

    /// <summary>
    /// Creates the editor inside the pane's window and reports whether the plugin offered one.
    /// </summary>
    public bool Attach()
    {
        if (_editor != IntPtr.Zero)
        {
            return true;
        }

        if (_surface == IntPtr.Zero)
        {
            return false;
        }

        _editor = _attach(_surface);
        ResizeEditor();
        return _editor != IntPtr.Zero;
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        int width = Math.Max(1, (int)ActualWidth);
        int height = Math.Max(1, (int)ActualHeight);

        _surface = CreateWindowEx(
            0,
            "static",
            string.Empty,
            WsChild | WsVisible | WsClipChildren | WsClipSiblings,
            0,
            0,
            width,
            height,
            hwndParent.Handle,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero);

        if (_surface != IntPtr.Zero)
        {
            // The pane's window exists now, which is the first moment the child can be given a
            // parent. HwndHost builds this window during the render pass, not during layout, so
            // attaching here is what keeps the editor from being asked for before there is a place
            // to put it.
            _editor = _attach(_surface);

            if (_editor != IntPtr.Zero)
            {
                ResizeEditor();
            }
            else
            {
                Dispatcher.BeginInvoke(new Action(() => AttachFailed?.Invoke(this, EventArgs.Empty)));
            }
        }

        return new HandleRef(this, _surface);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        // The editor is taken down by its own process before the parent disappears: a window whose
        // parent has been destroyed would be freed by the system without the view ever being
        // detached, and that is a crash inside the plugin rather than a shutdown.
        try
        {
            _close?.Invoke();
        }
        catch (Exception)
        {
            // Nothing useful can be done while a window is going away.
        }

        _editor = IntPtr.Zero;

        if (hwnd.Handle != IntPtr.Zero)
        {
            DestroyWindow(hwnd.Handle);
        }

        _surface = IntPtr.Zero;
    }

    protected override void OnRenderSizeChanged(System.Windows.SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        ResizeEditor();
    }

    private void ResizeEditor()
    {
        if (_editor == IntPtr.Zero)
        {
            return;
        }

        int width = (int)Math.Round(ActualWidth);
        int height = (int)Math.Round(ActualHeight);
        if (width <= 0 || height <= 0)
        {
            return;
        }

        SetWindowPos(_editor, IntPtr.Zero, 0, 0, width, height, SwpNoZOrder | SwpNoActivate);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(
        uint extendedStyle,
        string className,
        string windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        IntPtr parent,
        IntPtr menu,
        IntPtr instance,
        IntPtr parameter);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
