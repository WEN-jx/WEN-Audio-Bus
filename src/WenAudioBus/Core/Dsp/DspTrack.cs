using WenAudioBus.Core.Dsp.Routing;
using WenAudioBus.Core.Dsp.Stages;

namespace WenAudioBus.Core.Dsp;

/// <summary>
/// One track of the mix: its own plugin chain, its own delay compensation, and its own engine.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a track owns an engine rather than sharing one.</b> Each track is a different
/// application's audio with a different chain and a different latency, and the engine's lifecycle
/// is per chain: §11.1's five states are a statement about <i>this</i> chain, and a track that has
/// been quiet for a while must be able to stand down without standing the rest of the mix down with
/// it. One engine per track is what makes that possible, and it is also what makes a fault on one
/// track's plugin containable to that track (§14.2.6).
/// </para>
/// <para>
/// <b>How the compensation is attached.</b> Through the chain's
/// <see cref="PluginChain.PostStage"/>, so the track composes its engine exactly the way a bare
/// chain does and every structural change — a plugin added, a rate changed, a compensation
/// re-planned — goes through one re-attach path. The alternative, composing the array by hand here,
/// would mean two paths that could disagree, and the failure mode of that disagreement is a track
/// silently processing the wrong chain.
/// </para>
/// <para>
/// <b>What mute and solo are not.</b> §F-D-05 is explicit that track mute is an operation of the
/// <i>summing</i> stage, not of the Windows session volume. A muted track is therefore simply not
/// processed and not summed; its session volume is untouched, and nothing about it is written back
/// to the operating system. A muted track's plugins keep their state and their tails stop, which is
/// deliberate: a track nobody can hear should not be costing CPU (§14.2.9's principle).
/// </para>
/// </remarks>
internal sealed class DspTrack : IDisposable
{
    private readonly PluginChain _chain = new();
    private readonly LatencyCompensator _compensator = new();
    private readonly DspEngine _engine = new();
    private readonly BalanceStage _balance = new();

    private DspFormat _format = DspFormat.Default;
    private bool _disposed;

    /// <summary>This track's fader position, 1 = 100%. Applied after the chain.</summary>
    private float _gain = 1f;

    /// <summary>
    /// The fader as the last block actually left it. The gesture is the target; this is the ramp
    /// towards it, which is what keeps a drag from putting a step at every block boundary.
    /// </summary>
    private GainRamp _trim;

    /// <summary>Frames a full fader move may take, set from the rate by <see cref="SetFormat"/>.</summary>
    private int _rampFrames = 960;

    public DspTrack(int index, string name)
    {
        Index = index;
        Name = string.IsNullOrWhiteSpace(name) ? $"track {index}" : name;
        _rampFrames = GainRamp.FramesFor(_format.SampleRate);

        // The compensation rides after the plugins, and the chain owns the composition so that the
        // engine is configured from one place.
        _chain.PostStage = _compensator;
        _chain.SetFormat(_format);
        _chain.ApplyTo(_engine);
        _balance.Prepare(_format);
    }

    /// <summary>Position in the mix, counted from zero.</summary>
    public int Index { get; internal set; }

    /// <summary>Display name, normally the application the track carries.</summary>
    public string Name { get; internal set; }

    /// <summary>This track's plugin chain. The only way to edit it.</summary>
    public PluginChain Chain => _chain;

    /// <summary>This track's delay compensation.</summary>
    public LatencyCompensator Compensator => _compensator;

    /// <summary>This track's engine, which processes the chain followed by the compensation.</summary>
    public DspEngine Engine => _engine;

    /// <summary>Whether the track is excluded from the sum.</summary>
    public bool IsMuted { get; set; }

    /// <summary>
    /// This track's fader, 0–200% (0..<see cref="GainStage.MaxGain"/>), default 100%.
    /// </summary>
    /// <remarks>
    /// A summing-stage trim, <b>not</b> the Windows session volume: it is applied to the track's
    /// output after its chain and before the sum, so it is where the product's own boost lives.
    /// It carries no latency, so changing it never moves the alignment. Values are sanitised
    /// through <see cref="GainStage.Sanitize"/>: non-finite or negative collapse to silence,
    /// anything above 200% clamps to 200%.
    /// </remarks>
    public float Gain
    {
        get => _gain;
        set => _gain = GainStage.Sanitize(value);
    }

    /// <summary>Whether the track is one of the soloed ones.</summary>
    public bool IsSoloed { get; set; }

    /// <summary>
    /// The bus this track feeds. Bus 0 — the master — unless the host routed it elsewhere.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is an <i>output</i>, not a send: setting it moves the track's signal, while
    /// <see cref="Routing.SendSpec"/> adds a copy without moving the original. The difference is
    /// audible, which is why they are two operations and not one.
    /// </para>
    /// <para>
    /// The host routes through <see cref="MixGraph.SetTrackBus"/>, which allocates the bus's buffer
    /// at the same time. Writing this property directly is possible and is deliberately not checked:
    /// the audio path must not be able to fail an assignment, and a bus with no buffer is reported
    /// by <see cref="BusSpace.RoutingProblems"/> rather than throwing mid-block.
    /// </para>
    /// </remarks>
    public BusId OutputBus { get; set; } = BusId.Master;

    /// <summary>
    /// Stereo balance in [-1, 1]: negative leans left, positive leans right, 0 is untouched.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is balance and not pan, and the distinction is audible: a pan control moves a mono
    /// source across the field, while balance keeps the two channels apart and attenuates one of
    /// them. WEN sees two channels that already carry a stereo image — it is capturing an
    /// application, not placing a source — so leaning one side down is the honest operation and
    /// panning would be inventing a mono sum.
    /// </para>
    /// <para>
    /// It rides after the chain and after the fader, like the fader itself: no latency, no
    /// replan, and no effect on how a dynamics plugin behaves. At 0 both channels pass through
    /// bit-exact.
    /// </para>
    /// </remarks>
    public float Balance
    {
        get => _balance.Balance;
        set => _balance.Balance = value;
    }

    /// <summary>The track's own latency, before compensation: its whole plugin chain's.</summary>
    public int ChainLatencyFrames => _chain.PluginLatencyFrames;

    /// <summary>How much this track is currently held back.</summary>
    public int CompensationFrames => _compensator.CompensationFrames;

    /// <summary>
    /// The track's latency once compensation is applied. Equal to the mix's target when the plan is
    /// in force, which is the whole point of the plan.
    /// </summary>
    public int LatencyFrames => ChainLatencyFrames + CompensationFrames;

    /// <summary>Whether every plugin on this track reported a real latency (§13.2).</summary>
    public bool LatencyIsKnown => _chain.AllPluginLatencyKnown;

    /// <summary>
    /// Whether the track takes part in the sum: not muted, and either nothing is soloed or it is.
    /// </summary>
    /// <remarks>
    /// Solo is a property of the whole mix, so the caller has to say whether anything is soloed —
    /// a track cannot answer that about itself, and a track that guessed would either silence the
    /// mix or ignore the solo.
    /// </remarks>
    public bool Participates(bool anythingSoloed) => !IsMuted && (!anythingSoloed || IsSoloed);

    /// <summary>Sets the format and re-attaches, because the format is what the stages prepare with.</summary>
    public void SetFormat(DspFormat format)
    {
        _format = format;
        _rampFrames = GainRamp.FramesFor(format.SampleRate);
        _chain.SetFormat(format);
        _chain.RefreshEngine(_engine);
        _balance.Prepare(format);
    }

    /// <summary>
    /// Sets the compensation and re-attaches so it takes effect.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The compensator's delay line <i>is</i> its delay, so a new figure needs a new buffer, and a
    /// new buffer is a structural change. Announcing it as one is what makes the re-attach happen
    /// without a second code path for this case.
    /// </para>
    /// <para>
    /// <b>The refresh happens even when the figure did not change.</b> This is the one place the mix
    /// applies edits, so it is also where a plugin the user added to this track becomes audible. A
    /// plugin that reports no latency — a gain, a filter, most of them — leaves the plan untouched,
    /// and a refresh tied to a changed figure would therefore never run: the plugin would be in the
    /// chain, counted, displayed, and never heard. The chain's own
    /// <see cref="PluginChain.RefreshEngine"/> is a no-op when nothing has changed, so paying for the
    /// call unconditionally costs nothing and closes that hole.
    /// </para>
    /// </remarks>
    public void SetCompensation(int frames)
    {
        if (frames != _compensator.CompensationFrames)
        {
            _compensator.SetCompensationFrames(frames);
            _chain.Reevaluate(PluginChainChange.BufferChanged);
        }

        _chain.RefreshEngine(_engine);
    }

    /// <summary>
    /// Re-attaches the chain to the engine, for a change made directly on the chain.
    /// </summary>
    public void Refresh() => _chain.RefreshEngine(_engine);

    /// <summary>
    /// Tells the engine what the host knows about the source, so §11.3.3's transport signal is
    /// available to this track exactly as it is to a bare chain.
    /// </summary>
    public void SetSourceActive(bool? active) => _engine.SetSourceActive(active);

    /// <summary>
    /// Processes one block in place. The block <b>is</b> the track's output, with the track's own
    /// fader applied.
    /// </summary>
    /// <remarks>
    /// The fader rides after the engine, so it trims the track's finished output: plugins run at
    /// their own level and the fader cannot change how a dynamics plugin behaves. A plain multiply
    /// adds no latency, which is why the mix's alignment is independent of it.
    /// </remarks>
    public void ProcessInto(float[] buffer, int frames)
    {
        ProcessChainInto(buffer, frames);
        ApplyTrim(buffer, frames);
    }

    /// <summary>
    /// Runs the plugin chain only, leaving the fader and the balance for
    /// <see cref="ApplyTrim"/>.
    /// </summary>
    /// <remarks>
    /// The two halves are separate so a pre-fader send can tap the signal between them. Tapping
    /// anywhere else would mean either running the chain twice — paying for the plugins a second
    /// time — or taking the send after the fader and calling it pre-fader.
    /// </remarks>
    public void ProcessChainInto(float[] buffer, int frames) => _engine.ProcessInto(buffer, frames);

    /// <summary>
    /// Applies the track's fader and then its balance. The complement of
    /// <see cref="ProcessChainInto"/>.
    /// </summary>
    public void ApplyTrim(float[] buffer, int frames)
    {
        if (frames <= 0)
        {
            return;
        }

        // The fader travels instead of stepping. Scaling a block by one new number leaves a
        // discontinuity where it meets the previous block, and a discontinuity is a click — which
        // a dragged slider turns into a stream of them. The ramp costs one multiply per sample,
        // which is what the plain multiply cost anyway.
        _trim.Apply(buffer, frames, _format.Channels, _gain, _rampFrames);

        // After the fader, and independent of it: a balance is a channel-weight and not a level, so
        // it applies whether or not the fader happens to be at 100%. Folding it into the fader's
        // path would have made "push the fader to unity and the stereo image comes back" — a bug
        // that only shows up at the one position everyone leaves the control in.
        _balance.Process(buffer, 0, frames);
    }

    /// <summary>Clears the chain's and the compensation's internal state without freeing anything.</summary>
    public void Reset()
    {
        _engine.ResetChain();
        _compensator.Reset();
        _balance.Reset();

        // A reset means the next block has no predecessor to be continuous with, so the fader
        // adopts its position rather than ramping from a value the user never heard.
        _trim.Reset();
    }

    /// <summary>A compact rendering for the log and the UI.</summary>
    public string Describe()
    {
        string flags = IsMuted ? ", muted" : IsSoloed ? ", soloed" : string.Empty;
        string lean = _balance.Balance == 0f
            ? string.Empty
            : $", balance {(_balance.Balance > 0f ? "R" : "L")}{Math.Abs(Math.Round(_balance.Balance * 100))}";
        return $"{Name}: own={ChainLatencyFrames}, compensation={CompensationFrames}, "
            + $"effective={LatencyFrames}{flags}{lean}";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _engine.Dispose();
        _chain.Dispose();
        _compensator.Dispose();
        _balance.Dispose();
        _disposed = true;
    }
}
