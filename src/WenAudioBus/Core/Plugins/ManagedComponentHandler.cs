using System.Runtime.InteropServices;

namespace WenAudioBus.Core.Plugins;

/// <summary>
/// The host side of <c>IComponentHandler</c>: the object a VST3 controller calls when the user
/// moves something in the plugin's own interface.
/// </summary>
/// <remarks>
/// <para>
/// The VST3 contract says the host must hand the controller a handler before the controller is
/// used, and a controller that has none is entitled to refuse to build its editor. Measured on this
/// machine, that is not a theoretical rule: of eight plugins tried, only FabFilter's created a view
/// while the host passed no handler, and the others — Valhalla, SSL, Krotos, Accentize, UVI — all
/// answered <c>createView("editor")</c> with null.
/// </para>
/// <para>
/// <b>The layout is a real native object</b>, the same shape as <see cref="ManagedStateStream"/>: a
/// block of memory holds a vtable pointer followed by a handle back to this instance. The delegates
/// behind the vtable are rooted for the object's whole life, because a collected delegate leaves the
/// vtable pointing at freed code.
/// </para>
/// <para>
/// The edits are recorded, not applied: a plugin calling <c>performEdit</c> is describing a change
/// it has already made to itself, and calling back into the controller from inside that call is how
/// hosts deadlock. What the host needs is the fact that something changed, so the preset can be
/// marked dirty and captured later.
/// </para>
/// </remarks>
internal sealed class ManagedComponentHandler : IDisposable
{
    /// <summary>Slots: FUnknown has three, IComponentHandler adds four.</summary>
    private const int VtableSlots = 7;

    private readonly QueryInterfaceFn _queryInterface;
    private readonly AddRefFn _addRef;
    private readonly ReleaseFn _release;
    private readonly BeginEditFn _beginEdit;
    private readonly PerformEditFn _performEdit;
    private readonly EndEditFn _endEdit;
    private readonly RestartComponentFn _restartComponent;

    private readonly IntPtr _vtable;
    private readonly IntPtr _object;
    private GCHandle _selfHandle;

    private bool _disposed;
    private long _edits;

    public ManagedComponentHandler()
    {
        _queryInterface = OnQueryInterface;
        _addRef = OnAddRef;
        _release = OnRelease;
        _beginEdit = OnBeginEdit;
        _performEdit = OnPerformEdit;
        _endEdit = OnEndEdit;
        _restartComponent = OnRestartComponent;

        GC.KeepAlive(_queryInterface);
        GC.KeepAlive(_addRef);
        GC.KeepAlive(_release);
        GC.KeepAlive(_beginEdit);
        GC.KeepAlive(_performEdit);
        GC.KeepAlive(_endEdit);
        GC.KeepAlive(_restartComponent);

        _vtable = Marshal.AllocHGlobal(VtableSlots * IntPtr.Size);
        Marshal.WriteIntPtr(_vtable, 0 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_queryInterface));
        Marshal.WriteIntPtr(_vtable, 1 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_addRef));
        Marshal.WriteIntPtr(_vtable, 2 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_release));
        Marshal.WriteIntPtr(_vtable, 3 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_beginEdit));
        Marshal.WriteIntPtr(_vtable, 4 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_performEdit));
        Marshal.WriteIntPtr(_vtable, 5 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_endEdit));
        Marshal.WriteIntPtr(_vtable, 6 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_restartComponent));

        _object = Marshal.AllocHGlobal(2 * IntPtr.Size);
        Marshal.WriteIntPtr(_object, 0, _vtable);

        _selfHandle = GCHandle.Alloc(this, GCHandleType.Normal);
        Marshal.WriteIntPtr(_object, IntPtr.Size, GCHandle.ToIntPtr(_selfHandle));
    }

    /// <summary>The pointer to hand to <c>IEditController::setComponentHandler</c>.</summary>
    public IntPtr Pointer => _object;

    /// <summary>
    /// How many parameter edits the plugin has reported. The product uses this as the honest
    /// "the plugin's own interface changed something" signal.
    /// </summary>
    public long Edits => Interlocked.Read(ref _edits);

    /// <summary>The last parameter the plugin reported, or zero when nothing has been reported.</summary>
    public uint LastParameterId { get; private set; }

    /// <summary>The normalized value of that parameter.</summary>
    public double LastValue { get; private set; }

    /// <summary>
    /// Called with every edit the plugin reports, on whatever thread the plugin's window is on.
    /// </summary>
    /// <remarks>
    /// <b>This is the second half of the parameter path, not a duplicate.</b> A value moved in the
    /// plugin's own window is a value the <i>controller</i> changed; the processor still has to be
    /// told, and the channel for that is the per-block queue the host owns. Reporting the edit here
    /// is what puts it on that queue. It is not a call back into the controller — doing that from
    /// inside <c>performEdit</c> is the classic host deadlock, which is why the body below records
    /// and forwards instead of writing the value back.
    /// </remarks>
    public Action<uint, double>? Edited { get; set; }

    /// <summary>
    /// Called when the plugin reports a parameter edit completed or a restart that may change state,
    /// so the host can capture and persist the updated preset promptly.
    /// </summary>
    public Action? StateChanged { get; set; }

    private static ManagedComponentHandler FromSelf(IntPtr self)
    {
        var handle = Marshal.ReadIntPtr(self, IntPtr.Size);
        return (ManagedComponentHandler)GCHandle.FromIntPtr(handle).Target!;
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
            || requested.AsSpan().SequenceEqual(Vst3InterfaceIds.IComponentHandler))
        {
            result = self;
            return Vst3Vtable.SOk;
        }

        return Vst3Vtable.ENoInterface;
    }

    private uint OnAddRef(IntPtr self) => 1;

    private uint OnRelease(IntPtr self) => 0;

    private int OnBeginEdit(IntPtr self, uint id) => Vst3Vtable.SOk;

    private int OnPerformEdit(IntPtr self, uint id, double valueNormalized)
    {
        var handler = FromSelf(self);
        handler.LastParameterId = id;
        handler.LastValue = valueNormalized;
        Interlocked.Increment(ref handler._edits);

        try
        {
            handler.Edited?.Invoke(id, valueNormalized);
        }
        catch (Exception)
        {
            // A plugin's window must not see a managed exception leave its own callback.
        }

        return Vst3Vtable.SOk;
    }

    private int OnEndEdit(IntPtr self, uint id)
    {
        var handler = FromSelf(self);
        try
        {
            handler.StateChanged?.Invoke();
        }
        catch (Exception)
        {
            // A plugin's window must not see a managed exception leave its own callback.
        }

        return Vst3Vtable.SOk;
    }

    private int OnRestartComponent(IntPtr self, int flags)
    {
        var handler = FromSelf(self);
        try
        {
            handler.StateChanged?.Invoke();
        }
        catch (Exception)
        {
            // A plugin's window must not see a managed exception leave its own callback.
        }

        return Vst3Vtable.SOk;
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
    private delegate int BeginEditFn(IntPtr self, uint id);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int PerformEditFn(IntPtr self, uint id, double valueNormalized);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int EndEditFn(IntPtr self, uint id);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int RestartComponentFn(IntPtr self, int flags);
}
