namespace WenAudioBus.Core.Dsp;

/// <summary>
/// A gain that travels to its target instead of jumping to it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this exists.</b> Every fader in this product used to multiply a whole block by one
/// number. A block is a contiguous run of samples handed to the device, so a gain that is 1.0 for
/// the block before the gesture and 0.5 for the block after it leaves a step in the waveform at the
/// join. A step is broadband — it is heard as a click, and a slider dragged across its travel
/// produces a stream of them. The fix is not a smaller step but a continuous one.
/// </para>
/// <para>
/// <b>Why the ramp is per frame, not per block.</b> A per-block coefficient would still leave a step
/// at each block boundary, only smaller ones; forty steps a second is the noise people describe as
/// crackling. Advancing inside the block removes the discontinuity entirely.
/// </para>
/// <para>
/// <b>Why the speed is fixed for the length of a move.</b> Deriving the step from the distance that
/// is left makes the ramp approach its target geometrically: each block covers a fixed fraction of
/// what remains, so the last thousandth of a decibel is never reached and the fader sits a hair
/// below where it was put. A move is therefore planned once — start, target, frames — and then
/// walked at a constant step, which lands exactly.
/// </para>
/// <para>
/// <b>Why there is a floor on the duration.</b> The block can be shorter than the ramp should be:
/// at 128 frames a block is under three milliseconds, and a gain that crossed its whole travel in
/// one block would still be a click. A move is spread over <c>rampFrames</c> blocks' worth of
/// frames, carrying the remainder into the next block. A move shorter than one block finishes
/// inside it and the rest of the block is at the new value.
/// </para>
/// <para>
/// <b>Why the first block snaps.</b> A chain attached mid-stream has no history to smooth from;
/// fading in from an arbitrary guess would be a fade nobody asked for. The first block adopts its
/// target and every block after it is continuous with the one before.
/// </para>
/// </remarks>
internal struct GainRamp
{
    /// <summary>
    /// How long a gain move takes. Long enough to remove the step, short enough that a fader still
    /// feels like it is being dragged rather than slewed.
    /// </summary>
    public const float DefaultSeconds = 0.02f;

    /// <summary>The gain the previous block ended on, which is where the next one starts.</summary>
    private float _applied;

    /// <summary>Where the move in progress started. Only meaningful while <see cref="_left"/> is positive.</summary>
    private float _from;

    /// <summary>The move in progress's destination, kept so a repeated target does not restart it.</summary>
    private float _to;

    /// <summary>The gain added per frame for the move in progress.</summary>
    private float _step;

    /// <summary>Frames of the move in progress that have not been walked yet.</summary>
    private int _left;

    /// <summary>Whether <see cref="_applied"/> describes a real block yet.</summary>
    private bool _primed;

    /// <summary>Frames a full move should take at this rate, never fewer than one.</summary>
    public static int FramesFor(int sampleRate) =>
        Math.Max(1, (int)(sampleRate * DefaultSeconds));

    /// <summary>Forgets the ramp, so the next block adopts its target.</summary>
    public void Reset()
    {
        _primed = false;
        _applied = 1f;
        _from = 1f;
        _to = 1f;
        _step = 0f;
        _left = 0;
    }

    /// <summary>
    /// Scales an interleaved block towards <paramref name="target"/> and returns the gain the block
    /// ended on.
    /// </summary>
    /// <param name="buffer">Interleaved samples; every frame gets the same gain.</param>
    /// <param name="frames">Frames in this block.</param>
    /// <param name="channels">Channels per frame.</param>
    /// <param name="target">Where the gain should end up.</param>
    /// <param name="rampFrames">Frames a full move should take, from <see cref="FramesFor"/>.</param>
    public float Apply(float[] buffer, int frames, int channels, float target, int rampFrames)
    {
        int samples = frames * channels;

        if (frames <= 0 || channels <= 0)
        {
            // An empty block has no frames to travel over, so it must not consume the move: a
            // caller that hands one in the middle of a ramp would otherwise finish the ramp in
            // that block and step at the next boundary, which is the click this exists to avoid.
            if (!_primed)
            {
                _primed = true;
                _applied = target;
                _to = target;
            }

            return _applied;
        }

        if (!_primed)
        {
            // No history: adopt the target this block and stay continuous from here on.
            _primed = true;
            _applied = target;
            _to = target;
            _left = 0;

            if (target != 1f)
            {
                Scale(buffer, samples, target);
            }

            return target;
        }

        if (target != _to)
        {
            // A new destination cancels whatever was in flight and starts from where the last block
            // actually ended, so a fader dragged quickly is followed rather than fought.
            _from = _applied;
            _to = target;
            _left = Math.Max(1, rampFrames);
            _step = (_to - _from) / _left;
        }

        if (_left <= 0)
        {
            if (target != 1f)
            {
                Scale(buffer, samples, target);
            }

            _applied = target;
            return target;
        }

        // The part of this block that is still travelling, and the part after it that is not.
        int ramped = frames < _left ? frames : _left;
        float gain = _applied;

        for (int frame = 0; frame < ramped; frame++)
        {
            gain += _step;

            int index = frame * channels;
            for (int channel = 0; channel < channels; channel++)
            {
                buffer[index + channel] *= gain;
            }
        }

        _left -= ramped;

        if (_left == 0)
        {
            // Land exactly on the destination rather than wherever the float additions put us.
            gain = _to;
        }

        _applied = gain;

        for (int frame = ramped; frame < frames; frame++)
        {
            int index = frame * channels;
            for (int channel = 0; channel < channels; channel++)
            {
                buffer[index + channel] *= gain;
            }
        }

        return gain;
    }

    private static void Scale(float[] buffer, int samples, float gain)
    {
        for (int i = 0; i < samples; i++)
        {
            buffer[i] *= gain;
        }
    }
}
