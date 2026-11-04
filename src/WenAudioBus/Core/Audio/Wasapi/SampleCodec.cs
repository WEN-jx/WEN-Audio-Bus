using System.Runtime.InteropServices;

namespace WenAudioBus.Core.Audio.Wasapi;

/// <summary>
/// The container one sample occupies in a device's buffer.
/// </summary>
/// <remarks>
/// Not a preference: the device's mix format decides it, and shared mode does not convert. A host
/// that only speaks one of these either refuses to run on the machine whose card chose another, or
/// writes the bytes as if they were the kind it wanted — which is not silence or noise but full
/// scale garbage. Both are worse than converting, so this exists.
/// </remarks>
internal enum SampleEncoding
{
    /// <summary>IEEE 754 binary32, the container WASAPI mixes in.</summary>
    Float32,

    /// <summary>Signed 16-bit little endian.</summary>
    Int16,

    /// <summary>Signed 24-bit little endian, three bytes, the layout most interfaces use at 24 bit.</summary>
    Int24,

    /// <summary>Signed 32-bit little endian. Also carries 24 valid bits left justified.</summary>
    Int32,

    /// <summary>Unsigned 8-bit, offset by 128. The oldest container in the format and still legal.</summary>
    UInt8,
}

/// <summary>
/// Converts between the mix's floats and whatever container the device actually runs at.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this is not just a cast.</b> A float outside ±1 is meaningful in the graph — a chain is
/// allowed to be louder than full scale and the output limiter is what decides — but it is not
/// representable in an integer container. Writing it with a cast wraps it to the opposite sign,
/// which is the loudest possible click rather than a clip. Everything here clamps first, then
/// rounds, and rounds rather than truncates because truncation is a bias: every sample is pulled
/// half a step towards zero, which on quiet material is audible as a gritty edge.
/// </para>
/// <para>
/// <b>Dither only where it pays.</b> A float carries 24 bits of mantissa, so a 24- or 32-bit
/// integer container loses nothing that dither could recover; adding it there would be noise for
/// nothing. At 16 bits and below the quantisation step is coarser than the signal's own precision,
/// so truncation error becomes correlated with the signal and reads as distortion rather than
/// hiss. There the error is randomised with a triangular distribution of one step peak to peak,
/// which trades a distortion for a noise floor — the standard trade, and the right way round.
/// </para>
/// <para>
/// <b>An exact zero stays exactly zero.</b> Dither exists to break up quantisation error; a sample
/// of zero has none, and turning it into ±1 step would make an idle device emit a noise floor it
/// did not have. The check costs one comparison and keeps silence silent, which matters in a
/// product that sits in the audio path of everything else on the machine.
/// </para>
/// <para>
/// <b>Nothing here allocates.</b> These run on the audio thread, once per block, in both
/// directions. Samples are read and written through the pointer the device handed out, so there is
/// no staging buffer to size, keep, or get wrong.
/// </para>
/// </remarks>
internal static class SampleCodec
{
    /// <summary>Bytes one sample of this kind occupies.</summary>
    public static int BytesPerSample(SampleEncoding encoding) => encoding switch
    {
        SampleEncoding.UInt8 => 1,
        SampleEncoding.Int16 => 2,
        SampleEncoding.Int24 => 3,
        _ => 4,
    };

    /// <summary>
    /// Whether this container is coarse enough that truncation error would be heard as distortion.
    /// </summary>
    public static bool NeedsDither(SampleEncoding encoding)
        => encoding is SampleEncoding.Int16 or SampleEncoding.UInt8;

    /// <summary>Reads device samples into the graph's float buffer.</summary>
    public static void Decode(IntPtr source, float[] destination, int startIndex, int samples,
                              SampleEncoding encoding)
    {
        switch (encoding)
        {
            case SampleEncoding.Float32:
                Marshal.Copy(source, destination, startIndex, samples);
                return;

            case SampleEncoding.Int16:
                for (int i = 0; i < samples; i++)
                {
                    destination[startIndex + i] =
                        Marshal.ReadInt16(source, i * 2) * (1f / 32768f);
                }

                return;

            case SampleEncoding.Int24:
                for (int i = 0; i < samples; i++)
                {
                    int offset = i * 3;
                    int value = Marshal.ReadByte(source, offset)
                        | (Marshal.ReadByte(source, offset + 1) << 8)
                        | (Marshal.ReadByte(source, offset + 2) << 16);

                    // Sign extension: a 24-bit two's complement value in a 32-bit slot.
                    if ((value & 0x800000) != 0)
                    {
                        value |= unchecked((int)0xFF000000);
                    }

                    destination[startIndex + i] = value * (1f / 8388608f);
                }

                return;

            case SampleEncoding.Int32:
                for (int i = 0; i < samples; i++)
                {
                    destination[startIndex + i] =
                        (float)(Marshal.ReadInt32(source, i * 4) * (1.0 / 2147483648.0));
                }

                return;

            case SampleEncoding.UInt8:
                for (int i = 0; i < samples; i++)
                {
                    destination[startIndex + i] = (Marshal.ReadByte(source, i) - 128) * (1f / 128f);
                }

                return;

            default:
                // An encoding added without a reader must not become a silent block.
                throw new ArgumentOutOfRangeException(nameof(encoding));
        }
    }

    /// <summary>Writes the graph's float buffer into the device's container.</summary>
    public static void Encode(float[] source, int startIndex, IntPtr destination, int samples,
                              SampleEncoding encoding, ref uint dither)
    {
        if (encoding == SampleEncoding.Float32)
        {
            // The graph's own container: no clamp, because headroom above full scale is real here
            // and the device handles it. Anything that is not a number is a plugin's fault and is
            // not allowed to reach the card as one.
            for (int i = 0; i < samples; i++)
            {
                float value = source[startIndex + i];
                if (!float.IsFinite(value))
                {
                    source[startIndex + i] = 0f;
                }
            }

            Marshal.Copy(source, startIndex, destination, samples);
            return;
        }

        bool ditherThis = NeedsDither(encoding);

        for (int i = 0; i < samples; i++)
        {
            float value = source[startIndex + i];
            if (!float.IsFinite(value))
            {
                value = 0f;
            }

            value = Math.Clamp(value, -1f, 1f);

            switch (encoding)
            {
                case SampleEncoding.Int16:
                {
                    float scaled = value * 32768f;
                    if (ditherThis && scaled != 0f)
                    {
                        scaled += NextUnit(ref dither) - NextUnit(ref dither);
                    }

                    int quantised = (int)MathF.Round(scaled);
                    Marshal.WriteInt16(destination, i * 2,
                        (short)Math.Clamp(quantised, -32768, 32767));
                    break;
                }

                case SampleEncoding.Int24:
                {
                    int quantised = Math.Clamp(
                        (int)MathF.Round(value * 8388608f), -8388608, 8388607);

                    int offset = i * 3;
                    Marshal.WriteByte(destination, offset, (byte)(quantised & 0xFF));
                    Marshal.WriteByte(destination, offset + 1, (byte)((quantised >> 8) & 0xFF));
                    Marshal.WriteByte(destination, offset + 2, (byte)((quantised >> 16) & 0xFF));
                    break;
                }

                case SampleEncoding.Int32:
                {
                    double quantised = Math.Round(value * 2147483648.0);
                    int clamped = quantised > int.MaxValue
                        ? int.MaxValue
                        : quantised < int.MinValue ? int.MinValue : (int)quantised;

                    Marshal.WriteInt32(destination, i * 4, clamped);
                    break;
                }

                case SampleEncoding.UInt8:
                {
                    float scaled = value * 128f;
                    if (ditherThis && scaled != 0f)
                    {
                        scaled += NextUnit(ref dither) - NextUnit(ref dither);
                    }

                    int quantised = (int)MathF.Round(scaled) + 128;
                    Marshal.WriteByte(destination, i, (byte)Math.Clamp(quantised, 0, 255));
                    break;
                }

                default:
                    throw new ArgumentOutOfRangeException(nameof(encoding));
            }
        }
    }

    /// <summary>
    /// One uniform value in [0, 1) from a xorshift generator.
    /// </summary>
    /// <remarks>
    /// Two of these subtracted give a triangular distribution, which is what dither wants: a
    /// rectangular (single random) distribution adds noise modulation of its own. Not
    /// <c>Random</c>, because that allocates a generator per call and this runs per sample on the
    /// audio thread; and not seeded from the clock, because two devices opening at once should not
    /// get correlated dither.
    /// </remarks>
    private static float NextUnit(ref uint state)
    {
        if (state == 0)
        {
            state = 0x9E3779B9;
        }

        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;

        // 24 bits, the width of the mantissa, so the result is a value this type can hold exactly.
        return (state >> 8) * (1f / 16777216f);
    }
}
