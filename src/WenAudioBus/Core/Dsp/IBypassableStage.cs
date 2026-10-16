namespace WenAudioBus.Core.Dsp;

/// <summary>
/// A stage whose host can bypass it while keeping its instance and its reported latency alive.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this is not on <see cref="IDspStage"/>.</b> Bypass is a routing decision, and the stages
/// that can honour it are the ones holding a live plugin instance — a built-in gain stage has
/// nothing to keep alive. Putting it on every stage would give each one a flag meaning "skip me",
/// which is already what <see cref="IDspStage.Enabled"/> says, and the two would then be free to
/// disagree.
/// </para>
/// <para>
/// <b>Why it is separate from disabling.</b> §10.3 requires bypass and disable to give opposite
/// answers about releasing resources, so they cannot be the same call. Bypass sets this flag and
/// changes nothing else: the instance stays, its reported latency stays available, and audio simply
/// does not pass through it. Disabling is a manager-level decision that may destroy the instance.
/// </para>
/// <para>
/// <b>What bypass does to latency.</b> §13.1.5 makes bypass a change that re-evaluates latency, and
/// the re-evaluation has something to say: a bypassed stage is out of the processing path, so it is
/// out of the chain's latency sum, and the compensation is re-planned. What survives the toggle is
/// the <i>plugin's own report</i> — the instance is still there and still declares its delay — so
/// un-bypassing restores the previous figure without asking the plugin again. Both halves are
/// asserted, because either one alone would be satisfied by a bug: dropping the instance would keep
/// the total right and lose the report, and keeping the stage in the sum would keep the report and
/// retime audio the user only meant to hear dry.
/// </para>
/// </remarks>
internal interface IBypassableStage
{
    /// <summary>Whether the host has bypassed this stage.</summary>
    bool Bypassed { get; }

    /// <summary>
    /// Bypasses or un-bypasses the stage. Never releases anything, and never touches the plugin's
    /// own state — this is a routing change, not a lifecycle one.
    /// </summary>
    void SetBypass(bool bypass);
}
