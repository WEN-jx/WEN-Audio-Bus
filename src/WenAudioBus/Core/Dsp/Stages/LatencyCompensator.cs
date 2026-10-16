using WenAudioBus.Core.Dsp;

namespace WenAudioBus.Core.Dsp.Stages;

/// <summary>
/// The chain's delay-compensation stage: holds a track back by a fixed number of frames so that it
/// lines up with the slowest track.
/// </summary>
/// <remarks>
/// <para>
/// <b>What it is.</b> A pure delay line of exactly <see cref="CompensationFrames"/> frames. It is
/// the only way to implement delay compensation, because a track that is early cannot be advanced —
/// it can only be joined by holding the others back to the latest one.
/// </para>
/// <para>
/// <b>Why it reports zero latency.</b> The stage deliberately contributes nothing to the chain's
/// latency sum. Its delay <i>is</i> the compensation: reporting it would make the chain's own total
/// grow every time a plan was applied, and a re-plan would then chase its own tail. The chain's
/// latency stays the sum of the plugins, and the compensation is a separate, derived quantity —
/// which is also what keeps §13.1.7's distinction between alignment and absolute delay intact.
/// </para>
/// <para>
/// <b>Why the buffer is exactly the delay length.</b> A ring of exactly N frames delays by exactly
/// N frames for any block size: at frame <i>k</i> the ring holds the previous N frames, so the
/// sample read out is the one that arrived N frames earlier and the incoming sample replaces it.
/// Nothing about the block size enters the arithmetic, so the engine's chunking of oversized blocks
/// cannot shift the alignment, and no per-block scratch buffer is needed.
/// </para>
/// <para>
/// <b>Changing the delay re-prepares.</b> <see cref="SetCompensationFrames"/> is a control-plane
/// call: it records the new figure and drops the old ring, because the ring's length <i>is</i> the
/// delay. The engine's next <see cref="DspStage.Prepare"/> allocates the right one. Until then
/// <see cref="IsReady"/> is false and the stage passes audio through undelayed — which is visible
/// to the host rather than silent, so a host that forgets to refresh can be caught by a test
/// instead of by a listener.
/// </para>
/// <para>
/// <b>Allocation and locking.</b> <see cref="Process"/> allocates nothing, takes no lock and does
/// no I/O; the only allocation is in <see cref="Prepare"/>, as the engine's contract requires.
/// </para>
/// </remarks>
internal sealed class LatencyCompensator : DspStage
{
    private int _frames;
    private float[] _ring = Array.Empty<float>();
    private int _ringFrames;
    private int _writeFrame;
    private bool _prepared;

    public LatencyCompensator(int compensationFrames = 0) => SetCompensationFrames(compensationFrames);

    /// <inheritdoc />
    public override string Name => "Delay Compensation";

    /// <summary>The delay this stage applies, in frames. Zero means it is transparent.</summary>
    public int CompensationFrames => _frames;

    /// <summary>Whether the stage currently has a delay line matching <see cref="CompensationFrames"/>.</summary>
    /// <remarks>
    /// False after <see cref="SetCompensationFrames"/> has changed the figure and before the engine
    /// has re-prepared. The host is expected to refresh the chain in between.
    /// </remarks>
    public bool IsReady => _prepared;

    /// <summary>Whether the stage is actually holding audio back.</summary>
    public bool IsDelaying => _prepared && _frames > 0;

    /// <summary>How many buffers the stage owns: the delay line, once it has one.</summary>
    public override int BufferCount => _ring.Length > 0 ? 1 : 0;

    /// <summary>
    /// A delay compensates; it does not contribute latency of its own. See the class remarks.
    /// </summary>
    protected override int ReportedLatencySamples => 0;

    /// <summary>
    /// Sets the delay, in frames. Control plane: it drops the existing delay line, so the caller
    /// must refresh the chain before the new figure takes effect.
    /// </summary>
    public void SetCompensationFrames(int frames)
    {
        frames = Math.Max(0, frames);
        if (frames == _frames)
        {
            return;
        }

        _frames = frames;
        _ring = Array.Empty<float>();
        _ringFrames = 0;
        _writeFrame = 0;
        _prepared = false;
    }

    /// <summary>Allocates the delay line. The only allocating member, as the contract requires.</summary>
    public override void Prepare(DspFormat format)
    {
        base.Prepare(format);

        _prepared = false;
        _writeFrame = 0;

        if (_frames <= 0)
        {
            // A zero delay needs no storage at all, so a plan with nothing to do costs nothing.
            _ring = Array.Empty<float>();
            _ringFrames = 0;
            _prepared = true;
            return;
        }

        _ringFrames = _frames;
        _ring = new float[_ringFrames * format.Channels];
        _prepared = true;
    }

    /// <summary>
    /// Rotates the block through the delay line, in place.
    /// </summary>
    /// <remarks>
    /// The stage reads its own output position before overwriting it, which is what makes the
    /// delay exactly the ring's length and makes the first N frames come out silent — the correct
    /// behaviour for a track being held back to meet a later one.
    /// </remarks>
    public override void Process(float[] buffer, int offset, int frames)
    {
        if (!_prepared || frames <= 0 || _frames <= 0)
        {
            return;
        }

        int channels = Format.Channels;
        int samples = frames * channels;
        if (offset < 0 || offset + samples > buffer.Length)
        {
            throw new ArgumentOutOfRangeException(
                nameof(frames),
                $"delay compensation was handed {frames} frame(s) at offset {offset}, "
                + $"past the end of a {buffer.Length}-sample buffer");
        }

        var ring = _ring;
        int ringSamples = _ringFrames * channels;
        int position = _writeFrame * channels;
        int end = offset + samples;

        for (int i = offset; i < end; i += channels)
        {
            for (int channel = 0; channel < channels; channel++)
            {
                float incoming = buffer[i + channel];
                buffer[i + channel] = ring[position + channel];
                ring[position + channel] = incoming;
            }

            position += channels;
            if (position >= ringSamples)
            {
                position = 0;
            }
        }

        _writeFrame = position / channels;
    }

    /// <summary>Frees the delay line, as the Disabled state requires (§10.2).</summary>
    public override void Release()
    {
        _ring = Array.Empty<float>();
        _ringFrames = 0;
        _writeFrame = 0;
        _prepared = false;
    }

    /// <summary>
    /// Empties the delay line without changing its length, so the next block starts from silence
    /// rather than replaying audio from before the reset.
    /// </summary>
    public override void Reset()
    {
        if (_ring.Length > 0)
        {
            Array.Clear(_ring, 0, _ring.Length);
        }

        _writeFrame = 0;
    }
}
