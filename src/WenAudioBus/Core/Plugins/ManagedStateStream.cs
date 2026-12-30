using System.Runtime.InteropServices;

namespace WenAudioBus.Core.Plugins;

/// <summary>
/// A host-side <c>IBStream</c> implemented in managed code.
/// </summary>
/// <remarks>
/// <para>
/// VST3 requires the <i>host</i> to supply a stream when it asks a plugin to serialise its state,
/// and there is no managed type that satisfies the ABI. Without one, <c>getState</c> and
/// <c>setState</c> cannot be exercised at all — the V2-0 audit had to record its state round-trip
/// test as <c>BLOCKED-BY-HARNESS</c> for exactly this reason. This closes that gap, which is what
/// makes "the plugin's preset is carried with the track" implementable rather than aspirational.
/// </para>
/// <para>
/// <b>The layout is a real native object.</b> A block of memory holds a vtable pointer followed
/// by a handle that leads back to this managed instance, and the vtable holds function pointers
/// to the <c>read</c>, <c>write</c>, <c>seek</c> and <c>tell</c> thunks below. The delegates are
/// rooted for the object's whole life, because a collected delegate leaves the vtable pointing at
/// freed code — a crash that only shows up under memory pressure, which is the worst kind.
/// </para>
/// <para>
/// The stream is intended for control-plane use only: reading and writing a preset allocates and
/// copies, and it is never touched from the audio thread.
/// </para>
/// </remarks>
internal sealed class ManagedStateStream : IDisposable
{
    /// <summary>The seek modes the ABI defines.</summary>
    private const int SeekSet = 0;
    private const int SeekCurrent = 1;
    private const int SeekEnd = 2;

    /// <summary>Slots: FUnknown has three, IBStream adds four.</summary>
    private const int VtableSlots = 7;

    private readonly QueryInterfaceFn _queryInterface;
    private readonly AddRefFn _addRef;
    private readonly ReleaseFn _release;
    private readonly StreamReadFn _read;
    private readonly StreamWriteFn _write;
    private readonly StreamSeekFn _seek;
    private readonly StreamTellFn _tell;

    private readonly IntPtr _vtable;
    private readonly IntPtr _object;
    private GCHandle _selfHandle;

    private byte[] _buffer;
    private long _length;
    private long _position;
    private bool _disposed;

    /// <param name="initial">Initial contents. A stream opened on a saved preset starts with it.</param>
    public ManagedStateStream(byte[]? initial = null)
    {
        _buffer = initial?.ToArray() ?? Array.Empty<byte>();
        _length = _buffer.LongLength;
        _position = 0;

        _queryInterface = OnQueryInterface;
        _addRef = OnAddRef;
        _release = OnRelease;
        _read = OnRead;
        _write = OnWrite;
        _seek = OnSeek;
        _tell = OnTell;

        // Root every thunk for the object's lifetime; the vtable holds raw pointers to them.
        GC.KeepAlive(_queryInterface);
        GC.KeepAlive(_addRef);
        GC.KeepAlive(_release);
        GC.KeepAlive(_read);
        GC.KeepAlive(_write);
        GC.KeepAlive(_seek);
        GC.KeepAlive(_tell);

        _vtable = Marshal.AllocHGlobal(VtableSlots * IntPtr.Size);
        Marshal.WriteIntPtr(_vtable, 0 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_queryInterface));
        Marshal.WriteIntPtr(_vtable, 1 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_addRef));
        Marshal.WriteIntPtr(_vtable, 2 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_release));
        Marshal.WriteIntPtr(_vtable, 3 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_read));
        Marshal.WriteIntPtr(_vtable, 4 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_write));
        Marshal.WriteIntPtr(_vtable, 5 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_seek));
        Marshal.WriteIntPtr(_vtable, 6 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_tell));

        _object = Marshal.AllocHGlobal(2 * IntPtr.Size);
        Marshal.WriteIntPtr(_object, 0, _vtable);

        _selfHandle = GCHandle.Alloc(this, GCHandleType.Normal);
        Marshal.WriteIntPtr(_object, IntPtr.Size, GCHandle.ToIntPtr(_selfHandle));
    }

    /// <summary>The pointer to hand to a plugin's <c>getState</c>/<c>setState</c>.</summary>
    public IntPtr Pointer => _object;

    /// <summary>How many bytes the stream currently holds.</summary>
    public long Length => _length;

    /// <summary>The current read/write cursor.</summary>
    public long Position => _position;

    /// <summary>A copy of everything written so far, excluding over-allocated capacity.</summary>
    public byte[] ToArray() => _length <= 0 ? Array.Empty<byte>() : _buffer.AsSpan(0, (int)_length).ToArray();

    private static ManagedStateStream FromSelf(IntPtr self)
    {
        var handle = Marshal.ReadIntPtr(self, IntPtr.Size);
        return (ManagedStateStream)GCHandle.FromIntPtr(handle).Target!;
    }

    private int OnQueryInterface(IntPtr self, IntPtr interfaceId, out IntPtr result)
    {
        result = IntPtr.Zero;

        var requested = new byte[Vst3Layout.TuidBytes];
        Marshal.Copy(interfaceId, requested, 0, Vst3Layout.TuidBytes);

        if (requested.AsSpan().SequenceEqual(Vst3InterfaceIds.IBStream)
            || requested.AsSpan().SequenceEqual(Vst3InterfaceIds.FUnknown))
        {
            result = self;
            OnAddRef(self);
            return Vst3Vtable.SOk;
        }

        return Vst3Vtable.ENoInterface;
    }

    private uint OnAddRef(IntPtr self)
    {
        // The stream is owned by the host, not reference-counted by the plugin. Reporting a
        // constant is safe and avoids a plugin that releases twice destroying a live object.
        return 1;
    }

    private uint OnRelease(IntPtr self)
    {
        return 0;
    }

    private int OnRead(IntPtr self, IntPtr destination, int numBytes, IntPtr numBytesRead)
    {
        var stream = FromSelf(self);
        long available = stream._length - stream._position;
        int count = (int)Math.Clamp(available, 0, numBytes);

        if (count > 0)
        {
            Marshal.Copy(stream._buffer, (int)stream._position, destination, count);
            stream._position += count;
        }

        if (numBytesRead != IntPtr.Zero)
        {
            Marshal.WriteInt32(numBytesRead, count);
        }

        return Vst3Vtable.SOk;
    }

    private int OnWrite(IntPtr self, IntPtr source, int numBytes, IntPtr numBytesWritten)
    {
        var stream = FromSelf(self);

        if (numBytes < 0)
        {
            return Vst3Vtable.KNotImplemented;
        }

        long end = stream._position + numBytes;
        if (end > stream._buffer.LongLength)
        {
            // Grow to a power-of-two-ish size so a plugin that writes in small pieces does not
            // reallocate on every call.
            long capacity = Math.Max(end, stream._buffer.LongLength * 2);
            capacity = Math.Max(capacity, 1024);
            var grown = new byte[capacity];
            Array.Copy(stream._buffer, grown, stream._buffer.Length);
            stream._buffer = grown;
        }

        Marshal.Copy(source, stream._buffer, (int)stream._position, numBytes);
        stream._position = end;
        if (end > stream._length)
        {
            stream._length = end;
        }

        if (numBytesWritten != IntPtr.Zero)
        {
            Marshal.WriteInt32(numBytesWritten, numBytes);
        }

        return Vst3Vtable.SOk;
    }

    private int OnSeek(IntPtr self, long position, int mode, IntPtr result)
    {
        var stream = FromSelf(self);

        long target = mode switch
        {
            SeekSet => position,
            SeekCurrent => stream._position + position,
            SeekEnd => stream._length + position,
            _ => stream._position,
        };

        if (target < 0)
        {
            target = 0;
        }

        stream._position = target;

        if (result != IntPtr.Zero)
        {
            Marshal.WriteInt64(result, target);
        }

        return Vst3Vtable.SOk;
    }

    private int OnTell(IntPtr self, IntPtr position)
    {
        var stream = FromSelf(self);
        if (position != IntPtr.Zero)
        {
            Marshal.WriteInt64(position, stream._position);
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
        _buffer = Array.Empty<byte>();
        _length = 0;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int StreamReadFn(IntPtr self, IntPtr buffer, int numBytes, IntPtr numBytesRead);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int StreamWriteFn(IntPtr self, IntPtr buffer, int numBytes, IntPtr numBytesWritten);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int StreamSeekFn(IntPtr self, long position, int mode, IntPtr result);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int StreamTellFn(IntPtr self, IntPtr position);
}
