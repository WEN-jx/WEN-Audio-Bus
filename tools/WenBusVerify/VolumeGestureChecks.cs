using WenAudioBus.Core.Audio;

namespace WenBusVerify;

/// <summary>
/// The volume a carried application's own slider produces, checked with synthetic numbers and no
/// device.
/// </summary>
/// <remarks>
/// <para>
/// These cases exist because of one user-visible failure: dragging the volume inside a carried
/// application — PotPlayer's slider, the Windows volume mixer — produced crackle instead of a
/// level change. The mechanism: the capture is taken after the session's own volume, so the
/// gesture rescales the capture mid-stream, and a block divided by a divisor that does not match
/// the scale it carries is a hole or a burst. A drag is a stream of those.
/// </para>
/// <para>
/// The shape of the fix, and what each case pins down:
/// the gesture is <b>adopted</b> as the application's level (<c>001</c>, <c>002</c>), the pin
/// stays exact underneath it (<c>001</c>, <c>003</c>), a divisor that does not match can never
/// divide by zero or explode past the ceiling (<c>004</c>), and the handler that sees the gesture
/// re-pins immediately rather than waiting for the next reconcile pass (<c>005</c>).
/// </para>
/// </remarks>
internal static class VolumeGestureChecks
{
    public static IEnumerable<TestCase> All()
    {
        yield return new TestCase(
            "V3-AU-PIN-001",
            "The pin does not make the application quiet: unity in, unity out",
            CaseKind.Model,
            "Fader 1.0, the application's own level 1.0, the session sitting on the pin (1e-4).",
            "Compute the restore gain with the product's own formula.",
            "The gain is exactly the makeup ceiling (1e4), so the application reaches the output at the level it had.",
            _ =>
            {
                float gain = AudioEngine.RestoreGainFor(1f, 1f, AudioEngine.SessionCeiling);
                return NearlyEqual(gain, AudioEngine.MakeupGain)
                    ? CaseVerdict.Pass($"gain {gain} == makeup {AudioEngine.MakeupGain}")
                    : CaseVerdict.Fail($"gain {gain} != makeup {AudioEngine.MakeupGain}");
            });

        yield return new TestCase(
            "V3-AU-PIN-002",
            "The application's own slider is adopted, not cancelled",
            CaseKind.Model,
            "Fader 1.0; the application's own slider at 0.5, then at 0, with the session on the pin.",
            "Compute the restore gain for both.",
            "0.5 halves the output; 0 silences it. Neither turns the gesture into a burst.",
            _ =>
            {
                float half = AudioEngine.RestoreGainFor(1f, 0.5f, AudioEngine.SessionCeiling);
                float zero = AudioEngine.RestoreGainFor(1f, 0f, AudioEngine.SessionCeiling);

                bool ok = NearlyEqual(half, 0.5f * AudioEngine.MakeupGain) && zero == 0f;
                return ok
                    ? CaseVerdict.Pass($"slider 0.5 → gain {half}, slider 0 → gain {zero}")
                    : CaseVerdict.Fail($"slider 0.5 → gain {half}, slider 0 → gain {zero}");
            });

        yield return new TestCase(
            "V3-AU-PIN-003",
            "The block the application's own write won is restored exactly, not bursted",
            CaseKind.Model,
            "Fader 1.0, own level 1.0, the session holding 0.25 — the number the application wrote.",
            "Compute the restore gain.",
            "The gain is 4, so the block arrives at unity: the old constant-1e4 multiplier would have made this block a clipped burst.",
            _ =>
            {
                float gain = AudioEngine.RestoreGainFor(1f, 1f, 0.25f);
                return NearlyEqual(gain, 4f)
                    ? CaseVerdict.Pass($"gain {gain} == 4")
                    : CaseVerdict.Fail($"gain {gain} != 4");
            });

        yield return new TestCase(
            "V3-AU-PIN-004",
            "A nonsensical divisor can neither divide by zero nor leave the ceiling",
            CaseKind.Model,
            "Session volume 0 (a sanitized zero), and a NaN from a broken control surface.",
            "Compute the restore gain for both.",
            "Both come back at the makeup ceiling — clamped, finite, never an exception.",
            _ =>
            {
                float zeroDivisor = AudioEngine.RestoreGainFor(1f, 1f, 0f);
                float nanDivisor = AudioEngine.RestoreGainFor(1f, 1f, float.NaN);

                bool ok = NearlyEqual(zeroDivisor, AudioEngine.MakeupGain)
                    && NearlyEqual(nanDivisor, AudioEngine.MakeupGain);
                return ok
                    ? CaseVerdict.Pass($"zero → {zeroDivisor}, NaN → {nanDivisor}, ceiling {AudioEngine.MakeupGain}")
                    : CaseVerdict.Fail($"zero → {zeroDivisor}, NaN → {nanDivisor}, ceiling {AudioEngine.MakeupGain}");
            });

        yield return new TestCase(
            "V3-AU-PIN-005",
            "A volume gesture re-pins the session now, adopts the level, and stands the copy down",
            CaseKind.Static,
            "The handler that runs on the session-callback thread, the moment a carried application moves its own volume.",
            "Read MixerViewModel's OnSessionVolumeObserved and the event that feeds it.",
            "The external change adopts the level, stands the processed copy down for the write, and writes the pin on this thread; the event distinguishes WEN's own echo from the application's gesture.",
            ctx =>
            {
                var discovery = V3PluginChecks.Source(ctx, "Core", "Audio", "AudioSessionDiscovery.cs");
                var mixer = V3PluginChecks.Source(ctx, "ViewModels", "MixerViewModel.cs");

                string[] needles =
                [
                    "engine.SetExternalLevel(key, volume)",
                    "engine.SuppressForRepin(key)",
                    "_discovery.TrySetSessionVolume(instanceId, AudioEngine.SessionCeiling)",
                    "engine.ResumeAfterRepin(key)",
                ];

                var missing = needles.Where(needle =>
                        discovery?.Contains(needle) != true && mixer?.Contains(needle) != true)
                    .ToList();

                bool originRaised = (discovery?.Contains("eventContext != SessionVolumeControl.WenEventContext") ?? false)
                    && (discovery?.Contains("SessionVolumeObserved?.Invoke") ?? false);

                return missing.Count == 0 && originRaised
                    ? CaseVerdict.Pass("the gesture is adopted, stood down, and re-pinned on the callback thread")
                    : CaseVerdict.Fail("missing: " + string.Join(", ",
                        missing.Concat(originRaised ? [] : ["the event does not tell WEN's echo from a gesture"])));
            });
    }

    private static bool NearlyEqual(float a, float b) => Math.Abs(a - b) <= Math.Max(a, b) * 1e-4f;
}
