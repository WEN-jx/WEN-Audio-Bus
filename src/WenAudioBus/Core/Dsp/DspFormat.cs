namespace WenAudioBus.Core.Dsp;

/// <summary>
/// The sample format the engine and every stage agree on.
/// </summary>
/// <remarks>
/// <para>
/// Audio is interleaved 32-bit float. A block is described in <b>frames</b>, never
/// in samples, because every stage in the V2 chain reasons per frame (a delay, a
/// balance, a latency compensation all mean "per frame"). Converting to samples is
/// <see cref="SampleCount"/> and happens once, at the point of use.
/// </para>
/// <para>
/// The sample rate is carried explicitly rather than assumed. The V2-0 prototype
/// hard-coded 48 kHz when converting silent frames to milliseconds, which would
/// have made the auto-sleep threshold wrong on a 44.1 kHz device. That is fixed
/// here: the engine never guesses the rate.
/// </para>
/// </remarks>
internal readonly record struct DspFormat(int SampleRate, int Channels, int MaxBlockFrames)
{
    /// <summary>Frames per block when the host does not say.</summary>
    public const int DefaultMaxBlockFrames = 1024;

    /// <summary>Channels when the host does not say.</summary>
    public const int DefaultChannels = 2;

    /// <summary>Rate when the host does not say.</summary>
    public const int DefaultSampleRate = 48000;

    /// <summary>
    /// Builds a format, substituting defaults for anything a caller left at zero or
    /// below. A stage is never handed a nonsensical format.
    /// </summary>
    public static DspFormat Create(int sampleRate, int channels, int maxBlockFrames) => new(
        sampleRate > 0 ? sampleRate : DefaultSampleRate,
        channels > 0 ? channels : DefaultChannels,
        maxBlockFrames > 0 ? maxBlockFrames : DefaultMaxBlockFrames);

    /// <summary>The default stereo 48 kHz format.</summary>
    public static DspFormat Default => new(DefaultSampleRate, DefaultChannels, DefaultMaxBlockFrames);

    /// <summary>How many float samples a block of <paramref name="frames"/> frames occupies.</summary>
    public int SampleCount(int frames) => frames * Channels;

    /// <summary>How many whole frames fit in a buffer of <paramref name="bufferLength"/> floats.</summary>
    public int FramesIn(int bufferLength) => Channels > 0 ? bufferLength / Channels : 0;

    /// <summary>Converts a frame count to milliseconds at this format's rate.</summary>
    public double FramesToMilliseconds(int frames) => frames * 1000.0 / SampleRate;
}
