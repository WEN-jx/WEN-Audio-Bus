namespace WenAudioBus.Core.Dsp.Stages;

/// <summary>
/// The chain's built-in mute stage: clears the block when engaged.
/// </summary>
/// <remarks>
/// <para>
/// Mute is implemented as an explicit zero-fill rather than as gain zero so that the
/// intent is legible in a chain listing, and so that "muted" and "gain happens to be
/// zero" stay distinguishable in diagnostics.
/// </para>
/// <para>
/// Note the interaction with auto-sleep: the engine decides whether the input is silent
/// <b>before</b> the chain runs, so engaging mute does not by itself make the engine
/// sleep. Silence is an observation about what arrived, not about what this stage did
/// with it.
/// </para>
/// </remarks>
internal sealed class MuteStage : DspStage
{
    private bool _muted;

    public MuteStage(bool muted = false) => _muted = muted;

    public override string Name => "Mute";

    /// <summary>Whether the stage is currently clearing its input.</summary>
    public bool Muted
    {
        get => _muted;
        set => _muted = value;
    }

    public override void Process(float[] buffer, int offset, int frames)
    {
        if (!_muted)
        {
            return;
        }

        Array.Clear(buffer, offset, frames * Channels);
    }
}
