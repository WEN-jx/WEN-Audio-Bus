using WenAudioBus.Core.Dsp.Stages;

namespace WenAudioBus.Core.Dsp.Routing;

/// <summary>
/// A send: an extra copy of one track's signal, at a level, into a bus.
/// </summary>
/// <remarks>
/// <para>
/// This is Ardour's sense of the word, and it is worth being exact about because the word is used
/// for two different things. A send is a <i>copy</i>: the track still feeds its own output bus, and
/// the send adds a second copy somewhere else. It is not an assign — moving a track's output from
/// one bus to another is <see cref="DspTrack.OutputBus"/>, and it is a different operation with a
/// different sound.
/// </para>
/// <para>
/// <b>Pre-fader and post-fader are both real.</b> A post-fader send follows the track's fader: pull
/// the track down and the send goes quiet with it, which is what a reverb send is normally meant to
/// do. A pre-fader send does not, so a monitor mix can stay up while the front-of-house fader moves.
/// Both are implemented by tapping the signal at the right point in the track — see
/// <see cref="DspTrack.ProcessChainInto"/> and <see cref="DspTrack.ApplyTrim"/> — rather than by
/// re-processing the chain a second time, which would cost the plugins twice.
/// </para>
/// <para>
/// <b>A send carries no latency.</b> It is a copy and a multiply, so adding one never moves the
/// alignment and never needs a replan. That is only true while a bus has no chain of its own; see
/// <see cref="BusSpace"/>.
/// </para>
/// </remarks>
internal sealed class SendSpec
{
    private float _level = 1f;

    public SendSpec(int trackIndex, BusId target, float level = 1f, bool preFader = false)
    {
        if (trackIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(trackIndex), trackIndex, "a send has to come from a track");
        }

        TrackIndex = trackIndex;
        Target = target;
        Level = level;
        PreFader = preFader;
    }

    /// <summary>The track the send taps, by position in the mix.</summary>
    public int TrackIndex { get; internal set; }

    /// <summary>The bus the copy goes to.</summary>
    public BusId Target { get; }

    /// <summary>
    /// The send level, 0–200%, default 100%. Sanitised like every other gain in the product.
    /// </summary>
    public float Level
    {
        get => _level;
        set => _level = GainStage.Sanitize(value);
    }

    /// <summary>Whether the send taps before the track's fader.</summary>
    public bool PreFader { get; set; }

    /// <summary>How the send names itself, for the log and the UI.</summary>
    public override string ToString()
        => $"track {TrackIndex} -> {Target} at {Math.Round(Level * 100)}%"
           + (PreFader ? " (pre)" : " (post)");
}
