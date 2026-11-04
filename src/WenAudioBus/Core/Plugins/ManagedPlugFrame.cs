using System.Runtime.InteropServices;

namespace WenAudioBus.Core.Plugins;

/// <summary>
/// The host side of <c>IPlugFrame</c>: the object a plugin's view calls when it wants the host to
/// give it more room.
/// </summary>
/// <remarks>
/// <para>
/// A VST3 view is not laid out by the host alone. The plugin decides its own size, and the contract
/// says it tells the host through <c>IPlugFrame::resizeView</c> — the host then has to resize its
/// window and call <c>IPlugView::onSize</c> back. The host object carrying that call is this one,
/// and it is the piece this editor never supplied.
/// </para>
/// <para>
/// <b>Missing it is not a cosmetic gap.</b> A view that is attached without a frame and then tries
/// to size itself is calling through a null pointer it was entitled to expect. Several plugins of
/// the modern kind — Accentize and iZotope among them — build their whole editor around that first
/// resize, so the user sees either nothing or a panel frozen at a default canvas. That is why the
/// editor is offered a frame before it is attached, not after.
/// </para>
/// <para>
/// The layout is the same native shape as <see cref="ManagedComponentHandler"/>: a block of memory
/// holding a vtable pointer followed by a handle back to this instance. The delegates behind the
/// vtable are rooted for the object's whole life, because a collected delegate leaves the vtable
/// pointing at freed code.
/// </para>
/// </remarks>
internal sealed class ManagedPlugFrame : IDisposable
{
    /// <summary>Slots: FUnknown has three, IPlugFrame adds one.</summary>
    private const int VtableSlots = 4;

    private readonly QueryInterfaceFn _queryInterface;
    private readonly AddRefFn _addRef;
    private readonly ReleaseFn _release;
    private readonly ResizeViewFn _resizeView;

    private readonly IntPtr _vtable;
    private readonly IntPtr _object;
    private GCHandle _selfHandle;

    private bool _disposed;

    // A plugin is allowed to ask for a size from inside the onSize we send back to it. That is not
    // a loop the host can win, so a second request arriving while the first is still being served
    // is acknowledged and dropped.
    private int _resizing;

    public ManagedPlugFrame()
    {
        _queryInterface = OnQueryInterface;
        _addRef = OnAddRef;
        _release = OnRelease;
        _resizeView = OnResizeView;

        GC.KeepAlive(_queryInterface);
        GC.KeepAlive(_addRef);
        GC.KeepAlive(_release);
        GC.KeepAlive(_resizeView);

        _vtable = Marshal.AllocHGlobal(VtableSlots * IntPtr.Size);
        Marshal.WriteIntPtr(_vtable, 0 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_queryInterface));
        Marshal.WriteIntPtr(_vtable, 1 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_addRef));
        Marshal.WriteIntPtr(_vtable, 2 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_release));
        Marshal.WriteIntPtr(_vtable, 3 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_resizeView));

        _object = Marshal.AllocHGlobal(2 * IntPtr.Size);
        Marshal.WriteIntPtr(_object, 0, _vtable);

        _selfHandle = GCHandle.Alloc(this, GCHandleType.Normal);
        Marshal.WriteIntPtr(_object, IntPtr.Size, GCHandle.ToIntPtr(_selfHandle));
    }

    /// <summary>The pointer to hand to <c>IPlugView::setFrame</c>.</summary>
    public IntPtr Pointer => _object;

    /// <summary>
    /// How many sizes the plugin has asked for since the editor opened. A view that asks for zero
    /// is telling us it never wanted to negotiate, which is worth reporting rather than guessing.
    /// </summary>
    public int ResizeRequests { get; private set; }

    /// <summary>
    /// Serves one resize request: <c>(width, height) -&gt; tresult</c>.
    /// </summary>
    /// <remarks>
    /// Owned by the editor host, because only it knows the window and the view. Returning a failure
    /// here is visible to the plugin, so the host answers honestly rather than reporting success
    /// for a resize it did not perform.
    /// </remarks>
    public Func<int, int, int>? ResizeRequested { get; set; }

    private static ManagedPlugFrame FromSelf(IntPtr self)
    {
        var handle = Marshal.ReadIntPtr(self, IntPtr.Size);
        return (ManagedPlugFrame)GCHandle.FromIntPtr(handle).Target!;
    }

    private int OnQueryInterface(IntPtr self, IntPtr interfaceId, out IntPtr result)
    {
        result = IntPtr.Zero;

        if (interfaceId == IntPtr.Zero)
        {
            return Vst3Vtable.ENoInterface;
        }

        var requested = new byte[Vst3Layout.TuidBytes];
        Marshal.Copy(interfaceId, requested, 0, Vst3Layout.TuidBytes);

        if (requested.AsSpan().SequenceEqual(Vst3InterfaceIds.FUnknown)
            || requested.AsSpan().SequenceEqual(Vst3InterfaceIds.IPlugFrame))
        {
            result = self;
            return Vst3Vtable.SOk;
        }

        return Vst3Vtable.ENoInterface;
    }

    private uint OnAddRef(IntPtr self) => 1;

    private uint OnRelease(IntPtr self) => 0;

    private int OnResizeView(IntPtr self, IntPtr view, IntPtr newSize)
    {
        if (newSize == IntPtr.Zero)
        {
            return Vst3Vtable.KInvalidArgument;
        }

        var frame = FromSelf(self);
        frame.ResizeRequests++;

        if (Interlocked.CompareExchange(ref frame._resizing, 1, 0) != 0)
        {
            return Vst3Vtable.SOk;
        }

        try
        {
            var rect = Marshal.PtrToStructure<ViewRectAbi>(newSize);
            int width = rect.Right - rect.Left;
            int height = rect.Bottom - rect.Top;

            if (width <= 0 || height <= 0)
            {
                return Vst3Vtable.KInvalidArgument;
            }

            var apply = frame.ResizeRequested;
            if (apply is null)
            {
                return Vst3Vtable.KNotImplemented;
            }

            return apply(width, height);
        }
        catch (Exception)
        {
            // A managed exception must never leave a callback the plugin is sitting inside.
            return Vst3Vtable.KNotImplemented;
        }
        finally
        {
            Volatile.Write(ref frame._resizing, 0);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_selfHandle.IsAllocated)
        {
            _selfHandle.Free();
        }

        Marshal.FreeHGlobal(_vtable);
        Marshal.FreeHGlobal(_object);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ResizeViewFn(IntPtr self, IntPtr view, IntPtr newSize);
}
