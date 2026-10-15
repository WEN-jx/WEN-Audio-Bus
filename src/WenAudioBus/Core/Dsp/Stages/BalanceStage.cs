namespace WenAudioBus.Core.Dsp.Stages;

/// <summary>
/// The chain's built-in stereo balance stage: attenuates one side, leaves the other alone.
/// </summary>
/// <remarks>
/// <para>
/// Balance is not pan. A pan control moves a mono source across the field; balance keeps
/// the two channels distinct and simply attenuates one of them. At balance 0 both
/// channels pass through unchanged, which means the neutral position is bit-exact.
/// </para>
/// <para>
/// On a mono format the stage is a no-op: there is nothing to lean between.
/// </para>
/// </remarks>
internal sealed class BalanceStage : DspStage
{
    private float _balance;

    public BalanceStage(float balance = 0f) => Balance = balance;

    public override string Name => "Balance";

    /// <summary>
    /// Balance in [-1, 1]. Negative leans left (the right channel is attenuated),
    /// positive leans right, zero passes both channels untouched.
    /// </summary>
    public float Balance
    {
        get => _balance;
        set => _balance = Sanitize(value);
    }

    public override void Process(float[] buffer, int offset, int frames)
    {
        int channels = Channels;
        if (channels < 2)
        {
            return;
        }

        float balance = _balance;
        if (balance == 0f)
        {
            return;
        }

        float leftGain = balance > 0f ? 1f - balance : 1f;
        float rightGain = balance < 0f ? 1f + balance : 1f;

        int end = offset + (frames * channels);
        for (int i = offset; i < end; i += channels)
        {
            buffer[i] *= leftGain;
            buffer[i + 1] *= rightGain;
        }
    }

    private static float Sanitize(float value)
    {
        if (!float.IsFinite(value))
        {
            return 0f;
        }

        if (value < -1f)
        {
            return -1f;
        }

        return value > 1f ? 1f : value;
    }
}
