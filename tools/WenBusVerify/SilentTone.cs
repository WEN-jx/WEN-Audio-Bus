using System.Runtime.InteropServices;
using System.Text;

namespace WenBusVerify;

/// <summary>
/// Creates a real, silent audio session owned by the verifier process itself, so
/// the volume write path can be exercised end to end without touching any of the
/// user's applications or producing audible sound.
/// </summary>
internal static class SilentTone
{
    private const uint SND_ASYNC = 0x0001;
    private const uint SND_NODEFAULT = 0x0002;
    private const uint SND_LOOP = 0x0008;
    private const uint SND_FILENAME = 0x00020000;

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool PlaySound(string? pszSound, IntPtr hmod, uint fdwSound);

    /// <summary>
    /// Writes a one-second mono WAV and returns its path. Silence by default, a real tone when
    /// asked for one.
    /// </summary>
    /// <remarks>
    /// A silent file creates a session but no signal, so every "is the application playing"
    /// measurement taken against it measured nothing and read as a working capture. The tone is
    /// the difference between a session that exists and audio that exists.
    /// </remarks>
    public static string CreateSilentWav(string directory, double frequencyHz = 0, double amplitude = 0.2)
    {
        const int sampleRate = 8000;
        const int seconds = 1;
        const short channels = 1;
        const short bitsPerSample = 16;
        var dataBytes = sampleRate * seconds * channels * (bitsPerSample / 8);

        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "verify-silence.wav");

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        using var writer = new BinaryWriter(stream, Encoding.ASCII);

        writer.Write("RIFF"u8.ToArray());
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8.ToArray());
        writer.Write("fmt "u8.ToArray());
        writer.Write(16);
        writer.Write((short)1);                                   // PCM
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * channels * (bitsPerSample / 8)); // byte rate
        writer.Write((short)(channels * (bitsPerSample / 8)));     // block align
        writer.Write(bitsPerSample);
        writer.Write("data"u8.ToArray());
        writer.Write(dataBytes);

        var samples = new short[dataBytes / 2];
        if (frequencyHz > 0)
        {
            for (var i = 0; i < samples.Length; i++)
            {
                var t = (double)i / sampleRate;
                samples[i] = (short)Math.Clamp(
                    Math.Sin(2 * Math.PI * frequencyHz * t) * amplitude * short.MaxValue,
                    short.MinValue, short.MaxValue);
            }
        }

        foreach (var sample in samples)
        {
            writer.Write(sample);
        }

        return path;
    }

    /// <summary>Starts the silent WAV looping asynchronously on this process.</summary>
    public static bool Start(string wavPath)
        => PlaySound(wavPath, IntPtr.Zero, SND_FILENAME | SND_ASYNC | SND_LOOP | SND_NODEFAULT);

    /// <summary>Stops playback and releases the session.</summary>
    public static void Stop() => PlaySound(null, IntPtr.Zero, 0);
}
