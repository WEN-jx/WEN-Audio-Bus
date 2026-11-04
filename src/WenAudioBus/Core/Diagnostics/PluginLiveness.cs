using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Plugins;
using WenAudioBus.Core.Plugins.Bridge;

namespace WenAudioBus.Core.Diagnostics;

/// <summary>
/// Why a strip's plugins are, or are not, changing what the user hears.
/// </summary>
/// <remarks>
/// The causes are ordered from "nothing is wrong" through "someone meant this" to "this is a
/// fault", because the answer the host can act on depends on which of the three it is. Conflating
/// them is what makes a plugin look mysteriously intermittent: a muted track, a bypassed engine and
/// a chain that was never attached are three different problems and only one of them is a bug.
/// </remarks>
internal enum LivenessCause
{
    /// <summary>The chain is attached, running and audible.</summary>
    InPath,

    /// <summary>There is nothing on the strip to judge.</summary>
    NoPlugins,

    /// <summary>Every plugin is off, by the user's own hand.</summary>
    PluginsBypassed,

    /// <summary>The engine is bypassed, by the user's own hand.</summary>
    EngineBypassed,

    /// <summary>The strip is muted.</summary>
    TrackMuted,

    /// <summary>The fader is closed, so nothing leaves the strip.</summary>
    FaderClosed,

    /// <summary>A plugin threw, and the engine took it out of the chain to keep the rest playing.</summary>
    Faulted,

    /// <summary>The chain's latest edit never reached the engine that renders this track.</summary>
    NotAttached,

    /// <summary>A bridged plugin's host process is gone, so its stage passes audio untouched.</summary>
    BridgeDead,

    /// <summary>A stage reported a failure of its own.</summary>
    PluginFailed,

    /// <summary>The stage is in the chain but Process does nothing, so the plugin is a pass-through.</summary>
    NotProcessing,
}

/// <summary>What the host can do about a cause, if anything.</summary>
internal enum LivenessRemedy
{
    /// <summary>Nothing to do: either it works, or the state is the user's intent, or only the user can fix it.</summary>
    None,

    /// <summary>Re-attach the chain to its engine. Cheap, and a no-op when nothing has changed.</summary>
    RefreshChain,

    /// <summary>Clear the fault flags, reset the stages and put back the ones a fault took out.</summary>
    ResetChain,
}

/// <summary>One strip's verdict, with the evidence that produced it.</summary>
/// <param name="TrackKey">The application or input the strip carries.</param>
/// <param name="Cause">What the diagnostic concluded.</param>
/// <param name="Remedy">What the host may safely do about it.</param>
/// <param name="Subject">The plugin or stage the verdict is about, when it is about one.</param>
/// <param name="Detail">The stage's own words, when it gave any.</param>
internal sealed record LivenessReport(
    string TrackKey,
    LivenessCause Cause,
    LivenessRemedy Remedy,
    string? Subject = null,
    string? Detail = null)
{
    /// <summary>Whether the plugins are doing their job.</summary>
    public bool IsHealthy => Cause is LivenessCause.InPath or LivenessCause.NoPlugins;

    /// <summary>Whether the user's own settings explain the silence.</summary>
    public bool IsIntentional => Cause is LivenessCause.PluginsBypassed
        or LivenessCause.EngineBypassed
        or LivenessCause.TrackMuted
        or LivenessCause.FaderClosed;

    /// <summary>Whether something is actually wrong, and worth putting on the strip.</summary>
    public bool IsFault => !IsHealthy && !IsIntentional;

    /// <summary>Whether the host can act on this report by itself.</summary>
    public bool IsRemediable => Remedy != LivenessRemedy.None;
}

/// <summary>
/// Reads a track's chain, engine and stages and says whether the plugins are in the audio.
/// </summary>
/// <remarks>
/// <para>
/// This exists because of the one failure a listener cannot describe: the rack is full, the knobs
/// move, the meters move, and the sound is untouched. Every cause below has produced that symptom
/// at some point in this product's history, and each one has a different answer, so the diagnostic
/// states the cause rather than a boolean.
/// </para>
/// <para>
/// It reads only. Applying the remedy is the caller's decision, because only the caller knows
/// whether it is a good moment to flush a delay line, and because a diagnostic that silently
/// changes the mix is not a diagnostic.
/// </para>
/// </remarks>
internal static class PluginLiveness
{
    /// <summary>Inspects one track and returns the most specific true statement about it.</summary>
    public static LivenessReport Inspect(string trackKey, DspTrack track)
    {
        ArgumentException.ThrowIfNullOrEmpty(trackKey);
        ArgumentNullException.ThrowIfNull(track);

        var chain = track.Chain;
        if (chain.Count == 0)
        {
            return new LivenessReport(trackKey, LivenessCause.NoPlugins, LivenessRemedy.None);
        }

        // A stage that says it failed outranks the rest: it is the reason, not a symptom. The
        // bridge case is checked first because a dead child process leaves every call it made
        // unanswered, and the stage's own failure text is then a consequence rather than a cause.
        foreach (var slot in chain.Slots)
        {
            if (slot.Stage is RemoteVst3PluginStage remote && !remote.IsBridgeAlive)
            {
                return new LivenessReport(
                    trackKey,
                    LivenessCause.BridgeDead,
                    LivenessRemedy.None,
                    slot.Name,
                    remote.Failure);
            }
        }

        foreach (var slot in chain.Slots)
        {
            if (FailureOf(slot.Stage) is not { Length: > 0 } failure)
            {
                continue;
            }

            // A stage that never prepared is not merely reporting a problem, it is passing audio
            // through untouched: Process returns before it reads a sample, so the plugin is in the
            // rack, its editor opens, and nothing it does reaches the listener. That is the exact
            // shape of "I added it and nothing happened", so it gets its own answer.
            //
            // The check is paired with a failure text rather than standing on its own: a stage
            // that is simply between Prepare calls has no failure to report, and calling that a
            // fault would put an amber lamp on every plugin the moment it is added.
            bool inert = !IsPrepared(slot.Stage);
            return new LivenessReport(
                trackKey,
                inert ? LivenessCause.NotProcessing : LivenessCause.PluginFailed,
                LivenessRemedy.RefreshChain,
                slot.Name,
                failure);
        }

        // A faulted stage is already out of the engine's array, so "attached" alone would not
        // catch it: the chain's revision was applied exactly as it should have been.
        var engine = track.Engine;
        if (engine.FaultedStageCount > 0)
        {
            return new LivenessReport(
                trackKey,
                LivenessCause.Faulted,
                LivenessRemedy.ResetChain,
                engine.LastFaultedStage);
        }

        if (!chain.IsAttached)
        {
            return new LivenessReport(trackKey, LivenessCause.NotAttached, LivenessRemedy.RefreshChain);
        }

        if (engine.IsBypassed)
        {
            return new LivenessReport(trackKey, LivenessCause.EngineBypassed, LivenessRemedy.None);
        }

        if (track.IsMuted)
        {
            return new LivenessReport(trackKey, LivenessCause.TrackMuted, LivenessRemedy.None);
        }

        if (track.Gain <= 0f)
        {
            return new LivenessReport(trackKey, LivenessCause.FaderClosed, LivenessRemedy.None);
        }

        bool anyTakingPart = false;
        foreach (var slot in chain.Slots)
        {
            if (slot.IsEnabled && !slot.IsBypassed)
            {
                anyTakingPart = true;
                break;
            }
        }

        return anyTakingPart
            ? new LivenessReport(trackKey, LivenessCause.InPath, LivenessRemedy.None)
            : new LivenessReport(trackKey, LivenessCause.PluginsBypassed, LivenessRemedy.None);
    }

    /// <summary>
    /// Applies a report's remedy, and reports what is true afterwards.
    /// </summary>
    /// <remarks>
    /// Re-inspecting rather than assuming is the point: a remedy that did not take is the one
    /// result the caller must not be told is a success, and a refresh that leaves the chain
    /// unattached means the edit path is broken rather than the plugin.
    /// </remarks>
    public static LivenessReport Remedy(LivenessReport report, DspTrack track)
    {
        ArgumentNullException.ThrowIfNull(track);

        switch (report.Remedy)
        {
            case LivenessRemedy.RefreshChain:
                track.Refresh();
                break;

            case LivenessRemedy.ResetChain:
                // Clearing the flags is not enough on its own: the stages a fault took out are only
                // put back when the engine rebuilds, which is what ResetChain does.
                track.Engine.ResetChain();
                track.Refresh();
                break;

            default:
                return report;
        }

        return Inspect(report.TrackKey, track);
    }

    /// <summary>The stage's own failure text, for the two kinds that keep one.</summary>
    private static string? FailureOf(DspStage stage) => stage switch
    {
        Vst3PluginStage inProcess => inProcess.Failure,
        RemoteVst3PluginStage bridged => bridged.Failure,
        _ => null,
    };

    /// <summary>
    /// Whether a stage is actually running, for the two kinds that can decline to.
    /// </summary>
    /// <remarks>
    /// The built-in stages answer true because they have no preparation step to fail: a gain or a
    /// filter always multiplies. Only a plugin, whether in this process or across the bridge, can
    /// be installed and inert at the same time.
    /// </remarks>
    private static bool IsPrepared(DspStage stage) => stage switch
    {
        Vst3PluginStage inProcess => inProcess.IsPrepared,
        RemoteVst3PluginStage bridged => bridged.IsPrepared,
        _ => true,
    };
}
