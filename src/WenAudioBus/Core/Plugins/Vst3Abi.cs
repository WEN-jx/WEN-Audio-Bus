using System.Runtime.InteropServices;

namespace WenAudioBus.Core.Plugins;

// ============================================================================
//  Vst3Abi.cs — the host-side VST3 binary interface, written by hand.
//
//  VST3 is NOT COM. An interface is a pointer to a pointer to an array of
//  function pointers, calls use the platform calling convention, and there is
//  no registry, no class object and no HRESULT contract beyond "0 means S_OK".
//  Every slot index below is annotated with the method it addresses so the
//  whole layer can be diffed against the published interface order by eye.
//
//  This file is the V2-3 successor of E:\V2Lab\src\Vst3Probe\Vst3Abi.cs. The
//  prototype proved the slot order, the argument marshalling, the FUID
//  encoding and the host-side IBStream against a plugin written from the same
//  header. What changes here is that the layer is now product code: it is
//  expected to face plugins nobody wrote a header for, so every read is
//  defensive and every failure is reported rather than thrown.
//
//  A NOTE ON THE IIDs. Two different encodings of the same interface id
//  circulate, because the prototype's first draft used the 8E102FA9... form
//  for IAudioProcessor while the V2-0 audit used 42043F99... for the same
//  interface, and both were accepted by different code paths. The audit's
//  forms are used here (they are the ones the closed loop verified end to end
//  against a real plugin), and Vst3InterfaceIds carries both so a future
//  correction is a data change rather than a rewrite.
// ============================================================================

/// <summary>The fixed-layout structures the VST3 interface passes across the boundary.</summary>
/// <remarks>
/// Every struct here is declared with an explicit layout that matches the published C++
/// declaration field for field. A field added, removed or reordered silently corrupts the ABI,
/// so each one carries the layout it is mirroring.
/// </remarks>
internal static class Vst3Layout
{
    /// <summary>Bytes reserved for a fixed-size ASCII string field.</summary>
    public const int String64 = 64;

    /// <summary>Bytes reserved for a fixed-size ASCII string field.</summary>
    public const int String128 = 128;

    /// <summary>Bytes reserved for a fixed-size ASCII string field.</summary>
    public const int String256 = 256;

    /// <summary>Characters in a VST3 <c>String128</c>.</summary>
    public const int Utf16Chars = 128;

    /// <summary>Bytes in a VST3 <c>String128</c>.</summary>
    public const int Utf16Bytes = Utf16Chars * 2;

    /// <summary>Bytes in a TUID/FUID class or interface identifier.</summary>
    public const int TuidBytes = 16;
}

[StructLayout(LayoutKind.Sequential)]
internal struct PFactoryInfoAbi
{
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = Vst3Layout.String64)]
    public byte[] Vendor;

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = Vst3Layout.String256)]
    public byte[] Url;

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = Vst3Layout.String128)]
    public byte[] Email;

    public int Flags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct PClassInfoAbi
{
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = Vst3Layout.TuidBytes)]
    public byte[] ClassId;

    public int Cardinality;

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
    public byte[] Category;

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
    public byte[] Name;
}

/// <summary>
/// VST3 <c>PClassInfo2</c> returned by <c>IPluginFactory2::getClassInfo2</c>, carrying
/// pipe-separated <c>SubCategories</c> such as <c>"Fx|EQ"</c> or <c>"Fx|Dynamics|Compressor"</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PClassInfo2Abi
{
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = Vst3Layout.TuidBytes)]
    public byte[] ClassId;

    public int Cardinality;

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
    public byte[] Category;

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = Vst3Layout.String64)]
    public byte[] Name;

    public uint ClassFlags;

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = Vst3Layout.String128)]
    public byte[] SubCategories;

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = Vst3Layout.String64)]
    public byte[] Vendor;

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = Vst3Layout.String64)]
    public byte[] Version;

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = Vst3Layout.String64)]
    public byte[] SdkVersion;
}

[StructLayout(LayoutKind.Sequential)]
internal struct BusInfoAbi
{
    /// <summary>128 UTF-16 characters, i.e. 256 bytes, not 256 characters.</summary>
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = Vst3Layout.Utf16Bytes)]
    public byte[] Name;

    public int BusType;
    public int Flags;
    public int ChannelCount;
    public int Direction;
    public ulong ChannelMask;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ProcessSetupAbi
{
    public int ProcessMode;
    public int SymbolicSampleSize;
    public int MaxSamplesPerBlock;
    public double SampleRate;
}

[StructLayout(LayoutKind.Sequential)]
internal struct AudioBusBuffersAbi
{
    public int NumChannels;
    public ulong SilenceFlags;

    /// <summary>The <c>float**</c> arm of the union. The <c>double**</c> arm shares the offset.</summary>
    public IntPtr ChannelBuffers32;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ProcessDataAbi
{
    public int ProcessMode;
    public int SymbolicSampleSize;
    public int NumSamples;
    public int NumInputs;
    public int NumOutputs;
    public IntPtr Inputs;
    public IntPtr Outputs;
    public IntPtr InputParameterChanges;
    public IntPtr OutputParameterChanges;
    public IntPtr InputEvents;
    public IntPtr OutputEvents;
    public IntPtr ProcessContext;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ParameterInfoAbi
{
    public uint Id;

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = Vst3Layout.Utf16Bytes)]
    public byte[] Title;

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = Vst3Layout.Utf16Bytes)]
    public byte[] ShortTitle;

    [MarshalAs(UnmanagedType.ByValArray, SizeConst = Vst3Layout.Utf16Bytes)]
    public byte[] Units;

    public int StepCount;
    public double DefaultNormalizedValue;
    public int UnitId;
    public int Flags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct ViewRectAbi
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
}

/// <summary>
/// The interface identifiers the host needs, in the byte form the ABI actually compares.
/// </summary>
/// <remarks>
/// A TUID is four 32-bit words, each stored little-endian. Writing them as hex literals hides
/// that, so <see cref="Tuid"/> builds them from the four words and the values stay readable
/// against the SDK headers.
/// </remarks>
internal static class Vst3InterfaceIds
{
    /// <summary>The base interface every VST3 object answers to.</summary>
    public static readonly byte[] FUnknown = Tuid.From(0x00000000, 0x00000000, 0xC0000000, 0x00000046);

    public static readonly byte[] IPluginBase = Tuid.From(0x22888DDB, 0x156E45AE, 0x8358B348, 0x08190625);

    public static readonly byte[] IComponent = Tuid.From(0xE831FF31, 0xF2D54301, 0x928EBBEE, 0x25697802);

    public static readonly byte[] IAudioProcessor = Tuid.From(0x42043F99, 0xB7DA453C, 0xA569E79D, 0x9AAEC33D);

    public static readonly byte[] IEditController = Tuid.From(0xDCD7BBE3, 0x7742448D, 0xA874AACC, 0x979C759E);

    public static readonly byte[] IPluginFactory = Tuid.From(0x7A4D811C, 0x52114A1F, 0xAED9D2EE, 0x0B43BF9F);

    /// <summary>Extended factory exposing <c>getClassInfo2</c> with VST3 subcategories (slot 6).</summary>
    public static readonly byte[] IPluginFactory2 = Tuid.From(0x0007B650, 0xF24B4C0B, 0xA464EDB9, 0xF00B2ABB);

    public static readonly byte[] IBStream = Tuid.From(0xC3BF6EA2, 0x30994752, 0x9B6BF990, 0x1EE33E9B);

    public static readonly byte[] IPlugView = Tuid.From(0x5BC32507, 0xD06049EA, 0xA6151B52, 0x2B755B29);

    /// <summary>
    /// The context a host passes to <c>IPluginBase::initialize</c>. Values from the SDK's
    /// <c>ivsthostapplication.h</c>: 58E595CC-DB2D4969-8B6AAF8C-36A664E5.
    /// </summary>
    public static readonly byte[] IHostApplication = Tuid.From(0x58E595CC, 0xDB2D4969, 0x8B6AAF8C, 0x36A664E5);

    /// <summary>
    /// A message a plugin asks the host context for. Values from the SDK's <c>ivstmessage.h</c>:
    /// 936F033B-C6C047DB-BB0882F8-13C1E613.
    /// </summary>
    public static readonly byte[] IMessage = Tuid.From(0x936F033B, 0xC6C047DB, 0xBB0882F8, 0x13C1E613);

    /// <summary>
    /// The attribute list an <see cref="IMessage"/> carries. Values from the SDK's
    /// <c>ivstattributes.h</c>: 1E5F0AEB-CC7F4533-A2544011-38AD5EE4.
    /// </summary>
    public static readonly byte[] IAttributeList = Tuid.From(0x1E5F0AEB, 0xCC7F4533, 0xA2544011, 0x38AD5EE4);

    /// <summary>
    /// The callback a view uses to ask the host for room. Passed to <c>IPlugView::setFrame</c>.
    /// </summary>
    /// <remarks>
    /// A view is entitled to call <c>resizeView</c> from inside <c>attached</c>, so this object has
    /// to exist before the view is attached. Without it a plugin that sizes itself calls through a
    /// null frame — the modern editors that build their layout that way show nothing at all.
    /// </remarks>
    public static readonly byte[] IPlugFrame = Tuid.From(0x367FAF01, 0xAFA94693, 0x8D4DA2A0, 0xED0882A3);

    /// <summary>
    /// The handler a controller talks back to. The host must supply one before the controller is
    /// used; without it several plugins on this machine refuse to build their editor at all.
    /// </summary>
    /// <remarks>
    /// <b>The value is the one in the SDK header, and it used to be a different one.</b> The four
    /// words here read <c>0x93A0BEA0, 0x3F5D4B5E, 0x8B7E4A0E, 0x1B4E6E7F</c> — plausible-looking,
    /// and matching nothing. A plugin asks the host object <c>queryInterface(IComponentHandler)</c>
    /// before it calls it, so the wrong id made every controller conclude the host had no handler:
    /// no <c>performEdit</c> ever arrived, and the plugin's own window was editing a value the
    /// host never learned about. It fails silently by construction — the plugin does not report a
    /// missing handler, it just behaves as if it were running without a host.
    /// </remarks>
    public static readonly byte[] IComponentHandler = Tuid.From(0x93A0BEA3, 0x0BD045DB, 0x8E890B0C, 0xC1E46AC6);

    /// <summary>The per-block parameter changes a processor reads from <c>ProcessData</c>.</summary>
    public static readonly byte[] IParameterChanges = Tuid.From(0xA4779663, 0x0BB64A56, 0xB44384A8, 0x466FEB9D);

    /// <summary>One parameter's points inside <see cref="IParameterChanges"/>.</summary>
    public static readonly byte[] IParamValueQueue = Tuid.From(0x01263A18, 0xED074F6F, 0x98C9D356, 0x4686F9BA);

    /// <summary>
    /// The link between a component and a separate controller. The ABI requires the host to connect
    /// the two; an unconnected pair still processes audio, but the controller's editor is built on
    /// state the connection carries, and plugins answer <c>createView</c> with null without it.
    /// </summary>
    public static readonly byte[] IConnectionPoint = Tuid.From(0x70A4156F, 0x6E6E4026, 0x989148BF, 0xAA60D8D1);
}

/// <summary>Builds and formats TUIDs — the 16-byte identifiers VST3 uses for classes and interfaces.</summary>
internal static class Tuid
{
    /// <summary>Builds the 16 bytes a VST3 interface compares against.</summary>
    /// <remarks>
    /// <para>
    /// The four words are the ones the SDK's <c>DECLARE_CLASS_IID</c> names, but the byte layout
    /// is the Windows GUID layout the SDK uses when <c>COM_COMPATIBLE</c> is defined (it is, on
    /// Windows): the first word little-endian, the two 16-bit halves of the second word
    /// little-endian, and the third and fourth words big-endian.
    /// </para>
    /// <para>
    /// <b>Writing all four words little-endian — what this method used to do — produces an id no
    /// plugin matches.</b> A native plugin answered <c>kNoInterface</c> to every
    /// <c>queryInterface(IPluginFactory)</c>, so the scanner reported "factory does not implement
    /// IPluginFactory" for all 70 modules on a machine with 70 installed, and none could be added
    /// to a chain. The rule above is not taken on faith: <c>probe --qi</c> offered real plugins
    /// both layouts and only the GUID layout was accepted.
    /// </para>
    /// </remarks>
    public static byte[] From(uint d1, uint d2, uint d3, uint d4)
    {
        var bytes = new byte[Vst3Layout.TuidBytes];
        WriteLittleEndian(bytes, 0, d1);
        WriteLittleEndian16(bytes, 4, (ushort)(d2 >> 16));
        WriteLittleEndian16(bytes, 6, (ushort)(d2 & 0xFFFF));
        WriteBigEndian(bytes, 8, d3);
        WriteBigEndian(bytes, 12, d4);
        return bytes;
    }

    /// <summary>Render a class id as the 32-character hex form the SDK prints (byte order).</summary>
    public static string ToPlainString(byte[]? tuid)
    {
        if (tuid is null || tuid.Length < Vst3Layout.TuidBytes)
        {
            return string.Empty;
        }

        var text = new System.Text.StringBuilder(Vst3Layout.TuidBytes * 2);
        for (int index = 0; index < Vst3Layout.TuidBytes; index++)
        {
            text.Append(tuid[index].ToString("X2"));
        }

        return text.ToString();
    }

    /// <summary>Render a class id in the dashed 8-4-4-4-8 form some hosts display.</summary>
    public static string ToDashedString(byte[]? tuid)
    {
        var plain = ToPlainString(tuid);
        if (plain.Length != 32)
        {
            return plain;
        }

        return $"{plain[..8]}-{plain[8..12]}-{plain[12..16]}-{plain[16..20]}-{plain[20..]}";
    }

    /// <summary>Parse the 32-character hex form printed by the SDK into bytes, or <c>null</c>.</summary>
    public static byte[]? FromPlainString(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var cleaned = text.Replace("-", string.Empty, StringComparison.Ordinal);
        if (cleaned.Length != Vst3Layout.TuidBytes * 2)
        {
            return null;
        }

        var bytes = new byte[Vst3Layout.TuidBytes];
        for (int index = 0; index < Vst3Layout.TuidBytes; index++)
        {
            if (!byte.TryParse(cleaned.AsSpan(index * 2, 2),
                               System.Globalization.NumberStyles.HexNumber,
                               System.Globalization.CultureInfo.InvariantCulture,
                               out bytes[index]))
            {
                return null;
            }
        }

        return bytes;
    }

    /// <summary>Read a NUL-terminated fixed-width ASCII field.</summary>
    public static string ReadFixedAscii(byte[]? raw)
    {
        if (raw is null || raw.Length == 0)
        {
            return string.Empty;
        }

        int length = Array.IndexOf(raw, (byte)0);
        if (length < 0)
        {
            length = raw.Length;
        }

        return System.Text.Encoding.ASCII.GetString(raw, 0, length);
    }

    /// <summary>Read a NUL-terminated fixed-width UTF-16 field.</summary>
    public static string ReadFixedUtf16(byte[]? raw)
    {
        if (raw is null || raw.Length < 2)
        {
            return string.Empty;
        }

        var text = System.Text.Encoding.Unicode.GetString(raw);
        int end = text.IndexOf('\0');
        return end < 0 ? text : text[..end];
    }

    private static void WriteLittleEndian(byte[] target, int offset, uint value)
    {
        target[offset + 0] = (byte)(value & 0xFF);
        target[offset + 1] = (byte)((value >> 8) & 0xFF);
        target[offset + 2] = (byte)((value >> 16) & 0xFF);
        target[offset + 3] = (byte)((value >> 24) & 0xFF);
    }

    private static void WriteLittleEndian16(byte[] target, int offset, ushort value)
    {
        target[offset + 0] = (byte)(value & 0xFF);
        target[offset + 1] = (byte)((value >> 8) & 0xFF);
    }

    private static void WriteBigEndian(byte[] target, int offset, uint value)
    {
        target[offset + 0] = (byte)((value >> 24) & 0xFF);
        target[offset + 1] = (byte)((value >> 16) & 0xFF);
        target[offset + 2] = (byte)((value >> 8) & 0xFF);
        target[offset + 3] = (byte)(value & 0xFF);
    }
}

// ------------------------------------------------------------------ delegates
//
// The slot index each delegate addresses is in its comment. They are grouped by
// interface so a wrong index can only ever be a wrong index inside the right
// interface, which is the failure mode that produces plausible-looking audio
// rather than an immediate crash.

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int QueryInterfaceFn(IntPtr self, IntPtr iid, out IntPtr obj);          // FUnknown [0]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate uint AddRefFn(IntPtr self);                                             // FUnknown [1]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate uint ReleaseFn(IntPtr self);                                            // FUnknown [2]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int InitializeFn(IntPtr self, IntPtr context);                          // IPluginBase [3]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int TerminateFn(IntPtr self);                                           // IPluginBase [4]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int GetControllerClassIdFn(IntPtr self, IntPtr classId);                // IComponent [5]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int SetIoModeFn(IntPtr self, int mode);                                 // IComponent [6]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int GetBusCountFn(IntPtr self, int mediaType, int direction);           // IComponent [7]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int GetBusInfoFn(IntPtr self, int mediaType, int direction, int index, IntPtr info); // [8]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int GetRoutingInfoFn(IntPtr self, IntPtr inInfo, IntPtr outInfo);       // IComponent [9]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int ActivateBusFn(IntPtr self, int mediaType, int direction, int index, byte state); // [10]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int SetActiveFn(IntPtr self, byte state);                               // IComponent [11]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int ComponentSetStateFn(IntPtr self, IntPtr stream);                    // IComponent [12]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int ComponentGetStateFn(IntPtr self, IntPtr stream);                    // IComponent [13]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int SetBusArrangementsFn(IntPtr self, IntPtr inputs, int numInputs,
                                           IntPtr outputs, int numOutputs);               // IAudioProcessor [3]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int GetBusArrangementFn(IntPtr self, int direction, int index, IntPtr arrangement); // [4]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int CanProcessSampleSizeFn(IntPtr self, int symbolicSampleSize);        // IAudioProcessor [5]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate uint GetLatencySamplesFn(IntPtr self);                                  // IAudioProcessor [6]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int SetupProcessingFn(IntPtr self, IntPtr setup);                       // IAudioProcessor [7]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int SetProcessingFn(IntPtr self, byte state);                           // IAudioProcessor [8]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int ProcessFn(IntPtr self, IntPtr data);                                // IAudioProcessor [9]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate uint GetTailSamplesFn(IntPtr self);                                     // IAudioProcessor [10]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int ControllerSetComponentStateFn(IntPtr self, IntPtr stream);          // IEditController [5]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int ControllerSetStateFn(IntPtr self, IntPtr stream);                   // IEditController [6]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int ControllerGetStateFn(IntPtr self, IntPtr stream);                   // IEditController [7]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int GetParameterCountFn(IntPtr self);                                   // IEditController [8]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int GetParameterInfoFn(IntPtr self, int index, IntPtr info);            // IEditController [9]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate double GetParamNormalizedFn(IntPtr self, uint id);                      // IEditController [14]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int SetParamNormalizedFn(IntPtr self, uint id, double value);           // IEditController [15]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int SetComponentHandlerFn(IntPtr self, IntPtr handler);                 // IEditController [16]

/// <summary>
/// <c>IEditController::createView</c>, called in a shape both of its signatures accept.
/// </summary>
/// <remarks>
/// <para>
/// <b>The method changed signature and kept its vtable slot.</b> Up to SDK 3.6.13 it was
/// <c>tresult createView (FIDString name, IPlugView** view)</c> — the pointer came back through
/// the second argument and the return value said whether it worked. From 3.6.14 it is
/// <c>IPlugView* createView (FIDString name)</c>, returning the pointer itself.
/// </para>
/// <para>
/// Calling the old one as if it were the new one is silent and total: the plugin writes its view
/// into an argument that was never passed, and answers <c>kResultOk</c>, which is zero — so the
/// host sees "null view" and falls back to a parameter list for a plugin that has a perfectly
/// good editor. That is what every plugin from one vendor did, and it is why the whole bundle
/// looked like it had no interface.
/// </para>
/// <para>
/// Passing both arguments and reading both answers covers the two cases at once. An implementation
/// of the new signature ignores the extra argument and returns the pointer; an implementation of
/// the old one writes the pointer into it and returns a status. Neither is disturbed by being
/// called this way, and no guess about the plugin's SDK version is needed.
/// </para>
/// </remarks>
[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate IntPtr CreateViewFn(IntPtr self, IntPtr name, out IntPtr view);           // IEditController [17]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int ConnectFn(IntPtr self, IntPtr other);                               // IConnectionPoint [3]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int GetFactoryInfoFn(IntPtr self, IntPtr info);                         // IPluginFactory [3]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int CountClassesFn(IntPtr self);                                        // IPluginFactory [4]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int GetClassInfoFn(IntPtr self, int index, IntPtr info);                // IPluginFactory [5]

/// <summary>
/// <c>IPluginFactory::createInstance</c>: <c>(FIDString cid, FIDString iid, void** obj)</c>.
/// </summary>
/// <remarks>
/// Both ids arrive as <b>NUL-terminated ASCII strings</b> in the canonical dash-free 32-character
/// form, and there is no class-index argument. An earlier draft of this layer modelled the call as
/// <c>(int classIndex, byte* cid, byte* iid, void** obj)</c> — a different function. The argument
/// count alone made every instantiation return <c>0xFFFFFFFF</c>, which is exactly the failure a
/// wrong ABI produces: the plugin read a string pointer from the wrong register and rejected it.
/// </remarks>
[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int CreateInstanceFn(IntPtr self, IntPtr classId, IntPtr interfaceId, out IntPtr obj); // [6]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int IsPlatformTypeSupportedFn(IntPtr self, IntPtr type);                // IPlugView [3]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int ViewAttachedFn(IntPtr self, IntPtr parent, IntPtr type);            // IPlugView [4]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int ViewRemovedFn(IntPtr self);                                         // IPlugView [5]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int ViewGetSizeFn(IntPtr self, IntPtr rect);                            // IPlugView [9]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int ViewOnSizeFn(IntPtr self, IntPtr rect);                             // IPlugView [10]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int ViewCanResizeFn(IntPtr self);                                       // IPlugView [13]

/// <summary>
/// <c>IPlugView::setFrame</c>: hands the view the object it calls to ask for room.
/// </summary>
/// <remarks>
/// Slot 12, not 9: the current <c>IPlugView</c> carries <c>onWheel</c>, <c>onKeyDown</c> and
/// <c>onKeyUp</c> between <c>removed</c> and <c>getSize</c>. A null frame is a legal value and
/// detaches the previous one.
/// </remarks>
[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int ViewSetFrameFn(IntPtr self, IntPtr frame);                           // IPlugView [12]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate int GetClassInfo2Fn(IntPtr self, int index, IntPtr classInfo2);         // IPluginFactory2 [6]

[UnmanagedFunctionPointer(CallingConvention.Winapi)]
internal delegate IntPtr GetPluginFactoryFn();

/// <summary>
/// Reaches into a raw VST3 object's vtable.
/// </summary>
/// <remarks>
/// Nothing here validates the pointer. These are the raw primitives; the loaded-plugin classes
/// above them are where a null or stale pointer is caught, because only they know which call is
/// the first one and what a failure there means.
/// </remarks>
internal static class Vst3Vtable
{
    /// <summary>The result code the ABI uses for success.</summary>
    public const int SOk = 0;

    /// <summary><c>E_NOINTERFACE</c>, returned by a query the object cannot satisfy.</summary>
    public const int ENoInterface = unchecked((int)0x80004002);

    /// <summary>A host refusing an argument, in the ABI's own words: E_INVALIDARG.</summary>
    public const int EInvalidArg = unchecked((int)0x80070057);

    /// <summary>Unspecified failure: E_FAIL, the honest answer when nothing more precise is known.</summary>
    public const int EFail = unchecked((int)0x80004005);

    /// <summary>The result a plugin returns when it does not implement a method.</summary>
    public const int KNotImplemented = unchecked((int)0x80004001);

    /// <summary>The result for a call whose argument cannot be honoured, such as a zero-sized rect.</summary>
    public const int KInvalidArgument = unchecked((int)0x80070057);

    /// <summary>Reads the address of slot <paramref name="slot"/> of <paramref name="obj"/>.</summary>
    public static IntPtr Slot(IntPtr obj, int slot)
    {
        var vtable = Marshal.ReadIntPtr(obj);
        return Marshal.ReadIntPtr(vtable, slot * IntPtr.Size);
    }

    /// <summary>Binds slot <paramref name="slot"/> to a delegate of the right shape.</summary>
    public static T Function<T>(IntPtr obj, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Slot(obj, slot));

    /// <summary>
    /// Calls <c>queryInterface</c>. The identity is copied into native memory first, because a
    /// byte array's managed address is not stable for the duration of the call.
    /// </summary>
    public static int QueryInterface(IntPtr obj, byte[] interfaceId, out IntPtr result)
    {
        var buffer = Marshal.AllocHGlobal(Vst3Layout.TuidBytes);
        try
        {
            Marshal.Copy(interfaceId, 0, buffer, Vst3Layout.TuidBytes);
            return Function<QueryInterfaceFn>(obj, 0)(obj, buffer, out result);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>
    /// Whether a <c>queryInterface</c> answer is a success.
    /// </summary>
    /// <remarks>
    /// Success may be reported as <c>kResultOk</c> (0) <i>or</i> <c>kResultTrue</c> (1) — JUCE's
    /// queryInterface answers 1 — and only a negative result is a refusal. Comparing against zero
    /// alone treats a JUCE plugin's own controller as absent, which is how a whole family of
    /// plugins lost its editors to a stub the factory publishes for compatibility.
    /// </remarks>
    public static bool QueryInterfaceOk(int hr, IntPtr result) => hr >= 0 && result != IntPtr.Zero;

    /// <summary>Calls <c>release</c> if the pointer is not null. Never throws.</summary>
    public static void TryRelease(IntPtr obj)
    {
        if (obj == IntPtr.Zero)
        {
            return;
        }

        try
        {
            Function<ReleaseFn>(obj, 2)(obj);
        }
        catch (Exception)
        {
            // Releasing a broken object cannot be allowed to fail the teardown that follows it.
        }
    }

    /// <summary>Formats a result code the way the ABI's own documentation writes it.</summary>
    public static string Describe(int result) =>
        result == SOk ? "S_OK" : $"0x{result:X8}";
}
