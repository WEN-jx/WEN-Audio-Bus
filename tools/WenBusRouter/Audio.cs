using System.Runtime.InteropServices;

namespace WenBusRouter;

/// <summary>Parsed description of a WAVEFORMATEX / WAVEFORMATEXTENSIBLE block.</summary>
internal sealed class DeviceFormat
{
    public ushort Tag;
    public int Channels;
    public int SampleRate;
    public int ContainerBits;   // wBitsPerSample (container, not valid bits)
    public int BlockAlign;
    public bool IsFloat;
    public Guid SubFormat;
    public int RawSize;         // bytes to copy when handing this format back to WASAPI
    public IntPtr Raw;          // unmanaged copy owned by this instance

    public double FrameRate => SampleRate;

    public string Describe()
    {
        string kind = IsFloat ? "float" : "pcm";
        return $"{SampleRate} Hz / {Channels} ch / {ContainerBits}-bit {kind} / blockAlign {BlockAlign}";
    }

    public static DeviceFormat FromPtr(IntPtr p)
    {
        var wfx = Marshal.PtrToStructure<WAVEFORMATEX>(p);
        var f = new DeviceFormat
        {
            Tag = wfx.wFormatTag,
            Channels = wfx.nChannels,
            SampleRate = (int)wfx.nSamplesPerSec,
            ContainerBits = wfx.wBitsPerSample,
            BlockAlign = wfx.nBlockAlign,
            RawSize = 18 + wfx.cbSize
        };

        if (wfx.wFormatTag == AudioConst.WAVE_FORMAT_EXTENSIBLE && wfx.cbSize >= 22)
        {
            f.SubFormat = Marshal.PtrToStructure<Guid>(p + 24);
            f.IsFloat = f.SubFormat == new Guid("00000003-0000-0010-8000-00AA00389B71");
        }
        else
        {
            f.IsFloat = wfx.wFormatTag == AudioConst.WAVE_FORMAT_IEEE_FLOAT;
        }

        f.Raw = Marshal.AllocHGlobal(f.RawSize);
        for (int i = 0; i < f.RawSize; i++) Marshal.WriteByte(f.Raw, i, Marshal.ReadByte(p, i));
        return f;
    }

    public void Free()
    {
        if (Raw != IntPtr.Zero) { Marshal.FreeHGlobal(Raw); Raw = IntPtr.Zero; }
    }

    public bool SameAs(DeviceFormat o) =>
        SampleRate == o.SampleRate && Channels == o.Channels &&
        ContainerBits == o.ContainerBits && IsFloat == o.IsFloat && BlockAlign == o.BlockAlign;
}

/// <summary>Converts raw device buffers to interleaved float32 in [-1, 1].</summary>
internal static class SampleConvert
{
    /// <summary>Bytes per sample actually stored in the block.</summary>
    public static int BytesPerSample(DeviceFormat f) => f.BlockAlign / Math.Max(1, f.Channels);

    public static void ToFloat(IntPtr src, int frames, DeviceFormat f, float[] dst, short[] scratch16, int[] scratch32)
    {
        int ch = f.Channels;
        int n = frames * ch;
        int bps = BytesPerSample(f);

        if (f.IsFloat && bps == 4)
        {
            Marshal.Copy(src, dst, 0, n);
            return;
        }

        if (bps == 2)
        {
            if (scratch16.Length < n) throw new InvalidOperationException("scratch16 too small");
            Marshal.Copy(src, scratch16, 0, n);
            for (int i = 0; i < n; i++) dst[i] = scratch16[i] / 32768f;
            return;
        }

        if (bps == 4)
        {
            if (scratch32.Length < n) throw new InvalidOperationException("scratch32 too small");
            Marshal.Copy(src, scratch32, 0, n);
            for (int i = 0; i < n; i++) dst[i] = (float)(scratch32[i] / 2147483648.0);
            return;
        }

        if (bps == 3)
        {
            // 24-bit packed little endian.
            for (int i = 0; i < n; i++)
            {
                int b0 = Marshal.ReadByte(src, i * 3);
                int b1 = Marshal.ReadByte(src, i * 3 + 1);
                int b2 = Marshal.ReadByte(src, i * 3 + 2);
                int v = b0 | (b1 << 8) | (b2 << 16);
                if ((v & 0x800000) != 0) v |= unchecked((int)0xFF000000);
                dst[i] = v / 8388608f;
            }
            return;
        }

        throw new NotSupportedException($"unsupported sample container: {bps} bytes ({f.Describe()})");
    }

    /// <summary>Writes interleaved float32 back into a device buffer using the device's own format.</summary>
    public static void FromFloat(float[] src, IntPtr dst, int frames, DeviceFormat f, short[] scratch16)
    {
        int ch = f.Channels;
        int n = frames * ch;
        int bps = BytesPerSample(f);

        if (f.IsFloat && bps == 4)
        {
            Marshal.Copy(src, 0, dst, n);
            return;
        }

        if (bps == 2)
        {
            if (scratch16.Length < n) throw new InvalidOperationException("scratch16 too small");
            for (int i = 0; i < n; i++)
            {
                float v = src[i];
                if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
                scratch16[i] = (short)(v * 32767f);
            }
            Marshal.Copy(scratch16, 0, dst, n);
            return;
        }

        if (bps == 4)
        {
            for (int i = 0; i < n; i++)
            {
                float v = src[i];
                if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
                int s = (int)(v * 2147483647.0);
                Marshal.WriteInt32(dst, i * 4, s);
            }
            return;
        }

        if (bps == 3)
        {
            for (int i = 0; i < n; i++)
            {
                float v = src[i];
                if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
                int s = (int)(v * 8388607f);
                Marshal.WriteByte(dst, i * 3, (byte)(s & 0xFF));
                Marshal.WriteByte(dst, i * 3 + 1, (byte)((s >> 8) & 0xFF));
                Marshal.WriteByte(dst, i * 3 + 2, (byte)((s >> 16) & 0xFF));
            }
            return;
        }

        throw new NotSupportedException($"unsupported render container: {bps} bytes ({f.Describe()})");
    }

    /// <summary>Maps srcCh channels to dstCh channels. Caller guarantees dst is large enough.</summary>
    public static void MapChannels(float[] src, int frames, int srcCh, float[] dst, int dstCh)
    {
        if (srcCh == dstCh)
        {
            Array.Copy(src, dst, frames * srcCh);
            return;
        }

        if (srcCh == 1)
        {
            for (int i = 0; i < frames; i++)
            {
                float v = src[i];
                for (int c = 0; c < dstCh; c++) dst[i * dstCh + c] = v;
            }
            return;
        }

        if (dstCh == 1)
        {
            for (int i = 0; i < frames; i++)
            {
                float sum = 0;
                for (int c = 0; c < srcCh; c++) sum += src[i * srcCh + c];
                dst[i] = sum / srcCh;
            }
            return;
        }

        int copy = Math.Min(srcCh, dstCh);
        for (int i = 0; i < frames; i++)
        {
            for (int c = 0; c < copy; c++) dst[i * dstCh + c] = src[i * srcCh + c];
            for (int c = copy; c < dstCh; c++) dst[i * dstCh + c] = 0f;
        }
    }
}

/// <summary>
/// Fractional-position linear resampler. Keeps a persistent fractional accumulator so that
/// non-integer ratios (e.g. 44100 -> 48000) do not accumulate rounding drift.
/// </summary>
internal sealed class LinearResampler
{
    private readonly int _ch;
    private readonly double _step;     // source frames per output frame
    private double _frac;
    private bool _hasPrev;
    private float[] _prev;
    private float[] _out = Array.Empty<float>();

    public LinearResampler(int channels, int srcRate, int dstRate)
    {
        _ch = channels;
        _step = (double)srcRate / dstRate;
        _prev = new float[channels];
    }

    public bool IsIdentity => Math.Abs(_step - 1.0) < 1e-12;

    /// <summary>Resamples interleaved float32. Returns the number of output frames.</summary>
    public int Process(float[] src, int frames, ref float[] dst)
    {
        int maxOut = (int)Math.Ceiling(frames / _step) + 2;
        int need = maxOut * _ch;
        if (dst.Length < need) dst = new float[need];

        if (IsIdentity)
        {
            Array.Copy(src, dst, frames * _ch);
            return frames;
        }

        int written = 0;
        for (int i = 0; i < frames; i++)
        {
            if (!_hasPrev)
            {
                Array.Copy(src, i * _ch, _prev, 0, _ch);
                _hasPrev = true;
                continue;
            }

            while (_frac < 1.0)
            {
                int o = written * _ch;
                for (int c = 0; c < _ch; c++)
                {
                    float a = _prev[c];
                    float b = src[i * _ch + c];
                    dst[o + c] = a + (b - a) * (float)_frac;
                }
                written++;
                _frac += _step;
            }

            _frac -= 1.0;
            Array.Copy(src, i * _ch, _prev, 0, _ch);
        }

        return written;
    }
}

/// <summary>Single-producer / single-consumer float ring buffer measured in frames.</summary>
internal sealed class FloatRing
{
    private readonly float[] _buf;
    private readonly int _ch;
    private readonly int _capacity;
    private readonly object _gate = new();
    private int _head;
    private int _count;

    public FloatRing(int capacityFrames, int channels)
    {
        _capacity = capacityFrames;
        _ch = channels;
        _buf = new float[capacityFrames * channels];
    }

    public int Capacity => _capacity;

    public int Count { get { lock (_gate) return _count; } }

    public int Write(float[] src, int frames)
    {
        lock (_gate)
        {
            int space = _capacity - _count;
            int n = Math.Min(frames, space);
            if (n <= 0) return 0;

            int tail = (_head + _count) % _capacity;
            int first = Math.Min(n, _capacity - tail);
            Array.Copy(src, 0, _buf, tail * _ch, first * _ch);
            if (n > first) Array.Copy(src, first * _ch, _buf, 0, (n - first) * _ch);

            _count += n;
            return n;
        }
    }

    public int Read(float[] dst, int frames)
    {
        lock (_gate)
        {
            int n = Math.Min(frames, _count);
            if (n <= 0) return 0;

            int first = Math.Min(n, _capacity - _head);
            Array.Copy(_buf, _head * _ch, dst, 0, first * _ch);
            if (n > first) Array.Copy(_buf, 0, dst, first * _ch, (n - first) * _ch);

            _head = (_head + n) % _capacity;
            _count -= n;
            return n;
        }
    }
}

/// <summary>Minimal PCM16 WAV writer for offline analysis.</summary>
internal sealed class WavWriter : IDisposable
{
    private readonly FileStream _fs;
    private readonly BinaryWriter _bw;
    private readonly int _ch;
    private readonly int _rate;
    private long _frames;

    public WavWriter(string path, int rate, int channels)
    {
        _ch = channels;
        _rate = rate;
        _fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        _bw = new BinaryWriter(_fs);
        WriteHeader(0);
    }

    private void WriteHeader(int dataBytes)
    {
        _bw.Write(new[] { 'R', 'I', 'F', 'F' });
        _bw.Write(36 + dataBytes);
        _bw.Write(new[] { 'W', 'A', 'V', 'E' });
        _bw.Write(new[] { 'f', 'm', 't', ' ' });
        _bw.Write(16);
        _bw.Write((short)1);
        _bw.Write((short)_ch);
        _bw.Write(_rate);
        _bw.Write(_rate * _ch * 2);
        _bw.Write((short)(_ch * 2));
        _bw.Write((short)16);
        _bw.Write(new[] { 'd', 'a', 't', 'a' });
        _bw.Write(dataBytes);
    }

    public void Write(float[] interleaved, int frames)
    {
        int n = frames * _ch;
        for (int i = 0; i < n; i++)
        {
            float v = interleaved[i];
            if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
            _bw.Write((short)(v * 32767f));
        }
        _frames += frames;
    }

    public long Frames => _frames;

    public void Dispose()
    {
        int dataBytes = (int)(_frames * _ch * 2);
        _bw.Flush();
        _fs.Seek(0, SeekOrigin.Begin);
        WriteHeader(dataBytes);
        _bw.Flush();
        _bw.Dispose();
        _fs.Dispose();
    }
}

/// <summary>Goertzel single-bin energy, used to decide whether a tone is present.</summary>
internal static class Goertzel
{
    public static double ToneDbFs(ReadOnlySpan<float> samples, int rate, double freq)
    {
        if (samples.Length == 0) return -200;
        double w = 2.0 * Math.PI * freq / rate;
        double coeff = 2.0 * Math.Cos(w);
        double s0 = 0, s1 = 0, s2 = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            s0 = samples[i] + coeff * s1 - s2;
            s2 = s1;
            s1 = s0;
        }
        double power = s1 * s1 + s2 * s2 - coeff * s1 * s2;
        double mag = Math.Sqrt(Math.Max(power, 0)) / samples.Length * 2.0;
        return 20.0 * Math.Log10(Math.Max(mag, 1e-12));
    }

    public static double Rms(ReadOnlySpan<float> samples)
    {
        if (samples.Length == 0) return 0;
        double sum = 0;
        for (int i = 0; i < samples.Length; i++) sum += samples[i] * (double)samples[i];
        return Math.Sqrt(sum / samples.Length);
    }
}
