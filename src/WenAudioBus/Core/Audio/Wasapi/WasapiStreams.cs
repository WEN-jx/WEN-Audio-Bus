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
internal sealed class ProcessCaptureStream : IDisposable
{
    /// <summary>0.68 s at 48 kHz. Deep enough for a scheduling hiccup, small enough to stay cheap.</summary>
    private const int RingFrames = 32768;

    private readonly IAudioClient _client;
    private readonly IAudioCaptureClient _capture;
    private readonly int _channels;
    private readonly float[] _ring;

    private int _read;
    private int _write;
    private int _count;

    private bool _disposed;

    private ProcessCaptureStream(uint processId, IAudioClient client, IAudioCaptureClient capture,
                                 int channels)
    {
        ProcessId = processId;
        _client = client;
        _capture = capture;
        _channels = channels;
        _ring = new float[RingFrames * channels];
    }

    public uint ProcessId { get; }

    /// <summary>Total frames pulled from the device since the stream opened.</summary>
    public long FramesCaptured { get; private set; }

    /// <summary>True once a packet with a non-zero sample has arrived.</summary>
    public bool HeardAudio { get; private set; }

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

            // 200 ms is the room the device gets to buffer; the engine drains it every render
            // period, so the ring — not this buffer — is what absorbs jitter.
            int hr = client.Initialize(
                WasapiConstants.ShareModeShared,
                WasapiConstants.StreamFlagsLoopback,
                200 * WasapiConstants.HnsPerMillisecond,
                0,
                format.Raw,
                IntPtr.Zero);

            if (hr < 0)
            {
                failure = $"capture Initialize failed: 0x{hr:X8}";
                Marshal.ReleaseComObject(client);
                return null;
            }

            var iid = WasapiConstants.IidAudioCaptureClient;
            hr = client.GetService(ref iid, out IntPtr rawCapture);
            if (hr < 0)
            {
                failure = $"GetService(IAudioCaptureClient) failed: 0x{hr:X8}";
                Marshal.ReleaseComObject(client);
                return null;
            }

            var capture = (IAudioCaptureClient)Marshal.GetObjectForIUnknown(rawCapture);
            Marshal.Release(rawCapture);

            hr = client.Start();
            if (hr < 0)
            {
                failure = $"capture Start failed: 0x{hr:X8}";
                Marshal.ReleaseComObject(capture);
                Marshal.ReleaseComObject(client);
                return null;
            }

            return new ProcessCaptureStream(processId, client, capture, format.Channels);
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

    /// <summary>
    /// Reads one block. The block is always full: whatever the ring does not hold is silence.
    /// </summary>
    public void Read(float[] destination, int frames)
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
        while (true)
        {
            int hr = _capture.GetNextPacketSize(out uint packetFrames);
            if (hr < 0 || packetFrames == 0)
            {
                return;
            }

            hr = _capture.GetBuffer(out IntPtr data, out uint frames, out uint flags, out _, out _);
            if (hr < 0)
            {
                return;
            }

            if (frames == 0)
            {
                _capture.ReleaseBuffer(0);
                continue;
            }

            Push(data, frames, (flags & WasapiConstants.BufferFlagsSilent) != 0);

            _capture.ReleaseBuffer(frames);
            FramesCaptured += frames;
        }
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
                Marshal.Copy(data + (skip * sizeof(float)), _ring, 0, RingFrames * _channels);
                _read = 0;
                _write = 0;
                _count = RingFrames;
                HeardAudio |= HasSignal(_ring, RingFrames * _channels);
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
            WriteSegment(silent ? IntPtr.Zero : data + (first * _channels * sizeof(float)),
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

        Marshal.Copy(data, _ring, offset, samples);
        HeardAudio |= HasSignal(_ring, offset, samples);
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

    private static bool HasSignal(float[] buffer, int length) => HasSignal(buffer, 0, length);

    private static bool HasSignal(float[] buffer, int offset, int length)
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

    private static void SafeRelease(object? comObject)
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

        SafeRelease(_capture);
        SafeRelease(_client);
    }
}

/// <summary>
/// The default output device, shared mode, event driven.
/// </summary>
/// <remarks>
/// Shared mode is the whole point: WEN plays its mix on the same device as everything else, so
/// the user keeps hearing every application that is not being processed. The stream asks the
/// device for its own mix format and never converts, because capture and render then agree on
/// rate and channel count by construction.
/// </remarks>
internal sealed class RenderStream : IDisposable
{
    private readonly IAudioClient _client;
    private readonly IAudioRenderClient _render;

    private bool _disposed;

    private RenderStream(IAudioClient client, IAudioRenderClient render, WasapiFormat format,
                         uint bufferFrames, IntPtr eventHandle)
    {
        _client = client;
        _render = render;
        Format = format;
        BufferFrames = bufferFrames;
        EventHandle = eventHandle;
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
                Marshal.ReleaseComObject(client);
                return null;
            }

            var format = WasapiFormat.FromPointer(pFormat);
            Marshal.FreeCoTaskMem(pFormat);

            if (!format.IsFloat || format.ContainerBits != 32)
            {
                failure = "the device mix format is not 32-bit float: " + format.Describe();
                format.Free();
                Marshal.ReleaseComObject(client);
                return null;
            }

            hr = client.Initialize(
                WasapiConstants.ShareModeShared,
                WasapiConstants.StreamFlagsEventCallback,
                bufferMilliseconds * WasapiConstants.HnsPerMillisecond,
                0,
                format.Raw,
                IntPtr.Zero);

            if (hr < 0)
            {
                failure = $"render Initialize failed: 0x{hr:X8}";
                format.Free();
                Marshal.ReleaseComObject(client);
                return null;
            }

            client.GetBufferSize(out uint bufferFrames);

            IntPtr handle = WasapiNative.CreateEventW(IntPtr.Zero, false, false, IntPtr.Zero);
            if (handle == IntPtr.Zero)
            {
                failure = "CreateEvent failed";
                format.Free();
                Marshal.ReleaseComObject(client);
                return null;
            }

            hr = client.SetEventHandle(handle);
            if (hr < 0)
            {
                failure = $"SetEventHandle failed: 0x{hr:X8}";
                WasapiNative.CloseHandle(handle);
                format.Free();
                Marshal.ReleaseComObject(client);
                return null;
            }

            var renderIid = WasapiConstants.IidAudioRenderClient;
            hr = client.GetService(ref renderIid, out IntPtr rawRender);
            if (hr < 0)
            {
                failure = $"GetService(IAudioRenderClient) failed: 0x{hr:X8}";
                WasapiNative.CloseHandle(handle);
                format.Free();
                Marshal.ReleaseComObject(client);
                return null;
            }

            var render = (IAudioRenderClient)Marshal.GetObjectForIUnknown(rawRender);
            Marshal.Release(rawRender);

            hr = client.Start();
            if (hr < 0)
            {
                failure = $"render Start failed: 0x{hr:X8}";
                Marshal.ReleaseComObject(render);
                WasapiNative.CloseHandle(handle);
                format.Free();
                Marshal.ReleaseComObject(client);
                return null;
            }

            return new RenderStream(client, render, format, bufferFrames, handle);
        }
        catch (Exception ex)
        {
            failure = ex.GetType().Name + ": " + ex.Message;

            if (client is not null)
            {
                try
                {
                    Marshal.ReleaseComObject(client);
                }
                catch
                {
                }
            }

            return null;
        }
        finally
        {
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

        Marshal.Copy(source, 0, destination, frames * channels);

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
