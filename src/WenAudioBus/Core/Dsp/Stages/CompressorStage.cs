namespace WenAudioBus.Core.Dsp.Stages;

/// <summary>
/// The output compressor: a deliberately simple, zero-latency, feed-forward peak compressor whose
/// one job is to even out how loud different applications are.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why it exists.</b> Applications master themselves. A music player at full volume is routinely
/// 6–12 dB hotter than a chat client or a browser tab at full volume, so a mix of the two arrives at
/// the machine at very different levels. Windows can only scale each session down within
/// 0–100%; it cannot pull a hot application back toward the others while leaving a quiet one alone.
/// That is a dynamics problem, and this stage is the product's answer to it.
/// </para>
/// <para>
/// <b>Feed-forward and zero latency, on purpose.</b> The detector reads the same sample it then
/// scales; there is no look-ahead delay line and no sidechain. That keeps the stage's
/// <see cref="LatencySamples"/> at zero, so adding it never moves the mix's alignment plan and never
/// has to be compensated for. The honest cost is stated rather than hidden: during the
/// <see cref="AttackMs"/> after a sudden loud passage begins, the detector has not risen yet, so the
/// makeup gain is applied <b>before</b> the reduction catches up — which means the first few
/// milliseconds of a sudden sound can pass at or slightly above the input level. A look-ahead
/// compressor would catch that transient, and would also add latency to every application. For
/// leveling applications, which is the point here, that is the right trade.
/// </para>
/// <para>
/// <b>Peak detector, not RMS.</b> A peak detector with a release time is what makes the reading the
/// UI shows meaningful: "this block was pulled down by N dB" is a statement about a peak, and it is
/// the figure the balance hint reports. An RMS detector would level more smoothly and would make that
/// reading a fiction.
/// </para>
/// <para>
/// <b>Threading.</b> The four controls and the makeup are written by the UI thread and read by the
/// audio thread as plain <see cref="float"/> fields. A changed control can therefore take effect
/// mid-block, which is inaudible at these time constants and is the same bargain
/// <see cref="GainStage"/> makes; taking a lock on the audio path to prevent it is what §14.1
/// forbids. <see cref="GainReductionDb"/> is written by the audio thread and read by the UI: one
/// aligned 32-bit store, so a reader sees an old or a new figure and never a torn one.
/// </para>
/// </remarks>
internal sealed class CompressorStage : DspStage
{
    // The legal ranges. Each is a named constant rather than a literal at the call site, so the UI,
    // the persistence sanitiser and this stage cannot disagree about what "a legal ratio" is.
    public const float MinThresholdDb = -60f;
    public const float MaxThresholdDb = 0f;
    public const float MinRatio = 1f;
    public const float MaxRatio = 20f;
    public const float MinAttackMs = 0.1f;
    public const float MaxAttackMs = 200f;
    public const float MinReleaseMs = 5f;
    public const float MaxReleaseMs = 2000f;
    public const float MaxMakeupDb = 24f;

    /// <summary>
    /// The threshold the one-knob preset reaches at full strength. Named because the UI maps a
    /// restored threshold back to a knob position, and two copies of this figure could drift.
    /// </summary>
    public const float PresetTopThresholdDb = -30f;

    /// <summary>
    /// The detector level below which the signal is treated as silence. Keeps <c>log10</c> away from
    /// zero, which is where a naive compressor turns a quiet passage into negative infinity and then
    /// a NaN.
    /// </summary>
    private const float FloorLinear = 1e-6f;

    private float _thresholdDb = -18f;
    private float _ratio = 3f;
    private float _attackMs = 10f;
    private float _releaseMs = 150f;
    private float _makeupDb;

    private float _attackCoef = 0.5f;
    private float _releaseCoef = 1e-3f;

    private float _envelope;
    private float _gainReductionDb;

    public override string Name => "Compressor";

    /// <summary>Level above which the stage starts to pull the signal down, in dBFS (−60..0).</summary>
    public float ThresholdDb
    {
        get => _thresholdDb;
        set => _thresholdDb = Clamp(value, MinThresholdDb, MaxThresholdDb, -18f);
    }

    /// <summary>How hard it pulls, as an input:output ratio (1..20). 1 is a no-op.</summary>
    public float Ratio
    {
        get => _ratio;
        set => _ratio = Clamp(value, MinRatio, MaxRatio, 3f);
    }

    /// <summary>Detector attack time in milliseconds (0.1..200).</summary>
    public float AttackMs
    {
        get => _attackMs;
        set
        {
            _attackMs = Clamp(value, MinAttackMs, MaxAttackMs, 10f);
            RecomputeCoefficients();
        }
    }

    /// <summary>Detector release time in milliseconds (5..2000).</summary>
    public float ReleaseMs
    {
        get => _releaseMs;
        set
        {
            _releaseMs = Clamp(value, MinReleaseMs, MaxReleaseMs, 150f);
            RecomputeCoefficients();
        }
    }

    /// <summary>
    /// A flat lift applied after compression (0..24 dB), so pulling the peaks down does not simply
    /// make everything quieter.
    /// </summary>
    public float MakeupDb
    {
        get => _makeupDb;
        set => _makeupDb = Clamp(value, 0f, MaxMakeupDb, 0f);
    }

    /// <summary>
    /// The greatest gain reduction the last processed block needed, in dB as a positive number.
    /// </summary>
    /// <remarks>
    /// Zero when the stage did nothing. This is what the UI reports as "how hard it is working" and
    /// what the balance hint turns into a suggestion, so it is a real measurement of this stage's
    /// behaviour rather than an estimate of the input.
    /// </remarks>
    public float GainReductionDb => _gainReductionDb;

    /// <summary>
    /// Sets all four shaping controls from a single 0..1 strength figure.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is a <b>preset, not a constraint</b>. It writes threshold, ratio, attack, release and
    /// makeup; it is not stored, and it is not kept in sync afterwards — moving an individual control
    /// by hand simply leaves this figure describing where the preset <i>was</i>. That is the honest
    /// shape for a "one knob" convenience sitting next to "the parameters", and it avoids a second
    /// copy of the state that could disagree with the first.
    /// </para>
    /// <para>
    /// At zero the stage is effectively transparent (0 dB threshold, 1:1), so the momentary position
    /// of the strength control is also a bypass without needing a separate one.
    /// </para>
    /// </remarks>
    public void SetAmount(float amount)
    {
        float a = float.IsFinite(amount) ? Math.Clamp(amount, 0f, 1f) : 0f;

        ThresholdDb = Lerp(MaxThresholdDb, PresetTopThresholdDb, a);
        Ratio = Lerp(MinRatio, 8f, a);
        AttackMs = Lerp(30f, 5f, a);
        ReleaseMs = Lerp(250f, 80f, a);
        MakeupDb = Lerp(0f, 9f, a);
    }

    public override void Prepare(DspFormat format)
    {
        base.Prepare(format);
        RecomputeCoefficients();
        Reset();
    }

    public override void Process(float[] buffer, int offset, int frames)
    {
        if (frames <= 0)
        {
            return;
        }

        int channels = Channels;
        if (channels <= 0)
        {
            return;
        }

        float threshold = _thresholdDb;
        float slope = 1f - (1f / _ratio);
        float makeupDb = _makeupDb;
        float attack = _attackCoef;
        float release = _releaseCoef;
        float envelope = _envelope;
        float worst = 0f;

        for (int frame = 0; frame < frames; frame++)
        {
            int baseIndex = offset + (frame * channels);

            // The detector follows the loudest channel, and every channel is scaled by the same
            // figure. Scaling channels independently would move the stereo image whenever one side
            // happened to be momentarily louder, which is a change nobody asked the compressor for.
            float peak = 0f;
            for (int channel = 0; channel < channels; channel++)
            {
                float magnitude = MathF.Abs(buffer[baseIndex + channel]);
                if (magnitude > peak)
                {
                    peak = magnitude;
                }
            }

            // Branchless one-pole envelope: fast up (attack), slow down (release).
            envelope = peak > envelope
                ? attack * envelope + (1f - attack) * peak
                : release * envelope + (1f - release) * peak;

            float levelDb = 20f * MathF.Log10(envelope > FloorLinear ? envelope : FloorLinear);
            float over = levelDb - threshold;
            if (over < 0f)
            {
                over = 0f;
            }

            float reductionDb = over * slope;
            if (reductionDb > worst)
            {
                worst = reductionDb;
            }

            float gain = MathF.Pow(10f, (makeupDb - reductionDb) * 0.05f);
            if (gain != 1f)
            {
                for (int channel = 0; channel < channels; channel++)
                {
                    buffer[baseIndex + channel] *= gain;
                }
            }
        }

        _envelope = envelope;
        _gainReductionDb = worst;
    }

    public override void Reset()
    {
        _envelope = 0f;
        _gainReductionDb = 0f;
    }

    private void RecomputeCoefficients()
    {
        float rate = Format.SampleRate > 0f ? Format.SampleRate : 48000f;
        _attackCoef = TimeCoefficient(_attackMs, rate);
        _releaseCoef = TimeCoefficient(_releaseMs, rate);
    }

    /// <summary>
    /// One-pole coefficient for a time constant: the fraction of the previous envelope value kept
    /// per sample. <paramref name="timeMs"/> is the time to cover 1 − 1/e of a step.
    /// </summary>
    private static float TimeCoefficient(float timeMs, float sampleRate)
    {
        if (!(timeMs > 0f) || !(sampleRate > 0f))
        {
            return 0f;
        }

        return MathF.Exp(-1f / (timeMs * 0.001f * sampleRate));
    }

    private static float Lerp(float from, float to, float t) => from + ((to - from) * t);

    /// <summary>
    /// Clamps a control to its range, replacing a non-finite value with the stage's default so a
    /// NaN can never reach the audio path and poison the envelope for every later block.
    /// </summary>
    private static float Clamp(float value, float min, float max, float fallback)
    {
        if (!float.IsFinite(value))
        {
            return fallback;
        }

        if (value < min)
        {
            return min;
        }

        return value > max ? max : value;
    }
}
