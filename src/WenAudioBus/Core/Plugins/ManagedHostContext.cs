using System.Runtime.InteropServices;

namespace WenAudioBus.Core.Plugins;

/// <summary>
/// The host context every VST3 host must pass to <c>IPluginBase::initialize</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this exists.</b> The product used to pass <c>null</c> as the context, and most plugins
/// tolerated it — which was exactly the problem: the ones that did not were indistinguishable from
/// plugins without editors. A controller that asks its context for anything (a host name, a
/// message factory) got nothing, and the measured result on this machine was a controller that
/// reported zero parameters, refused <c>setComponentState</c> and answered <c>createView</c> with
/// null: every symptom of a broken host wearing the face of a broken plugin.
/// </para>
/// <para>
/// <see cref="OnCreateInstance"/> hands out <c>Vst::IMessage</c> objects — the one thing a plugin
/// meaningfully asks a context for — and answers "no such object" for anything else, which is a
/// normal, documented answer a plugin can branch on. The alternative — a null object that answers
/// every question by crashing — is what passing no context at all really means.
/// </para>
/// <para>
/// The layout is the same real native object as <see cref="ManagedComponentHandler"/>: a vtable
/// pointer followed by a handle back to this instance, with the delegates rooted for the object's
/// life.
/// </para>
/// </remarks>
internal sealed class ManagedHostContext : IDisposable
{
    /// <summary>Slots: FUnknown has three, IHostApplication adds two.</summary>
    private const int VtableSlots = 5;

    /// <summary>String128 is 128 UTF-16 code units.</summary>
    private const int NameBytes = 128 * 2;

    private readonly QueryInterfaceFn _queryInterface;
    private readonly AddRefFn _addRef;
    private readonly ReleaseFn _release;
    private readonly HostGetNameFn _getName;
    private readonly HostCreateInstanceFn _createInstance;

    private readonly IntPtr _vtable;
    private readonly IntPtr _object;
    private GCHandle _selfHandle;

    private bool _disposed;

    public ManagedHostContext()
    {
        _queryInterface = OnQueryInterface;
        _addRef = OnAddRef;
        _release = OnRelease;
        _getName = OnGetName;
        _createInstance = OnCreateInstance;

        GC.KeepAlive(_queryInterface);
        GC.KeepAlive(_addRef);
        GC.KeepAlive(_release);
        GC.KeepAlive(_getName);
        GC.KeepAlive(_createInstance);

        _vtable = Marshal.AllocHGlobal(VtableSlots * IntPtr.Size);
        Marshal.WriteIntPtr(_vtable, 0 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_queryInterface));
        Marshal.WriteIntPtr(_vtable, 1 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_addRef));
        Marshal.WriteIntPtr(_vtable, 2 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_release));
        Marshal.WriteIntPtr(_vtable, 3 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_getName));
        Marshal.WriteIntPtr(_vtable, 4 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_createInstance));

        _object = Marshal.AllocHGlobal(2 * IntPtr.Size);
        Marshal.WriteIntPtr(_object, 0, _vtable);

        _selfHandle = GCHandle.Alloc(this, GCHandleType.Normal);
        Marshal.WriteIntPtr(_object, IntPtr.Size, GCHandle.ToIntPtr(_selfHandle));
    }

    /// <summary>The pointer to hand to <c>IPluginBase::initialize</c>.</summary>
    public IntPtr Pointer => _object;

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
            || requested.AsSpan().SequenceEqual(Vst3InterfaceIds.IHostApplication))
        {
            result = self;
            return Vst3Vtable.SOk;
        }

        return Vst3Vtable.ENoInterface;
    }

    private uint OnAddRef(IntPtr self) => 1;

    private uint OnRelease(IntPtr self) => 0;

    /// <summary>
    /// Writes the host's name, the way a plugin that says "designed for" or that guards its editor
    /// behind a host check reads it.
    /// </summary>
    private int OnGetName(IntPtr self, IntPtr name)
    {
        if (name == IntPtr.Zero)
        {
            return Vst3Vtable.EInvalidArg;
        }

        try
        {
            // String128: 128 UTF-16 code units, zero-filled past the text, so a plugin reading it
            // as a C string stops where the name ends.
            var bytes = new byte[NameBytes];
            var units = "WEN Audio Bus".ToCharArray();
            for (int i = 0; i < units.Length && i < 128; i++)
            {
                bytes[2 * i] = (byte)(units[i] & 0xFF);
                bytes[(2 * i) + 1] = (byte)(units[i] >> 8);
            }

            Marshal.Copy(bytes, 0, name, bytes.Length);
            return Vst3Vtable.SOk;
        }
        catch (Exception)
        {
            return Vst3Vtable.EFail;
        }
    }

    private int OnCreateInstance(IntPtr self, IntPtr classId, IntPtr interfaceId, out IntPtr obj)
    {
        obj = IntPtr.Zero;

        if (classId != IntPtr.Zero)
        {
            var requested = new byte[Vst3Layout.TuidBytes];
            Marshal.Copy(classId, requested, 0, Vst3Layout.TuidBytes);

            if (requested.AsSpan().SequenceEqual(Vst3InterfaceIds.IMessage))
            {
                // The one object this host has to offer. A plugin that asks for a message is
                // running a handshake — JUCE's controller introduces itself to its component this
                // way — and answering "no such object" here is how a whole plugin family lost its
                // editors while looking like plugins without any.
                var message = new ManagedVstMessage();
                _messages.Add(message);
                obj = message.Pointer;
                return Vst3Vtable.SOk;
            }
        }

        return Vst3Vtable.ENoInterface;
    }

    /// <summary>The messages handed out, rooted until the context goes away.</summary>
    private readonly List<ManagedVstMessage> _messages = [];

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        foreach (var message in _messages)
        {
            message.Dispose();
        }

        _messages.Clear();

        if (_selfHandle.IsAllocated)
        {
            _selfHandle.Free();
        }

        Marshal.FreeHGlobal(_vtable);
        Marshal.FreeHGlobal(_object);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int HostGetNameFn(IntPtr self, IntPtr name);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int HostCreateInstanceFn(IntPtr self, IntPtr classId, IntPtr interfaceId, out IntPtr obj);
}
