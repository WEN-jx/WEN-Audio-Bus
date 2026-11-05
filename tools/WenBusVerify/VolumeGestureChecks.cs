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
                    "HandoffMilliseconds",
                    "HandoffSteps",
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

                        // Both scales equal: the application's copy and the frames are at the
                        // same number, which is the case the fade spends most of its life in.
                        float gain = AudioEngine.HandoffGainFor(fader, start, scale, scale);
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
            "Frames that lag the session are paired with the scale they carry, not with the divisor",
            CaseKind.Model,
            "A slider left at 0.5, the session walked down to the pin, but the frames reaching the audio thread still rendered four steps earlier — what the mixer's own working does.",
            "Run the fade twice at every step: once giving the gain the frames' measured scale alone, once giving it both that scale and the session's current level.",
            "The two-scale gain holds the sum to the ask within 1%; the one-scale shape falls short by exactly the lag, which is the dip heard as the track ducking and climbing back at the end of every wheel step.",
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

                float worstTwo = 0f;
                float worstOne = 0f;

                for (int i = lag; i < written.Count; i++)
                {
                    // The frames in hand were rendered four writes ago; the session is current.
                    float frames = written[i - lag];
                    float session = written[i];
                    float ask = start;

                    float two = AudioEngine.HandoffGainFor(1f, start, session, frames);
                    worstTwo = MathF.Max(worstTwo, MathF.Abs((frames * two) + session - ask));

                    // The shape this case exists to keep out: the ask divided by the frames' scale
                    // alone, which leaves the sum short by whatever the session has moved since.
                    float one = MathF.Max(0f, (ask / frames) - 1f);
                    worstOne = MathF.Max(worstOne, MathF.Abs((frames * one) + session - ask));
                }

                bool ok = worstTwo < start * 0.01f && worstOne > start * 0.15f;
                return ok
                    ? CaseVerdict.Pass($"two scales worst {worstTwo:0.000000}; one scale misses by {worstOne:0.000000} of {start}")
                    : CaseVerdict.Fail($"two scales worst {worstTwo:0.000000}; one scale misses by {worstOne:0.000000} of {start}");
            });

        yield return new TestCase(
            "V3-AU-PIN-008",
            "A measurement that reads low is capped, so it is a dip and never a burst",
            CaseKind.Model,
            "Frames whose real peak is 0.5 but whose envelope reads a tenth of that; ask 0.5; also NaN and a silent reference.",
            "Ask for the fade gain, then apply the peak cap the audio path applies to every gain.",
            "Uncapped the gain would put five times the ask on the wire; capped, the block leaves at the ceiling exactly, and every broken input still comes back finite.",
            _ =>
            {
                const float blockPeak = 0.5f;
                const float ask = 0.5f;

                float gain = AudioEngine.HandoffGainFor(1f, ask, 0f, blockPeak * 0.1f);
                float uncapped = blockPeak * gain;
                float capped = MathF.Min(gain, AudioEngine.MaxBlockPeak / blockPeak);
                float leaves = blockPeak * capped;

                float broken = AudioEngine.HandoffGainFor(1f, ask, float.NaN, float.NaN);
                float silent = AudioEngine.HandoffGainFor(1f, ask, ask, 0f);

                bool ok = float.IsFinite(gain) && float.IsFinite(broken) && float.IsFinite(silent)
                    && gain <= AudioEngine.MakeupGain
                    && uncapped > AudioEngine.MaxBlockPeak
                    && leaves <= AudioEngine.MaxBlockPeak + 1e-5f;
                return ok
                    ? CaseVerdict.Pass($"gain {gain:0.00} would leave at {uncapped:0.00}, the cap holds it at {leaves:0.00}")
                    : CaseVerdict.Fail($"gain {gain:0.00} would leave at {uncapped:0.00}, the cap holds it at {leaves:0.00}");
            });

        yield return new TestCase(
            "V3-AU-PIN-009",
            "The fade is milliseconds, not a quarter of a second: two copies overlapping that long is an echo",
            CaseKind.Static,
            "The settle pass that walks a session back onto the pin, and the engine's backstop for a fade that never closes.",
            "Read the walk's budget and its timing, and the engine's window limit.",
            "The walk is thirty milliseconds over twenty-four writes, paced by a stopwatch rather than by Thread.Sleep — the default timer resolution would stretch thirty sleeps into half a second. The engine's backstop is a hundred and twenty milliseconds, not a second and a half.",
            ctx =>
            {
                var mixer = V3PluginChecks.Source(ctx, "ViewModels", "MixerViewModel.cs");
                var engine = V3PluginChecks.Source(ctx, "Core", "Audio", "AudioEngine.cs");

                string walk = ExtractMethod(mixer, "private void RampSessionToPin") ?? string.Empty;

                bool budgeted = mixer?.Contains("HandoffMilliseconds = 30", StringComparison.Ordinal) == true
                    && mixer?.Contains("HandoffSteps = 24", StringComparison.Ordinal) == true;

                bool pacedByClock = walk.Contains("Stopwatch.GetTimestamp()", StringComparison.Ordinal)
                    && walk.Contains("Thread.SpinWait", StringComparison.Ordinal)
                    && !walk.Contains("Thread.Sleep(", StringComparison.Ordinal);

                bool backstop = engine?.Contains("HandoffWindowMilliseconds = 120", StringComparison.Ordinal) == true;

                // The step size the old walk used is gone: one decibel per three milliseconds is
                // ninety decibels of fade, which is two hundred and seventy milliseconds of two
                // copies beating against each other.
                bool noLadder = mixer?.Contains("HandoffStepFactor", StringComparison.Ordinal) != true;

                return budgeted && pacedByClock && backstop && noLadder
                    ? CaseVerdict.Pass("thirty milliseconds, twenty-four writes, paced by the clock; backstop 120 ms")
                    : CaseVerdict.Fail("budget=" + budgeted + ", clock=" + pacedByClock
                        + ", backstop=" + backstop + ", ladder gone=" + noLadder);
            });

        yield return new TestCase(
            "V3-AU-PIN-010",
            "One block, two scales: the session has moved but the frames have not, and the sum still lands on the ask",
            CaseKind.Model,
            "The application's own copy already walked to 0.25 while the frames in hand were still rendered at 0.5; fader and own level at unity.",
            "Compute the fade gain for that block both ways.",
            "The two-scale gain puts 0.75 of processed copy beside 0.25 of the application's, summing to 1.0. The one-scale shape puts 0.5 beside it and sums to 0.75 — a quarter of the track missing for as long as the lag lasts.",
            _ =>
            {
                const float session = 0.25f;
                const float frames = 0.5f;
                const float ask = 1f;

                float gain = AudioEngine.HandoffGainFor(1f, 1f, session, frames);
                float sum = (frames * gain) + session;

                float one = MathF.Max(0f, (ask / frames) - 1f);
                float sumOne = (frames * one) + session;

                bool ok = MathF.Abs(sum - ask) < ask * 0.01f && sumOne < ask * 0.85f;
                return ok
                    ? CaseVerdict.Pass($"gain {gain:0.00} → sum {sum:0.000}; the one-scale shape sums to {sumOne:0.000}")
                    : CaseVerdict.Fail($"gain {gain:0.00} → sum {sum:0.000}; the one-scale shape sums to {sumOne:0.000}");
            });

        yield return new TestCase(
            "V3-AU-PIN-011",
            "The pin's echo does not silence the copy a fade is already carrying",
            CaseKind.Static,
            "The engine's resume, called when the echo of the final pin write arrives.",
            "Read ResumeAfterRepin.",
            "A track with a fade in flight is left alone: extending the stand-down there would silence the processed copy for the drain while the application's own copy is already at the pin — the one stretch of a settle with nothing playing in it.",
            ctx =>
            {
                var engine = V3PluginChecks.Source(ctx, "Core", "Audio", "AudioEngine.cs");
                string body = ExtractMethod(engine, "ResumeAfterRepin") ?? string.Empty;

                bool guarded = body.Contains("track.HandoffFrom > 0f", StringComparison.Ordinal);
                bool drains = body.Contains("SuppressUntilTicks", StringComparison.Ordinal);

                return guarded && drains
                    ? CaseVerdict.Pass("a fade in flight is left to finish; the drain still applies to the other path")
                    : CaseVerdict.Fail("guarded=" + guarded + ", drain kept=" + drains);
            });

        yield return new TestCase(
            "V3-AU-PIN-012",
            "Inside the fade the measured scale is the block's own peak, or it reads two blocks behind",
            CaseKind.Model,
            "A thirty-millisecond fade in three blocks, the music steady, the session walking from 0.5 to the pin; the scale measured once from the block peak and once from a follower with a fourteen-millisecond release.",
            "Compare each measurement with the scale the frames actually carried at that block.",
            "The block peak recovers the scale exactly at every block. The follower is within a few percent on the first and then far above it, because a twenty-decibel drop per block cannot be followed by any release at all — and a scale read high asks for a gain far too low, which is the track falling away and catching itself.",
            _ =>
            {
                const float from = 0.5f;
                const float music = 0.4f;
                const int blocks = 3;
                const float blockMilliseconds = 10.7f;
                const float release = 14f;

                float startPeak = from * music;
                float worstPeak = 0f;
                float worstFollower = 0f;
                float follower = startPeak;

                for (int i = 1; i <= blocks; i++)
                {
                    float scale = from * MathF.Pow(AudioEngine.SessionCeiling / from, (float)i / blocks);
                    float blockPeak = scale * music;

                    float measured = AudioEngine.HandoffScaleFor(from, startPeak, blockPeak) ?? 0f;
                    worstPeak = MathF.Max(worstPeak, MathF.Abs(measured - scale) / scale);

                    follower = MathF.Max(blockPeak, follower * MathF.Exp(-blockMilliseconds / release));
                    float lagged = AudioEngine.HandoffScaleFor(from, startPeak, follower) ?? 0f;
                    worstFollower = MathF.Max(worstFollower, MathF.Abs(lagged - scale) / scale);
                }

                bool ok = worstPeak < 0.01f && worstFollower > 0.2f;
                return ok
                    ? CaseVerdict.Pass($"block peak within {worstPeak:0.0000}; the follower is off by {worstFollower:0.0000}")
                    : CaseVerdict.Fail($"block peak within {worstPeak:0.0000}; the follower is off by {worstFollower:0.0000}");
            });

        yield return new TestCase(
            "V3-AU-PIN-013",
            "The engine sees the level the walk wrote, and the closed fade is not drained a second time",
            CaseKind.Static,
            "The walk that steps a session onto the pin, the engine's fade, and the resume that follows the final write.",
            "Read RampSessionToPin, Makeup and ResumeAfterRepin.",
            "Every step hands the engine the level it just wrote — the mixer's own report arrives milliseconds late, which inside a thirty-millisecond fade is a dozen decibels of stale divisor. Inside the fade the envelope is the block's own peak, and a track whose fade has just closed is not drained again: the twenty milliseconds of silence that drain would buy is the catch heard right after the wheel stops.",
            ctx =>
            {
                var mixer = V3PluginChecks.Source(ctx, "ViewModels", "MixerViewModel.cs");
                var engine = V3PluginChecks.Source(ctx, "Core", "Audio", "AudioEngine.cs");

                string walk = ExtractMethod(mixer, "private void RampSessionToPin") ?? string.Empty;
                string makeup = ExtractMethod(engine, "private float Makeup") ?? string.Empty;
                string resume = ExtractMethod(engine, "public void ResumeAfterRepin") ?? string.Empty;

                bool engineTold = walk.Contains("engine.SetSessionVolume(key, from)", StringComparison.Ordinal);
                bool envelopeIsPeak = makeup.Contains("track.Envelope = Peak();", StringComparison.Ordinal);
                bool noSecondDrain = resume.Contains("FadeSettledMilliseconds", StringComparison.Ordinal);

                return engineTold && envelopeIsPeak && noSecondDrain
                    ? CaseVerdict.Pass("the engine is told each step, the fade measures the block, the closed fade is left alone")
                    : CaseVerdict.Fail("engine told=" + engineTold + ", envelope is block peak=" + envelopeIsPeak
                        + ", no second drain=" + noSecondDrain);
            });

        yield return new TestCase(
            "V3-AU-PIN-014",
            "The wheel is a volume gesture on the panel's master fader, and nothing else",
            CaseKind.Static,
            "The slider control, and the compact panel's master row.",
            "Read ClickSlider and CompactWindow.",
            "The wheel steps the value only where the slider opts in — off everywhere else, because the channel strips sit inside a scrolling list and a wheel that both scrolls and adjusts would change a track's volume on the way past. Where it is on, the step goes through the same begin/end pair a drag does, so the model treats a wheel like a hand on the fader.",
            ctx =>
            {
                var slider = V3PluginChecks.Source(ctx, "Controls", "ClickSlider.cs") ?? string.Empty;
                var compact = V3PluginChecks.Source(ctx, "Views", "CompactWindow.xaml") ?? string.Empty;

                string wheel = ExtractMethod(slider, "protected override void OnMouseWheel") ?? string.Empty;

                bool optIn = slider.Contains("PropertyMetadata(false)", StringComparison.Ordinal);
                bool gesture = wheel.Contains("BeginUserDrag()", StringComparison.Ordinal)
                    && wheel.Contains("EndDrag()", StringComparison.Ordinal)
                    && wheel.Contains("WheelAdjustsValue", StringComparison.Ordinal);
                bool onTheMaster = compact.Contains("WheelAdjustsValue=\"True\"", StringComparison.Ordinal);

                return optIn && gesture && onTheMaster
                    ? CaseVerdict.Pass("opt-in by default; the master row opts in; the step is a drag")
                    : CaseVerdict.Fail("opt-in=" + optIn + ", gesture=" + gesture + ", master=" + onTheMaster);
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
