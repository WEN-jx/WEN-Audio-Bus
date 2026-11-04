using System.Runtime.InteropServices;
using System.Text;

namespace WenAudioBus.Core.Plugins;

/// <summary>
/// The host side of <c>Vst::IMessage</c> and its <c>IAttributeList</c>: the objects a host hands a
/// plugin that asks its context for a message to send.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this exists.</b> JUCE-family plugins run a handshake the ABI allows but nothing forces:
/// the separately-created controller, once the host connects it to the component, asks the host
/// context for an <c>IMessage</c>, puts its own pointer in an attribute, and sends it to the
/// component — and only then does the component hand the controller its <c>AudioProcessor</c>, the
/// thing the controller's parameters and its whole editor are built from. A host whose context
/// answers "no such object" breaks the handshake silently: the controller keeps reporting zero
/// parameters and answers <c>createView</c> with null, which reads as "this plugin has no
/// interface" in every list the host shows.
/// </para>
/// <para>
/// The message holds: a message id (an ANSI string), and a list of attributes keyed by ANSI
/// string. Only what the handshake needs is measured — id, int, string, binary — but every method
/// of the ABI is implemented, so a plugin asking for something else gets an answer rather than a
/// call into unmapped memory.
/// </para>
/// <para>
/// The layout is the same real native object as <see cref="ManagedComponentHandler"/>. The
/// attributes list is a second object with its own vtable; the message's <c>getAttributes</c>
/// hands out its pointer.
/// </para>
/// </remarks>
internal sealed class ManagedVstMessage : IDisposable
{
    private const int MessageSlots = 6;    // FUnknown 3 + getMessageID, setMessageID, getAttributes
    private const int AttributeSlots = 11; // FUnknown 3 + setInt..getBinary

    // ---- message vtable delegates ---------------------------------------------------------------
    private readonly QueryInterfaceFn _messageQueryInterface;
    private readonly AddRefFn _messageAddRef;
    private readonly ReleaseFn _messageRelease;
    private readonly GetMessageIdFn _getMessageId;
    private readonly SetMessageIdFn _setMessageId;
    private readonly GetAttributesFn _getAttributes;

    // ---- attribute vtable delegates -------------------------------------------------------------
    private readonly QueryInterfaceFn _attributesQueryInterface;
    private readonly AddRefFn _attributesAddRef;
    private readonly ReleaseFn _attributesRelease;
    private readonly AttributesSetIntFn _attributesSetInt;
    private readonly AttributesGetIntFn _attributesGetInt;
    private readonly AttributesSetFloatFn _attributesSetFloat;
    private readonly AttributesGetFloatFn _attributesGetFloat;
    private readonly AttributesSetStringFn _attributesSetString;
    private readonly AttributesGetStringFn _attributesGetString;
    private readonly AttributesSetBinaryFn _attributesSetBinary;
    private readonly AttributesGetBinaryFn _attributesGetBinary;

    private readonly IntPtr _messageVtable;
    private readonly IntPtr _messageObject;
    private readonly IntPtr _attributesVtable;
    private readonly IntPtr _attributesObject;
    private GCHandle _selfHandle;

    private IntPtr _messageIdPointer;
    private readonly Dictionary<string, long> _ints = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _floats = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _strings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _binaries = new(StringComparer.Ordinal);
    private readonly List<IntPtr> _stringBuffers = [];

    private bool _disposed;

    public ManagedVstMessage()
    {
        _messageQueryInterface = OnMessageQueryInterface;
        _messageAddRef = OnAddRef;
        _messageRelease = OnRelease;
        _getMessageId = OnGetMessageId;
        _setMessageId = OnSetMessageId;
        _getAttributes = OnGetAttributes;

        _attributesQueryInterface = OnAttributesQueryInterface;
        _attributesAddRef = OnAddRef;
        _attributesRelease = OnRelease;
        _attributesSetInt = OnAttributesSetInt;
        _attributesGetInt = OnAttributesGetInt;
        _attributesSetFloat = OnAttributesSetFloat;
        _attributesGetFloat = OnAttributesGetFloat;
        _attributesSetString = OnAttributesSetString;
        _attributesGetString = OnAttributesGetString;
        _attributesSetBinary = OnAttributesSetBinary;
        _attributesGetBinary = OnAttributesGetBinary;

        GC.KeepAlive(_messageQueryInterface);
        GC.KeepAlive(_getMessageId);
        GC.KeepAlive(_setMessageId);
        GC.KeepAlive(_getAttributes);
        GC.KeepAlive(_attributesQueryInterface);
        GC.KeepAlive(_attributesSetInt);
        GC.KeepAlive(_attributesGetInt);
        GC.KeepAlive(_attributesSetFloat);
        GC.KeepAlive(_attributesGetFloat);
        GC.KeepAlive(_attributesSetString);
        GC.KeepAlive(_attributesGetString);
        GC.KeepAlive(_attributesSetBinary);
        GC.KeepAlive(_attributesGetBinary);

        _messageVtable = Marshal.AllocHGlobal(MessageSlots * IntPtr.Size);
        Marshal.WriteIntPtr(_messageVtable, 0 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_messageQueryInterface));
        Marshal.WriteIntPtr(_messageVtable, 1 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_messageAddRef));
        Marshal.WriteIntPtr(_messageVtable, 2 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_messageRelease));
        Marshal.WriteIntPtr(_messageVtable, 3 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_getMessageId));
        Marshal.WriteIntPtr(_messageVtable, 4 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_setMessageId));
        Marshal.WriteIntPtr(_messageVtable, 5 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_getAttributes));

        _attributesVtable = Marshal.AllocHGlobal(AttributeSlots * IntPtr.Size);
        Marshal.WriteIntPtr(_attributesVtable, 0 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_attributesQueryInterface));
        Marshal.WriteIntPtr(_attributesVtable, 1 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_attributesAddRef));
        Marshal.WriteIntPtr(_attributesVtable, 2 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_attributesRelease));
        Marshal.WriteIntPtr(_attributesVtable, 3 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_attributesSetInt));
        Marshal.WriteIntPtr(_attributesVtable, 4 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_attributesGetInt));
        Marshal.WriteIntPtr(_attributesVtable, 5 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_attributesSetFloat));
        Marshal.WriteIntPtr(_attributesVtable, 6 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_attributesGetFloat));
        Marshal.WriteIntPtr(_attributesVtable, 7 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_attributesSetString));
        Marshal.WriteIntPtr(_attributesVtable, 8 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_attributesGetString));
        Marshal.WriteIntPtr(_attributesVtable, 9 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_attributesSetBinary));
        Marshal.WriteIntPtr(_attributesVtable, 10 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_attributesGetBinary));

        _messageObject = Marshal.AllocHGlobal(2 * IntPtr.Size);
        Marshal.WriteIntPtr(_messageObject, 0, _messageVtable);

        _attributesObject = Marshal.AllocHGlobal(2 * IntPtr.Size);
        Marshal.WriteIntPtr(_attributesObject, 0, _attributesVtable);

        _selfHandle = GCHandle.Alloc(this, GCHandleType.Normal);
        Marshal.WriteIntPtr(_messageObject, IntPtr.Size, GCHandle.ToIntPtr(_selfHandle));
        Marshal.WriteIntPtr(_attributesObject, IntPtr.Size, GCHandle.ToIntPtr(_selfHandle));
    }

    /// <summary>The pointer to hand out as the <c>IMessage</c>.</summary>
    public IntPtr Pointer => _messageObject;

    private static ManagedVstMessage FromSelf(IntPtr self)
    {
        var handle = Marshal.ReadIntPtr(self, IntPtr.Size);
        return (ManagedVstMessage)GCHandle.FromIntPtr(handle).Target!;
    }

    private static string? ReadAnsi(IntPtr pointer)
    {
        if (pointer == IntPtr.Zero)
        {
            return null;
        }

        var length = 0;
        while (Marshal.ReadByte(pointer, length) != 0 && length < 1024)
        {
            length++;
        }

        var bytes = new byte[length];
        Marshal.Copy(pointer, bytes, 0, length);
        return Encoding.UTF8.GetString(bytes);
    }

    private int OnMessageQueryInterface(IntPtr self, IntPtr interfaceId, out IntPtr result)
    {
        result = IntPtr.Zero;

        if (interfaceId == IntPtr.Zero)
        {
            return Vst3Vtable.ENoInterface;
        }

        var requested = new byte[Vst3Layout.TuidBytes];
        Marshal.Copy(interfaceId, requested, 0, Vst3Layout.TuidBytes);

        if (requested.AsSpan().SequenceEqual(Vst3InterfaceIds.FUnknown)
            || requested.AsSpan().SequenceEqual(Vst3InterfaceIds.IMessage))
        {
            result = self;
            return Vst3Vtable.SOk;
        }

        return Vst3Vtable.ENoInterface;
    }

    private int OnAttributesQueryInterface(IntPtr self, IntPtr interfaceId, out IntPtr result)
    {
        result = IntPtr.Zero;

        if (interfaceId == IntPtr.Zero)
        {
            return Vst3Vtable.ENoInterface;
        }

        var requested = new byte[Vst3Layout.TuidBytes];
        Marshal.Copy(interfaceId, requested, 0, Vst3Layout.TuidBytes);

        if (requested.AsSpan().SequenceEqual(Vst3InterfaceIds.FUnknown)
            || requested.AsSpan().SequenceEqual(Vst3InterfaceIds.IAttributeList))
        {
            result = self;
            return Vst3Vtable.SOk;
        }

        return Vst3Vtable.ENoInterface;
    }

    private uint OnAddRef(IntPtr self) => 1;

    private uint OnRelease(IntPtr self) => 0;

    private IntPtr OnGetMessageId(IntPtr self) => FromSelf(self)._messageIdPointer;

    private void OnSetMessageId(IntPtr self, IntPtr id)
    {
        var message = FromSelf(self);

        if (message._messageIdPointer != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(message._messageIdPointer);
            message._messageIdPointer = IntPtr.Zero;
        }

        var text = ReadAnsi(id);
        if (text is not null)
        {
            message._messageIdPointer = Marshal.StringToHGlobalAnsi(text);
        }
    }

    private IntPtr OnGetAttributes(IntPtr self) => FromSelf(self)._attributesObject;

    // ---- the attribute list ---------------------------------------------------------------------

    private int OnAttributesSetInt(IntPtr self, IntPtr id, long value)
    {
        var key = ReadAnsi(id);
        if (key is null)
        {
            return Vst3Vtable.EInvalidArg;
        }

        FromSelf(self)._ints[key] = value;
        return Vst3Vtable.SOk;
    }

    private int OnAttributesGetInt(IntPtr self, IntPtr id, out long value)
    {
        value = 0;

        var key = ReadAnsi(id);
        if (key is null)
        {
            return Vst3Vtable.EInvalidArg;
        }

        if (!FromSelf(self)._ints.TryGetValue(key, out value))
        {
            return Vst3Vtable.ENoInterface;
        }

        return Vst3Vtable.SOk;
    }

    private int OnAttributesSetFloat(IntPtr self, IntPtr id, double value)
    {
        var key = ReadAnsi(id);
        if (key is null)
        {
            return Vst3Vtable.EInvalidArg;
        }

        FromSelf(self)._floats[key] = value;
        return Vst3Vtable.SOk;
    }

    private int OnAttributesGetFloat(IntPtr self, IntPtr id, out double value)
    {
        value = 0;

        var key = ReadAnsi(id);
        if (key is null)
        {
            return Vst3Vtable.EInvalidArg;
        }

        if (!FromSelf(self)._floats.TryGetValue(key, out value))
        {
            return Vst3Vtable.ENoInterface;
        }

        return Vst3Vtable.SOk;
    }

    private int OnAttributesSetString(IntPtr self, IntPtr id, IntPtr text)
    {
        var key = ReadAnsi(id);
        if (key is null)
        {
            return Vst3Vtable.EInvalidArg;
        }

        // The ABI's strings are UTF-16; the length is found the only way it can be.
        var units = new List<char>();
        if (text != IntPtr.Zero)
        {
            for (int i = 0; i < 4096; i++)
            {
                var unit = (char)Marshal.ReadInt16(text, 2 * i);
                if (unit == 0)
                {
                    break;
                }

                units.Add(unit);
            }
        }

        FromSelf(self)._strings[key] = new string(units.ToArray());
        return Vst3Vtable.SOk;
    }

    private int OnAttributesGetString(IntPtr self, IntPtr id, IntPtr text, uint sizeInBytes)
    {
        var key = ReadAnsi(id);
        if (key is null || text == IntPtr.Zero)
        {
            return Vst3Vtable.EInvalidArg;
        }

        if (!FromSelf(self)._strings.TryGetValue(key, out var value))
        {
            return Vst3Vtable.ENoInterface;
        }

        var capacity = (int)(sizeInBytes / 2);
        var written = 0;

        while (written < capacity - 1 && written < value.Length)
        {
            Marshal.WriteInt16(text, 2 * written, value[written]);
            written++;
        }

        if (capacity > 0)
        {
            Marshal.WriteInt16(text, 2 * written, 0);
        }

        return Vst3Vtable.SOk;
    }

    private int OnAttributesSetBinary(IntPtr self, IntPtr id, IntPtr data, uint sizeInBytes)
    {
        var key = ReadAnsi(id);
        if (key is null)
        {
            return Vst3Vtable.EInvalidArg;
        }

        var bytes = new byte[sizeInBytes];
        if (sizeInBytes > 0 && data != IntPtr.Zero)
        {
            Marshal.Copy(data, bytes, 0, (int)sizeInBytes);
        }

        FromSelf(self)._binaries[key] = bytes;
        return Vst3Vtable.SOk;
    }

    private int OnAttributesGetBinary(IntPtr self, IntPtr id, out IntPtr data, out uint sizeInBytes)
    {
        var message = FromSelf(self);
        data = IntPtr.Zero;
        sizeInBytes = 0;

        var key = ReadAnsi(id);
        if (key is null)
        {
            return Vst3Vtable.EInvalidArg;
        }

        if (!message._binaries.TryGetValue(key, out var bytes))
        {
            return Vst3Vtable.ENoInterface;
        }

        // The pointer has to stay valid until the next getBinary of the same id, so the buffer is
        // rooted in the message rather than handed out as a pinned managed array.
        var buffer = Marshal.AllocHGlobal(bytes.Length);
        if (bytes.Length > 0)
        {
            Marshal.Copy(bytes, 0, buffer, bytes.Length);
        }

        message._stringBuffers.Add(buffer);

        data = buffer;
        sizeInBytes = (uint)bytes.Length;
        return Vst3Vtable.SOk;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_messageIdPointer != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_messageIdPointer);
        }

        foreach (var buffer in _stringBuffers)
        {
            Marshal.FreeHGlobal(buffer);
        }

        if (_selfHandle.IsAllocated)
        {
            _selfHandle.Free();
        }

        Marshal.FreeHGlobal(_attributesVtable);
        Marshal.FreeHGlobal(_attributesObject);
        Marshal.FreeHGlobal(_messageVtable);
        Marshal.FreeHGlobal(_messageObject);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr GetMessageIdFn(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void SetMessageIdFn(IntPtr self, IntPtr id);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr GetAttributesFn(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int AttributesSetIntFn(IntPtr self, IntPtr id, long value);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int AttributesGetIntFn(IntPtr self, IntPtr id, out long value);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int AttributesSetFloatFn(IntPtr self, IntPtr id, double value);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int AttributesGetFloatFn(IntPtr self, IntPtr id, out double value);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int AttributesSetStringFn(IntPtr self, IntPtr id, IntPtr text);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int AttributesGetStringFn(IntPtr self, IntPtr id, IntPtr text, uint sizeInBytes);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int AttributesSetBinaryFn(IntPtr self, IntPtr id, IntPtr data, uint sizeInBytes);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int AttributesGetBinaryFn(IntPtr self, IntPtr id, out IntPtr data, out uint sizeInBytes);
}
