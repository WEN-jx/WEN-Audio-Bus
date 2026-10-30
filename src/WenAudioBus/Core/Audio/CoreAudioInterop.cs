using System.Runtime.InteropServices;

namespace WenAudioBus.Core.Audio;

// ---------------------------------------------------------------------------
// Windows Core Audio interop for WEN Audio Bus.
//
// M2 added READ-ONLY audio session discovery.
// M3 adds per-session VOLUME / MUTE (ISimpleAudioVolume) — still Control Plane.
// M7 adds the ENDPOINT (system master) volume / mute of the current default
// render device (IAudioEndpointVolume + IAudioEndpointVolumeCallback).
// M9 adds the minimum device safety behaviour: IMMNotificationClient, used only
// to notice that the default output device changed or went away so the endpoint
// volume control can be re-acquired. This is NOT a device lifecycle manager —
// there is no device list, no device selection and no hot-plug handling.
//
// Endpoint volume and session volume are two different surfaces and are never
// mixed: the endpoint is the device, the session is one application on it.
// See docs/Product Constitution.md §4.3, and §4.4 for the M9 scope.
//
// Interfaces that must appear in a vtable for layout reasons but are never
// called are declared with IntPtr placeholders.
//
// Actual Core Audio surface used:
//   IMMDeviceEnumerator.EnumAudioEndpoints / GetDefaultAudioEndpoint /
//     RegisterEndpointNotificationCallback /
//     UnregisterEndpointNotificationCallback
//   IMMDeviceCollection.GetCount / Item
//   IMMDevice.GetId / Activate
//   IMMDevice.OpenPropertyStore -> IPropertyStore.GetValue   (V1: read-only
//     friendly name of the default output device, so the compact panel can name
//     the device the master volume belongs to)
//   IAudioSessionManager2.GetSessionEnumerator /
//     RegisterSessionNotification / UnregisterSessionNotification
//   IAudioSessionEnumerator.GetCount / GetSession
//   IAudioSessionControl2.GetState / GetDisplayName /
//     GetSessionIdentifier / GetSessionInstanceIdentifier /
//     GetProcessId / IsSystemSoundsSession /
//     RegisterAudioSessionNotification / UnregisterAudioSessionNotification
//   IAudioSessionNotification.OnSessionCreated           (implemented)
//   IAudioSessionEvents.OnStateChanged /
//     OnSessionDisconnected / OnSimpleVolumeChanged      (implemented)
//   ISimpleAudioVolume.GetMasterVolume / SetMasterVolume /
//     GetMute / SetMute                                  (M3)
//   IAudioMeterInformation.GetPeakValue                   (V2, read-only)
//   IAudioEndpointVolume.GetMasterVolumeLevelScalar /
//     SetMasterVolumeLevelScalar / GetMute / SetMute /
//     RegisterControlChangeNotify /
//     UnregisterControlChangeNotify                      (M7)
//   IAudioEndpointVolumeCallback.OnNotify                (M7, implemented)
//   IMMNotificationClient.OnDefaultDeviceChanged /
//     OnDeviceStateChanged / OnDeviceRemoved             (M9, implemented)
//
// Deliberately absent here: IAudioClient, IAudioRenderClient, IAudioCaptureClient,
// IChannelAudioVolume, IPolicyConfig, IAudioPolicyConfigFactory,
// ActivateAudioInterfaceAsync / process loopback. Those live in Core/Audio/Wasapi/
// and exist for exactly one purpose: the audio path that carries an application
// with a plugin, or with its fader past unity, through WEN's own graph. This file
// stays the control surface, and nothing here opens a stream.
//
// V2 adds IAudioMeterInformation (read-only peak metering). It was on the
// absent list through M9, and its arrival is a widening of what the product
// reads, so it is stated here rather than folded in quietly. It exists for
// exactly one purpose: the output balance hint needs to know whether the
// applications on the machine are wildly different in loudness, which cannot
// be answered from settings alone. It reads a level and changes nothing —
// no stream is opened, no buffer is touched, and no level is ever stored.
//
// IPropertyStore is the one non-Core-Audio interface declared here. It is a
// propsys control-plane interface, used for a single read-only lookup: the
// friendly name of the default output device. It opens no stream, takes no
// audio path and cannot process audio.
// ---------------------------------------------------------------------------

internal enum AudioSessionStateKind
{
    Inactive = 0,
    Active = 1,
    Expired = 2,
}

internal enum AudioSessionDisconnectReasonKind
{
    DeviceRemoval = 0,
    ServerShutdown = 1,
    FormatChanged = 2,
    SessionLogoff = 3,
    SessionDisconnected = 4,
    ExclusiveModeOverride = 5,
}

internal enum EDataFlow
{
    eRender = 0,
    eCapture = 1,
    eAll = 2,
}

[Flags]
internal enum DeviceState
{
    Active = 0x1,
    Disabled = 0x2,
    NotPresent = 0x4,
    Unplugged = 0x8,
    All = 0xF,
}

/// <summary>
/// Device role. Only <see cref="eConsole"/> is used: that is the role the
/// taskbar volume slider and the hardware volume keys act on.
/// </summary>
internal enum ERole
{
    eConsole = 0,
    eMultimedia = 1,
    eCommunications = 2,
}

internal static class CoreAudioGuids
{
    public static readonly Guid MMDeviceEnumerator =
        new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    public static readonly Guid IAudioSessionManager2 =
        new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

    /// <summary>Official, public endpoint (system master) volume interface.</summary>
    public static readonly Guid IAudioEndpointVolume =
        new("5CDF2C82-841E-4546-9722-0CF74078229A");

    /// <summary>
    /// The read-only peak meter, activated on a capture endpoint so an input can be drawn while it
    /// is being recorded. Same interface the sessions expose, activated on the device instead.
    /// </summary>
    public static readonly Guid IAudioMeterInformation =
        new("C02216F6-8C67-4B5B-9D00-D008E73E0064");
}

internal static class ClsCtx
{
    public const uint All = 23; // CLSCTX_INPROC_SERVER | LOCAL_SERVER | REMOTE_SERVER
}

// ---------------------------------------------------------------------------
// Device enumeration (read-only)
// ---------------------------------------------------------------------------

[ComImport]
[Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    void EnumAudioEndpoints(EDataFlow dataFlow, DeviceState dwStateMask, out IMMDeviceCollection ppDevices);
    void GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice ppEndpoint);
    void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);

    // M9: was an IntPtr placeholder through M2–M7. Now the real interface, so
    // the endpoint volume control can be told when the default device changes.
    void RegisterEndpointNotificationCallback(IMMNotificationClient pClient);
    void UnregisterEndpointNotificationCallback(IMMNotificationClient pClient);
}

[ComImport]
[Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection
{
    void GetCount(out int pcDevices);
    void Item(int nDevice, out IMMDevice ppDevice);
}

[ComImport]
[Guid("D666063F-1587-4E43-81F1-B948E807363F")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    void Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams,
                  [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    void OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties);
    void GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
    void GetState(out DeviceState pdwState);
}

// ---------------------------------------------------------------------------
// V1 — read-only device property access (friendly name)
// ---------------------------------------------------------------------------

internal static class Stgm
{
    /// <summary>STGM_READ: the property store is only ever read, never written.</summary>
    public const uint Read = 0;
}

internal static class DevicePropertyKeys
{
    /// <summary>
    /// PKEY_Device_FriendlyName — the name Windows itself shows for the device
    /// in Settings and in the volume flyout.
    /// </summary>
    public static readonly PropertyKey FriendlyName = new()
    {
        FormatId = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        PropertyId = 14,
    };
}

internal static class PropVariantType
{
    /// <summary>VT_LPWSTR — a CoTaskMem-allocated UTF-16 string.</summary>
    public const ushort LpwStr = 31;
}

/// <summary>
/// <c>PROPVARIANT</c>, declared at its full size so the property store can
/// write one through an <c>out</c> parameter.
/// </summary>
/// <remarks>
/// The native type is a 4x <c>ushort</c> header followed by a 16-byte union on
/// x64. Only the union's first pointer is ever read, and only when the type is
/// <see cref="PropVariantType.LpwStr"/>; the second pointer exists so the struct
/// is the size the callee will write.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
internal struct PropVariant
{
    public ushort VarType;
    public ushort Reserved1;
    public ushort Reserved2;
    public ushort Reserved3;
    public IntPtr Value1;
    public IntPtr Value2;
}

/// <summary>
/// The property store of a device. Declared because <c>IMMDevice</c> exposes it
/// by vtable position; only <c>GetValue</c> is ever called, and only to read the
/// device's friendly name.
/// </summary>
[ComImport]
[Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    void GetCount(out uint cProps);
    void GetAt(uint iProp, out PropertyKey pkey);
    void GetValue(ref PropertyKey key, out PropVariant pv);
    void SetValue(ref PropertyKey key, ref PropVariant pv);
    void Commit();
}

// ---------------------------------------------------------------------------
// Session discovery (read-only)
// ---------------------------------------------------------------------------

[ComImport]
[Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionManager2
{
    // --- IAudioSessionManager ---
    // These two slots exist ONLY because the CLR maps a [ComImport] interface
    // by vtable position: IAudioSessionManager2 inherits them, so they must be
    // present before GetSessionEnumerator. Both are declared with an IntPtr
    // placeholder and are NEVER called.
    //
    // M3 does not need them: the session control object returned by
    // GetSession() also implements ISimpleAudioVolume, so WEN obtains the
    // volume control by QueryInterface on that object (see SessionVolumeControl)
    // rather than by asking the manager for a session GUID it does not have.
    void GetAudioSessionControl(ref Guid audioSessionGuid, uint streamFlags, out IntPtr sessionControl);
    void GetSimpleAudioVolume(ref Guid audioSessionGuid, uint streamFlags, out IntPtr simpleAudioVolume);

    // --- IAudioSessionManager2 ---
    void GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
    void RegisterSessionNotification(IAudioSessionNotification sessionNotification);
    void UnregisterSessionNotification(IAudioSessionNotification sessionNotification);
    void RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId, IntPtr duckNotification);
    void UnregisterDuckNotification(IntPtr duckNotification);
}

[ComImport]
[Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionEnumerator
{
    void GetCount(out int sessionCount);
    void GetSession(int sessionIndex, out IAudioSessionControl2 session);
}

// Flat vtable: IAudioSessionControl (9 slots) followed by IAudioSessionControl2 (5 slots).
// Declared flat because the CLR maps [ComImport] interfaces by slot order.
// Every session control object also implements IAudioSessionControl2, so the
// CLR can satisfy this QI directly.
[ComImport]
[Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionControl2
{
    // --- IAudioSessionControl ---
    void GetState(out AudioSessionStateKind retVal);
    void GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string retVal);
    void SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
    void GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string retVal);
    void SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
    void GetGroupingParam(out Guid retVal);
    void SetGroupingParam(ref Guid override_, ref Guid eventContext);
    void RegisterAudioSessionNotification(IAudioSessionEvents newNotifications);
    void UnregisterAudioSessionNotification(IAudioSessionEvents newNotifications);

    // --- IAudioSessionControl2 ---
    void GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string retVal);
    void GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string retVal);
    void GetProcessId(out uint retVal);
    [PreserveSig] int IsSystemSoundsSession();
    [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
}

// ---------------------------------------------------------------------------
// Callback sinks
// ---------------------------------------------------------------------------

[ComImport]
[Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionNotification
{
    void OnSessionCreated(IAudioSessionControl2 newSession);
}

// IAudioSessionEvents mandates the full slot list.
// Implemented slots: OnStateChanged, OnSessionDisconnected, OnSimpleVolumeChanged.
// The remaining slots satisfy the vtable and are no-ops.
//
// LPCGUID parameters are declared as IntPtr because Windows legitimately passes
// NULL when no event context was supplied; a `ref Guid` would dereference null.
[ComImport]
[Guid("24918ACC-64B3-37C1-8CA9-74A66E9957A8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionEvents
{
    void OnDisplayNameChanged([MarshalAs(UnmanagedType.LPWStr)] string newDisplayName, IntPtr eventContext);
    void OnIconPathChanged([MarshalAs(UnmanagedType.LPWStr)] string newIconPath, IntPtr eventContext);
    void OnSimpleVolumeChanged(float newVolume, [MarshalAs(UnmanagedType.Bool)] bool newMute, IntPtr eventContext);
    void OnChannelVolumeChanged(uint channelCount, IntPtr newChannelVolumeArray, uint changedChannel, IntPtr eventContext);
    void OnGroupingParamChanged(IntPtr newGroupingParam, IntPtr eventContext);
    void OnStateChanged(AudioSessionStateKind newState);
    void OnSessionDisconnected(AudioSessionDisconnectReasonKind disconnectReason);
}

// ---------------------------------------------------------------------------
// M3 — per-session volume / mute (Control Plane)
// ---------------------------------------------------------------------------

/// <summary>
/// Per-session volume and mute. Obtained by QueryInterface on the session
/// control object; it is the session-scoped control surface, NOT the endpoint
/// (system master) volume, which has its own separate interface —
/// <see cref="IAudioEndpointVolume"/> (M7).
/// </summary>
[ComImport]
[Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISimpleAudioVolume
{
    void SetMasterVolume(float level, ref Guid eventContext);
    void GetMasterVolume(out float level);
    void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
    void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
}

// ---------------------------------------------------------------------------
// V2 — read-only per-session peak metering
// ---------------------------------------------------------------------------

/// <summary>
/// A peak meter on one audio session.
/// </summary>
/// <remarks>
/// <para>
/// Obtained by QueryInterface on the same session control object discovery already holds, exactly
/// like <see cref="ISimpleAudioVolume"/>. It reports the loudest sample seen in the preceding
/// metering period, normalised to [0, 1] — an observation, not a control: there is no method here
/// that changes anything.
/// </para>
/// <para>
/// This is the one place the product reads a level rather than a setting, and it is why the interop
/// header's absent list changed for V2. Nothing in the audio path uses it and no reading is stored.
/// </para>
/// </remarks>
[ComImport]
[Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioMeterInformation
{
    /// <summary>
    /// The loudest sample value across the stream's channels, in [0, 1]. A device without a hardware
    /// meter has it implemented in software by the audio engine.
    /// </summary>
    float GetPeakValue();

    uint GetMeteringChannelCount();

    [PreserveSig] int GetChannelsPeakValues(uint u32ChannelCount, IntPtr afPeakValues);

    void QueryHardwareSupport(out uint pdwHardwareSupportMask);
}

// ---------------------------------------------------------------------------
// M7 — endpoint (system master) volume / mute of one output device
// ---------------------------------------------------------------------------

/// <summary>
/// The volume / mute surface of one audio ENDPOINT (an output device), which is
/// what the Windows taskbar slider and the media keys drive.
/// </summary>
/// <remarks>
/// <para>
/// This is not the same thing as <see cref="ISimpleAudioVolume"/>: that one is
/// scoped to a single application's session, this one to the whole device.
/// WEN keeps them apart on purpose — see docs/Product Constitution.md §4.3.
/// </para>
/// <para>
/// The full slot list is declared in vtable order because the CLR maps a
/// [ComImport] interface by slot position. Only the scalar volume, mute and
/// control-change-notification slots are ever called; the rest exist so the
/// layout stays correct and are never invoked.
/// </para>
/// </remarks>
[ComImport]
[Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEndpointVolume
{
    void RegisterControlChangeNotify(IAudioEndpointVolumeCallback pNotify);
    void UnregisterControlChangeNotify(IAudioEndpointVolumeCallback pNotify);
    void GetChannelCount(out uint pnChannelCount);
    void SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
    void SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
    void GetMasterVolumeLevel(out float pfLevelDB);
    void GetMasterVolumeLevelScalar(out float pfLevel);
    void SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
    void SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
    void GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
    void GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
    void SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
    void GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    void GetVolumeStepInfo(out uint pnStep, out uint pnStepCount);
    void VolumeStepUp(ref Guid pguidEventContext);
    void VolumeStepDown(ref Guid pguidEventContext);
    void QueryHardwareSupport(out uint pdwHardwareSupportMask);
    void GetVolumeRange(out float pfMin, out float pfMax, out float pfIncrement);
}

/// <summary>
/// Endpoint volume change notification. Windows calls this whenever the
/// endpoint volume or mute changes — including for WEN's own writes, which is
/// how the two directions of the sync are reconciled (the event context says
/// who wrote it, so no event bus or polling is needed).
/// </summary>
/// <remarks>
/// <c>OnNotify</c> returns an HRESULT, so it is declared with
/// <see cref="PreserveSigAttribute"/>: a throwing callback would be turned into
/// a failed HRESULT by the runtime, but returning S_OK explicitly is clearer and
/// keeps a managed exception from escaping into the audio service.
/// </remarks>
[ComImport]
[Guid("657804FA-D6AD-4496-8A60-352752AF4F89")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEndpointVolumeCallback
{
    [PreserveSig] int OnNotify(IntPtr pNotify);
}

/// <summary>
/// The leading, fixed part of <c>AUDIO_VOLUME_NOTIFICATION_DATA</c>.
/// </summary>
/// <remarks>
/// The native struct ends with a variable-length <c>float afChannelVolumes[]</c>
/// which WEN does not read: the scalar master volume and the mute flag are all
/// the Control Plane needs. Reading only the fixed prefix is safe — the buffer
/// Windows passes is at least this large.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
internal struct AudioVolumeNotificationData
{
    /// <summary>GUID the writer supplied; GUID_NULL when it supplied none.</summary>
    public Guid EventContext;

    /// <summary>Win32 BOOL, i.e. four bytes.</summary>
    [MarshalAs(UnmanagedType.Bool)] public bool Muted;

    /// <summary>Scalar master volume in [0, 1].</summary>
    public float MasterVolume;

    /// <summary>Number of channels in the trailing array.</summary>
    public uint ChannelCount;
}

// ---------------------------------------------------------------------------
// M9 — minimum device safety behaviour
// ---------------------------------------------------------------------------

/// <summary>
/// <c>PROPERTYKEY</c>: a property set GUID plus an index. Only needed so the
/// notification client's vtable has the right shape; the value is never read.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PropertyKey
{
    public Guid FormatId;
    public uint PropertyId;
}

/// <summary>
/// Device notifications from the audio service. WEN uses this for exactly one
/// purpose: noticing that the <b>default output device</b> changed or went away,
/// so the endpoint volume control can be re-acquired. Nothing here manages
/// devices — no device list, no device selection, no hot-plug handling.
/// </summary>
/// <remarks>
/// <para>
/// The full five-slot vtable is declared because the CLR maps a [ComImport]
/// interface by slot position. Only <c>OnDefaultDeviceChanged</c>,
/// <c>OnDeviceStateChanged</c> and <c>OnDeviceRemoved</c> do anything; the other
/// two satisfy the layout and are no-ops.
/// </para>
/// <para>
/// <c>OnDefaultDeviceChanged</c> and <c>OnDeviceAdded</c>/<c>Removed</c> may pass
/// a NULL device id, which marshals to null.
/// </para>
/// </remarks>
[ComImport]
[Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMNotificationClient
{
    void OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, DeviceState dwNewState);
    void OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
    void OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
    void OnDefaultDeviceChanged(EDataFlow flow, ERole role, [MarshalAs(UnmanagedType.LPWStr)] string pwstrDefaultDeviceId);
    void OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, PropertyKey key);
}
