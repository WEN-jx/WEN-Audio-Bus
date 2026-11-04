using System.Runtime.InteropServices;
namespace WenAudioBus.Core.Audio.Wasapi;

/// <summary>
/// A capture stream opened only to be looked at: it reads an input's level and throws the samples
/// away.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this exists at all.</b> The obvious way to draw an input's waveform is the endpoint's own
/// meter, and it is the wrong way: measured on this machine, <c>IAudioMeterInformation</c> on a
/// capture endpoint reports zero while nothing is capturing it, even with sound playing into the
/// device. A meter that only moves once something else already opened the device would be a picture
/// that is flat exactly when it is needed. So the picture opens a shared-mode stream of its own —
/// the same thing Windows' own "test your microphone" does — and closes it when the mixer is no
/// longer on screen.
/// </para>
/// <para>
/// <b>It changes nothing.</b> Shared mode, no processing, no writes, and the samples are read for
/// their absolute maximum and dropped in the same loop. WEN's own capture of the same device is
/// untouched: shared mode is meant to have several clients, and both are shared.
/// </para>
/// <para>
/// <b>It costs one thread per visible input, and only while visible.</b> That is the bound the
/// product is willing to pay for a meter; a hidden mixer opens nothing.
/// </para>
/// </remarks>
internal sealed class MeterStream : IPeakSource, IDisposable
{
    private readonly IAudioClient _client;
    private readonly IAudioCaptureClient _capture;
    private readonly int _channels;
    private readonly SampleEncoding _encoding;
    private readonly Thread _worker;
    private readonly ManualResetEventSlim _stop = new(false);

    private volatile float _peak;
    private volatile bool _running = true;
    private volatile bool _reading;
    private int _disposed;

    private MeterStream(IAudioClient client, IAudioCaptureClient capture, int channels,
                        string deviceId, SampleEncoding encoding)
    {
        _client = client;
        _capture = capture;
        _channels = Math.Max(1, channels);
        _encoding = encoding;
        DeviceId = deviceId;

        _worker = new Thread(Loop)
        {
            IsBackground = true,
            Name = "wen-meter",
        };
    }

    public string DeviceId { get; }

    /// <summary>Opens a metering stream on one input device, or returns null with the reason.</summary>
    public static MeterStream? Open(string? deviceId, out string? failure)
    {
        failure = null;

        if (string.IsNullOrEmpty(deviceId))
        {
            failure = "no device id";
            return null;
        }

        IMMDevice? device = null;
        IAudioClient? client = null;

        try
        {
            var type = Type.GetTypeFromCLSID(CoreAudioGuids.MMDeviceEnumerator);
            if (type is null)
            {
                failure = "the device enumerator could not be created";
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
                failure = "the device is gone";
                return null;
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

            if (!format.IsSupported)
            {
                // A meter reads a level, not a stream: there is nothing to convert into, and a
                // device whose samples cannot be read is a device whose picture cannot be drawn.
                failure = "the device's sample format cannot be read: " + format.Describe();
                format.Free();
                Marshal.ReleaseComObject(client);
                return null;
            }

            int channels = format.Channels;

            hr = client.Initialize(
                WasapiConstants.ShareModeShared,
                0,
                200 * WasapiConstants.HnsPerMillisecond,
                0,
                format.Raw,
                IntPtr.Zero);

            format.Free();

            if (hr < 0)
            {
                failure = $"Initialize failed: 0x{hr:X8}";
                Marshal.ReleaseComObject(client);
                return null;
            }

            var captureIid = WasapiConstants.IidAudioCaptureClient;
            hr = client.GetService(ref captureIid, out IntPtr rawCapture);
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
                failure = $"Start failed: 0x{hr:X8}";
                Marshal.ReleaseComObject(capture);
                Marshal.ReleaseComObject(client);
                return null;
            }

            var stream = new MeterStream(client, capture, channels, deviceId, format.Encoding);
            stream._worker.Start();
            return stream;
        }
        catch (Exception ex)
        {
            failure = ex.GetType().Name + ": " + ex.Message;

            if (client is not null)
            {
                Marshal.ReleaseComObject(client);
            }

            return null;
        }
        finally
        {
            if (device is not null)
            {
                Marshal.FinalReleaseComObject(device);
            }
        }
    }

    /// <summary>True once a packet has been read, so "silent" can be told from "not yet running".</summary>
    public bool IsReading => _reading;

    public bool TryReadPeak(out float peak)
    {
        peak = _peak;
        return _reading;
    }

    private void Loop()
    {
        var buffer = new float[8192];

        while (_running)
        {
            try
            {
                float loudest = 0f;
                bool sawPacket = false;

                while (true)
                {
                    if (_capture.GetNextPacketSize(out uint frames) < 0 || frames == 0)
                    {
                        break;
                    }

                    if (_capture.GetBuffer(out IntPtr data, out uint got, out uint flags, out _, out _) < 0)
                    {
                        break;
                    }

                    try
                    {
                        if ((flags & WasapiConstants.BufferFlagsSilent) == 0 && got > 0 && data != IntPtr.Zero)
                        {
                            int samples = (int)Math.Min((long)got * _channels, buffer.Length);

                            if (samples > 0)
                            {
                                SampleCodec.Decode(data, buffer, 0, samples, _encoding);

                                for (int i = 0; i < samples; i++)
                                {
                                    float value = buffer[i];
                                    if (!float.IsFinite(value))
                                    {
                                        continue;
                                    }

                                    float magnitude = value < 0f ? -value : value;
                                    if (magnitude > loudest)
                                    {
                                        loudest = magnitude;
                                    }
                                }
                            }
                        }
                    }
                    finally
                    {
                        _capture.ReleaseBuffer(got);
                    }

                    sawPacket = true;
                }

                if (sawPacket)
                {
                    _reading = true;

                    // Held for a moment, the way a level meter drops rather than snapping to zero
                    // between two packets: a peak per packet flickers without it.
                    _peak = Math.Max(SessionMeter.Sanitize(loudest), _peak * 0.6f);
                }

                _stop.Wait(8);
            }
            catch (Exception)
            {
                // A device that went away ends the stream; the channel will be told by discovery.
                _running = false;
                _reading = false;
                _peak = 0f;
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _running = false;
        _stop.Set();

        if (_worker.IsAlive)
        {
            _worker.Join(500);
        }

        try
        {
            _client.Stop();
        }
        catch (Exception)
        {
        }

        try
        {
            Marshal.ReleaseComObject(_capture);
        }
        catch (Exception)
        {
        }

        try
        {
            Marshal.ReleaseComObject(_client);
        }
        catch (Exception)
        {
        }

        _stop.Dispose();
    }
}
