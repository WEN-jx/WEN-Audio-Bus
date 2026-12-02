using WenAudioBus.Core.Audio;
using WenAudioBus.Core.Settings;
using WenAudioBus.ViewModels;

namespace WenBusVerify;

/// <summary>
/// What happens to the Windows volume of an application WEN carried, once WEN stops carrying it.
/// </summary>
/// <remarks>
/// <para>
/// This is the one failure of the pin that is worse than a click: a carried application's session
/// sits at −80 dB, which the Windows mixer draws as a slider at the bottom, and if nothing raises
/// it again the application stays silent long after WEN has let go — or has been closed. A user
/// reads that as "the audio tool turned my player down", and they are right.
/// </para>
/// <para>
/// The pin is only honest while something carries the application, so every case here is about the
/// three ways out of that state: the release (which must raise every session it can, not only the
/// ones it wrote down), a session that appeared while the pin was held (which must be written down
/// before it is lowered), and a pin the audio path never picked up (which must be taken back).
/// </para>
/// </remarks>
internal static class PinRecoveryChecks
{
    public static IEnumerable<TestCase> All()
    {
        yield return new TestCase(
            "V3-PIN-001",
            "The pin is one exact number, and a level the user chose is never one of them",
            CaseKind.Model,
            "The pin (1e-4), the band around it, zero, a quiet level, unity, and a broken reading.",
            "Ask the product's own test for a pin.",
            "Only the pin and its neighbourhood count. Zero is the user silencing the application — the bottom of a slider is 0, not 0.0001 — so it must not be adopted as WEN's mark.",
            _ =>
            {
                bool pin = MixerViewModel.MatchesPin(AudioEngine.SessionCeiling);
                bool band = MixerViewModel.MatchesPin(AudioEngine.SessionCeiling * 3f);
                bool zero = MixerViewModel.MatchesPin(0f);
                bool quiet = MixerViewModel.MatchesPin(0.05f);
                bool unity = MixerViewModel.MatchesPin(1f);

                bool ok = pin && band && !zero && !quiet && !unity;
                return ok
                    ? CaseVerdict.Pass($"pin={pin}, band={band}, zero={zero}, 5%={quiet}, unity={unity}")
                    : CaseVerdict.Fail($"pin={pin}, band={band}, zero={zero}, 5%={quiet}, unity={unity}");
            });

        yield return new TestCase(
            "V3-PIN-002",
            "A session that appears while the pin is held is written down before it is lowered",
            CaseKind.Model,
            "Three new sessions: one at 5%, one already sitting on the pin with a record that knows 40%, one already on the pin with an empty record.",
            "Ask for the level to remember for each.",
            "5% is remembered as 5%; the pinned one takes the loudest level the record still holds; with nothing to go on it falls back to unity, because a release that lands at −80 dB is worse than one that lands too loud.",
            _ =>
            {
                var record = new List<PinnedSession>
                {
                    new() { InstanceId = "old", Volume = 0.4f },
                };

                float real = MixerViewModel.PrePinLevelFor(Session(0.05f), record);
                float pinned = MixerViewModel.PrePinLevelFor(Session(AudioEngine.SessionCeiling), record);
                float unknown = MixerViewModel.PrePinLevelFor(Session(AudioEngine.SessionCeiling), []);

                bool ok = Math.Abs(real - 0.05f) < 1e-6f
                    && Math.Abs(pinned - 0.4f) < 1e-6f
                    && Math.Abs(unknown - 1f) < 1e-6f;
                return ok
                    ? CaseVerdict.Pass($"5% → {real:0.000}, pinned → {pinned:0.000}, unknown → {unknown:0.000}")
                    : CaseVerdict.Fail($"5% → {real:0.000}, pinned → {pinned:0.000}, unknown → {unknown:0.000}");
            });

        yield return new TestCase(
            "V3-PIN-003",
            "A release raises sessions the record never named",
            CaseKind.Static,
            "The release path in MixerViewModel.",
            "Read Unpin and the sweep it calls.",
            "Unpin still writes the record back, and then sweeps the application's live sessions for anything still sitting on the pin. Windows recycles session ids whenever an application goes quiet, so a record alone is not a complete list of what WEN lowered.",
            ctx =>
            {
                var mixer = V3PluginChecks.Source(ctx, "ViewModels", "MixerViewModel.cs");
                string unpin = ExtractMethod(mixer, "private void Unpin") ?? string.Empty;
                string sweep = ExtractMethod(mixer, "private float? SweepPinnedSessions") ?? string.Empty;

                bool calls = unpin.Contains("SweepPinnedSessions(", StringComparison.Ordinal);
                bool recorded = unpin.Contains("TrySetSessionVolume(pinned.InstanceId, target)", StringComparison.Ordinal);
                bool byProcess = sweep.Contains("session.ProcessId != row.ProcessId", StringComparison.Ordinal);
                bool onlyPins = sweep.Contains("MatchesPin(session.Volume)", StringComparison.Ordinal);
                bool raises = sweep.Contains("TrySetSessionVolume(session.InstanceId, target)", StringComparison.Ordinal);

                return calls && recorded && byProcess && onlyPins && raises
                    ? CaseVerdict.Pass("the record is written, then the process is swept for anything left on the pin")
                    : CaseVerdict.Fail("sweep called=" + calls + ", record written=" + recorded
                        + ", by process=" + byProcess + ", pin-only=" + onlyPins + ", raises=" + raises);
            });

        yield return new TestCase(
            "V3-PIN-004",
            "A pin the audio path never picked up is taken back, and the reason is said",
            CaseKind.Static,
            "The pin audit in MixerViewModel: the timer, the grace period and the release.",
            "Read the audit and the place that arms it.",
            "Every second, while anything is pinned, a pin whose track the engine is not carrying is released after three seconds, the application is refused for the rest of the run, and the note names the path's own status — which is what a machine without a usable output device needs.",
            ctx =>
            {
                var mixer = V3PluginChecks.Source(ctx, "ViewModels", "MixerViewModel.cs");
                var engine = V3PluginChecks.Source(ctx, "Core", "Audio", "AudioEngine.cs");
                string audit = ExtractMethod(mixer, "private void AuditPins") ?? string.Empty;
                string pin = ExtractMethod(mixer, "private bool Pin") ?? string.Empty;

                bool armed = pin.Contains("ArmPinWatch()", StringComparison.Ordinal);
                bool carrying = audit.Contains("IsCarrying(key)", StringComparison.Ordinal);
                bool grace = audit.Contains("PinGraceMilliseconds", StringComparison.Ordinal);
                bool releases = audit.Contains("Unpin(key)", StringComparison.Ordinal);
                bool refuses = audit.Contains("_refused[key]", StringComparison.Ordinal);
                bool explains = audit.Contains("_audio.Status", StringComparison.Ordinal);

                bool budget = MixerViewModel.PinGraceMilliseconds >= 1000
                    && MixerViewModel.PinGraceMilliseconds <= 5000;

                bool engineCanAnswer = engine?.Contains("public bool IsCarrying(string key)", StringComparison.Ordinal) == true;

                return armed && carrying && grace && releases && refuses && explains && budget && engineCanAnswer
                    ? CaseVerdict.Pass($"audited at the pin, released after {MixerViewModel.PinGraceMilliseconds} ms, reason taken from the path")
                    : CaseVerdict.Fail("armed=" + armed + ", asks the engine=" + carrying + ", grace=" + grace
                        + ", releases=" + releases + ", refuses=" + refuses + ", explains=" + explains
                        + ", budget=" + budget + ", engine answers=" + engineCanAnswer);
            });

        yield return new TestCase(
            "V3-PIN-005",
            "A run that died holding the pin is repaired at the next start, even when the sessions are new",
            CaseKind.Static,
            "The startup repair in MixerViewModel.",
            "Read RestorePinnedSessions.",
            "The record is restored by id first, and then every live session still sitting on the pin is raised to unity — the ids in the record cannot match a session Windows recreated, and that is exactly the case where an application would otherwise start silent for the rest of the day. The sweep does not depend on the record having named anything: a run killed between lowering a session and writing the record leaves a pin no record mentions.",
            ctx =>
            {
                var mixer = V3PluginChecks.Source(ctx, "ViewModels", "MixerViewModel.cs");
                string restore = ExtractMethod(mixer, "private void RestorePinnedSessions") ?? string.Empty;

                bool byRecord = restore.Contains("TrySetSessionVolume(pinned.InstanceId, target)", StringComparison.Ordinal);
                bool sweep = restore.Contains("MatchesPin(session.Volume)", StringComparison.Ordinal);
                bool unity = restore.Contains("TrySetSessionVolume(session.InstanceId, 1f)", StringComparison.Ordinal);
                bool reported = restore.Contains("rescued", StringComparison.Ordinal);

                // The old shape returned early when the record was empty, so a pin left by a run that
                // died before writing the record was never even looked for.
                bool ungated = !restore.Contains("if (record.Count == 0)", StringComparison.Ordinal);

                return byRecord && sweep && unity && reported && ungated
                    ? CaseVerdict.Pass("the record is restored, then any leftover on the pin is raised and counted — whether or not the record named one")
                    : CaseVerdict.Fail("record=" + byRecord + ", sweep=" + sweep + ", unity=" + unity
                        + ", reported=" + reported + ", not gated by the record=" + ungated);
            });

        yield return new TestCase(
            "V3-PIN-006",
            "The numbers an older build left in saved faders are recognised as compensation, and 200% is not",
            CaseKind.Model,
            "1.0442, 1.0849, 1.0940, 1.1681 (reciprocals of real session levels), 2.0 (the fader's ceiling), 1.0 and null (unity), 0.92 (below unity).",
            "Ask the repair's own predicate about each.",
            "Every ratio found in the field is inside the band; the ceiling the user can actually drag to is outside it, so a deliberate boost is never rewritten. Unity and below are not compensation — they are not even a reason to carry.",
            _ =>
            {
                float[] field = [1.0442424f, 1.0849351f, 1.0940026f, 1.168052f];
                bool inside = field.All(value => MixerViewModel.IsCompensationGain(value));

                bool ceiling = MixerViewModel.IsCompensationGain(2f);
                bool unity = MixerViewModel.IsCompensationGain(1f);
                bool below = MixerViewModel.IsCompensationGain(0.92f);
                bool missing = MixerViewModel.IsCompensationGain(null);

                bool ok = inside && !ceiling && !unity && !below && !missing;
                return ok
                    ? CaseVerdict.Pass($"1.044/1.085/1.094/1.168 → compensation, 2.0/1.0/0.92/null → kept")
                    : CaseVerdict.Fail($"field={inside}, ceiling(2.0)={ceiling}, unity={unity}, below={below}, null={missing}");
            });

        yield return new TestCase(
            "V3-PIN-007",
            "The repair runs once, touches only empty chains, and writes unity the way the file spells it",
            CaseKind.Static,
            "The repair in MixerViewModel and the flag it reads.",
            "Read RepairCompensationGains and WenSettings.",
            "Guarded by a persisted flag so a boost set afterwards is never revisited; a chain with a plugin, a solo, or a balance the strip would draw as a pan is somebody's chain and keeps its number; and the fader is written as null, which is how the file says unity, so nothing is left of the number it removed.",
            ctx =>
            {
                var mixer = V3PluginChecks.Source(ctx, "ViewModels", "MixerViewModel.cs");
                var settings = V3PluginChecks.Source(ctx, "Core", "Settings", "WenSettings.cs");
                string repair = ExtractMethod(mixer, "private void RepairCompensationGains") ?? string.Empty;

                bool guarded = repair.Contains("CompensationGainsRepaired", StringComparison.Ordinal);
                bool skipsPlugins = repair.Contains("chain.Plugins is { Count: > 0 }", StringComparison.Ordinal);
                bool skipsSolo = repair.Contains("chain.Solo == true", StringComparison.Ordinal);
                bool skipsPan = repair.Contains("AudioAppViewModel.BalanceClaimBand", StringComparison.Ordinal);
                bool writesUnity = repair.Contains("chain.Gain = null", StringComparison.Ordinal);
                bool declared = settings?.Contains("public bool CompensationGainsRepaired", StringComparison.Ordinal) == true;

                return guarded && skipsPlugins && skipsSolo && skipsPan && writesUnity && declared
                    ? CaseVerdict.Pass("guarded by a persisted flag, skips chains with any content, writes unity")
                    : CaseVerdict.Fail("guarded=" + guarded + ", plugins=" + skipsPlugins + ", solo=" + skipsSolo
                        + ", pan=" + skipsPan + ", unity=" + writesUnity + ", declared=" + declared);
            });

        yield return new TestCase(
            "V3-PIN-008",
            "Nothing claims an application for a number the strip draws as untouched",
            CaseKind.Static,
            "WantsWen and BalanceText in AudioAppViewModel.",
            "Read the predicate, its bands, and the balance's own reading.",
            "The fader's reading rounds to whole percent and the balance reads C until it is off centre by its band, so both claiming tests use the same bands. A stricter test is how a −0.2% pan left by a click, or a 100.3% fader, took an application over forever — and taking it over means holding its Windows volume at −80 dB, which is the one thing the user sees and cannot explain.",
            ctx =>
            {
                var row = V3PluginChecks.Source(ctx, "ViewModels", "AudioAppViewModel.cs") ?? string.Empty;

                bool usesGain = row.Contains("_gain > GainClaimBand", StringComparison.Ordinal);
                bool usesBalance = row.Contains("Math.Abs(_balance) >= BalanceClaimBand", StringComparison.Ordinal);
                bool gainBand = row.Contains("GainClaimBand = 1.005f", StringComparison.Ordinal);
                bool balanceBand = row.Contains("BalanceClaimBand = 0.005f", StringComparison.Ordinal);
                bool textAgrees = row.Contains("Math.Abs(_balance) < BalanceClaimBand", StringComparison.Ordinal);

                return usesGain && usesBalance && gainBand && balanceBand && textAgrees
                    ? CaseVerdict.Pass("claim: fader > 100.5%, balance off centre ≥ 0.5% — the same numbers the strip draws")
                    : CaseVerdict.Fail("gain=" + usesGain + ", balance=" + usesBalance + ", bands="
                        + gainBand + "/" + balanceBand + ", text agrees=" + textAgrees);
            });
    }

    private static AudioSessionSnapshot Session(float volume) => new()
    {
        InstanceId = "s",
        SessionId = "s",
        ProcessId = 1,
        State = AudioSessionStateKind.Active,
        DeviceId = "d",
        Volume = volume,
        VolumeAvailable = true,
    };

    /// <summary>The body of one method of a source file, braces included, or null.</summary>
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
}
