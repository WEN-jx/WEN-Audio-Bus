namespace WenAudioBus.Core.Dsp;

/// <summary>
/// The six latency classes the V2 amendment requires the host to keep apart (§13.1.6).
/// </summary>
/// <remarks>
/// <para>
/// Keeping them apart is what makes §13.1.7 statable at all. Delay compensation aligns the tracks
/// with each other; it says nothing about the system's absolute input-to-output delay. A single
/// summed figure cannot distinguish "the tracks are aligned" from "the whole system is fast", so
/// collapsing the classes would make those two claims indistinguishable in the product's own
/// reporting — which is the one place they must not be.
/// </para>
/// <para>
/// The six also differ in who can act on them. Classes 1 and 3 belong to the plugin and are only
/// knowable from its own report; classes 2 and 5 are the host's own buffers, and are the only ones
/// that may be tuned — §13.1.10 forbids growing them without bound to hide a problem; class 4 is
/// the capture side and class 6 the render side, the two ends of the figure §13.1.8 asks for.
/// </para>
/// <para>
/// Only classes 1 and 2 differ <b>between tracks</b>. Classes 3 to 6 are common to every track, so
/// they move the whole system in time without ever misaligning one track against another. That
/// split is what <see cref="LatencyBudget.RelativeAlignmentIsKnown"/> is built on.
/// </para>
/// </remarks>
internal enum LatencyClass
{
    /// <summary>1 — the plugin's own internal processing delay.</summary>
    PluginProcessing = 0,

    /// <summary>2 — the track buffer's contribution.</summary>
    TrackBuffer = 1,

    /// <summary>3 — sample-rate conversion, when the chain's rate differs from the source's.</summary>
    SampleRateConversion = 2,

    /// <summary>4 — the application's audio reaching the product: the capture side.</summary>
    AppCapture = 3,

    /// <summary>5 — the master bus buffer's contribution.</summary>
    MasterBusBuffer = 4,

    /// <summary>6 — the final output device's own latency.</summary>
    OutputDevice = 5,
}

/// <summary>
/// Where a latency figure came from, which decides how far it may be trusted.
/// </summary>
/// <remarks>
/// The three are kept apart because they answer different questions. A <see cref="Reported"/>
/// figure is the plugin's own claim and may still be wrong (F-5: plugins that report zero); a
/// <see cref="ManualOverride"/> is the user's correction and is deliberately labelled as an
/// assertion rather than a measurement, so the UI never presents one as the other; and
/// <see cref="Unknown"/> is the case §13.2 forbids silently rounding to zero.
/// </remarks>
internal enum LatencySource
{
    /// <summary>The plugin or device reported it.</summary>
    Reported = 0,

    /// <summary>The user asserted it, because the plugin's own report was wrong or absent.</summary>
    ManualOverride = 1,

    /// <summary>Nobody knows it. §13.2 forbids treating this as zero.</summary>
    Unknown = 2,
}

/// <summary>
/// Converts a latency between frames and milliseconds.
/// </summary>
/// <remarks>
/// <para>
/// The two units answer different questions, and they drift apart when the sample rate changes.
/// A plugin reports in frames <i>at the rate it is currently configured for</i>, so a rate change
/// is handled by asking it again rather than by arithmetic. A figure the host or the user holds in
/// milliseconds — a manual override, a device buffer — must be converted, and that conversion is
/// where a rate change would otherwise silently misalign the chain.
/// </para>
/// <para>
/// Rounding is to the nearest frame, not truncation. The V2-0 prototype's E-L05 measured the round
/// trip: 1024 frames at 48 kHz is 21.333 ms, which is 941 frames at 44.1 kHz, 2048 at 96 kHz and
/// 4096 at 192 kHz. Truncation would give 940 at 44.1 kHz and put the alignment off by a sample.
/// </para>
/// <para>
/// The midpoint rule is <see cref="MidpointRounding.AwayFromZero"/> so that the result does not
/// depend on which side of a half-frame the runtime's banker's rounding happens to fall.
/// </para>
/// </remarks>
internal static class LatencyConverter
{
    /// <summary>Converts a frame count at <paramref name="sampleRate"/> to milliseconds.</summary>
    public static double FramesToMilliseconds(int frames, int sampleRate) =>
        sampleRate > 0 ? frames * 1000.0 / sampleRate : 0.0;

    /// <summary>
    /// Converts milliseconds to a frame count at <paramref name="sampleRate"/>. A rate that is not
    /// positive, or a duration that is not finite and positive, yields zero rather than a guess.
    /// </summary>
    public static int MillisecondsToFrames(double milliseconds, int sampleRate)
    {
        if (sampleRate <= 0 || !double.IsFinite(milliseconds) || milliseconds <= 0.0)
        {
            return 0;
        }

        double frames = milliseconds * sampleRate / 1000.0;
        if (frames >= int.MaxValue)
        {
            return int.MaxValue;
        }

        return (int)Math.Round(frames, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// Rescales a frame count measured at one rate to the equivalent count at another, going
    /// through milliseconds so that the duration — not the count — is what is preserved.
    /// </summary>
    public static int RescaleFrames(int frames, int fromRate, int toRate) =>
        MillisecondsToFrames(FramesToMilliseconds(frames, fromRate), toRate);
}
