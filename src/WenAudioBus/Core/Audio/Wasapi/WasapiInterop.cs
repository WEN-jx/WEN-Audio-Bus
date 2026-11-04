using System.Runtime.InteropServices;

namespace WenAudioBus.Core.Audio.Wasapi;

/// <summary>
/// The audio-stream half of Core Audio: the three interfaces WEN needs to take one
/// application's audio, run it through the mix graph, and play the result on the default
/// output device.
/// </summary>
/// <remarks>
/// <para>
/// This file exists because the product crossed a line it had deliberately not crossed before:
/// it used to describe and attenuate other applications' audio, and now it also carries it.
/// The boundary is kept by location — every stream interface lives in this folder, and the
/// only thing outside it that may start a stream is <see cref="AudioEngine"/>.
/// </para>
/// <para>
/// Shared mode only. Exclusive mode would take the device away from everything else, which is
/// the opposite of what a mixer is for.
/// </para>
/// </remarks>
internal static class WasapiConstants
{
    public const int ShareModeShared = 0;

    /// <summary>Capture what is being played rather than recording from a microphone.</summary>
    public const uint StreamFlagsLoopback = 0x00020000;

    /// <summary>The stream signals an event when it needs more data.</summary>
    public const uint StreamFlagsEventCallback = 0x00040000;

    /// <summary>The packet carries silence; the buffer contents mean nothing.</summary>
    public const uint BufferFlagsSilent = 0x2;

    public const uint ClsCtxAll = 23;

    public const long HnsPerMillisecond = 10_000;

    /// <summary>The virtual device id that activates per-process capture.</summary>
    public const string ProcessLoopbackDevice = @"VAD\Process_Loopback";

    /// <summary>AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK.</summary>
    public const int ActivationTypeProcessLoopback = 1;

    /// <summary>PROCESS_LOOPBACK_MODE_INCLUDE_TREE: the process and every child it spawns.</summary>
    public const int ProcessLoopbackModeIncludeTree = 0;

    /// <summary>VT_BLOB, the variant type the activation parameters travel in.</summary>
    public const ushort VarTypeBlob = 65;

    public const ushort WaveFormatPcm = 1;
    public const ushort WaveFormatIeeeFloat = 3;
    public const ushort WaveFormatExtensible = 0xFFFE;

    public static readonly Guid IidAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    public static readonly Guid IidAudioCaptureClient = new("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
    public static readonly Guid IidAudioRenderClient = new("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");

    public static readonly Guid SubFormatFloat = new("00000003-0000-0010-8000-00AA00389B71");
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

internal static class WasapiNative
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
    int GetService(ref Guid iid, out IntPtr service);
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

[ComImport]
[Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioRenderClient
{
    [PreserveSig]
    int GetBuffer(uint framesRequested, out IntPtr data);

    [PreserveSig]
    int ReleaseBuffer(uint framesWritten, uint flags);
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

/// <summary>The COM callback the process-loopback activation completes on.</summary>
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
internal sealed class WasapiActivationHandler : IActivateAudioInterfaceCompletionHandler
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

/// <summary>
/// Parsed WAVEFORMATEX / WAVEFORMATEXTENSIBLE, with its own unmanaged copy.
/// </summary>
/// <remarks>
/// The copy is kept because <c>IAudioClient::Initialize</c> is called more than once per device
/// (one render stream, one capture stream per processed application) and the pointer the device
/// handed out is only valid inside the call that produced it.
/// </remarks>
internal sealed class WasapiFormat
{
    public ushort Tag;
    public int Channels;
    public int SampleRate;
    public int ContainerBits;

    /// <summary>
    /// Bits of the container the device actually uses. Equal to <see cref="ContainerBits"/> unless
    /// the format is extensible and says otherwise: 24 bits in a 32-bit slot is a real layout, and
    /// the top byte is then padding rather than more resolution.
    /// </summary>
    public int ValidBits;

    public int BlockAlign;
    public bool IsFloat;
    public int RawSize;
    public IntPtr Raw;

    /// <summary>Bytes per sample, from the block alignment rather than from a guess.</summary>
    public int ContainerBytes =>
        Channels > 0 && BlockAlign >= Channels ? BlockAlign / Channels : 0;

    /// <summary>Which container the device writes, as something that can be converted.</summary>
    /// <remarks>
    /// Derived from the block alignment, not from the declared bit count: a driver that says 24 and
    /// packs three bytes and a driver that says 24 and left-justifies into four are different
    /// layouts, and only the alignment tells them apart.
    /// </remarks>
    public SampleEncoding Encoding
    {
        get
        {
            if (IsFloat && ContainerBytes == 4)
            {
                return SampleEncoding.Float32;
            }

            return ContainerBytes switch
            {
                1 => SampleEncoding.UInt8,
                2 => SampleEncoding.Int16,
                3 => SampleEncoding.Int24,
                4 => SampleEncoding.Int32,
                _ => SampleEncoding.Int32,
            };
        }
    }

    /// <summary>
    /// Whether this format is one the conversion layer can carry.
    /// </summary>
    /// <remarks>
    /// False for the cases that exist in the type system but not on a Windows endpoint: 64-bit
    /// float, and a block alignment that does not divide into whole samples. Saying so plainly is
    /// better than converting it into something plausible.
    /// </remarks>
    public bool IsSupported =>
        Channels > 0
        && BlockAlign > 0
        && BlockAlign % Channels == 0
        && (IsFloat ? ContainerBytes == 4 : ContainerBytes is >= 1 and <= 4);

    public string Describe()
    {
        string kind = IsFloat ? "float" : "pcm";
        string valid = ValidBits > 0 && ValidBits != ContainerBits
            ? $" ({ValidBits} valid bits in {ContainerBytes} bytes)"
            : string.Empty;

        return $"{SampleRate} Hz / {Channels} ch / {ContainerBits}-bit {kind}{valid}";
    }

    /// <summary>
    /// A 32-bit float extent of the same shape, for a stream whose format this host chooses.
    /// </summary>
    /// <remarks>
    /// A process loopback is initialised with a format the caller supplies, and the engine supplies
    /// the render stream's. That is right when the card runs float, and wrong when it does not: the
    /// application's audio is float inside the mixer no matter what container the card consumes,
    /// and asking a loopback for a 16-bit integer format is a request a driver is free to refuse.
    /// So the loopback is asked for float, and the conversion happens once, at the render end.
    /// </remarks>
    public static WasapiFormat CreateFloat(int sampleRate, int channels)
    {
        const int size = 40; // WAVEFORMATEX (18) + cbSize (22)

        IntPtr raw = Marshal.AllocHGlobal(size);
        for (int i = 0; i < size; i++)
        {
            Marshal.WriteByte(raw, i, 0);
        }

        int blockAlign = channels * 4;

        Marshal.WriteInt16(raw, 0, unchecked((short)WasapiConstants.WaveFormatExtensible));
        Marshal.WriteInt16(raw, 2, (short)channels);
        Marshal.WriteInt32(raw, 4, sampleRate);
        Marshal.WriteInt32(raw, 8, sampleRate * blockAlign);
        Marshal.WriteInt16(raw, 12, (short)blockAlign);
        Marshal.WriteInt16(raw, 14, 32);          // wBitsPerSample
        Marshal.WriteInt16(raw, 16, 22);          // cbSize
        Marshal.WriteInt16(raw, 18, 32);          // wValidBitsPerSample
        Marshal.WriteInt32(raw, 20, channels == 2 ? 3 : 0); // SPEAKER_FRONT_LEFT|RIGHT

        Marshal.StructureToPtr(WasapiConstants.SubFormatFloat, raw + 24, false);

        return new WasapiFormat
        {
            Tag = WasapiConstants.WaveFormatExtensible,
            Channels = channels,
            SampleRate = sampleRate,
            ContainerBits = 32,
            ValidBits = 32,
            BlockAlign = blockAlign,
            IsFloat = true,
            RawSize = size,
            Raw = raw,
        };
    }

    public static WasapiFormat FromPointer(IntPtr p)
    {
        var wfx = Marshal.PtrToStructure<WaveFormatEx>(p);
        var format = new WasapiFormat
        {
            Tag = wfx.FormatTag,
            Channels = wfx.Channels,
            SampleRate = (int)wfx.SamplesPerSec,
            ContainerBits = wfx.BitsPerSample,
            ValidBits = wfx.BitsPerSample,
            BlockAlign = wfx.BlockAlign,
            RawSize = 18 + wfx.Size,
        };

        if (wfx.FormatTag == WasapiConstants.WaveFormatExtensible && wfx.Size >= 22)
        {
            var subFormat = Marshal.PtrToStructure<Guid>(p + 24);
            format.IsFloat = subFormat == WasapiConstants.SubFormatFloat;

            // wValidBitsPerSample sits at offset 18, before the channel mask. Zero is legal and
            // means "the same as the container".
            int valid = Marshal.ReadInt16(p, 18);
            if (valid > 0)
            {
                format.ValidBits = valid;
            }
        }
        else
        {
            format.IsFloat = wfx.FormatTag == WasapiConstants.WaveFormatIeeeFloat;
        }

        format.Raw = Marshal.AllocHGlobal(format.RawSize);
        for (int i = 0; i < format.RawSize; i++)
        {
            Marshal.WriteByte(format.Raw, i, Marshal.ReadByte(p, i));
        }

        return format;
    }

    /// <summary>
    /// An independent copy, with its own unmanaged block.
    /// </summary>
    /// <remarks>
    /// A capture is opened on a worker thread, and the format it needs belongs to the render
    /// stream that may be closed before the worker is done. Handing the worker the render stream's
    /// own block would leave it reading freed memory; handing it a copy makes the worker's
    /// lifetime independent of the stream's, which is the whole point of moving the open off the
    /// audio thread.
    /// </remarks>
    public WasapiFormat Copy()
    {
        var copy = new WasapiFormat
        {
            Tag = Tag,
            Channels = Channels,
            SampleRate = SampleRate,
            ContainerBits = ContainerBits,
            ValidBits = ValidBits,
            BlockAlign = BlockAlign,
            IsFloat = IsFloat,
            RawSize = RawSize,
        };

        if (Raw != IntPtr.Zero && RawSize > 0)
        {
            copy.Raw = Marshal.AllocHGlobal(RawSize);
            for (int i = 0; i < RawSize; i++)
            {
                Marshal.WriteByte(copy.Raw, i, Marshal.ReadByte(Raw, i));
            }
        }

        return copy;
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

/// <summary>Opens the default output device and reads its mix format.</summary>
internal static class WasapiEndpoint
{
    /// <summary>
    /// Returns the default render device's mix format, or null with a reason.
    /// </summary>
    /// <remarks>
    /// The format belongs to the device, not to WEN: capture and render both have to use it, or
    /// the two sides would need a resampler that this product does not have.
    /// </remarks>
    public static WasapiFormat? ReadDefaultFormat(out string? failure)
    {
        failure = null;
        IMMDevice? device = null;
        IAudioClient? client = null;

        try
        {
            var type = Type.GetTypeFromCLSID(CoreAudioGuids.MMDeviceEnumerator);
            if (type is null)
            {
                failure = "the MMDeviceEnumerator class could not be resolved";
                return null;
            }

            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
            try
            {
                enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out device);

                var iid = WasapiConstants.IidAudioClient;
                device.Activate(ref iid, WasapiConstants.ClsCtxAll, IntPtr.Zero, out object raw);
                client = (IAudioClient)raw;

                int hr = client.GetMixFormat(out IntPtr pFormat);
                if (hr < 0)
                {
                    failure = $"GetMixFormat failed: 0x{hr:X8}";
                    return null;
                }

                try
                {
                    return WasapiFormat.FromPointer(pFormat);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(pFormat);
                }
            }
            finally
            {
                if (client is not null)
                {
                    Marshal.ReleaseComObject(client);
                }

                if (device is not null)
                {
                    Marshal.ReleaseComObject(device);
                }

                Marshal.ReleaseComObject(enumerator);
            }
        }
        catch (Exception ex)
        {
            failure = ex.GetType().Name + ": " + ex.Message;
            return null;
        }
    }

    /// <summary>
    /// Returns one capture device's mix format, or null with a reason.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The counterpart of <see cref="ReadDefaultFormat"/>, pointed the other way, and it exists for
    /// the same reason: a hardware input has to be opened at the format the device actually speaks,
    /// and the only way to learn that is to ask the device.
    /// </para>
    /// <para>
    /// This is why it lives here and not next to the device list. Activating an
    /// <c>IAudioClient</c> is opening the audio surface, and the product's own boundary says exactly
    /// two places may name it. A format probe that sat beside a list of names would be a third.
    /// </para>
    /// </remarks>
    public static WasapiFormat? ReadCaptureFormat(string deviceId, out string? failure)
    {
        failure = null;
        IMMDevice? device = null;
        IAudioClient? client = null;

        try
        {
            var type = Type.GetTypeFromCLSID(CoreAudioGuids.MMDeviceEnumerator);
            if (type is null)
            {
                failure = "the MMDeviceEnumerator class could not be resolved";
                return null;
            }

            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
            try
            {
                enumerator.GetDevice(deviceId, out device);

                if (device is null)
                {
                    failure = "this capture device is no longer there";
                    return null;
                }

                var iid = WasapiConstants.IidAudioClient;
                device.Activate(ref iid, WasapiConstants.ClsCtxAll, IntPtr.Zero, out object raw);
                client = (IAudioClient)raw;

                int hr = client.GetMixFormat(out IntPtr pFormat);
                if (hr < 0)
                {
                    failure = $"GetMixFormat failed: 0x{hr:X8}";
                    return null;
                }

                try
                {
                    return WasapiFormat.FromPointer(pFormat);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(pFormat);
                }
            }
            finally
            {
                if (client is not null)
                {
                    Marshal.ReleaseComObject(client);
                }

                if (device is not null)
                {
                    Marshal.ReleaseComObject(device);
                }

                Marshal.ReleaseComObject(enumerator);
            }
        }
        catch (Exception ex)
        {
            failure = ex.GetType().Name + ": " + ex.Message;
            return null;
        }
    }

    /// <summary>Activates a process-tree loopback capture client for one process.</summary>
    public static IAudioClient? ActivateProcessCapture(uint processId, out string? failure)
    {
        failure = null;

        var parameters = new ProcessLoopbackActivation
        {
            ActivationType = WasapiConstants.ActivationTypeProcessLoopback,
            TargetProcessId = unchecked((int)processId),
            ProcessLoopbackMode = WasapiConstants.ProcessLoopbackModeIncludeTree,
        };

        int size = Marshal.SizeOf<ProcessLoopbackActivation>();
        IntPtr blob = Marshal.AllocHGlobal(size);
        IntPtr variant = Marshal.AllocHGlobal(Marshal.SizeOf<PropVariantBlob>());

        try
        {
            Marshal.StructureToPtr(parameters, blob, false);

            var propVariant = new PropVariantBlob
            {
                VarType = WasapiConstants.VarTypeBlob,
                BlobSize = (uint)size,
                BlobData = blob,
            };

            Marshal.StructureToPtr(propVariant, variant, false);

            var handler = new WasapiActivationHandler();
            var iid = WasapiConstants.IidAudioClient;

            int hr = WasapiNative.ActivateAudioInterfaceAsync(
                WasapiConstants.ProcessLoopbackDevice, ref iid, variant, handler, out _);

            if (hr < 0)
            {
                failure = $"ActivateAudioInterfaceAsync failed: 0x{hr:X8}";
                return null;
            }

            // Five seconds is not a latency budget: this runs when a chain is switched on, not per
            // block, and the callback normally lands in under a millisecond.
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
        catch (Exception ex)
        {
            failure = ex.GetType().Name + ": " + ex.Message;
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(variant);
            Marshal.FreeHGlobal(blob);
        }
    }
}
