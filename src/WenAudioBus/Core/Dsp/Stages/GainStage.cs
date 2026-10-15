namespace WenAudioBus.Core.Dsp.Stages;

/// <summary>
/// The chain's built-in gain stage: a single multiply across the block.
/// </summary>
/// <remarks>
/// <para>
/// This is a <b>baseline</b> module, not a plugin. It exists so the engine has a real
/// chain to exercise before any third-party code is loaded, and so the default signal
/// path is understood end to end.
/// </para>
/// <para>
/// The ceiling is unity. The V1 product constitution excludes gain above 100%, and V2
/// has not been ratified to change that, so this type deliberately clamps rather than
/// quietly offering headroom the product has not agreed to. Raising the ceiling is a
/// constitution decision, not a code decision.
/// </para>
/// </remarks>
internal sealed class GainStage : DspStage
{
    /// <summary>The largest gain this stage will apply. Unity, per the product constitution.</summary>
    public const float MaxGain = 1f;

    private float _gain;

    public GainStage(float gain = MaxGain) => Gain = gain;

    public override string Name => "Gain";

    /// <summary>
    /// Linear gain in [0, 1]. Non-finite input collapses to silence rather than
    /// propagating a NaN through the whole chain.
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

    private static float Sanitize(float value)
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
