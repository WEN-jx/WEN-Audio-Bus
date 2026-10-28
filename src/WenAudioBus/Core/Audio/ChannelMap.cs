namespace WenAudioBus.Core.Audio;

/// <summary>
/// Fits what a device delivered into what the mix expects.
/// </summary>
/// <remarks>
/// <para>
/// <b>One rule: a channel the device does not have repeats the last one it does.</b> Mono into
/// stereo therefore puts the same signal on both sides — which is what a mono microphone is — and a
/// six-channel interface into a stereo mix takes its first two. The alternative, filling the
/// missing channels with silence, would turn a perfectly good mono microphone into half a signal;
/// and averaging or summing would be inventing an opinion about someone's audio.
/// </para>
/// <para>
/// <b>What this is not: a resampler.</b> Channel counts can be adapted without touching a sample's
/// value; a sample rate cannot be adapted without deciding what the samples in between should be.
/// The product owns no resampler and will not grow one to make a mismatch disappear — a capture
/// whose rate differs from the mix's is refused, with both rates named, so the user can change one
/// of them. See <see cref="Wasapi.EndpointCaptureStream"/>.
/// </para>
/// </remarks>
internal static class ChannelMap
{
    /// <summary>
    /// Writes <paramref name="frames"/> frames of <paramref name="fromChannels"/> channels into a
    /// buffer of <paramref name="toChannels"/> channels.
    /// </summary>
    public static void Map(float[] source, int fromChannels, float[] destination, int toChannels, int frames)
    {
        if (fromChannels <= 0 || toChannels <= 0 || frames <= 0)
        {
            return;
        }

        for (int frame = 0; frame < frames; frame++)
        {
            int to = frame * toChannels;
            int from = frame * fromChannels;

            for (int channel = 0; channel < toChannels; channel++)
            {
                destination[to + channel] = source[from + Math.Min(channel, fromChannels - 1)];
            }
        }
    }
}
