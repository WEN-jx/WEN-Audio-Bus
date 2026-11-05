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
            "A volume gesture is carried by the application's own copy, and the pin is written once the slider is still",
            CaseKind.Static,
            "The handler that runs on the session-callback thread, the moment a carried application moves its own volume.",
            "Read MixerViewModel's OnSessionVolumeObserved, the settle pass it arms, and the engine's resume.",
            "The external change adopts the level and stands the processed copy down for the whole drag; the pin is not written on that thread — a settle pass writes it once the slider has been still, and the resume behind the pin's echo waits out the capture's drain. The event distinguishes WEN's own echo from the application's gesture.",
            ctx =>
            {
                var discovery = V3PluginChecks.Source(ctx, "Core", "Audio", "AudioSessionDiscovery.cs");
                var mixer = V3PluginChecks.Source(ctx, "ViewModels", "MixerViewModel.cs");
                var engine = V3PluginChecks.Source(ctx, "Core", "Audio", "AudioEngine.cs");

                // The gesture handler must not write the pin where it used to: that write, once
                // per step of a drag, is the crackle this whole case is about.
                string handlerBody = ExtractMethod(mixer, "OnSessionVolumeObserved");

                string[] gesturePath =
                [
                    "engine.SetExternalLevel(key, volume)",
                    "engine.SuppressForRepin(key, HandoffGuardMilliseconds * 2)",
                    "_gesturePins[instanceId] = new GesturePin(Environment.TickCount64, volume)",
                ];

                string[] settlePath =
                [
                    "SettleGesturePins",
                    "SettleMilliseconds",
                    "RampSessionToPin",
                    "engine.ResumeForHandoff(key, from)",
                    "HandoffStepFactor",
                    "_discovery.TrySetSessionVolume(instanceId, AudioEngine.SessionCeiling)",
                ];

                string[] resumePath =
                [
                    "drainMilliseconds",
                    "track.SuppressUntilTicks > Environment.TickCount64",
                ];

                string[] enginePath =
                [
                    "GainNow",
                    "SlewUpCoefficient",
                    "SlewDownCoefficient",
                    "HandoffGainFor",
                    "HandoffScaleFor",
                ];

                var missing = gesturePath.Concat(settlePath).Concat(resumePath).Concat(enginePath)
                    .Where(needle =>
                        discovery?.Contains(needle) != true
                        && mixer?.Contains(needle) != true
                        && engine?.Contains(needle) != true)
                    .ToList();

                bool pinNotWrittenInHandler =
                    handlerBody is null
                    || !handlerBody.Contains("_discovery.TrySetSessionVolume(instanceId", StringComparison.Ordinal);

                bool originRaised = (discovery?.Contains("eventContext != SessionVolumeControl.WenEventContext") ?? false)
                    && (discovery?.Contains("SessionVolumeObserved?.Invoke") ?? false);

                return missing.Count == 0 && pinNotWrittenInHandler && originRaised
                    ? CaseVerdict.Pass("the drag is carried end to end; the pin is written once, after the slider is still")
                    : CaseVerdict.Fail("missing: " + string.Join(", ",
                        missing.Concat(pinNotWrittenInHandler ? [] : ["the handler still writes the pin mid-drag"])
                            .Concat(originRaised ? [] : ["the event does not tell WEN's echo from a gesture"])));
            });

        yield return new TestCase(
            "V3-AU-PIN-006",
            "The handoff adds nothing: the sum is the louder of the two copies, never both at once",
            CaseKind.Model,
            "A slider left at 0.5, the session walked from 0.5 down to the pin in the product's steps, with the fader at 1.0 and at 0.5.",
            "For each step, add the application's own copy (the frames' scale) to the processed copy (that scale times the handoff gain).",
            "The sum is the ask for every step at unity, and the ask or the application's own copy — whichever is louder — below it, because a gain cannot subtract. The shape this replaced left the fader's attenuation in the sum as a swell, and snapped it away at the end of the fade.",
            _ =>
            {
                const float start = 0.5f;
                float worst = 0f;
                float worstOld = 0f;
                int steps = 0;

                foreach (float fader in (float[])[1f, 0.5f])
                {
                    float ask = fader * start;
                    float scale = start;

                    while (scale > AudioEngine.SessionCeiling)
                    {
                        // What the two copies can sum to: the ask, unless the application's own
                        // copy is already louder than the ask, in which case only it is heard.
                        float best = MathF.Max(ask, scale);

                        float gain = AudioEngine.HandoffGainFor(fader, start, scale);
                        worst = MathF.Max(worst, MathF.Abs((scale + (gain * scale)) - best));

                        // The shape this case exists to keep out: a fraction of the restore, which
                        // leaves the application's copy in the sum whenever ask != start.
                        float old = (ask / scale) * (1f - (scale / start));
                        worstOld = MathF.Max(worstOld, MathF.Abs((scale + (old * scale)) - best));

                        steps++;
                        scale = MathF.Max(scale * 0.89f, AudioEngine.SessionCeiling);
                    }
                }

                bool ok = steps > 20 && worst < start * 0.01f && worstOld > start * 0.15f;
                return ok
                    ? CaseVerdict.Pass($"{steps} steps, worst deviation {worst:0.000000}; the old shape missed by {worstOld:0.000000}")
                    : CaseVerdict.Fail($"{steps} steps, worst deviation {worst:0.000000}; the old shape missed by {worstOld:0.000000}");
            });

        yield return new TestCase(
            "V3-AU-PIN-007",
            "A capture that arrives late is measured, not assumed: the divisor leading the frames cannot burst",
            CaseKind.Model,
            "The session walked down in the product's steps, but the frames reaching the audio thread lag the divisor by three steps — what an application with its own buffer does.",
            "Run the handoff twice: once dividing by the control plane's divisor, once by the scale measured from the frames' own envelope.",
            "Dividing by the divisor overshoots the ask by more than 3 dB, which is the burst; the measured scale holds the sum to the ask within 1%.",
            _ =>
            {
                const float start = 0.5f;
                const int lag = 4;

                // The session as the control plane knows it, newest last.
                var written = new List<float> { start };
                float walk = start;

                while (walk > AudioEngine.SessionCeiling)
                {
                    walk = MathF.Max(walk * 0.89f, AudioEngine.SessionCeiling);
                    written.Add(walk);
                }

                float worstMeasured = 0f;
                float worstDivisor = 0f;

                for (int i = lag; i < written.Count; i++)
                {
                    // The frames in hand were rendered three writes ago; the divisor is current.
                    float scale = written[i - lag];
                    float divisor = written[i];
                    float ask = start;

                    float measured = AudioEngine.HandoffGainFor(1f, start, scale);
                    worstMeasured = MathF.Max(worstMeasured,
                        MathF.Abs((scale + (measured * scale)) - ask));

                    float assumed = AudioEngine.HandoffGainFor(1f, start, divisor);
                    worstDivisor = MathF.Max(worstDivisor,
                        MathF.Abs((scale + (assumed * scale)) - ask));
                }

                // 3 dB of the ask, as a ratio: anything above this is heard as a burst.
                float loudest = worstDivisor / start;
                bool ok = worstMeasured < start * 0.01f && loudest > 0.4f;
                return ok
                    ? CaseVerdict.Pass($"measured worst {worstMeasured:0.000000}, divisor worst {worstDivisor:0.000000} of {start}")
                    : CaseVerdict.Fail($"measured worst {worstMeasured:0.000000}, divisor worst {worstDivisor:0.000000} of {start}");
            });

        yield return new TestCase(
            "V3-AU-PIN-008",
            "A bad envelope can make a handoff quiet, never loud",
            CaseKind.Model,
            "An envelope that reads a transient as a level: peak at ten times the reference, and at half of it; also silent, NaN and negative references.",
            "Ask for the handoff gain from each measurement.",
            "Every gain is finite and within the makeup ceiling, and the processed amplitude it produces never exceeds the ask — the failure mode of a measurement is a dip, not a burst.",
            _ =>
            {
                float ask = 0.5f;
                float loudScale = AudioEngine.HandoffScaleFor(ask, 0.1f, 1.0f) ?? 1f;
                float loud = AudioEngine.HandoffGainFor(1f, ask, loudScale);
                float quiet = AudioEngine.HandoffGainFor(1f, ask, AudioEngine.HandoffScaleFor(ask, 0.1f, 0.05f) ?? 1f);
                float silent = AudioEngine.HandoffGainFor(1f, ask, AudioEngine.HandoffScaleFor(ask, 0f, 0f) ?? 0f);
                float broken = AudioEngine.HandoffGainFor(1f, ask, float.NaN);

                // What the processed copy actually emits at that scale — the self-limiting part.
                float loudAmp = loudScale * loud;
                bool ok = float.IsFinite(loud) && float.IsFinite(quiet) && float.IsFinite(silent)
                    && loudAmp <= ask * 1.01f
                    && loud <= AudioEngine.MakeupGain
                    && quiet <= AudioEngine.MakeupGain
                    && broken <= AudioEngine.MakeupGain;
                return ok
                    ? CaseVerdict.Pass($"transient → gain {loud:0.00} (amp {loudAmp:0.000} of ask {ask}), quiet → {quiet:0.00}")
                    : CaseVerdict.Fail($"transient → gain {loud:0.00} (amp {loudAmp:0.000} of ask {ask}), quiet → {quiet:0.00}");
            });
    }

    /// <summary>
    /// The body of one method of a source file, braces included, or null when the name is not there.
    /// </summary>
    /// <remarks>
    /// A loose brace-count scan rather than a parse: the verifier reads files that will not compile
    /// in its own project, and the only question asked here is whether one call appears between
    /// one method's braces.
    /// </remarks>
    private static string? ExtractMethod(string? source, string name)
    {
        if (source is null)
        {
            return null;
        }

        int at = source.IndexOf(name + "(", StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        int open = source.IndexOf('{', at);
        if (open < 0)
        {
            return null;
        }

        int depth = 0;
        for (int i = open; i < source.Length; i++)
        {
            if (source[i] == '{')
            {
                depth++;
            }
            else if (source[i] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return source[open..i];
                }
            }
        }

        return null;
    }

    private static bool NearlyEqual(float a, float b) => Math.Abs(a - b) <= Math.Max(a, b) * 1e-4f;
}
