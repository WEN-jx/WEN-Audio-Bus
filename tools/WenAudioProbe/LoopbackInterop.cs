using System.Runtime.InteropServices;

namespace WenAudioProbe;

// ---------------------------------------------------------------------------
// The audio-stream half of Core Audio: IAudioClient / IAudioCaptureClient and
// the process-loopback activation path.
//
// Deliberately probe-local. It is the smallest surface that can answer one
// question with a measurement:
//
//     when a process's session is muted (or its volume is 0), does the
//     process-loopback capture still carry that process's audio?
//
// That answer decides whether WEN can silence the original and render its own
// processed copy without the two overlapping -- which is the whole design.
// ---------------------------------------------------------------------------

internal static class StreamConst
{
    public const int WAVE_FORMAT_PCM = 1;
    public const int WAVE_FORMAT_IEEE_FLOAT = 3;
    public const int WAVE_FORMAT_EXTENSIBLE = 0xFFFE;

    /// <summary>Shared mode. Exclusive mode is never used here.</summary>
    public const int AUDCLNT_SHAREMODE_SHARED = 0;

    public const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
    public const uint AUDCLNT_STREAMFLAGS_EVENTCALLBACK = 0x00040000;

    public const uint BUFFERFLAGS_SILENT = 0x2;

    public const uint CLSCTX_ALL = 23;

    public const long HnsPerMillisecond = 10_000;

    /// <summary>The virtual device id that activates process-tree capture.</summary>
    public const string ProcessLoopbackDevice = @"VAD\Process_Loopback";

    public static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    public static readonly Guid IID_IAudioCaptureClient = new("C8ADBD64-E71E-48A0-A4DE-185C395CD317");

    /// <summary>AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK.</summary>
    public const int AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK = 1;

    /// <summary>PROCESS_LOOPBACK_MODE_INCLUDE_TREE: the process and its children.</summary>
    public const int PROCESS_LOOPBACK_MODE_INCLUDE_TREE = 0;

    /// <summary>VT_BLOB, the variant type the activation parameters travel in.</summary>
    public const ushort VT_BLOB = 65;
}

[StructLayout(LayoutKind.Sequential, Pack = 2)]
internal struct WaveFormatEx
{
    public ushort FormatTag;
    public ushort Channels;
    public uint SamplesPerSec;
    public uint AvgBytesPerSec;
    public ushort BlockAlign;
    public ushort BitsPerSample;
    public ushort Size;
}

/// <summary>PROPVARIANT carrying a VT_BLOB (24 bytes on x64).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PropVariantBlob
{
    public ushort VarType;
    public ushort Reserved1;
    public ushort Reserved2;
    public ushort Reserved3;
    public uint BlobSize;
    public uint Padding;
    public IntPtr BlobData;
}

/// <summary>AUDIOCLIENT_ACTIVATION_PARAMS for process loopback.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ProcessLoopbackActivation
{
    public int ActivationType;
    public int TargetProcessId;
    public int ProcessLoopbackMode;
}

[ComImport]
[Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioClient
{
    [PreserveSig]
    int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity,
                   IntPtr format, IntPtr audioSessionGuid);

    [PreserveSig]
    int GetBufferSize(out uint frames);

    [PreserveSig]
    int GetStreamLatency(out long latency);

    [PreserveSig]
    int GetCurrentPadding(out uint frames);

    [PreserveSig]
    int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);

    [PreserveSig]
    int GetMixFormat(out IntPtr format);

    [PreserveSig]
    int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);

    [PreserveSig]
    int Start();

    [PreserveSig]
    int Stop();

    [PreserveSig]
    int Reset();

    [PreserveSig]
    int SetEventHandle(IntPtr handle);

    [PreserveSig]
    int GetService(ref Guid iid, out IntPtr iface);
}

[ComImport]
[Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioCaptureClient
{
    [PreserveSig]
    int GetBuffer(out IntPtr data, out uint frames, out uint flags,
                  out ulong devicePosition, out ulong qpcPosition);

    [PreserveSig]
    int ReleaseBuffer(uint frames);

    [PreserveSig]
    int GetNextPacketSize(out uint frames);
}

/// <summary>Per-channel volume of one session (a second stage after the session volume).</summary>
/// <remarks>
/// Only the scalar methods are declared. The array pair (SetAllVolumes/GetAllVolumes) was tried
/// first and is deliberately absent: through this interop the array write put the target
/// application's channel state to zero and it persisted into sessions created afterwards, while
/// the array read reported zeros that were not there. The scalar path reads and writes what it
/// says it does, so that is the only one kept.
/// </remarks>
[ComImport]
[Guid("1C158861-B533-4B30-B1CF-E853E51C59B8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IChannelAudioVolume
{
    [PreserveSig]
    int GetChannelCount(out uint count);

    [PreserveSig]
    int SetChannelVolume(uint index, float level, ref Guid eventContext);

    [PreserveSig]
    int GetChannelVolume(uint index, out float level);

    // SetAllVolumes and GetAllVolumes are the next two slots in the real vtable and are left out
    // on purpose; omitting them from the end keeps the three slots above correct.
}

[ComImport]
[Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IActivateAudioInterfaceAsyncOperation
{
    [PreserveSig]
    int GetActivateResult(out int activateResult,
                          [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
}

[ComImport]
[Guid("41D949AB-9862-444A-80F6-C261334DA5EB")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IActivateAudioInterfaceCompletionHandler
{
    [PreserveSig]
    int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation);
}

internal static class NativeLoopback
{
    [DllImport("Mmdevapi.dll", ExactSpelling = true)]
    public static extern int ActivateAudioInterfaceAsync(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
        ref Guid riid,
        IntPtr activationParams,
        IActivateAudioInterfaceCompletionHandler completionHandler,
        out IActivateAudioInterfaceAsyncOperation activationOperation);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr CreateEventW(IntPtr attributes, bool manualReset, bool initialState, IntPtr name);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
}

/// <summary>The COM callback the activation completes on.</summary>
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
internal sealed class ActivationHandler : IActivateAudioInterfaceCompletionHandler
{
    private readonly ManualResetEventSlim _done = new(false);

    public int HResult { get; private set; } = unchecked((int)0x80004005);

    public object? Activated { get; private set; }

    public bool Wait(int milliseconds) => _done.Wait(milliseconds);

    public int ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation)
    {
        try
        {
            int hr = activateOperation.GetActivateResult(out int result, out object activated);
            HResult = hr < 0 ? hr : result;
            Activated = activated;
        }
        catch (Exception ex)
        {
            HResult = ex.HResult;
            Activated = null;
        }
        finally
        {
            _done.Set();
        }

        return 0;
    }
}

/// <summary>Activates a process-tree loopback capture client for one process.</summary>
internal static class ProcessLoopback
{
    public static IAudioClient? Activate(uint processId, out string? failure)
    {
        failure = null;

        var parameters = new ProcessLoopbackActivation
        {
            ActivationType = StreamConst.AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK,
            TargetProcessId = unchecked((int)processId),
            ProcessLoopbackMode = StreamConst.PROCESS_LOOPBACK_MODE_INCLUDE_TREE,
        };

        int size = Marshal.SizeOf<ProcessLoopbackActivation>();
        IntPtr blob = Marshal.AllocHGlobal(size);
        IntPtr variant = Marshal.AllocHGlobal(Marshal.SizeOf<PropVariantBlob>());

        try
        {
            Marshal.StructureToPtr(parameters, blob, false);

            var propVariant = new PropVariantBlob
            {
                VarType = StreamConst.VT_BLOB,
                BlobSize = (uint)size,
                BlobData = blob,
            };

            Marshal.StructureToPtr(propVariant, variant, false);

            var handler = new ActivationHandler();
            var iid = StreamConst.IID_IAudioClient;

            int hr = NativeLoopback.ActivateAudioInterfaceAsync(
                StreamConst.ProcessLoopbackDevice, ref iid, variant, handler, out var operation);

            if (hr < 0)
            {
                failure = $"ActivateAudioInterfaceAsync failed: 0x{hr:X8}";
                return null;
            }

            if (!handler.Wait(5000))
            {
                failure = "the activation callback did not arrive within 5 s";
                return null;
            }

            if (handler.HResult < 0 || handler.Activated is not IAudioClient client)
            {
                failure = $"the capture client could not be activated: 0x{handler.HResult:X8}";
                return null;
            }

            return client;
        }
        finally
        {
            Marshal.FreeHGlobal(variant);
            Marshal.FreeHGlobal(blob);
        }
    }
}

/// <summary>Parsed WAVEFORMATEX / WAVEFORMATEXTENSIBLE, with an unmanaged copy.</summary>
internal sealed class DeviceFormat
{
    public ushort Tag;
    public int Channels;
    public int SampleRate;
    public int ContainerBits;
    public int BlockAlign;
    public bool IsFloat;
    public int RawSize;
    public IntPtr Raw;

    public string Describe() =>
        $"{SampleRate} Hz / {Channels} ch / {ContainerBits}-bit {(IsFloat ? "float" : "pcm")}";

    public static DeviceFormat FromPtr(IntPtr p)
    {
        var wfx = Marshal.PtrToStructure<WaveFormatEx>(p);
        var format = new DeviceFormat
        {
            Tag = wfx.FormatTag,
            Channels = wfx.Channels,
            SampleRate = (int)wfx.SamplesPerSec,
            ContainerBits = wfx.BitsPerSample,
            BlockAlign = wfx.BlockAlign,
            RawSize = 18 + wfx.Size,
        };

        if (wfx.FormatTag == StreamConst.WAVE_FORMAT_EXTENSIBLE && wfx.Size >= 22)
        {
            var subFormat = Marshal.PtrToStructure<Guid>(p + 24);
            format.IsFloat = subFormat == new Guid("00000003-0000-0010-8000-00AA00389B71");
        }
        else
        {
            format.IsFloat = wfx.FormatTag == StreamConst.WAVE_FORMAT_IEEE_FLOAT;
        }

        format.Raw = Marshal.AllocHGlobal(format.RawSize);
        for (int i = 0; i < format.RawSize; i++)
        {
            Marshal.WriteByte(format.Raw, i, Marshal.ReadByte(p, i));
        }

        return format;
    }

    public void Free()
    {
        if (Raw != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(Raw);
            Raw = IntPtr.Zero;
        }
    }
}
