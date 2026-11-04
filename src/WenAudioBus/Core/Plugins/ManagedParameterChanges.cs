using System.Runtime.InteropServices;

namespace WenAudioBus.Core.Plugins;

/// <summary>
/// The host side of <c>IParameterChanges</c>: how a parameter written on the control plane
/// reaches the audio half of a plugin.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this has to exist.</b> A VST3 plugin is two objects. The parameter lives in the
/// <i>controller</i> — that is what the parameter list, the editor and the saved state all talk
/// to — while the sound is made by the <i>processor</i>, which knows nothing about it. The only
/// channel between them is <c>ProcessData::inputParameterChanges</c>, a host-supplied object the
/// processor reads once per block. A host that leaves that field null has, in the plugin's eyes,
/// told it "nothing changed this block" — every block, forever.
/// </para>
/// <para>
/// <b>What the absence looked like.</b> Exactly what it is: the slider moved, the value read
/// back, the plugin's own editor showed the new value, and the sound did not move at all. The
/// previous workaround copied the controller's whole serialised state into the processor after
/// every change. That works on plugins that honour <c>setState</c> mid-stream, costs a full
/// serialise and deserialise per slider tick, silently gives up above 256 KB, and — the part
/// that is not visible in a log — resets whatever internal state the plugin keeps, so a reverb's
/// tail is cut every time a knob is touched. This replaces it with the mechanism the ABI
/// actually provides.
/// </para>
/// <para>
/// <b>Layout.</b> One native-looking object for the changes list, plus one per parameter slot for
/// the queues, all pre-allocated: the processor calls into these on the audio thread and an
/// allocation there is not allowed. Queues are addressed by index in a fixed table, and a queue
/// is only ever created on the control plane, so the audio thread sees a stable shape.
/// </para>
/// <para>
/// <b>Lifetime.</b> The host owns all of it. <c>addRef</c> reports one and <c>release</c> reports
/// zero without freeing anything, which is what keeps a plugin that holds the pointer past the
/// block from freeing memory the host still uses.
/// </para>
/// </remarks>
internal sealed class ManagedParameterChanges : IDisposable
{
    /// <summary>How many distinct parameters one block can carry.</summary>
    /// <remarks>
    /// A person moves one control at a time, so a handful is the real case. The bound exists so
    /// the whole structure can be allocated once; a plugin that somehow needs more gets the first
    /// <see cref="MaxParameters"/> and the rest are counted in <see cref="Dropped"/>.
    /// </remarks>
    public const int MaxParameters = 64;

    /// <summary>Slots for <c>IParameterChanges</c>: FUnknown's three, then three of its own.</summary>
    private const int ChangesSlots = 6;

    /// <summary>Slots for <c>IParamValueQueue</c>: FUnknown's three, then four of its own.</summary>
    private const int QueueSlots = 7;

    /// <summary>Words per queue object: vtable pointer, slot index, owner handle.</summary>
    private const int QueueWords = 3;

    private const int InvalidArgument = unchecked((int)0x80070057);

    private readonly object _sync = new();

    private readonly QueryInterfaceFn _changesQueryInterface;
    private readonly AddRefFn _addRef;
    private readonly ReleaseFn _release;
    private readonly GetParameterCountFn _getParameterCount;
    private readonly GetParameterDataFn _getParameterData;
    private readonly AddParameterDataFn _addParameterData;

    private readonly QueryInterfaceFn _queueQueryInterface;
    private readonly GetParameterIdFn _getParameterId;
    private readonly GetPointCountFn _getPointCount;
    private readonly GetPointFn _getPoint;
    private readonly AddPointFn _addPoint;

    private readonly IntPtr _changesVtable;
    private readonly IntPtr _queueVtable;
    private readonly IntPtr _changesObject;
    private readonly IntPtr _queues;

    private readonly uint[] _ids = new uint[MaxParameters];
    private readonly double[] _values = new double[MaxParameters];

    private GCHandle _selfHandle;

    private int _count;
    private int _dropped;
    private bool _disposed;

    public ManagedParameterChanges()
    {
        _changesQueryInterface = OnChangesQueryInterface;
        _addRef = OnAddRef;
        _release = OnRelease;
        _getParameterCount = OnGetParameterCount;
        _getParameterData = OnGetParameterData;
        _addParameterData = OnAddParameterData;

        _queueQueryInterface = OnQueueQueryInterface;
        _getParameterId = OnGetParameterId;
        _getPointCount = OnGetPointCount;
        _getPoint = OnGetPoint;
        _addPoint = OnAddPoint;

        // Root every thunk for the object's whole life: the vtables hold raw code pointers, and a
        // collected delegate leaves them pointing at freed memory.
        GC.KeepAlive(_changesQueryInterface);
        GC.KeepAlive(_addRef);
        GC.KeepAlive(_release);
        GC.KeepAlive(_getParameterCount);
        GC.KeepAlive(_getParameterData);
        GC.KeepAlive(_addParameterData);
        GC.KeepAlive(_queueQueryInterface);
        GC.KeepAlive(_getParameterId);
        GC.KeepAlive(_getPointCount);
        GC.KeepAlive(_getPoint);
        GC.KeepAlive(_addPoint);

        _changesVtable = Marshal.AllocHGlobal(ChangesSlots * IntPtr.Size);
        Marshal.WriteIntPtr(_changesVtable, 0 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_changesQueryInterface));
        Marshal.WriteIntPtr(_changesVtable, 1 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_addRef));
        Marshal.WriteIntPtr(_changesVtable, 2 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_release));
        Marshal.WriteIntPtr(_changesVtable, 3 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_getParameterCount));
        Marshal.WriteIntPtr(_changesVtable, 4 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_getParameterData));
        Marshal.WriteIntPtr(_changesVtable, 5 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_addParameterData));

        _queueVtable = Marshal.AllocHGlobal(QueueSlots * IntPtr.Size);
        Marshal.WriteIntPtr(_queueVtable, 0 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_queueQueryInterface));
        Marshal.WriteIntPtr(_queueVtable, 1 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_addRef));
        Marshal.WriteIntPtr(_queueVtable, 2 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_release));
        Marshal.WriteIntPtr(_queueVtable, 3 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_getParameterId));
        Marshal.WriteIntPtr(_queueVtable, 4 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_getPointCount));
        Marshal.WriteIntPtr(_queueVtable, 5 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_getPoint));
        Marshal.WriteIntPtr(_queueVtable, 6 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_addPoint));

        _selfHandle = GCHandle.Alloc(this, GCHandleType.Normal);

        _changesObject = Marshal.AllocHGlobal(2 * IntPtr.Size);
        Marshal.WriteIntPtr(_changesObject, 0, _changesVtable);
        Marshal.WriteIntPtr(_changesObject, IntPtr.Size, GCHandle.ToIntPtr(_selfHandle));

        _queues = Marshal.AllocHGlobal(MaxParameters * QueueWords * IntPtr.Size);
        for (int i = 0; i < MaxParameters; i++)
        {
            var slot = QueueAt(i);
            Marshal.WriteIntPtr(slot, 0, _queueVtable);
            Marshal.WriteIntPtr(slot, IntPtr.Size, i);
            Marshal.WriteIntPtr(slot, 2 * IntPtr.Size, GCHandle.ToIntPtr(_selfHandle));
        }
    }

    /// <summary>The pointer to put in <c>ProcessData::inputParameterChanges</c>.</summary>
    public IntPtr Pointer => _changesObject;

    /// <summary>How many parameters the next block will carry.</summary>
    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _count;
            }
        }
    }

    /// <summary>How many changes were refused because the table was full. Diagnostics only.</summary>
    public int Dropped
    {
        get
        {
            lock (_sync)
            {
                return _dropped;
            }
        }
    }

    /// <summary>
    /// Records a parameter's new value for the next block. Called on the control plane.
    /// </summary>
    /// <remarks>
    /// A parameter written twice before the next block keeps only the later value: the processor
    /// has no use for an intermediate one it will never hear.
    /// </remarks>
    public void Add(uint id, double value)
    {
        lock (_sync)
        {
            for (int i = 0; i < _count; i++)
            {
                if (_ids[i] == id)
                {
                    _values[i] = value;
                    return;
                }
            }

            if (_count >= MaxParameters)
            {
                _dropped++;
                return;
            }

            _ids[_count] = id;
            _values[_count] = value;
            _count++;
        }
    }

    /// <summary>
    /// Forgets every recorded change. Called after the block that consumed them.
    /// </summary>
    public void Clear()
    {
        lock (_sync)
        {
            _count = 0;
        }
    }

    private IntPtr QueueAt(int index) =>
        _queues + (index * QueueWords * IntPtr.Size);

    /// <summary>The owner behind the changes object: vtable, then one handle.</summary>
    private static ManagedParameterChanges OwnerOfChanges(IntPtr self)
    {
        var handle = Marshal.ReadIntPtr(self, IntPtr.Size);
        return (ManagedParameterChanges)GCHandle.FromIntPtr(handle).Target!;
    }

    /// <summary>The owner behind a queue object: vtable, slot index, then one handle.</summary>
    private static ManagedParameterChanges OwnerOfQueue(IntPtr self)
    {
        var handle = Marshal.ReadIntPtr(self, 2 * IntPtr.Size);
        return (ManagedParameterChanges)GCHandle.FromIntPtr(handle).Target!;
    }

    private static int SlotOf(IntPtr self) => (int)Marshal.ReadIntPtr(self, IntPtr.Size);

    // ------------------------------------------------------------------
    // IParameterChanges
    // ------------------------------------------------------------------

    private int OnChangesQueryInterface(IntPtr self, IntPtr interfaceId, out IntPtr result)
    {
        result = IntPtr.Zero;

        if (interfaceId == IntPtr.Zero)
        {
            return Vst3Vtable.ENoInterface;
        }

        var requested = new byte[Vst3Layout.TuidBytes];
        Marshal.Copy(interfaceId, requested, 0, Vst3Layout.TuidBytes);

        if (requested.AsSpan().SequenceEqual(Vst3InterfaceIds.IParameterChanges)
            || requested.AsSpan().SequenceEqual(Vst3InterfaceIds.FUnknown))
        {
            result = self;
            return Vst3Vtable.SOk;
        }

        return Vst3Vtable.ENoInterface;
    }

    private int OnGetParameterCount(IntPtr self)
    {
        var owner = OwnerOfChanges(self);
        lock (owner._sync)
        {
            return owner._count;
        }
    }

    private IntPtr OnGetParameterData(IntPtr self, int index)
    {
        var owner = OwnerOfChanges(self);
        lock (owner._sync)
        {
            if (index < 0 || index >= owner._count)
            {
                return IntPtr.Zero;
            }
        }

        return owner.QueueAt(index);
    }

    /// <summary>
    /// <c>addParameterData</c>: the path a plugin takes when <i>it</i> wants to write a value.
    /// </summary>
    /// <remarks>
    /// A processor is allowed to call this to have the host record an output parameter. It is kept
    /// because the interface has it, and it behaves the same way as <see cref="Add"/> so the two
    /// cannot disagree about what a slot means.
    /// </remarks>
    private IntPtr OnAddParameterData(IntPtr self, IntPtr idPointer, out int index)
    {
        var owner = OwnerOfChanges(self);
        uint id = idPointer == IntPtr.Zero ? 0u : (uint)Marshal.ReadInt32(idPointer);
        double value = 0.0;

        lock (owner._sync)
        {
            index = -1;

            for (int i = 0; i < owner._count; i++)
            {
                if (owner._ids[i] == id)
                {
                    index = i;
                    return owner.QueueAt(i);
                }
            }

            if (owner._count >= MaxParameters)
            {
                owner._dropped++;
                return IntPtr.Zero;
            }

            index = owner._count;
            owner._ids[index] = id;
            owner._values[index] = value;
            owner._count++;
        }

        return owner.QueueAt(index);
    }

    // ------------------------------------------------------------------
    // IParamValueQueue
    // ------------------------------------------------------------------

    private int OnQueueQueryInterface(IntPtr self, IntPtr interfaceId, out IntPtr result)
    {
        result = IntPtr.Zero;

        if (interfaceId == IntPtr.Zero)
        {
            return Vst3Vtable.ENoInterface;
        }

        var requested = new byte[Vst3Layout.TuidBytes];
        Marshal.Copy(interfaceId, requested, 0, Vst3Layout.TuidBytes);

        if (requested.AsSpan().SequenceEqual(Vst3InterfaceIds.IParamValueQueue)
            || requested.AsSpan().SequenceEqual(Vst3InterfaceIds.FUnknown))
        {
            result = self;
            return Vst3Vtable.SOk;
        }

        return Vst3Vtable.ENoInterface;
    }

    private uint OnAddRef(IntPtr self) => 1;

    private uint OnRelease(IntPtr self) => 0;

    private uint OnGetParameterId(IntPtr self)
    {
        var owner = OwnerOfQueue(self);
        int slot = SlotOf(self);

        lock (owner._sync)
        {
            return slot >= 0 && slot < owner._count ? owner._ids[slot] : 0u;
        }
    }

    /// <summary>
    /// One point per parameter per block: the value it was set to, applied at the block's start.
    /// </summary>
    private int OnGetPointCount(IntPtr self)
    {
        var owner = OwnerOfQueue(self);
        int slot = SlotOf(self);

        lock (owner._sync)
        {
            return slot >= 0 && slot < owner._count ? 1 : 0;
        }
    }

    private int OnGetPoint(IntPtr self, int index, out int sampleOffset, out double value)
    {
        var owner = OwnerOfQueue(self);
        int slot = SlotOf(self);

        sampleOffset = 0;
        value = 0.0;

        lock (owner._sync)
        {
            if (index != 0 || slot < 0 || slot >= owner._count)
            {
                return InvalidArgument;
            }

            value = owner._values[slot];
            return Vst3Vtable.SOk;
        }
    }

    /// <summary>
    /// <c>addPoint</c>: the host never needs it, and a plugin calling it would be describing a
    /// change to its own block. Refusing is the documented answer.
    /// </summary>
    private int OnAddPoint(IntPtr self, int sampleOffset, double value, out int index)
    {
        index = -1;
        return Vst3Vtable.KNotImplemented;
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

        Marshal.FreeHGlobal(_changesVtable);
        Marshal.FreeHGlobal(_queueVtable);
        Marshal.FreeHGlobal(_changesObject);
        Marshal.FreeHGlobal(_queues);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetParameterCountFn(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr GetParameterDataFn(IntPtr self, int index);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr AddParameterDataFn(IntPtr self, IntPtr id, out int index);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint GetParameterIdFn(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetPointCountFn(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int GetPointFn(IntPtr self, int index, out int sampleOffset, out double value);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int AddPointFn(IntPtr self, int sampleOffset, double value, out int index);
}
