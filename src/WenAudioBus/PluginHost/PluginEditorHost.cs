using System.Runtime.InteropServices;
using WenAudioBus.Core.Plugins;

namespace WenAudioBus.PluginHost;

/// <summary>
/// Owns one plugin editor: its view object, its window, and the attach/remove cycle between them.
/// </summary>
/// <remarks>
/// <para>
/// A VST3 editor is more fragile than the audio half. A plugin may refuse to create a view at all
/// (many are headless), may support a platform other than <c>HWND</c>, and may report a size only
/// after it has been attached. Every one of those is an ordinary outcome here, not an error: the
/// caller is told which happened and falls back to a parameter list when there is no editor.
/// </para>
/// <para>
/// <b>The platform type is checked before attaching, never after.</b> Attaching a view to a
/// window type it does not support is one of the ways a plugin editor takes a host down, and the
/// check is free.
/// </para>
/// <para>
/// This type is pure control plane. Creating, attaching and removing an editor are all forbidden
/// on the audio thread (§14.2), and nothing here is reachable from the processing path.
/// </para>
/// </remarks>
internal sealed class PluginEditorHost : IDisposable
{
    private readonly PluginEditorWindow _window = new();

    private IntPtr _view;
    private bool _attached;
    private bool _disposed;

    /// <summary>The width the plugin reported, or 0 when it did not.</summary>
    public int Width { get; private set; }

    /// <summary>The height the plugin reported, or 0 when it did not.</summary>
    public int Height { get; private set; }

    /// <summary>Whether a view object was created.</summary>
    public bool HasView => _view != IntPtr.Zero;

    /// <summary>Whether the view is currently attached to the host window.</summary>
    public bool IsAttached => _attached;

    /// <summary>The window the plugin draws into, for embedding it into the product's UI.</summary>
    public IntPtr WindowHandle => _window?.Handle ?? IntPtr.Zero;

    /// <summary>Whether the view accepted the <c>HWND</c> platform type.</summary>
    public bool SupportsHwnd { get; private set; }

    /// <summary>Why no editor is available, when that is the case.</summary>
    public string? UnavailableReason { get; private set; }

    /// <summary>
    /// Creates and attaches the editor for an instance.
    /// </summary>
    /// <returns>
    /// True when an editor is on screen. False means the caller should fall back to parameters,
    /// with <see cref="UnavailableReason"/> explaining why.
    /// </remarks>
    public bool TryOpen(Vst3ProcessorInstance instance, IntPtr hostWindow = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!instance.HasController)
        {
            // A plugin whose editing half is a separate class still processes audio. The host
            // reports the missing editor rather than pretending the plugin is broken.
            UnavailableReason = "plugin has no edit controller in this module";
            return false;
        }

        if (!instance.TryCreateView("editor", out _view))
        {
            UnavailableReason = instance.ViewFailure ?? "plugin did not create a view";
            return false;
        }

        try
        {
            var platformPointer = StringToNativeAnsi("HWND");
            int platformResult;
            try
            {
                platformResult = Vst3Vtable.Function<IsPlatformTypeSupportedFn>(_view, 3)(
                    _view, platformPointer);
            }
            finally
            {
                Marshal.FreeHGlobal(platformPointer);
            }

            SupportsHwnd = platformResult == Vst3Vtable.SOk;

            if (!SupportsHwnd)
            {
                UnavailableReason = "plugin editor does not support the HWND platform type";
                return false;
            }

            ReadSize();

            // A plugin that reports nothing usable still gets a sane window rather than a
            // zero-sized one, because a zero-sized window is a plugin-drawn blank area.
            int width = Width > 0 ? Width : 640;
            int height = Height > 0 ? Height : 400;

            if (!_window.TryCreate(width, height, hostWindow))
            {
                UnavailableReason = $"could not create host window (win32 error {Marshal.GetLastWin32Error()})";
                return false;
            }

            int attachResult = AttachCore();
            if (attachResult != Vst3Vtable.SOk)
            {
                UnavailableReason = $"view refused to attach ({Vst3Vtable.Describe(attachResult)})";
                return false;
            }

            // Some plugins only report a real size once attached; re-read before sizing.
            ReadSize();
            _window.ResizeClient(Width > 0 ? Width : width, Height > 0 ? Height : height);

            // A view that says it can resize gets a resizable frame and every drag forwarded to
            // onSize. One that cannot gets a fixed frame, because a window that grows around a
            // canvas which will not follow it is just empty space pretending to be an editor.
            bool canResize = Vst3Vtable.Function<ViewCanResizeFn>(_view, 13)(_view) == Vst3Vtable.SOk;
            _window.ClientSizeChanged = (newWidth, newHeight) => OnWindowResized(newWidth, newHeight, canResize);
            _window.SetResizable(canResize);

            return true;
        }
        finally
        {
            if (!_attached)
            {
                ReleaseView();
            }
        }
    }

    /// <summary>Shows or hides the editor window.</summary>
    public void SetVisible(bool visible) => _window.SetVisible(visible);

    /// <summary>Detaches and destroys the editor. Safe to call twice.</summary>
    public void Close()
    {
        if (_disposed)
        {
            return;
        }

        if (_attached)
        {
            try
            {
                Vst3Vtable.Function<ViewRemovedFn>(_view, 5)(_view);
            }
            catch (Exception)
            {
                // A view that throws on removal must not stop the window being destroyed.
            }

            _attached = false;
        }

        ReleaseView();
        _window.Dispose();
        _disposed = true;
    }

    /// <summary>
    /// Tells a resizable view how much room it now has.
    /// </summary>
    private void OnWindowResized(int width, int height, bool canResize)
    {
        if (!canResize || !_attached || _view == IntPtr.Zero)
        {
            return;
        }

        if (width == Width && height == Height)
        {
            return;
        }

        Width = width;
        Height = height;

        var rect = new ViewRectAbi { Right = width, Bottom = height };
        var buffer = Marshal.AllocHGlobal(Marshal.SizeOf<ViewRectAbi>());
        try
        {
            Marshal.StructureToPtr(rect, buffer, false);
            Vst3Vtable.Function<ViewOnSizeFn>(_view, 10)(_view, buffer);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private int AttachCore()    {
        var typePointer = StringToNativeAnsi("HWND");
        try
        {
            int result = Vst3Vtable.Function<ViewAttachedFn>(_view, 4)(
                _view, _window.Handle, typePointer);
            _attached = result == Vst3Vtable.SOk;
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(typePointer);
        }
    }

    private void ReadSize()
    {
        if (_view == IntPtr.Zero)
        {
            return;
        }

        var rectSize = Marshal.SizeOf<ViewRectAbi>();
        var rectBuffer = Marshal.AllocHGlobal(rectSize);
        try
        {
            for (int offset = 0; offset < rectSize; offset++)
            {
                Marshal.WriteByte(rectBuffer, offset, 0);
            }

            int result = Vst3Vtable.Function<ViewGetSizeFn>(_view, 9)(_view, rectBuffer);
            if (result != Vst3Vtable.SOk)
            {
                return;
            }

            var rect = Marshal.PtrToStructure<ViewRectAbi>(rectBuffer);
            Width = rect.Right - rect.Left;
            Height = rect.Bottom - rect.Top;
        }
        finally
        {
            Marshal.FreeHGlobal(rectBuffer);
        }
    }

    private void ReleaseView()
    {
        if (_view == IntPtr.Zero)
        {
            return;
        }

        Vst3Vtable.TryRelease(_view);
        _view = IntPtr.Zero;
    }

    private static IntPtr StringToNativeAnsi(string text)
    {
        return Marshal.StringToHGlobalAnsi(text);
    }

    public void Dispose() => Close();
}
