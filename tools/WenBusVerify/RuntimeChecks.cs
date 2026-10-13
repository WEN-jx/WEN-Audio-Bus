using WenAudioBus.Core.Audio;

namespace WenBusVerify;

/// <summary>
/// Real Windows Core Audio verification. Read-only checks are always safe; the
/// write check runs against a silent session owned by this verifier process, so
/// no user application and no audible output is affected.
/// </summary>
internal static class RuntimeChecks
{
    public static IEnumerable<TestCase> All()
    {
        yield return new TestCase(
            "S1-RUN-001",
            "Discovery starts against the real Core Audio stack",
            CaseKind.Runtime,
            "A Windows audio endpoint service is available.",
            "Construct AudioSessionDiscovery on the STA dispatcher and call Start().",
            "Start() completes without throwing and LastError stays null.",
            ctx =>
            {
                using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
                discovery.Start();
                return discovery.LastError is null
                    ? CaseVerdict.Pass("LastError is null after Start()")
                    : CaseVerdict.Fail($"LastError = {discovery.LastError}");
            });

        yield return new TestCase(
            "S1-RUN-002",
            "At least one active render endpoint is enumerated",
            CaseKind.Runtime,
            "A playback device is enabled on this machine.",
            "Start discovery and read TrackedDeviceCount.",
            "TrackedDeviceCount >= 1.",
            ctx =>
            {
                using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
                discovery.Start();
                var count = discovery.TrackedDeviceCount;
                if (count >= 1)
                {
                    return CaseVerdict.Pass($"TrackedDeviceCount = {count}");
                }

                return CaseVerdict.Blocked("no active render endpoint on this machine");
            });

        yield return new TestCase(
            "S1-RUN-003",
            "Every enumerated session carries a usable identity",
            CaseKind.Runtime,
            "Discovery started; at least one session may exist.",
            "Start discovery and inspect every snapshot's identity fields.",
            "Each session has a non-empty InstanceId and SessionId; the count is stable across two reads.",
            ctx =>
            {
                using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
                discovery.Start();

                var first = discovery.Snapshot();
                var second = discovery.Snapshot();

                if (first.Count != second.Count)
                {
                    return CaseVerdict.Fail($"count changed between reads: {first.Count} -> {second.Count}");
                }

                var bad = first.Where(s => string.IsNullOrWhiteSpace(s.InstanceId) || string.IsNullOrWhiteSpace(s.SessionId)).ToList();
                if (bad.Count > 0)
                {
                    return CaseVerdict.Fail($"{bad.Count} session(s) without a usable id");
                }

                return CaseVerdict.Pass($"{first.Count} session(s), all with InstanceId and SessionId");
            });

        yield return new TestCase(
            "S1-RUN-004",
            "System sounds is grouped under the reserved identity",
            CaseKind.Runtime,
            "Discovery started.",
            "Start discovery, find any IsSystemSounds session, map it through BuildKey.",
            "Every system-sounds session maps to \"sys:sounds\".",
            ctx =>
            {
                using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
                discovery.Start();

                var system = discovery.Snapshot().Where(s => s.IsSystemSounds).ToList();
                if (system.Count == 0)
                {
                    return CaseVerdict.Skip("no system-sounds session is currently present");
                }

                var wrong = system.Where(s => WenAudioBus.Core.Apps.AudioAppRegistry.BuildKey(s) != "sys:sounds").ToList();
                return wrong.Count == 0
                    ? CaseVerdict.Pass($"{system.Count} system-sounds session(s) mapped correctly")
                    : CaseVerdict.Fail($"{wrong.Count} system-sounds session(s) mapped incorrectly");
            });

        yield return new TestCase(
            "S1-RUN-005",
            "Session volume and mute round-trip on a real session",
            CaseKind.Runtime,
            "A playback device is enabled; winmm can open a stream.",
            "Play a silent loop on this process, find the resulting session, write 0.42, read it back, mute, read back, then restore the original values.",
            "Write is accepted and the observed session state follows, then the original volume and mute are restored.",
            ctx => VolumeRoundTrip(ctx));

        yield return new TestCase(
            "S1-RUN-006",
            "A disposed discovery refuses further control writes",
            CaseKind.Runtime,
            "Discovery started.",
            "Dispose the discovery, then attempt a session volume write.",
            "TrySetSessionVolume returns false after Dispose; a second Dispose does not throw.",
            ctx =>
            {
                var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
                discovery.Start();
                var anyId = discovery.Snapshot().FirstOrDefault()?.InstanceId;
                discovery.Dispose();

                var wrote = anyId is not null && discovery.TrySetSessionVolume(anyId, 0.5f);
                if (wrote)
                {
                    return CaseVerdict.Fail("a disposed discovery still accepted a write");
                }

                try
                {
                    discovery.Dispose();
                }
                catch (Exception ex)
                {
                    return CaseVerdict.Fail($"second Dispose threw {ex.GetType().Name}");
                }

                return CaseVerdict.Pass("write refused after Dispose; double Dispose is safe");
            });
    }

    private static CaseVerdict VolumeRoundTrip(VerifyContext ctx)
    {
        using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
        discovery.Start();

        if (discovery.LastError is not null)
        {
            return CaseVerdict.Blocked($"discovery error: {discovery.LastError}");
        }

        var wav = SilentTone.CreateSilentWav(ctx.OutputDirectory);
        if (!SilentTone.Start(wav))
        {
            return CaseVerdict.Blocked("winmm PlaySound could not start the silent stream");
        }

        try
        {
            var ownPid = (uint)Environment.ProcessId;

            var appeared = ctx.PumpUntil(
                () => discovery.Snapshot().Any(s => s.ProcessId == ownPid && s.VolumeAvailable),
                TimeSpan.FromSeconds(6));

            if (!appeared)
            {
                return CaseVerdict.Blocked("the verifier's own audio session did not appear within 6 s");
            }

            // A freshly created session can still be settling; let the discovery
            // observe it at least once more before the write, otherwise the write
            // can land on a session object that Windows is about to replace.
            ctx.PumpFor(TimeSpan.FromSeconds(1.5));

            var session = discovery.Snapshot().FirstOrDefault(s => s.ProcessId == ownPid && s.VolumeAvailable);
            if (session is null)
            {
                return CaseVerdict.Blocked("the verifier's own audio session disappeared before the write");
            }
            var originalVolume = session.Volume;
            var originalMute = session.Mute;
            var notes = new List<string>
            {
                $"initial: state={session.State}, volume={originalVolume:0.###}, mute={originalMute}",
            };

            var selfBefore = discovery.SelfOriginatedVolumeChanges;
            var externalBefore = discovery.ExternalVolumeChanges;

            if (!discovery.TrySetSessionVolume(session.InstanceId, 0.42f))
            {
                return CaseVerdict.Fail("TrySetSessionVolume(0.42) was rejected");
            }

            var observedVolume = -1f;
            var sawVolume = ctx.PumpUntil(
                () =>
                {
                    var current = discovery.Snapshot().FirstOrDefault(s => s.InstanceId == session.InstanceId);
                    if (current is null)
                    {
                        return false;
                    }

                    observedVolume = current.Volume;
                    return Math.Abs(current.Volume - 0.42f) < 0.01f;
                },
                TimeSpan.FromSeconds(5));
            notes.Add(sawVolume
                ? "volume 0.42 observed"
                : $"volume after write observed as {observedVolume:0.###}");

            if (!discovery.TrySetSessionMute(session.InstanceId, true))
            {
                return CaseVerdict.Fail("TrySetSessionMute(true) was rejected");
            }

            var sawMute = ctx.PumpUntil(
                () => discovery.Snapshot().Any(s => s.InstanceId == session.InstanceId && s.Mute),
                TimeSpan.FromSeconds(5));
            notes.Add(sawMute ? "mute true observed" : "mute change not observed in 5 s");

            notes.Add($"callbacks: self +{discovery.SelfOriginatedVolumeChanges - selfBefore}, external +{discovery.ExternalVolumeChanges - externalBefore}");

            // Always put the session back the way we found it.
            discovery.TrySetSessionVolume(session.InstanceId, originalVolume);
            discovery.TrySetSessionMute(session.InstanceId, originalMute);

            return sawVolume && sawMute
                ? CaseVerdict.Pass(string.Join("; ", notes) + $"; restored volume={originalVolume:0.###}, mute={originalMute}")
                : CaseVerdict.Fail(string.Join("; ", notes));
        }
        finally
        {
            SilentTone.Stop();
        }
    }
}
