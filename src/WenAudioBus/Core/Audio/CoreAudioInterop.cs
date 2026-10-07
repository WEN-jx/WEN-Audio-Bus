using System.Runtime.InteropServices;

namespace WenAudioBus.Core.Audio;

// ---------------------------------------------------------------------------
// M2 scope: READ-ONLY Audio Session discovery.
//
// This file declares ONLY the Windows Core Audio interfaces needed to
// *observe* audio sessions. It deliberately contains no rendering, no capture,
// no loopback, no volume and no device-control surface.
//
// Interfaces that must appear in a vtable for layout reasons but that M2 never
// calls are declared with IntPtr placeholders so that the forbidden control
// surface is not even expressed as a managed type here.
//
// Actual Core Audio surface used by M2 (read-only):
//   IMMDeviceEnumerator.EnumAudioEndpoints
//   IMMDeviceCollection.GetCount / Item
//   IMMDevice.GetId / Activate
//   IAudioSessionManager2.GetSessionEnumerator /
//     RegisterSessionNotification / UnregisterSessionNotification
//   IAudioSessionEnumerator.GetCount / GetSession
//   IAudioSessionControl2.GetState / GetDisplayName /
//     GetSessionIdentifier / GetSessionInstanceIdentifier /
//     GetProcessId / IsSystemSoundsSession /
//     RegisterAudioSessionNotification / UnregisterAudioSessionNotification
//   IAudioSessionNotification.OnSessionCreated           (implemented)
//   IAudioSessionEvents.OnStateChanged /
//     OnSessionDisconnected                              (implemented)
//
// Deliberately absent: IAudioClient, IAudioRenderClient, IAudioCaptureClient,
// ISimpleAudioVolume, IAudioEndpointVolume, IChannelAudioVolume,
// IAudioMeterInformation, IMMNotificationClient, IPolicyConfig,
// ActivateAudioInterfaceAsync / process loopback.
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

internal static class CoreAudioGuids
{
    public static readonly Guid MMDeviceEnumerator =
        new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    public static readonly Guid IAudioSessionManager2 =
        new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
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
    void GetDefaultAudioEndpoint(EDataFlow dataFlow, int role, out IMMDevice ppEndpoint);
    void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
    void RegisterEndpointNotificationCallback(IntPtr pClient);
    void UnregisterEndpointNotificationCallback(IntPtr pClient);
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
    void OpenPropertyStore(uint stgmAccess, out IntPtr ppProperties);
    void GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
    void GetState(out DeviceState pdwState);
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
    // present before GetSessionEnumerator. They are declared with an IntPtr
    // placeholder (no ISimpleAudioVolume type exists anywhere in this project)
    // and are NEVER called. WEN performs no volume or per-session control.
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

// IAudioSessionEvents mandates the full slot list. M2 only acts on
// OnStateChanged and OnSessionDisconnected. The remaining slots exist purely
// to satisfy the vtable and are no-ops — in particular no volume value is
// read, stored or acted upon anywhere in this product.
[ComImport]
[Guid("24918ACC-64B3-37C1-8CA9-74A66E9957A8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionEvents
{
    void OnDisplayNameChanged([MarshalAs(UnmanagedType.LPWStr)] string newDisplayName, ref Guid eventContext);
    void OnIconPathChanged([MarshalAs(UnmanagedType.LPWStr)] string newIconPath, ref Guid eventContext);
    void OnSimpleVolumeChanged(float newVolume, [MarshalAs(UnmanagedType.Bool)] bool newMute, ref Guid eventContext);
    void OnChannelVolumeChanged(uint channelCount, IntPtr newChannelVolumeArray, uint changedChannel, ref Guid eventContext);
    void OnGroupingParamChanged(ref Guid newGroupingParam, ref Guid eventContext);
    void OnStateChanged(AudioSessionStateKind newState);
    void OnSessionDisconnected(AudioSessionDisconnectReasonKind disconnectReason);
}
