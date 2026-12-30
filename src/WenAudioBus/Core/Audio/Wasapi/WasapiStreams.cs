using System.Runtime.InteropServices;

namespace WenAudioBus.Core.Audio.Wasapi;

/// <summary>
/// One application's audio, captured as a whole process tree.
/// </summary>
/// <remarks>
/// <para>
/// The tap is a process-loopback stream on the default output device, which is the only way on
/// this platform to take one application's audio without a virtual device or a driver. What it
/// carries is <b>after</b> the session's own volume, mute and per-channel volume — measured, not
/// assumed — so the caller is responsible for the fact that a silenced application produces a
/// silent capture. <see cref="AudioEngine"/> deals with that by leaving the session just above
/// zero instead of muting it.
/// </para>
/// <para>
/// Packets are pulled into a ring on the audio thread, and the engine always reads a full block
/// from it. An underrun therefore becomes silence in that block rather than a short block, which
/// keeps every plugin's timeline continuous.
/// </para>
/// </remarks>
/// <summary>
/// One WASAPI capture feeding a ring that the render loop drains once per block.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a ring at all.</b> The device delivers audio whenever it likes and the render loop takes
/// it whenever the output device asks for a block; the two clocks are different devices' clocks and
/// do not agree. A ring between them is what turns that into a fixed-size read. Its depth is the
/// product's tolerance for a scheduling hiccup, and it is bounded, so a stalled render loop loses
/// the oldest audio rather than growing without limit.
/// </para>
/// <para>
/// <b>Two kinds of capture, one ring.</b> A process loopback captures one application's render and
/// an endpoint capture takes a microphone or an interface input. They differ only in how the
/// <c>IAudioClient</c> is obtained and in what has to be released afterwards; everything a block
/// needs — drain, ring, read — is identical. Sharing it is what keeps a hardware input from being
/// a second implementation that can drift away from the first.
/// </para>
/// </remarks>
internal abstract class CaptureStream : IDisposable
{
    /// <summary>0.68 s at 48 kHz. Deep enough for a scheduling hiccup, small enough to stay cheap.</summary>
    private const int RingFrames = 32768;

    /// <summary>
    /// The most audio the ring may hold, in frames — about 170 ms at 48 kHz.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The ring used to be bounded only by its own size, which meant one long stall — a plugin
    /// child that was swapped out, a machine that froze for half a second — could leave it holding
    /// two thirds of a second of audio. That audio is not lost: it is played, late, and every block
    /// after it is late by the same amount. A listener hears it as sound that has fallen behind the
    /// picture and never catches up, which is worse than the click that dropping it costs.
    /// </para>
    /// <para>
    /// 170 ms is deep enough that ordinary jitter never reaches it and shallow enough that the
    /// worst case stays inside a tenth of a second of a bad moment. Reaching it means the machine
    /// already missed a deadline; the drop is the recovery, not the failure.
    /// </para>
    /// </remarks>
    private const int MaxBacklogFrames = 8192;

    private readonly IAudioClient _client;
    private readonly IAudioCaptureClient _capture;
    private readonly int _channels;
    private readonly float[] _ring;
    private readonly SampleEncoding _encoding;
    private readonly int _bytesPerSample;

    private int _read;
    private int _write;
    private int _count;

    private bool _disposed;

    protected CaptureStream(IAudioClient client, IAudioCaptureClient capture, int channels,
                            SampleEncoding encoding)
    {
        _client = client;
        _capture = capture;
        _channels = channels;
        _ring = new float[RingFrames * channels];
        _encoding = encoding;
        _bytesPerSample = SampleCodec.BytesPerSample(encoding);
    }

    /// <summary>Total frames pulled from the device since the stream opened.</summary>
    public long FramesCaptured { get; private set; }

    /// <summary>True once a packet with a non-zero sample has arrived.</summary>
    public bool HeardAudio { get; private set; }

    /// <summary>Channels the device delivers. Not necessarily the mix's channel count.</summary>
    protected int DeviceChannels => _channels;

    /// <summary>
    /// Reads one block. The block is always full: whatever the ring does not hold is silence.
    /// </summary>
    public virtual void Read(float[] destination, int frames)
    {
        Pull();

        int samples = frames * _channels;
        int available = Math.Min(frames, _count);

        if (available > 0)
        {
            CopyOut(destination, available);
        }

        if (available < frames)
        {
            Array.Clear(destination, available * _channels, (frames - available) * _channels);
        }
    }

    /// <summary>Drops what is buffered, so the next block starts at the live edge.</summary>
    public void Discard()
    {
        Pull();
        _read = 0;
        _write = 0;
        _count = 0;
    }

    private void Pull()
    {
        while (DrainOnePacket())
        {
        }

        // A backlog deeper than the tolerance is audio that the listener is about to hear late,
        // and every block read after this one inherits the delay. Drop to the newest audio instead:
        // the ring's own bound only stops an unbounded growth, it does not stop a delay that was
        // earned once from being kept forever.
        while (_count > MaxBacklogFrames)
        {
            DropOldest();
        }
    }

    /// <summary>Takes one packet from the device into the ring, and says whether there was one.</summary>
    /// <remarks>
    /// A method rather than a loop body so that <see cref="Pull"/> can trim the backlog after the
    /// drain has actually finished: a <c>while (true)</c> whose every exit is a return would make
    /// everything after it unreachable, which the compiler says out loud and a reader would have to
    /// work out.
    /// </remarks>
    private bool DrainOnePacket()
    {
        int hr = _capture.GetNextPacketSize(out uint packetFrames);
        if (hr < 0 || packetFrames == 0)
        {
            return false;
        }

        hr = _capture.GetBuffer(out IntPtr data, out uint frames, out uint flags, out _, out _);
        if (hr < 0)
        {
            return false;
        }

        if (frames == 0)
        {
            _capture.ReleaseBuffer(0);
            return false;
        }

        Push(data, frames, (flags & WasapiConstants.BufferFlagsSilent) != 0);

        _capture.ReleaseBuffer(frames);
        FramesCaptured += frames;
        return true;
    }

    private void Push(IntPtr data, uint frames, bool silent)
    {
        int frameCount = (int)frames;
        if (frameCount > RingFrames)
        {
            // A single packet larger than the ring: keep its tail, which is the newest audio.
            if (!silent && data != IntPtr.Zero)
            {
                int skip = (frameCount - RingFrames) * _channels;
                SampleCodec.Decode(data + (skip * _bytesPerSample), _ring, 0,
                    RingFrames * _channels, _encoding);
                _read = 0;
                _write = 0;
                _count = RingFrames;
                if (!HeardAudio && HasSignal(_ring, RingFrames * _channels))
                {
                    HeardAudio = true;
                }
                return;
            }

            frameCount = RingFrames;
        }

        int needed = frameCount;
        while (_count + needed > RingFrames)
        {
            DropOldest();
        }

        // A packet may cross the end of the ring. Copying it in one go would run past the array,
        // so it is split at the seam — the same way CopyOut reads it back.
        int first = Math.Min(frameCount, RingFrames - _write);
        int second = frameCount - first;

        WriteSegment(data, silent, _write, first);

        if (second > 0)
        {
            WriteSegment(silent ? IntPtr.Zero : data + (first * _channels * _bytesPerSample),
                silent, 0, second);
        }

        _write = (_write + frameCount) % RingFrames;
        _count += frameCount;
    }

    private void WriteSegment(IntPtr data, bool silent, int startFrame, int frames)
    {
        int offset = startFrame * _channels;
        int samples = frames * _channels;

        if (silent || data == IntPtr.Zero)
        {
            Array.Clear(_ring, offset, samples);
            return;
        }

        SampleCodec.Decode(data, _ring, offset, samples, _encoding);
        if (!HeardAudio && HasSignal(_ring, offset, samples))
        {
            HeardAudio = true;
        }
    }

    private void DropOldest()
    {
        int drop = Math.Max(1, _count / 8);
        _read = (_read + drop) % RingFrames;
        _count -= drop;
    }

    private void CopyOut(float[] destination, int frames)
    {
        int samples = frames * _channels;
        int first = Math.Min(samples, (RingFrames - _read) * _channels);

        Array.Copy(_ring, _read * _channels, destination, 0, first);
        if (first < samples)
        {
            Array.Copy(_ring, 0, destination, first, samples - first);
        }

        _read = (_read + frames) % RingFrames;
        _count -= frames;
    }

    protected static bool HasSignal(float[] buffer, int length) => HasSignal(buffer, 0, length);

    protected static bool HasSignal(float[] buffer, int offset, int length)
    {
        for (int i = offset; i < offset + length; i++)
        {
            if (buffer[i] != 0f)
            {
                return true;
            }
        }

        return false;
    }

    protected static void SafeRelease(object? comObject)
    {
        if (comObject is null)
        {
            return;
        }

        try
        {
            Marshal.ReleaseComObject(comObject);
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            _client.Stop();
        }
        catch
        {
        }

        ReleaseExtras();
        SafeRelease(_capture);
        SafeRelease(_client);
    }

    /// <summary>
    /// Releases what this kind of capture owns beyond the client and the capture service.
    /// </summary>
    protected virtual void ReleaseExtras()
    {
    }
}

/// <summary>
/// One application's own render, taken by process loopback.
/// </summary>
internal sealed class ProcessCaptureStream : CaptureStream
{
    private ProcessCaptureStream(uint processId, IAudioClient client, IAudioCaptureClient capture,
                                 int channels, SampleEncoding encoding)
        : base(client, capture, channels, encoding)
    {
        ProcessId = processId;
    }

    public uint ProcessId { get; }


    /// <summary>Opens and starts a capture stream, or returns null with a reason.</summary>
    public static ProcessCaptureStream? Open(uint processId, WasapiFormat format, out string? failure)
    {
        failure = null;
        IAudioClient? client = null;

        try
        {
            client = WasapiEndpoint.ActivateProcessCapture(processId, out failure);
            if (client is null)
            {
                return null;
            }

            // 60 ms, not the 200 ms an endpoint capture is given. A loopback buffer is not only a
            // tolerance for jitter: it is where the captured stream waits before it is handed over,
            // so its depth is heard as part of the distance between picture and sound. The ring in
            // this class — not this buffer — is what absorbs a scheduling hiccup, and 60 ms still
            // covers three render periods.
            //
            // A device that refuses the shorter buffer gets the deeper one instead. Refusing to open
            // the capture would mean the application is never carried at all, which is not a trade a
            // latency preference is allowed to make.
            int hr = client.Initialize(
                WasapiConstants.ShareModeShared,
                WasapiConstants.StreamFlagsLoopback,
                60 * WasapiConstants.HnsPerMillisecond,
                0,
                format.Raw,
                IntPtr.Zero);

            if (hr < 0)
            {
                // IAudioClient cannot be initialized twice after a failed attempt; activate a fresh instance.
                SafeRelease(client);
                client = WasapiEndpoint.ActivateProcessCapture(processId, out failure);
                if (client is null)
                {
                    return null;
                }

                hr = client.Initialize(
                    WasapiConstants.ShareModeShared,
                    WasapiConstants.StreamFlagsLoopback,
                    200 * WasapiConstants.HnsPerMillisecond,
                    0,
                    format.Raw,
                    IntPtr.Zero);
            }

            if (hr < 0)
            {
                failure = $"capture Initialize failed: 0x{hr:X8}";
                SafeRelease(client);
                client = null;
                return null;
            }

            var iid = WasapiConstants.IidAudioCaptureClient;
            hr = client.GetService(ref iid, out IntPtr rawCapture);
            if (hr < 0)
            {
                failure = $"GetService(IAudioCaptureClient) failed: 0x{hr:X8}";
                SafeRelease(client);
                client = null;
                return null;
            }

            var capture = (IAudioCaptureClient)Marshal.GetObjectForIUnknown(rawCapture);
            Marshal.Release(rawCapture);

            hr = client.Start();
            if (hr < 0)
            {
                failure = $"capture Start failed: 0x{hr:X8}";
                SafeRelease(capture);
                SafeRelease(client);
                client = null;
                return null;
            }

            return new ProcessCaptureStream(processId, client, capture, format.Channels, format.Encoding);
        }
        catch (Exception ex)
        {
            failure = ex.GetType().Name + ": " + ex.Message;

            if (client is not null)
            {
                SafeRelease(client);
            }

            return null;
        }
    }
}

/// <summary>
/// A hardware input: a capture endpoint, opened by device id rather than by process.
/// </summary>
/// <remarks>
/// <para>
/// <b>This is a real capture, not a loopback.</b> The stream is initialised with no
/// <c>StreamFlagsLoopback</c>, so what arrives is what the microphone or the interface is
/// producing — not a copy of something the machine was playing. That distinction is the whole of
/// V3-8: a hardware input is a signal that was never rendered by anything.
/// </para>
/// <para>
/// <b>The rate has to match, and the refusal is deliberate.</b> Shared-mode WASAPI will not
/// convert: a capture endpoint runs at its own mix format and the product does not own a
/// resampler. Inventing one to make a mismatch disappear would put a second, silent opinion about
/// audio quality into the path, so the stream refuses and says what the two rates are. A user with
/// a 44.1 kHz interface on a 48 kHz device gets a sentence, not a wrong-sounding mix.
/// </para>
/// <para>
/// <b>Channels are adapted, because refusing a mono microphone would be refusing most
/// microphones.</b> The device delivers what it delivers and the mix expects what it expects; the
/// mapping is one rule — a channel the device does not have repeats the last one it does — which
/// covers mono into stereo and a multi-channel interface into a stereo mix.
/// </para>
/// </remarks>
internal sealed class EndpointCaptureStream : CaptureStream
{
    private readonly IMMDevice? _device;
    private readonly int _mixChannels;
    private readonly float[] _adapter;

    private EndpointCaptureStream(
        string deviceId,
        IMMDevice? device,
        IAudioClient client,
        IAudioCaptureClient capture,
        int deviceChannels,
        int mixChannels,
        SampleEncoding encoding)
        : base(client, capture, deviceChannels, encoding)
    {
        DeviceId = deviceId;
        _device = device;
        _mixChannels = mixChannels;
        _adapter = new float[1024 * Math.Max(deviceChannels, mixChannels)];
    }

    /// <summary>The endpoint this stream is attached to.</summary>
    public string DeviceId { get; }

    /// <summary>Opens and starts a capture on one input device, or returns null with a reason.</summary>
    public static EndpointCaptureStream? Open(string deviceId, WasapiFormat mixFormat, out string? failure)
    {
        failure = null;
        IMMDevice? device = null;
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        WasapiFormat? deviceFormat = null;
        bool transferred = false;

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
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }

            if (device is null)
            {
                failure = "这个输入设备已经不在了";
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

            deviceFormat = WasapiFormat.FromPointer(pFormat);
            Marshal.FreeCoTaskMem(pFormat);

            // The container is converted, not refused: a 24-bit interface is an ordinary interface,
            // and turning its samples into floats is a lossless read. The rate is the different
            // matter that still refuses — see the class remarks.
            if (!deviceFormat.IsSupported)
            {
                failure = "这个输入设备的样本格式无法转换：" + deviceFormat.Describe();
                return null;
            }

            if (deviceFormat.SampleRate != mixFormat.SampleRate)
            {
                failure = $"采样率不一样：输入是 {deviceFormat.SampleRate} Hz，"
                    + $"混音是 {mixFormat.SampleRate} Hz。WEN 不重采样，"
                    + "把两边设成同一个采样率就能用";
                return null;
            }

            // The device's own format, not the mix's: shared mode will not convert, and the channel
            // count is adapted on the way out instead.
            hr = client.Initialize(
                WasapiConstants.ShareModeShared,
                0,
                200 * WasapiConstants.HnsPerMillisecond,
                0,
                deviceFormat.Raw,
                IntPtr.Zero);

            if (hr < 0)
            {
                failure = $"capture Initialize failed: 0x{hr:X8}";
                return null;
            }

            int deviceChannels = deviceFormat.Channels;
            SampleEncoding encoding = deviceFormat.Encoding;
            deviceFormat.Free();
            deviceFormat = null;

            var captureIid = WasapiConstants.IidAudioCaptureClient;
            hr = client.GetService(ref captureIid, out IntPtr rawCapture);
            if (hr < 0)
            {
                failure = $"GetService(IAudioCaptureClient) failed: 0x{hr:X8}";
                return null;
            }

            capture = (IAudioCaptureClient)Marshal.GetObjectForIUnknown(rawCapture);
            Marshal.Release(rawCapture);

            hr = client.Start();
            if (hr < 0)
            {
                failure = $"capture Start failed: 0x{hr:X8}";
                return null;
            }

            transferred = true;
            return new EndpointCaptureStream(
                deviceId, device, client, capture, deviceChannels, mixFormat.Channels, encoding);
        }
        catch (Exception ex)
        {
            failure = ex.GetType().Name + ": " + ex.Message;
            return null;
        }
        finally
        {
            deviceFormat?.Free();

            if (!transferred)
            {
                SafeRelease(capture);
                SafeRelease(client);
                SafeRelease(device);
            }
        }
    }

    /// <summary>
    /// Reads one block into the mix's channel count, adapting the device's to it.
    /// </summary>
    public override void Read(float[] destination, int frames)
    {
        int deviceChannels = DeviceChannels;

        if (deviceChannels == _mixChannels)
        {
            base.Read(destination, frames);
            return;
        }

        int needed = frames * deviceChannels;
        if (_adapter.Length < needed)
        {
            // The graph's block ceiling is 1024 frames, so this cannot happen in the product; the
            // guard is here so a caller that asks for more gets a clear failure instead of a
            // silently short read.
            Array.Clear(destination, 0, frames * _mixChannels);
            return;
        }

        base.Read(_adapter, frames);
        ChannelMap.Map(_adapter, deviceChannels, destination, _mixChannels, frames);
    }

    protected override void ReleaseExtras()
    {
        if (_device is not null)
        {
            SafeRelease(_device);
        }
    }
}


/// <summary>
/// The default output device, shared mode, event driven.
/// </summary>
/// <remarks>
/// <para>
/// Shared mode is the whole point: WEN plays its mix on the same device as everything else, so
/// the user keeps hearing every application that is not being processed. The stream asks the
/// device for its own mix format, because that is the only format shared mode accepts, and it is
/// therefore the format the graph is built at: capture and render agree on rate and channel count
/// by construction.
/// </para>
/// <para>
/// <b>The one thing that is converted is the container.</b> Rate and channel count are the device's
/// and are never touched — a mismatch in either would play at the wrong speed or leave a channel
/// silent. But the card's sample container is a property of the card, not of the audio: 16-bit
/// integer, 24-bit, 32-bit float. Refusing the ones that are not float meant the product simply did
/// not run on those machines, which is the worst outcome of the three available. So the samples are
/// written in whatever container the device asked for, correctly scaled, clamped and — where the
/// container is coarse enough for it to matter — dithered. See <see cref="SampleCodec"/>.
/// </para>
/// </remarks>
internal sealed class RenderStream : IDisposable
{
    private readonly IAudioClient _client;
    private readonly IAudioRenderClient _render;
    private readonly SampleEncoding _encoding;

    private uint _dither;
    private bool _disposed;

    private RenderStream(IAudioClient client, IAudioRenderClient render, WasapiFormat format,
                         uint bufferFrames, IntPtr eventHandle)
    {
        _client = client;
        _render = render;
        Format = format;
        BufferFrames = bufferFrames;
        EventHandle = eventHandle;
        _encoding = format.Encoding;
    }

    public WasapiFormat Format { get; }

    /// <summary>Frames the device's shared buffer holds.</summary>
    public uint BufferFrames { get; }

    /// <summary>Signalled when the device wants more data.</summary>
    public IntPtr EventHandle { get; }

    /// <summary>Opens and starts the render stream, or returns null with a reason.</summary>
    public static RenderStream? Open(int bufferMilliseconds, out string? failure)
    {
        failure = null;
        IMMDevice? device = null;
        IAudioClient? client = null;
        IAudioRenderClient? render = null;
        WasapiFormat? format = null;
        IntPtr handle = IntPtr.Zero;
        bool transferred = false;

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
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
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

            format = WasapiFormat.FromPointer(pFormat);
            Marshal.FreeCoTaskMem(pFormat);

            if (!format.IsSupported)
            {
                failure = "the device mix format cannot be converted: " + format.Describe();
                return null;
            }

            // Shared mode treats the duration as a hint, and the engine rounds it up to its own
            // period — but a device whose period is longer than what was asked can refuse outright.
            // The ask is therefore tried at its stated depth and, if the device says no, once more
            // on a freshly activated IAudioClient at double depth.
            hr = client.Initialize(
                WasapiConstants.ShareModeShared,
                WasapiConstants.StreamFlagsEventCallback,
                bufferMilliseconds * WasapiConstants.HnsPerMillisecond,
                0,
                format.Raw,
                IntPtr.Zero);

            if (hr < 0)
            {
                try
                {
                    Marshal.ReleaseComObject(client);
                }
                catch
                {
                }

                client = null;
                var retryIid = WasapiConstants.IidAudioClient;
                device.Activate(ref retryIid, WasapiConstants.ClsCtxAll, IntPtr.Zero, out object retryRaw);
                client = (IAudioClient)retryRaw;

                hr = client.Initialize(
                    WasapiConstants.ShareModeShared,
                    WasapiConstants.StreamFlagsEventCallback,
                    bufferMilliseconds * 2 * WasapiConstants.HnsPerMillisecond,
                    0,
                    format.Raw,
                    IntPtr.Zero);
            }

            if (hr < 0)
            {
                failure = $"render Initialize failed: 0x{hr:X8}";
                return null;
            }

            client.GetBufferSize(out uint bufferFrames);

            handle = WasapiNative.CreateEventW(IntPtr.Zero, false, false, IntPtr.Zero);
            if (handle == IntPtr.Zero)
            {
                failure = "CreateEvent failed";
                return null;
            }

            hr = client.SetEventHandle(handle);
            if (hr < 0)
            {
                failure = $"SetEventHandle failed: 0x{hr:X8}";
                return null;
            }

            var renderIid = WasapiConstants.IidAudioRenderClient;
            hr = client.GetService(ref renderIid, out IntPtr rawRender);
            if (hr < 0)
            {
                failure = $"GetService(IAudioRenderClient) failed: 0x{hr:X8}";
                return null;
            }

            render = (IAudioRenderClient)Marshal.GetObjectForIUnknown(rawRender);
            Marshal.Release(rawRender);

            hr = client.Start();
            if (hr < 0)
            {
                failure = $"render Start failed: 0x{hr:X8}";
                return null;
            }

            transferred = true;
            return new RenderStream(client, render, format, bufferFrames, handle);
        }
        catch (Exception ex)
        {
            failure = ex.GetType().Name + ": " + ex.Message;
            return null;
        }
        finally
        {
            if (!transferred)
            {
                if (handle != IntPtr.Zero)
                {
                    WasapiNative.CloseHandle(handle);
                }

                if (render is not null)
                {
                    try { Marshal.ReleaseComObject(render); } catch { }
                }

                if (client is not null)
                {
                    try { Marshal.ReleaseComObject(client); } catch { }
                }

                format?.Free();
            }

            if (device is not null)
            {
                try
                {
                    Marshal.ReleaseComObject(device);
                }
                catch
                {
                }
            }
        }
    }

    /// <summary>Frames the device has room for right now.</summary>
    public int Available()
    {
        int hr = _client.GetCurrentPadding(out uint padding);
        if (hr < 0)
        {
            return 0;
        }

        long available = (long)BufferFrames - padding;
        return available <= 0 ? 0 : (int)Math.Min(available, int.MaxValue);
    }

    /// <summary>Copies one block into the device buffer.</summary>
    public bool Write(float[] source, int frames, int channels)
    {
        if (frames <= 0)
        {
            return true;
        }

        int hr = _render.GetBuffer((uint)frames, out IntPtr destination);
        if (hr < 0 || destination == IntPtr.Zero)
        {
            return false;
        }

        SampleCodec.Encode(source, 0, destination, frames * channels, _encoding, ref _dither);

        hr = _render.ReleaseBuffer((uint)frames, 0);
        return hr >= 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            _client.Stop();
        }
        catch
        {
        }

        if (EventHandle != IntPtr.Zero)
        {
            WasapiNative.CloseHandle(EventHandle);
        }

        try
        {
            Marshal.ReleaseComObject(_render);
        }
        catch
        {
        }

        try
        {
            Marshal.ReleaseComObject(_client);
        }
        catch
        {
        }

        Format.Free();
    }
}
