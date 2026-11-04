using System.Runtime.InteropServices;
using System.Text.Json;
using WenAudioBus.Core.Audio.Wasapi;

namespace WenBusVerify;

/// <summary>
/// The device-container conversion: what happens to a float sample on its way into a card that
/// does not run 32-bit float, and what happens to it on the way back.
/// </summary>
/// <remarks>
/// <para>
/// These cases exist because the failure they cover is inaudible until it is violent. A host that
/// writes floats into a 16-bit buffer, or that casts a value above full scale into a signed
/// integer, does not produce a slightly worse sound — it produces the loudest possible click, and
/// only on the machines whose card chose that container. The machines this product was developed
/// on all run float, so no amount of listening here would have found it.
/// </para>
/// <para>
/// Every case drives the real conversion with synthetic buffers: no device is opened, so the
/// verdict is identical on every machine and a failure is about the code rather than about what
/// hardware happened to be plugged in.
/// </para>
/// </remarks>
internal static class AudioFormatChecks
{
    private static readonly SampleEncoding[] Encodings =
    [
        SampleEncoding.Int16,
        SampleEncoding.Int24,
        SampleEncoding.Int32,
        SampleEncoding.UInt8,
    ];

    public static IEnumerable<TestCase> All()
    {
        yield return new TestCase(
            "V3-AU-BIT-001",
            "A sample survives every device container within its own quantisation step",
            CaseKind.Model,
            "A ramp of 256 values spanning -0.99 to +0.99.",
            "Encode it into each container the product accepts, read it back, compare.",
            "The largest error is inside one step of that container (two at the dithered depths).",
            ctx =>
            {
                var values = new float[256];
                for (int i = 0; i < values.Length; i++)
                {
                    values[i] = -0.99f + (1.98f * i / (values.Length - 1));
                }

                var report = new List<object>();
                bool ok = true;

                foreach (var encoding in Encodings)
                {
                    double step = 1.0 / ScaleOf(encoding);

                    // Two steps, not one: 16-bit and 8-bit are dithered, and dither moves the value
                    // by up to one step before it is rounded, which puts half a step more on top of
                    // the rounding error. 24- and 32-bit carry no dither because the float source
                    // is no more precise than the container.
                    double tolerance = SampleCodec.NeedsDither(encoding) ? 2.0 * step : step;

                    double error = RoundTrip(values, encoding, out double peak);
                    report.Add(new
                    {
                        encoding = encoding.ToString(),
                        step,
                        tolerance,
                        maxError = error,
                        peak,
                    });

                    if (!(error <= tolerance) || peak > 1.0)
                    {
                        ok = false;
                    }
                }

                string evidence = JsonSerializer.Serialize(report);
                ctx.WriteEvidence("V3-bit-roundtrip.json", evidence);

                return ok
                    ? CaseVerdict.Pass("every container round-trips inside its own step", evidence)
                    : CaseVerdict.Fail("a container lost more than a step, or left full scale", evidence);
            });

        yield return new TestCase(
            "V3-AU-BIT-002",
            "A value above full scale clips; it never wraps to the other sign",
            CaseKind.Model,
            "+1.5, -1.5, +12 and -12.",
            "Encode into 16-bit, 24-bit and 32-bit, read the raw integer back.",
            "Each is pinned at the container's extreme, and the decoded value is inside ±1.",
            ctx =>
            {
                var values = new[] { 1.5f, -1.5f, 12f, -12f };
                var report = new List<object>();
                bool ok = true;

                foreach (var encoding in new[]
                         { SampleEncoding.Int16, SampleEncoding.Int24, SampleEncoding.Int32 })
                {
                    IntPtr raw = Encode(values, encoding);
                    var decoded = new float[values.Length];

                    try
                    {
                        SampleCodec.Decode(raw, decoded, 0, values.Length, encoding);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(raw);
                    }

                    report.Add(new
                    {
                        encoding = encoding.ToString(),
                        decoded,
                    });

                    // The sign is the whole point: a cast that overflows turns +1.5 into a large
                    // negative number, which is a click rather than a clip.
                    for (int i = 0; i < values.Length; i++)
                    {
                        if (MathF.Abs(decoded[i]) > 1.0001f)
                        {
                            ok = false;
                        }

                        bool expectedPositive = values[i] > 0;
                        if ((decoded[i] > 0) != expectedPositive)
                        {
                            ok = false;
                        }
                    }
                }

                string evidence = JsonSerializer.Serialize(report);
                ctx.WriteEvidence("V3-bit-clip.json", evidence);

                return ok
                    ? CaseVerdict.Pass("over-full-scale input clips and keeps its sign")
                    : CaseVerdict.Fail("an over-full-scale sample changed sign or left the range", evidence);
            });

        yield return new TestCase(
            "V3-AU-BIT-003",
            "Coarse containers dither, and an exact zero stays exactly zero",
            CaseKind.Model,
            "4096 samples of 0.25 and 4096 samples of 0.0.",
            "Encode both into 16-bit and count the distinct values.",
            "0.25 lands on more than one code (dither is working); silence lands on exactly one.",
            ctx =>
            {
                var level = new float[4096];
                Array.Fill(level, 0.25f);
                var silence = new float[4096];

                var levelCodes = EncodeInt16(level);
                var silenceCodes = EncodeInt16(silence);

                int distinctLevel = levelCodes.Distinct().Count();
                int distinctSilence = silenceCodes.Distinct().Count();

                // 0.25 * 32768 is exactly 8192, so rounding alone would produce one code forever.
                // Dither must move it; without it the quantisation error stays correlated with the
                // signal and is heard as distortion rather than as a noise floor.
                bool ok = distinctLevel > 1
                    && distinctSilence == 1
                    && silenceCodes.All(c => c == 0)
                    && levelCodes.All(c => c == 8191 || c == 8192 || c == 8193);

                string evidence = JsonSerializer.Serialize(new
                {
                    distinctLevel,
                    distinctSilence,
                    silenceCode = silenceCodes[0],
                    levelMin = levelCodes.Min(),
                    levelMax = levelCodes.Max(),
                });
                ctx.WriteEvidence("V3-bit-dither.json", evidence);

                return ok
                    ? CaseVerdict.Pass(
                        $"0.25 uses {distinctLevel} codes; silence stays one code and is zero")
                    : CaseVerdict.Fail(
                        $"distinct={distinctLevel}/{distinctSilence}, silence={silenceCodes[0]}, "
                        + $"level {levelCodes.Min()}..{levelCodes.Max()}", evidence);
            });

        yield return new TestCase(
            "V3-AU-BIT-004",
            "The container is read from the format's layout, not from its declared bit count",
            CaseKind.Model,
            "Four synthetic WAVEFORMATEXTENSIBLE headers: 16-bit, 24-bit in 3 bytes, 24 valid bits in 4 bytes, 32-bit float.",
            "Parse each with the product's own parser.",
            "Each maps to its own encoding, and the float extent this host builds round-trips too.",
            ctx =>
            {
                var report = new List<object>();
                bool ok = true;

                foreach (var (bits, valid, isFloat, expected) in new[]
                         {
                             (16, 16, false, SampleEncoding.Int16),
                             (24, 24, false, SampleEncoding.Int24),
                             (32, 24, false, SampleEncoding.Int32),
                             (32, 32, true, SampleEncoding.Float32),
                         })
                {
                    IntPtr header = BuildFormat(channels: 2, rate: 48000, containerBits: bits,
                        validBits: valid, isFloat: isFloat);
                    try
                    {
                        var parsed = WasapiFormat.FromPointer(header);
                        try
                        {
                            bool match = parsed.Encoding == expected && parsed.IsSupported;
                            ok &= match;
                            report.Add(new
                            {
                                declared = bits,
                                valid,
                                isFloat,
                                containerBytes = parsed.ContainerBytes,
                                encoding = parsed.Encoding.ToString(),
                                expected = expected.ToString(),
                                describe = parsed.Describe(),
                            });
                        }
                        finally
                        {
                            parsed.Free();
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(header);
                    }
                }

                using (var extent = new FormatLease(WasapiFormat.CreateFloat(44100, 2)))
                {
                    bool floatOk = extent.Format.Encoding == SampleEncoding.Float32
                        && extent.Format.IsSupported
                        && extent.Format.SampleRate == 44100
                        && extent.Format.Channels == 2
                        && extent.Format.BlockAlign == 8;

                    ok &= floatOk;
                    report.Add(new
                    {
                        built = extent.Format.Describe(),
                        encoding = extent.Format.Encoding.ToString(),
                        blockAlign = extent.Format.BlockAlign,
                    });
                }

                string evidence = JsonSerializer.Serialize(report);
                ctx.WriteEvidence("V3-bit-detection.json", evidence);

                return ok
                    ? CaseVerdict.Pass("every layout maps to its own encoding")
                    : CaseVerdict.Fail("a layout was misread", evidence);
            });
    }

    // ------------------------------------------------------------------ helpers

    private static double ScaleOf(SampleEncoding encoding) => encoding switch
    {
        SampleEncoding.Int16 => 32768.0,
        SampleEncoding.Int24 => 8388608.0,
        SampleEncoding.Int32 => 2147483648.0,
        SampleEncoding.UInt8 => 128.0,
        _ => 1.0,
    };

    private static double RoundTrip(float[] values, SampleEncoding encoding, out double peak)
    {
        IntPtr raw = Encode(values, encoding);

        try
        {
            var decoded = new float[values.Length];
            SampleCodec.Decode(raw, decoded, 0, values.Length, encoding);

            double worst = 0;
            double loudest = 0;

            for (int i = 0; i < values.Length; i++)
            {
                double error = Math.Abs(decoded[i] - values[i]);
                if (error > worst)
                {
                    worst = error;
                }

                if (Math.Abs(decoded[i]) > loudest)
                {
                    loudest = Math.Abs(decoded[i]);
                }
            }

            peak = loudest;
            return worst;
        }
        finally
        {
            Marshal.FreeHGlobal(raw);
        }
    }

    private static IntPtr Encode(float[] values, SampleEncoding encoding)
    {
        int bytes = SampleCodec.BytesPerSample(encoding) * values.Length;
        IntPtr raw = Marshal.AllocHGlobal(Math.Max(1, bytes));
        uint dither = 0x1234567u;
        SampleCodec.Encode(values, 0, raw, values.Length, encoding, ref dither);
        return raw;
    }

    private static short[] EncodeInt16(float[] values)
    {
        int bytes = 2 * values.Length;
        IntPtr raw = Marshal.AllocHGlobal(bytes);
        uint dither = 0x2468ACEu;

        try
        {
            SampleCodec.Encode(values, 0, raw, values.Length, SampleEncoding.Int16, ref dither);

            var codes = new short[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                codes[i] = Marshal.ReadInt16(raw, i * 2);
            }

            return codes;
        }
        finally
        {
            Marshal.FreeHGlobal(raw);
        }
    }

    private static IntPtr BuildFormat(int channels, int rate, int containerBits, int validBits,
                                      bool isFloat)
    {
        const int size = 40;
        int blockAlign = channels * (containerBits / 8);

        IntPtr raw = Marshal.AllocHGlobal(size);
        for (int i = 0; i < size; i++)
        {
            Marshal.WriteByte(raw, i, 0);
        }

        Marshal.WriteInt16(raw, 0, unchecked((short)0xFFFE)); // WAVE_FORMAT_EXTENSIBLE
        Marshal.WriteInt16(raw, 2, (short)channels);
        Marshal.WriteInt32(raw, 4, rate);
        Marshal.WriteInt32(raw, 8, rate * blockAlign);
        Marshal.WriteInt16(raw, 12, (short)blockAlign);
        Marshal.WriteInt16(raw, 14, (short)containerBits);
        Marshal.WriteInt16(raw, 16, 22);
        Marshal.WriteInt16(raw, 18, (short)validBits);
        Marshal.WriteInt32(raw, 20, channels == 2 ? 3 : 0);

        var subFormat = isFloat
            ? WasapiConstants.SubFormatFloat
            : new Guid("00000001-0000-0010-8000-00AA00389B71");
        Marshal.StructureToPtr(subFormat, raw + 24, false);

        return raw;
    }

    /// <summary>Frees the unmanaged copy a <see cref="WasapiFormat"/> owns, however the case exits.</summary>
    private sealed class FormatLease(WasapiFormat format) : IDisposable
    {
        public WasapiFormat Format { get; } = format;

        public void Dispose() => Format.Free();
    }
}
