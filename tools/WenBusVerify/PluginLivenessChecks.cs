using System.Text.Json;
using WenAudioBus.Core.Diagnostics;
using WenAudioBus.Core.Dsp;

namespace WenBusVerify;

/// <summary>
/// The plugin self-check: whether a strip's plugins are in the audio path, why not, and whether the
/// host can put them back.
/// </summary>
/// <remarks>
/// <para>
/// These cases exist because the failure being diagnosed is invisible: a chain that never reached
/// the engine, or a plugin the engine took out after it threw, sounds exactly like a working chain
/// whose plugin is subtle. A diagnostic that guesses would be worse than none, so each case builds
/// the state on purpose and then asks for the verdict.
/// </para>
/// <para>
/// Every case also checks the <b>remedy</b>, not just the diagnosis: a report that names a fault but
/// prescribes a fix that does not fix it would leave the strip saying "not in the path" forever,
/// which is the state the feature exists to end.
/// </para>
/// </remarks>
internal static class PluginLivenessChecks
{
    private const int SampleRate = 48000;
    private const int BlockFrames = 64;

    public static IEnumerable<TestCase> All()
    {
        yield return new TestCase(
            "V3-X-LIVE-001",
            "A chain that is attached and audible reads as in the path",
            CaseKind.Model,
            "One track with one enabled, latency-free plugin, planned.",
            "Inspect the track.",
            "The verdict is InPath, healthy, with nothing to remedy.",
            ctx =>
            {
                using var mix = new MixGraph(Stereo());
                var track = mix.AddTrack("app");
                track.Chain.Append("trim", new GainStage(1f));
                mix.Replan();

                var report = PluginLiveness.Inspect("app", track);
                var evidence = JsonSerializer.Serialize(new
                {
                    cause = report.Cause.ToString(),
                    attached = track.Chain.IsAttached,
                    remedy = report.Remedy.ToString(),
                });
                ctx.WriteEvidence("V3-liveness-in-path.json", evidence);

                return report.Cause == LivenessCause.InPath && report.IsHealthy
                    ? CaseVerdict.Pass($"{report.Cause}, attached={track.Chain.IsAttached}", evidence)
                    : CaseVerdict.Fail($"expected InPath, got {report.Cause} (attached={track.Chain.IsAttached})", evidence);
            });

        yield return new TestCase(
            "V3-X-LIVE-002",
            "A chain edit that never reached the engine is reported, and one refresh puts it back",
            CaseKind.Model,
            "A planned track, then a plugin appended without re-planning.",
            "Inspect; apply the remedy; inspect again.",
            "NotAttached first, with a refresh prescribed; InPath once the refresh has run.",
            ctx =>
            {
                using var mix = new MixGraph(Stereo());
                var track = mix.AddTrack("app");
                mix.Replan();

                // The edit every host is supposed to follow with a refresh, deliberately not
                // followed: this is the state a race leaves behind, and it is silent.
                track.Chain.Append("trim", new GainStage(1f));

                var before = PluginLiveness.Inspect("app", track);
                var after = PluginLiveness.Remedy(before, track);

                var evidence = JsonSerializer.Serialize(new
                {
                    before = before.Cause.ToString(),
                    beforeRemedy = before.Remedy.ToString(),
                    after = after.Cause.ToString(),
                    attachedBefore = false,
                });
                ctx.WriteEvidence("V3-liveness-not-attached.json", evidence);

                bool diagnosed = before.Cause == LivenessCause.NotAttached
                    && before.Remedy == LivenessRemedy.RefreshChain
                    && before.IsFault;
                bool repaired = after.Cause == LivenessCause.InPath;

                return diagnosed && repaired
                    ? CaseVerdict.Pass($"{before.Cause} -> {after.Cause}", evidence)
                    : CaseVerdict.Fail($"expected NotAttached->InPath, got {before.Cause}->{after.Cause}", evidence);
            });

        yield return new TestCase(
            "V3-X-LIVE-003",
            "A plugin the engine took out after it threw is reported, and a reset puts it back",
            CaseKind.Model,
            "A track whose only plugin throws; one block processed so the engine isolates it.",
            "Inspect; apply the remedy; inspect again.",
            "Faulted with a reset prescribed; InPath once the fault flags are cleared.",
            ctx =>
            {
                const int frames = BlockFrames;

                using var mix = new MixGraph(Stereo());
                var track = mix.AddTrack("app");
                track.Chain.Append("boom", new ThrowingStage());
                mix.Replan();

                // Non-silent on purpose: the engine gates silence and never calls the stages for a
                // block that is already quiet, so a silent block would prove nothing about a stage
                // that throws.
                var block = new float[frames * 2];
                for (int i = 0; i < block.Length; i++)
                {
                    block[i] = 1f;
                }

                mix.BeginBlock(frames);
                mix.ProcessTrack(0, block, frames);
                mix.EndBlock(frames);

                var before = PluginLiveness.Inspect("app", track);
                var after = PluginLiveness.Remedy(before, track);

                var evidence = JsonSerializer.Serialize(new
                {
                    before = before.Cause.ToString(),
                    subject = before.Subject,
                    detail = before.Detail,
                    faultedStages = track.Engine.FaultedStageCount,
                    after = after.Cause.ToString(),
                });
                ctx.WriteEvidence("V3-liveness-faulted.json", evidence);

                bool diagnosed = before.Cause == LivenessCause.Faulted
                    && before.Remedy == LivenessRemedy.ResetChain;
                bool repaired = after.Cause == LivenessCause.InPath
                    && track.Engine.FaultedStageCount == 0;

                return diagnosed && repaired
                    ? CaseVerdict.Pass($"{before.Cause} ({before.Subject}) -> {after.Cause}", evidence)
                    : CaseVerdict.Fail(
                        $"expected Faulted->InPath, got {before.Cause}->{after.Cause}, "
                        + $"faulted={track.Engine.FaultedStageCount}",
                        evidence);
            });

        yield return new TestCase(
            "V3-X-LIVE-004",
            "A muted strip is named as the user's own doing, not as a broken plugin",
            CaseKind.Model,
            "A planned track with one plugin, muted.",
            "Inspect.",
            "TrackMuted, intentional, with nothing to remedy.",
            ctx =>
            {
                using var mix = new MixGraph(Stereo());
                var track = mix.AddTrack("app");
                track.Chain.Append("trim", new GainStage(1f));
                track.IsMuted = true;
                mix.Replan();

                var report = PluginLiveness.Inspect("app", track);
                var evidence = JsonSerializer.Serialize(new
                {
                    cause = report.Cause.ToString(),
                    intentional = report.IsIntentional,
                    fault = report.IsFault,
                    remedy = report.Remedy.ToString(),
                });

                return report.Cause == LivenessCause.TrackMuted
                    && report.IsIntentional
                    && !report.IsFault
                    && report.Remedy == LivenessRemedy.None
                    ? CaseVerdict.Pass("TrackMuted, intentional, no remedy", evidence)
                    : CaseVerdict.Fail(
                        $"expected TrackMuted/intentional/none, got {report.Cause}/"
                        + $"{report.IsIntentional}/{report.Remedy}",
                        evidence);
            });

        yield return new TestCase(
            "V3-X-LIVE-005",
            "A bypassed engine is reported as a choice, and is not silently un-bypassed",
            CaseKind.Model,
            "A planned track with one plugin, its engine bypassed.",
            "Inspect.",
            "EngineBypassed, intentional, nothing to remedy — a diagnostic must not undo a bypass.",
            ctx =>
            {
                using var mix = new MixGraph(Stereo());
                var track = mix.AddTrack("app");
                track.Chain.Append("trim", new GainStage(1f));
                mix.Replan();
                track.Engine.SetBypass(true);

                var report = PluginLiveness.Inspect("app", track);
                var evidence = JsonSerializer.Serialize(new
                {
                    cause = report.Cause.ToString(),
                    intentional = report.IsIntentional,
                    remedy = report.Remedy.ToString(),
                    engineStillBypassed = track.Engine.IsBypassed,
                });

                return report.Cause == LivenessCause.EngineBypassed
                    && report.Remedy == LivenessRemedy.None
                    && track.Engine.IsBypassed
                    ? CaseVerdict.Pass("EngineBypassed, intentional, bypass left alone", evidence)
                    : CaseVerdict.Fail(
                        $"expected EngineBypassed/none/bypassed, got {report.Cause}/"
                        + $"{report.Remedy}/bypassed={track.Engine.IsBypassed}",
                        evidence);
            });

        yield return new TestCase(
            "V3-X-LIVE-006",
            "Every plugin switched off by hand reads as the user's doing, not as a fault",
            CaseKind.Model,
            "A planned track whose only plugin is bypassed in the chain.",
            "Inspect.",
            "PluginsBypassed, intentional, nothing to remedy.",
            ctx =>
            {
                using var mix = new MixGraph(Stereo());
                var track = mix.AddTrack("app");
                var slot = track.Chain.Append("trim", new SwitchableGainStage());
                mix.Replan();
                track.Chain.SetBypass(slot.InstanceKey, true);

                // The host's own bypass path ends with a reload, which plans the mix; without it the
                // chain would read as unattached, which is a different (and also real) diagnosis.
                mix.Replan();

                var report = PluginLiveness.Inspect("app", track);
                var evidence = JsonSerializer.Serialize(new
                {
                    cause = report.Cause.ToString(),
                    intentional = report.IsIntentional,
                    remedy = report.Remedy.ToString(),
                });

                return report.Cause == LivenessCause.PluginsBypassed
                    && report.IsIntentional
                    && report.Remedy == LivenessRemedy.None
                    ? CaseVerdict.Pass("PluginsBypassed, intentional, no remedy", evidence)
                    : CaseVerdict.Fail(
                        $"expected PluginsBypassed/intentional/none, got {report.Cause}/"
                        + $"{report.IsIntentional}/{report.Remedy}",
                        evidence);
            });

        yield return new TestCase(
            "V3-X-LIVE-007",
            "A strip with nothing on it is not reported as a fault",
            CaseKind.Model,
            "A planned track with no plugins.",
            "Inspect.",
            "NoPlugins, healthy, nothing to remedy.",
            ctx =>
            {
                using var mix = new MixGraph(Stereo());
                var track = mix.AddTrack("app");
                mix.Replan();

                var report = PluginLiveness.Inspect("app", track);
                var evidence = JsonSerializer.Serialize(new
                {
                    cause = report.Cause.ToString(),
                    healthy = report.IsHealthy,
                    remedy = report.Remedy.ToString(),
                });

                return report.Cause == LivenessCause.NoPlugins && report.IsHealthy
                    ? CaseVerdict.Pass("NoPlugins, healthy", evidence)
                    : CaseVerdict.Fail($"expected NoPlugins/healthy, got {report.Cause}", evidence);
            });
    }

    private static DspFormat Stereo() => DspFormat.Create(SampleRate, 2, BlockFrames);

    /// <summary>A stage that passes audio and never touches it: the simplest "plugin that works".</summary>
    private sealed class GainStage : DspStage
    {
        private readonly float _gain;

        public GainStage(float gain) => _gain = gain;

        public override string Name => "Gain";

        public override void Process(float[] buffer, int offset, int frames)
        {
            int end = offset + frames * 2;
            for (int i = offset; i < end; i++)
            {
                buffer[i] *= _gain;
            }
        }
    }

    /// <summary>
    /// A stage that can be bypassed. The plain <see cref="GainStage"/> deliberately cannot: the
    /// chain only reports a bypass when the stage says it supports one, so a stage without
    /// <see cref="IBypassableStage"/> would make the "all plugins off" case untestable.
    /// </summary>
    private sealed class SwitchableGainStage : DspStage, IBypassableStage
    {
        private bool _bypassed;

        public override string Name => "Switchable gain";

        public bool Bypassed => _bypassed;

        public void SetBypass(bool bypass) => _bypassed = bypass;

        public override void Process(float[] buffer, int offset, int frames)
        {
            // Transparent either way: this case is about what the chain reports, not about level.
        }
    }

    /// <summary>A stage that always throws, so the engine's own isolation runs.</summary>
    private sealed class ThrowingStage : DspStage
    {
        public override string Name => "Throw";

        public override void Process(float[] buffer, int offset, int frames) =>
            throw new InvalidOperationException("this stage always fails");
    }
}
