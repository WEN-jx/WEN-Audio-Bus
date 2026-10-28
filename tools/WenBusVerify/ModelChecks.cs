using WenAudioBus.Core.Apps;
using WenAudioBus.Core.Audio;

namespace WenBusVerify;

/// <summary>
/// Exercises the product's identity and value rules in-process with synthetic
/// inputs. These are deterministic and touch no audio device — they are the
/// "mock" tier: the real product types, synthetic data.
/// </summary>
internal static class ModelChecks
{
    public static IEnumerable<TestCase> All()
    {
        yield return new TestCase(
            "S1-MOD-001",
            "App identity: system sounds keeps its reserved key",
            CaseKind.Model,
            "None.",
            "BuildKey on a snapshot with IsSystemSounds = true.",
            "\"sys:sounds\", regardless of any other field.",
            _ => Check(BuildKeyOf(IsSystemSounds: true, exe: @"C:\x\y.exe"), "sys:sounds"));

        yield return new TestCase(
            "S1-MOD-002",
            "App identity: executable path wins and is normalised",
            CaseKind.Model,
            "None.",
            "BuildKey on a snapshot with an executable path.",
            "\"exe:\" + lower-cased, backslash-normalised full path.",
            _ => Check(BuildKeyOf(exe: @"C:\Apps\Foo.EXE"), @"exe:c:\apps\foo.exe"));

        yield return new TestCase(
            "S1-MOD-003",
            "App identity: process name is the first fallback",
            CaseKind.Model,
            "None.",
            "BuildKey with no path but a process name.",
            "\"proc:\" + lower-cased process name.",
            _ => Check(BuildKeyOf(processName: "FooBar"), "proc:foobar"));

        yield return new TestCase(
            "S1-MOD-004",
            "App identity: session id then instance id are the last fallbacks",
            CaseKind.Model,
            "None.",
            "BuildKey with no path, no process name; then with neither session id nor instance id.",
            "\"sid:<id>\" then \"inst:<id>\".",
            _ =>
            {
                var sid = BuildKeyOf(sessionId: "S-123", instanceId: "I-999");
                if (sid != "sid:S-123")
                {
                    return CaseVerdict.Fail($"session-id fallback gave {sid}");
                }

                var inst = BuildKeyOf(sessionId: string.Empty, instanceId: "I-999");
                return inst == "inst:I-999"
                    ? CaseVerdict.Pass($"sid fallback ok, inst fallback ok ({inst})")
                    : CaseVerdict.Fail($"instance-id fallback gave {inst}");
            });

        yield return new TestCase(
            "S1-MOD-005",
            "Session volume clamp: non-finite and out-of-range inputs",
            CaseKind.Model,
            "None.",
            "Call SessionVolumeControl.Sanitize with NaN, +Inf, -Inf, -0.5, 0, 0.5, 1, 1.5.",
            "Non-finite -> 0; below 0 -> 0; above 1 -> 1; otherwise unchanged.",
            _ =>
            {
                var cases = new (float In, float Want)[]
                {
                    (float.NaN, 0f),
                    (float.PositiveInfinity, 0f),
                    (float.NegativeInfinity, 0f),
                    (-0.5f, 0f),
                    (0f, 0f),
                    (0.5f, 0.5f),
                    (1f, 1f),
                    (1.5f, 1f),
                };

                foreach (var (input, want) in cases)
                {
                    var got = SessionVolumeControl.Sanitize(input);
                    if (!Nearly(got, want))
                    {
                        return CaseVerdict.Fail($"Sanitize({input}) = {got}, expected {want}");
                    }
                }

                return CaseVerdict.Pass("8 boundary inputs clamped as specified");
            });

        yield return new TestCase(
            "S1-MOD-006",
            "A successful volume read marks the session volume-capable",
            CaseKind.Model,
            "None.",
            "Apply AudioSessionSnapshot.WithVolume and inspect the result.",
            "VolumeAvailable becomes true and identity fields are preserved.",
            _ =>
            {
                var original = Snapshot();
                var updated = original.WithVolume(0.42f, true);

                if (!updated.VolumeAvailable)
                {
                    return CaseVerdict.Fail("VolumeAvailable stayed false");
                }

                if (!Nearly(updated.Volume, 0.42f) || !updated.Mute)
                {
                    return CaseVerdict.Fail($"volume={updated.Volume}, mute={updated.Mute}");
                }

                var identityKept = updated.InstanceId == original.InstanceId
                                   && updated.SessionId == original.SessionId
                                   && updated.ProcessId == original.ProcessId;

                return identityKept
                    ? CaseVerdict.Pass("VolumeAvailable=true, identity preserved")
                    : CaseVerdict.Fail("identity fields changed");
            });

        yield return new TestCase(
            "S1-MOD-007",
            "Process facts resolve safely for the system-sounds pseudo process",
            CaseKind.Model,
            "None.",
            "Call ProcessFacts.Resolve(0).",
            "Returns (null, null, null) without throwing.",
            _ =>
            {
                var (exe, name, desc) = ProcessFacts.Resolve(0);
                return exe is null && name is null && desc is null
                    ? CaseVerdict.Pass("all three facts null")
                    : CaseVerdict.Fail($"exe={exe}, name={name}, desc={desc}");
            });

        yield return new TestCase(
            "S1-MOD-008",
            "WEN's own event context GUID is the fixed, agreed value",
            CaseKind.Model,
            "None.",
            "Compare SessionVolumeControl.WenEventContext with the documented GUID.",
            "6F1B9A24-5C3E-4B77-9E1D-2A8C4D6E0F31.",
            _ =>
            {
                var want = new Guid("6F1B9A24-5C3E-4B77-9E1D-2A8C4D6E0F31");
                return SessionVolumeControl.WenEventContext == want
                    ? CaseVerdict.Pass(want.ToString())
                    : CaseVerdict.Fail($"got {SessionVolumeControl.WenEventContext}");
            });

        yield return new TestCase(
            "S1-MOD-009",
            "App snapshot exposes the documented derived flags",
            CaseKind.Model,
            "None.",
            "Build snapshots for Available, MultipleSessions and NoLiveSession and read the derived flags.",
            "V3-1: Available and MultipleSessions are both writable (the track writes the whole set); "
            + "IsMultiSession marks the several-sessions case; NoLiveSession is still not writable.",
            _ =>
            {
                var available = AppSnapshot(VolumeControlAvailability.Available);
                var multi = AppSnapshot(VolumeControlAvailability.MultipleSessions);
                var none = AppSnapshot(VolumeControlAvailability.NoLiveSession);

                if (!available.VolumeAvailable || available.IsMultiSession)
                {
                    return CaseVerdict.Fail($"Available: VolumeAvailable={available.VolumeAvailable}, IsMultiSession={available.IsMultiSession}");
                }

                // Multi-session used to mean "not controllable". It now means "several
                // sessions behind one track", which is controllable — one row each, and
                // the track writes all of them.
                if (!multi.VolumeAvailable || !multi.IsMultiSession || multi.ControllableSessionCount != 2)
                {
                    return CaseVerdict.Fail($"MultipleSessions: VolumeAvailable={multi.VolumeAvailable}, "
                        + $"IsMultiSession={multi.IsMultiSession}, controllable={multi.ControllableSessionCount}");
                }

                if (none.VolumeAvailable || none.IsMultiSession)
                {
                    return CaseVerdict.Fail($"NoLiveSession: VolumeAvailable={none.VolumeAvailable}, IsMultiSession={none.IsMultiSession}");
                }

                return CaseVerdict.Pass("writable for Available and MultipleSessions, not for NoLiveSession");
            });
    }

    private static CaseVerdict Check(string actual, string expected)
        => string.Equals(actual, expected, StringComparison.Ordinal)
            ? CaseVerdict.Pass(actual)
            : CaseVerdict.Fail($"got \"{actual}\", expected \"{expected}\"");

    private static bool Nearly(float a, float b) => Math.Abs(a - b) < 0.0005f;

    private static AudioSessionSnapshot Snapshot(
        bool IsSystemSounds = false,
        string? exe = null,
        string? processName = null,
        string sessionId = "S-1",
        string instanceId = "I-1")
        => new()
        {
            InstanceId = instanceId,
            SessionId = sessionId,
            ProcessId = 4242,
            State = AudioSessionStateKind.Active,
            DeviceId = "{0.0.0.00000000}.{test}",
            IsSystemSounds = IsSystemSounds,
            ExecutablePath = exe,
            ProcessName = processName,
        };

    private static string BuildKeyOf(
        bool IsSystemSounds = false,
        string? exe = null,
        string? processName = null,
        string sessionId = "S-1",
        string instanceId = "I-1")
        => AudioAppRegistry.BuildKey(Snapshot(IsSystemSounds, exe, processName, sessionId, instanceId));

    /// <summary>
    /// A snapshot with the given availability. Multi-session carries two rows, because
    /// that is what several sessions means now: rows the user can set, not a refusal.
    /// </summary>
    private static AudioAppSnapshot AppSnapshot(VolumeControlAvailability availability)
        => new(
            "exe:c:\\apps\\foo.exe",
            "Foo",
            @"C:\Apps\Foo.exe",
            "Foo",
            AppState.Playing,
            availability == VolumeControlAvailability.MultipleSessions ? 2 : 1,
            4242,
            DateTime.Now,
            DateTime.Now,
            availability,
            "I-1",
            1f,
            false,
            true,
            availability == VolumeControlAvailability.MultipleSessions
                ? [Row("I-1"), Row("I-2")]
                : [Row("I-1")]);

    private static AudioSessionRow Row(string instanceId, bool volumeAvailable = true)
        => new(instanceId, 4242, AudioSessionStateKind.Active, 1f, false, volumeAvailable, null, null);
}
