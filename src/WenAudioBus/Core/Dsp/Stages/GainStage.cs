namespace WenAudioBus.Core.Dsp.Stages;

/// <summary>
/// The chain's built-in gain stage: a single multiply across the block.
/// </summary>
/// <remarks>
/// <para>
/// This is a <b>baseline</b> module, not a plugin. It exists so the engine has a real
/// chain to exercise before any third-party code is loaded, and so the default signal
/// path is understood end to end. The track and master faders reuse its ceiling and
/// its sanitising, so there is one definition of "how much gain this product allows".
/// </para>
/// <para>
/// The ceiling is <b>200% (+6.02 dB)</b>. V1 excluded gain above 100%; the product owner
/// ratified raising the ceiling for V2, so a track fader can boost as well as cut. Raising
/// it further is still a product decision, not a code decision — which is why the figure
/// lives here as one named constant rather than as a literal at each call site.
/// </para>
/// </remarks>
internal sealed class GainStage : DspStage
{
    /// <summary>The largest gain this stage will apply: 200% (+6.02 dB).</summary>
    public const float MaxGain = 2f;

    private float _gain;

    public GainStage(float gain = MaxGain) => Gain = gain;

    public override string Name => "Gain";

    /// <summary>
    /// Linear gain in [0, <see cref="MaxGain"/>] (0–200%). Non-finite input collapses to
    /// silence rather than propagating a NaN through the whole chain.
    /// </summary>
    public float Gain
    {
        get => _gain;
        set => _gain = Sanitize(value);
    }

    public override void Process(float[] buffer, int offset, int frames)
    {
        float gain = _gain;
        if (gain == 1f)
        {
            return;
        }

        int end = offset + (frames * Channels);
        for (int i = offset; i < end; i++)
        {
            buffer[i] *= gain;
        }
    }

    /// <summary>
    /// Clamps a gain to the product's range: non-finite and negative collapse to silence, and
    /// anything above <see cref="MaxGain"/> is clamped to it. Shared with the track and master
    /// faders so every gain in the product is sanitised the same way.
    /// </summary>
    internal static float Sanitize(float value)
    {
        if (!float.IsFinite(value))
        {
            return 0f;
        }

        if (value < 0f)
        {
            return 0f;
        }

        return value > MaxGain ? MaxGain : value;
    }
}
