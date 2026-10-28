using System.Diagnostics;
using WenAudioBus.Core.Apps;
using WenAudioBus.Core.Audio;

namespace WenBusVerify;

/// <summary>
/// Stage 2 — Core Audio core capability. Model cases drive the real registry
/// with synthetic session sets; runtime cases drive the real stack and a helper
/// process owned by the verifier.
/// </summary>
internal static class Stage2Checks
{
    private const string ExeA = @"C:\apps\alpha\player.exe";
    private const string ExeB = @"C:\apps\beta\player.exe";

    public static IEnumerable<TestCase> All()
    {
        // ---------------- Model: grouping, lifecycle, identity ----------------

        yield return new TestCase(
            "S2-MOD-001",
            "Two sessions of one application are never aggregated",
            CaseKind.Model,
            "None.",
            "Sync the registry with two sessions that share an executable path.",
            "One identity, SessionCount 2, and the two sessions kept apart as two rows "
            + "rather than averaged into one value (V3-1: multi-session is controllable, as a set).",
            ctx => Registry(ctx, registry =>
            {
                registry.Sync([Session("I-1", 100, ExeA), Session("I-2", 100, ExeA)]);
                var app = registry.Snapshot().Single();
                if (app.SessionCount != 2)
                {
                    return CaseVerdict.Fail($"SessionCount = {app.SessionCount}");
                }

                if (app.VolumeAvailability != VolumeControlAvailability.MultipleSessions)
                {
                    return CaseVerdict.Fail($"availability = {app.VolumeAvailability}, expected MultipleSessions");
                }

                // Not aggregated means exactly this: one row per session, each keeping
                // its own instance id. Collapsing them into one volume is what M3 did by
                // refusing control, and what V3-1 must not do either.
                var ids = app.SessionRows.Select(row => row.InstanceId).OrderBy(id => id, StringComparer.Ordinal).ToList();
                if (ids.Count != 2 || ids[0] != "I-1" || ids[1] != "I-2")
                {
                    return CaseVerdict.Fail($"rows = [{string.Join(", ", ids)}], expected I-1 and I-2");
                }

                if (!app.VolumeAvailable || app.ControllableSessionCount != 2)
                {
                    return CaseVerdict.Fail($"available = {app.VolumeAvailable}, controllable = {app.ControllableSessionCount}");
                }

                return CaseVerdict.Pass($"1 identity, SessionCount=2, rows [{string.Join(", ", ids)}], both writable");
            }));

        yield return new TestCase(
            "S2-MOD-002",
            "Same process name but different executables stay separate identities",
            CaseKind.Model,
            "None.",
            "Sync the registry with two sessions whose processes share a name but not a path.",
            "Two distinct identities.",
            ctx => Registry(ctx, registry =>
            {
                registry.Sync([Session("I-1", 100, ExeA, processName: "player"), Session("I-2", 200, ExeB, processName: "player")]);
                var apps = registry.Snapshot();
                return apps.Count == 2
                    ? CaseVerdict.Pass($"2 identities: {apps[0].Key} | {apps[1].Key}")
                    : CaseVerdict.Fail($"{apps.Count} identities: {string.Join(" | ", apps.Select(a => a.Key))}");
            }));

        yield return new TestCase(
            "S2-MOD-003",
            "A vanishing session keeps its application identity",
            CaseKind.Model,
            "None.",
            "Sync one session, then sync an empty set.",
            "The identity is retained, becomes NoLiveSession, and is never controllable.",
            ctx => Registry(ctx, registry =>
            {
                registry.Sync([Session("I-1", 0, ExeA)]);
                var before = registry.Snapshot().Single();

                registry.Sync([]);
                var after = registry.Snapshot().SingleOrDefault();

                if (after is null)
                {
                    return CaseVerdict.Fail("the identity was deleted when its session vanished");
                }

                if (after.VolumeAvailability != VolumeControlAvailability.NoLiveSession || after.VolumeAvailable)
                {
                    return CaseVerdict.Fail($"availability = {after.VolumeAvailability}");
                }

                return after.Key == before.Key
                    ? CaseVerdict.Pass($"identity kept ({after.Key}), state={after.State}, {after.VolumeAvailability}")
                    : CaseVerdict.Fail("identity key changed");
            }));

        yield return new TestCase(
            "S2-MOD-004",
            "Mixer eligibility follows session activity only",
            CaseKind.Model,
            "None.",
            "Sync an active session, then sync an empty set.",
            "Eligible while playing; not eligible once no live session remains.",
            ctx => Registry(ctx, registry =>
            {
                registry.Sync([Session("I-1", 0, ExeA, state: AudioSessionStateKind.Active)]);
                var playing = registry.Snapshot().Single().IsMixerEligible;

                registry.Sync([]);
                var gone = registry.Snapshot().Single().IsMixerEligible;

                return playing && !gone
                    ? CaseVerdict.Pass($"playing={playing}, no-live-session={gone}")
                    : CaseVerdict.Fail($"playing={playing}, no-live-session={gone}");
            }));

        yield return new TestCase(
            "S2-MOD-005",
            "An application restart is recognised as the same identity",
            CaseKind.Model,
            "None.",
            "Sync a session, drop it, then sync a new session for the same executable with a new process id and instance id.",
            "The identity key is unchanged and the application count stays at one.",
            ctx => Registry(ctx, registry =>
            {
                registry.Sync([Session("I-1", 100, ExeA)]);
                var key1 = registry.Snapshot().Single().Key;

                registry.Sync([]);
                registry.Sync([Session("I-2", 200, ExeA)]);
                var apps = registry.Snapshot();

                if (apps.Count != 1)
                {
                    return CaseVerdict.Fail($"{apps.Count} identities after restart");
                }

                return apps[0].Key == key1
                    ? CaseVerdict.Pass($"stable key across restart: {key1}")
                    : CaseVerdict.Fail($"key changed: {key1} -> {apps[0].Key}");
            }));

        // ---------------- Runtime: real sessions, real lifecycle ----------------

        yield return new TestCase(
            "S2-RUN-001",
            "A new session is discovered by event after discovery has started",
            CaseKind.Runtime,
            "A playback device is enabled; the verifier can launch its own helper.",
            "Start discovery, then launch a helper process that plays a silent loop; observe the session appear without a re-scan.",
            "The helper's session appears and is volume-capable.",
            ctx => WithHelper(ctx, 20, (discovery, helper) =>
            {
                var appeared = ctx.PumpUntil(
                    () => discovery.Snapshot().Any(s => s.ProcessId == (uint)helper.Id && s.VolumeAvailable),
                    TimeSpan.FromSeconds(10));

                return appeared
                    ? CaseVerdict.Pass($"helper pid {helper.Id} discovered as a volume-capable session")
                    : CaseVerdict.Blocked($"helper pid {helper.Id} was not discovered within 10 s");
            }));

        yield return new TestCase(
            "S2-RUN-002",
            "A session disappears once its application exits",
            CaseKind.Runtime,
            "A playback device is enabled.",
            "Launch a short-lived helper, wait for its session, wait for the helper to exit, then observe the session leave the set.",
            "The session is removed after the owning process exits.",
            ctx =>
            {
                using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
                discovery.Start();

                var helper = HelperProcess.Start(4);
                try
                {
                    var pid = (uint)helper.Id;
                    var appeared = ctx.PumpUntil(
                        () => discovery.Snapshot().Any(s => s.ProcessId == pid),
                        TimeSpan.FromSeconds(10));
                    if (!appeared)
                    {
                        return CaseVerdict.Blocked($"helper pid {pid} session never appeared");
                    }

                    helper.WaitForExit(10000);

                    var gone = ctx.PumpUntil(
                        () => !discovery.Snapshot().Any(s => s.ProcessId == pid),
                        TimeSpan.FromSeconds(20));

                    return gone
                        ? CaseVerdict.Pass($"session of pid {pid} removed after exit")
                        : CaseVerdict.Fail($"session of pid {pid} still present 20 s after exit");
                }
                finally
                {
                    HelperProcess.Stop(helper);
                }
            });

        yield return new TestCase(
            "S2-RUN-003",
            "A change made outside WEN is classified as external",
            CaseKind.Runtime,
            "A playback device is enabled.",
            "Write the helper's session volume through raw COM using a foreign event context, then observe the counters.",
            "ExternalVolumeChanges increments and SelfOriginatedChanges does not.",
            ctx => WithHelper(ctx, 20, (discovery, helper) =>
            {
                var pid = (uint)helper.Id;
                if (!ctx.PumpUntil(() => discovery.Snapshot().Any(s => s.ProcessId == pid && s.VolumeAvailable), TimeSpan.FromSeconds(10)))
                {
                    return CaseVerdict.Blocked($"helper pid {pid} session never appeared");
                }

                var volume = RawSessionVolume.Find(discovery.Enumerator!, pid);
                if (volume is null)
                {
                    return CaseVerdict.Blocked("could not obtain a raw ISimpleAudioVolume for the helper session");
                }

                var selfBefore = discovery.SelfOriginatedVolumeChanges;
                var externalBefore = discovery.ExternalVolumeChanges;

                var foreign = new Guid("A1B2C3D4-0000-4000-8000-0000000000FF");
                volume.SetMasterVolume(0.37f, ref foreign);

                var seen = ctx.PumpUntil(
                    () => discovery.ExternalVolumeChanges > externalBefore,
                    TimeSpan.FromSeconds(5));

                var selfDelta = discovery.SelfOriginatedVolumeChanges - selfBefore;
                var externalDelta = discovery.ExternalVolumeChanges - externalBefore;

                if (!seen)
                {
                    return CaseVerdict.Fail($"external change not observed (self +{selfDelta}, external +{externalDelta})");
                }

                return selfDelta == 0
                    ? CaseVerdict.Pass($"external +{externalDelta}, self +{selfDelta}")
                    : CaseVerdict.Fail($"classified as self: self +{selfDelta}, external +{externalDelta}");
            }));

        yield return new TestCase(
            "S2-RUN-004",
            "Rapid successive volume writes settle on the last value",
            CaseKind.Runtime,
            "A playback device is enabled.",
            "Issue five volume writes back to back without waiting, then observe the settled value.",
            "The session ends at the last written value.",
            ctx => WithHelper(ctx, 20, (discovery, helper) =>
            {
                var pid = (uint)helper.Id;
                if (!ctx.PumpUntil(() => discovery.Snapshot().Any(s => s.ProcessId == pid && s.VolumeAvailable), TimeSpan.FromSeconds(10)))
                {
                    return CaseVerdict.Blocked($"helper pid {pid} session never appeared");
                }

                var session = discovery.Snapshot().First(s => s.ProcessId == pid && s.VolumeAvailable);
                foreach (var value in new[] { 0.2f, 0.4f, 0.6f, 0.8f, 0.5f })
                {
                    if (!discovery.TrySetSessionVolume(session.InstanceId, value))
                    {
                        return CaseVerdict.Fail($"write of {value} was rejected");
                    }
                }

                var settled = ctx.PumpUntil(
                    () => discovery.Snapshot().Any(s => s.InstanceId == session.InstanceId && Math.Abs(s.Volume - 0.5f) < 0.01f),
                    TimeSpan.FromSeconds(5));

                var actual = discovery.Snapshot().FirstOrDefault(s => s.InstanceId == session.InstanceId)?.Volume ?? -1f;
                return settled
                    ? CaseVerdict.Pass($"settled at 0.5 after 5 rapid writes")
                    : CaseVerdict.Fail($"settled at {actual:0.###}, expected 0.5");
            }));

        yield return new TestCase(
            "S2-RUN-005",
            "Repeated discovery create and dispose does not leak handles",
            CaseKind.Runtime,
            "A playback device is enabled.",
            "Run five create/start/dispose cycles, forcing a collection, and compare the process handle count.",
            "Handle count growth stays small (<= 30).",
            ctx =>
            {
                for (var i = 0; i < 5; i++)
                {
                    using var warmup = new AudioSessionDiscovery(ctx.Dispatcher);
                    warmup.Start();
                }

                Collect();
                var before = Process.GetCurrentProcess().HandleCount;

                for (var i = 0; i < 5; i++)
                {
                    using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
                    discovery.Start();
                    ctx.PumpFor(TimeSpan.FromMilliseconds(200));
                }

                Collect();
                var after = Process.GetCurrentProcess().HandleCount;
                var growth = after - before;

                return growth <= 30
                    ? CaseVerdict.Pass($"handles {before} -> {after} (growth {growth})")
                    : CaseVerdict.Fail($"handles {before} -> {after} (growth {growth} > 30)");
            });

        yield return new TestCase(
            "S2-RUN-006",
            "Master volume control binds to the default render endpoint",
            CaseKind.Runtime,
            "A playback device is enabled.",
            "Start the master volume controller against the real endpoint and read its state twice.",
            "Available, a device id is reported, notifications are subscribed, volume stays within [0,1] and is stable.",
            ctx =>
            {
                using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
                discovery.Start();

                var master = new MasterVolumeController(ctx.Dispatcher, discovery.Enumerator);
                try
                {
                    master.Start();

                    if (!master.IsAvailable)
                    {
                        return CaseVerdict.Blocked($"master volume unavailable: {master.LastError}");
                    }

                    if (string.IsNullOrWhiteSpace(master.DeviceId))
                    {
                        return CaseVerdict.Fail("no device id reported");
                    }

                    var first = master.Volume;
                    var firstMute = master.Mute;
                    master.Refresh();
                    var second = master.Volume;

                    if (first < 0f || first > 1f)
                    {
                        return CaseVerdict.Fail($"volume out of range: {first}");
                    }

                    if (Math.Abs(first - second) > 0.0005f)
                    {
                        return CaseVerdict.Fail($"unstable read: {first} -> {second}");
                    }

                    return master.NotificationsSubscribed
                        ? CaseVerdict.Pass($"device={master.DeviceId}, volume={first:0.###}, mute={firstMute}, notifications subscribed")
                        : CaseVerdict.Fail("control-change notifications were not subscribed");
                }
                finally
                {
                    // Must run before the discovery releases the borrowed enumerator.
                    master.Dispose();
                }
            });
    }

    // ---------------------------------------------------------------------

    private static CaseVerdict Registry(VerifyContext ctx, Func<AudioAppRegistry, CaseVerdict> body)
    {
        using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
        using var registry = new AudioAppRegistry(discovery);
        return body(registry);
    }

    private static CaseVerdict WithHelper(VerifyContext ctx, int seconds, Func<AudioSessionDiscovery, Process, CaseVerdict> body)
    {
        using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
        discovery.Start();

        var helper = HelperProcess.Start(seconds);
        try
        {
            return body(discovery, helper);
        }
        finally
        {
            HelperProcess.Stop(helper);
        }
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    private static AudioSessionSnapshot Session(
        string instanceId,
        uint processId,
        string? exe,
        string? processName = null,
        AudioSessionStateKind state = AudioSessionStateKind.Active,
        float volume = 1f,
        bool mute = false,
        bool volumeAvailable = true)
        => new()
        {
            InstanceId = instanceId,
            SessionId = "session-" + instanceId,
            ProcessId = processId,
            State = state,
            DeviceId = "{0.0.0.00000000}.{verify}",
            ExecutablePath = exe,
            ProcessName = processName,
            Volume = volume,
            Mute = mute,
            VolumeAvailable = volumeAvailable,
        };
}

/// <summary>Owns a verifier-spawned helper process; always cleaned up by the caller.</summary>
internal static class HelperProcess
{
    public static Process Start(int seconds)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("no process path");
        var start = new ProcessStartInfo(exe, $"--audio-helper {seconds}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        return Process.Start(start) ?? throw new InvalidOperationException("could not start the helper");
    }

    /// <summary>Test cleanup only: ends the verifier's own child, never a user process.</summary>
    public static void Stop(Process helper)
    {
        try
        {
            if (!helper.HasExited)
            {
                helper.Kill(entireProcessTree: true);
            }
        }
        catch
        {
        }
        finally
        {
            helper.Dispose();
        }
    }
}

/// <summary>
/// Minimal, independent enumeration used to write a session volume the way a
/// non-WEN program would: raw COM, and a foreign event context.
/// </summary>
internal static class RawSessionVolume
{
    public static ISimpleAudioVolume? Find(IMMDeviceEnumerator enumerator, uint processId)
    {
        enumerator.EnumAudioEndpoints(EDataFlow.eRender, DeviceState.Active, out var devices);
        devices.GetCount(out var deviceCount);

        for (var d = 0; d < deviceCount; d++)
        {
            devices.Item(d, out var device);

            var iid = CoreAudioGuids.IAudioSessionManager2;
            device.Activate(ref iid, ClsCtx.All, IntPtr.Zero, out var raw);
            if (raw is not IAudioSessionManager2 manager)
            {
                continue;
            }

            manager.GetSessionEnumerator(out var sessions);
            sessions.GetCount(out var sessionCount);

            for (var i = 0; i < sessionCount; i++)
            {
                sessions.GetSession(i, out var control);
                control.GetProcessId(out var pid);
                if (pid == processId && control is ISimpleAudioVolume volume)
                {
                    return volume;
                }
            }
        }

        return null;
    }
}
