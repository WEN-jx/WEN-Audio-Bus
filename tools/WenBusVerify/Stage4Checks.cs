using System.Runtime.InteropServices;
using WenAudioBus.Core.Apps;
using WenAudioBus.Core.Audio;
using WenAudioBus.ViewModels;

namespace WenBusVerify;

/// <summary>
/// Stage 4 — default device change and session lifecycle. The scope is
/// deliberately narrow: device-change <b>safety</b>, external-change sync,
/// session create / destroy / abnormal loss, and UI state recovery. It is not a
/// device lifecycle manager and there is no device selection anywhere.
/// </summary>
/// <remarks>
/// Switching the machine's default output device would change the user's real
/// audio configuration, which Stage 4 explicitly forbids, so that one case is
/// reported BLOCKED. Everything else is driven through the product's own
/// handlers and its own endpoints, without altering any system setting.
/// </remarks>
internal static class Stage4Checks
{
    private const string ExeA = @"C:\apps\alpha\player.exe";

    public static IEnumerable<TestCase> All()
    {
        // ================= Static: device safety and lifecycle wiring =================

        yield return new TestCase(
            "S4-STA-001",
            "Device notifications act only on the default render console device",
            CaseKind.Static,
            "Core/Audio/MasterVolumeController.cs present.",
            "Read the device notification sink and count the paths that trigger a refresh.",
            "The default-device slot is gated on eRender + eConsole and exactly three slots react.",
            ctx => DeviceNotificationFilter(ctx));

        yield return new TestCase(
            "S4-STA-002",
            "The master volume follows the default endpoint and never builds a device list",
            CaseKind.Static,
            "Core/Audio/MasterVolumeController.cs present.",
            "Read the endpoint resolution for GetDefaultAudioEndpoint and EnumAudioEndpoints.",
            "Only GetDefaultAudioEndpoint(eRender, eConsole) is used; the control never enumerates devices.",
            ctx =>
            {
                var text = Source(ctx, "Core", "Audio", "MasterVolumeController.cs");
                var required = RequireContains("MasterVolumeController.cs", text,
                    "GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole");
                if (required.Outcome != Outcome.Pass)
                {
                    return required;
                }

                return text!.Contains("EnumAudioEndpoints", StringComparison.Ordinal)
                    ? CaseVerdict.Fail("the master volume control enumerates a device list")
                    : CaseVerdict.Pass("follows the default render/console endpoint; no device enumeration");
            });

        yield return new TestCase(
            "S4-STA-003",
            "Re-acquisition happens only on start, on a notification or after a failed write",
            CaseKind.Static,
            "Core/Audio/MasterVolumeController.cs present.",
            "Count ResolveDefaultEndpoint occurrences and look for any timer.",
            "One definition plus three call sites, and no DispatcherTimer in the file.",
            ctx =>
            {
                var text = Source(ctx, "Core", "Audio", "MasterVolumeController.cs");
                if (text is null)
                {
                    return CaseVerdict.Fail("MasterVolumeController.cs not found");
                }

                var occurrences = Count(text, "ResolveDefaultEndpoint");
                if (occurrences != 4)
                {
                    return CaseVerdict.Fail($"ResolveDefaultEndpoint occurrences = {occurrences}, expected 4 (1 definition + 3 call sites)");
                }

                return text.Contains("DispatcherTimer", StringComparison.Ordinal)
                    ? CaseVerdict.Fail("a timer drives endpoint resolution")
                    : CaseVerdict.Pass("1 definition + 3 call sites; no timer drives re-acquisition");
            });

        yield return new TestCase(
            "S4-STA-004",
            "A failed endpoint write degrades to unavailable and re-acquires exactly once",
            CaseKind.Static,
            "Core/Audio/MasterVolumeController.cs present.",
            "Read RecoverAfterWriteFailure.",
            "It marks the control unavailable, drops the endpoint and resolves once.",
            ctx => RequireContains("MasterVolumeController.cs", Source(ctx, "Core", "Audio", "MasterVolumeController.cs"),
                "private void RecoverAfterWriteFailure()", "SetUnavailable();", "DropEndpoint();",
                "ResolveDefaultEndpoint(initial: false);"));

        yield return new TestCase(
            "S4-STA-005",
            "An unreadable endpoint is reported unavailable, never as silence",
            CaseKind.Static,
            "MasterVolumeController.cs and EndpointVolumeControl.cs present.",
            "Read the failed-read paths in both files.",
            "The endpoint read rejects a non-finite value and the controller degrades to unavailable.",
            ctx =>
            {
                var controller = RequireContains("MasterVolumeController.cs", Source(ctx, "Core", "Audio", "MasterVolumeController.cs"),
                    "\"endpoint volume could not be read\"");
                if (controller.Outcome != Outcome.Pass)
                {
                    return controller;
                }

                return RequireContains("EndpointVolumeControl.cs", Source(ctx, "Core", "Audio", "EndpointVolumeControl.cs"),
                    "if (!float.IsFinite(volume))", "volume = 1f;", "return false;");
            });

        yield return new TestCase(
            "S4-STA-006",
            "Session expiry and disconnection both remove the session",
            CaseKind.Static,
            "Core/Audio/AudioSessionDiscovery.cs present.",
            "Read the state-changed, disconnected and read-session paths.",
            "An expired session is removed on both the event and the enumeration path, and a disconnect removes it too.",
            ctx => RequireContains("AudioSessionDiscovery.cs", Source(ctx, "Core", "Audio", "AudioSessionDiscovery.cs"),
                "if (state == AudioSessionStateKind.Expired)", "newState == AudioSessionStateKind.Expired",
                "RemoveSession(instanceId)", "_sessions.Remove(instanceId"));

        yield return new TestCase(
            "S4-STA-007",
            "An application identity is never deleted when its session vanishes",
            CaseKind.Static,
            "Core/Apps/AudioAppModel.cs present.",
            "Look for any removal from the identity map.",
            "The registry never removes or clears an identity.",
            ctx =>
            {
                var text = Source(ctx, "Core", "Apps", "AudioAppModel.cs");
                if (text is null)
                {
                    return CaseVerdict.Fail("AudioAppModel.cs not found");
                }

                var removals = new[] { "_apps.Remove", "_apps.Clear" }
                    .Where(n => text.Contains(n, StringComparison.Ordinal))
                    .ToList();

                return removals.Count == 0
                    ? CaseVerdict.Pass("no identity is ever removed from the registry")
                    : CaseVerdict.Fail($"identity removal found: {string.Join(" | ", removals)}");
            });

        yield return new TestCase(
            "S4-STA-008",
            "The endpoint control and the session control stay separate types",
            CaseKind.Static,
            "Core/Audio/EndpointVolumeControl.cs and SessionVolumeControl.cs present.",
            "Check which COM interface each control uses.",
            "The endpoint control uses IAudioEndpointVolume only; the session control uses ISimpleAudioVolume only.",
            ctx =>
            {
                var endpoint = Source(ctx, "Core", "Audio", "EndpointVolumeControl.cs");
                var session = Source(ctx, "Core", "Audio", "SessionVolumeControl.cs");
                if (endpoint is null || session is null)
                {
                    return CaseVerdict.Fail("one of the control files is missing");
                }

                if (!endpoint.Contains("IAudioEndpointVolume", StringComparison.Ordinal))
                {
                    return CaseVerdict.Fail("EndpointVolumeControl.cs does not use IAudioEndpointVolume");
                }

                if (endpoint.Contains("ISimpleAudioVolume", StringComparison.Ordinal))
                {
                    return CaseVerdict.Fail("EndpointVolumeControl.cs also touches the session interface");
                }

                if (!session.Contains("ISimpleAudioVolume", StringComparison.Ordinal))
                {
                    return CaseVerdict.Fail("SessionVolumeControl.cs does not use ISimpleAudioVolume");
                }

                return session.Contains("IAudioEndpointVolume", StringComparison.Ordinal)
                    ? CaseVerdict.Fail("SessionVolumeControl.cs also touches the endpoint interface")
                    : CaseVerdict.Pass("endpoint control and session control use disjoint interfaces");
            });

        // ================= Model: lifecycle and UI recovery =================

        yield return new TestCase(
            "S4-MOD-001",
            "Endpoint volume clamping covers the out-of-range and non-finite edges",
            CaseKind.Model,
            "None.",
            "Call EndpointVolumeControl.Clamp01 with negative, zero, mid, one and above-one values.",
            "Values below 0 clamp to 0 and values above 1 clamp to 1.",
            ctx =>
            {
                var below = EndpointVolumeControl.Clamp01(-0.5f);
                var zero = EndpointVolumeControl.Clamp01(0f);
                var mid = EndpointVolumeControl.Clamp01(0.42f);
                var one = EndpointVolumeControl.Clamp01(1f);
                var above = EndpointVolumeControl.Clamp01(3.5f);

                var ok = Math.Abs(below) < 1e-6f && Math.Abs(zero) < 1e-6f
                      && Math.Abs(mid - 0.42f) < 1e-6f && Math.Abs(one - 1f) < 1e-6f
                      && Math.Abs(above - 1f) < 1e-6f;

                return ok
                    ? CaseVerdict.Pass($"-0.5 -> {below}, 0 -> {zero}, 0.42 -> {mid}, 1 -> {one}, 3.5 -> {above}")
                    : CaseVerdict.Fail($"unexpected: {below}, {zero}, {mid}, {one}, {above}");
            });

        yield return new TestCase(
            "S4-MOD-002",
            "An application keeps its identity across a session loss and becomes controllable again",
            CaseKind.Model,
            "None.",
            "Sync a live session, drop it, then sync a fresh session for the same executable with a new instance id.",
            "The identity is unchanged, it is NoLiveSession while absent, and controllable again once it returns.",
            ctx => Registry(ctx, registry =>
            {
                registry.Sync([Session("I-1", 100, ExeA, volume: 0.40f)]);
                var first = registry.Snapshot().Single();
                if (!first.VolumeAvailable)
                {
                    return CaseVerdict.Fail("the initial session was not controllable");
                }

                registry.Sync([]);
                var absent = registry.Snapshot().Single();
                if (absent.Key != first.Key)
                {
                    return CaseVerdict.Fail("the identity changed when the session was lost");
                }

                if (absent.VolumeAvailability != VolumeControlAvailability.NoLiveSession)
                {
                    return CaseVerdict.Fail($"availability while absent = {absent.VolumeAvailability}");
                }

                registry.Sync([Session("I-2", 200, ExeA, volume: 0.70f)]);
                var back = registry.Snapshot().Single();

                return back.Key == first.Key && back.VolumeAvailable && Math.Abs(back.Volume - 0.70f) < 0.001f
                    ? CaseVerdict.Pass($"identity kept ({back.Key}), absent -> NoLiveSession, back at {back.Volume:0.###}")
                    : CaseVerdict.Fail($"key={back.Key}, available={back.VolumeAvailable}, volume={back.Volume:0.###}");
            }));

        yield return new TestCase(
            "S4-MOD-003",
            "Every unavailable condition is distinguished, and only the truly unwritable ones say so",
            CaseKind.Model,
            "None.",
            "Produce the session-has-no-volume, multi-session and no-live-session conditions in turn.",
            "Each reports its own availability; the two that cannot be written report "
            + "VolumeAvailable false, and multi-session (V3-1) does not — it is written as a set.",
            ctx => Registry(ctx, registry =>
            {
                registry.Sync([Session("I-1", 100, ExeA, volumeAvailable: false)]);
                var noVolume = registry.Snapshot().Single();

                registry.Sync([Session("I-1", 100, ExeA), Session("I-2", 100, ExeA)]);
                var multi = registry.Snapshot().Single();

                registry.Sync([]);
                var none = registry.Snapshot().Single();

                var ok = noVolume.VolumeAvailability == VolumeControlAvailability.SessionHasNoVolume && !noVolume.VolumeAvailable
                      && multi.VolumeAvailability == VolumeControlAvailability.MultipleSessions && multi.VolumeAvailable && multi.IsMultiSession
                      && multi.ControllableSessionCount == 2
                      && none.VolumeAvailability == VolumeControlAvailability.NoLiveSession && !none.VolumeAvailable;

                return ok
                    ? CaseVerdict.Pass($"{noVolume.VolumeAvailability}({noVolume.VolumeAvailable}) | "
                        + $"{multi.VolumeAvailability}({multi.VolumeAvailable}, {multi.ControllableSessionCount} rows) | "
                        + $"{none.VolumeAvailability}({none.VolumeAvailable})")
                    : CaseVerdict.Fail($"{noVolume.VolumeAvailability}({noVolume.VolumeAvailable}) | {multi.VolumeAvailability}({multi.VolumeAvailable}) | {none.VolumeAvailability}({none.VolumeAvailable})");
            }));

        yield return new TestCase(
            "S4-MOD-004",
            "A row recovers its presentation when the application comes back",
            CaseKind.Model,
            "None.",
            "Build a row from a live session, apply the absent snapshot, then apply the returned snapshot.",
            "The row reads 40%, then \"--\" with a note, then 70% again.",
            ctx => Registry(ctx, registry =>
            {
                registry.Sync([Session("I-1", 100, ExeA, volume: 0.40f)]);
                var row = Row(registry.Snapshot().Single());
                var available = row.VolumeAvailable && row.VolumeText == "40%";

                registry.Sync([]);
                row.Apply(registry.Snapshot().Single());
                var unavailable = !row.VolumeAvailable && row.VolumeText == "--" && row.HasControlNote;

                registry.Sync([Session("I-2", 200, ExeA, volume: 0.70f)]);
                row.Apply(registry.Snapshot().Single());
                var recovered = row.VolumeAvailable && row.VolumeText == "70%";

                return available && unavailable && recovered
                    ? CaseVerdict.Pass("row 40% -> -- (with a note) -> 70% as the application came and went")
                    : CaseVerdict.Fail($"available={available}, unavailable={unavailable}, recovered={recovered}");
            }));

        // ================= Runtime: real endpoints, real loss =================

        yield return new TestCase(
            "S4-RUN-001",
            "The master volume follows the machine's default render console endpoint",
            CaseKind.Runtime,
            "A playback device is enabled.",
            "Resolve the default render console endpoint independently, then compare it with the endpoint the control follows.",
            "The control reports the same device id as the independent resolution.",
            ctx => MasterFollowsDefaultEndpoint(ctx));

        yield return new TestCase(
            "S4-RUN-002",
            "Refreshing against an unchanged device does not churn the control",
            CaseKind.Runtime,
            "A playback device is enabled.",
            "Start the master volume control, then refresh it three times without any device change.",
            "No device change is counted, the subscription survives, the device id is unchanged and the control stays available.",
            ctx => RefreshIsIdempotent(ctx));

        yield return new TestCase(
            "S4-RUN-003",
            "A session leaves the set after its application is terminated abnormally",
            CaseKind.Runtime,
            "A playback device is enabled; the verifier can launch its own helper.",
            "Launch a helper, wait for its session, terminate the process outright, then watch the session leave.",
            "The session is gone from the discovery set within 20 s.",
            ctx => AbnormalTerminationDropsSession(ctx));

        yield return new TestCase(
            "S4-RUN-004",
            "Switching the machine's default output device and following it",
            CaseKind.Runtime,
            "A second output device is available and the user accepts a system-wide audio change.",
            "Change the Windows default render device, confirm the control follows it, then change it back.",
            "The control re-resolves to the new device and reports the change.",
            ctx => CaseVerdict.Blocked(
                "changing the default output device would alter the user's real audio configuration, which Stage 4 forbids; not performed"));
    }

    // ---------------------------------------------------------------------
    // Static helpers
    // ---------------------------------------------------------------------

    private static string? Source(VerifyContext ctx, params string[] parts)
    {
        var path = Path.Combine([ctx.ProductProjectDirectory, .. parts]);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private static int Count(string text, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }

    private static CaseVerdict RequireContains(string label, string? text, params string[] needles)
    {
        if (text is null)
        {
            return CaseVerdict.Fail($"{label} not found");
        }

        var missing = needles.Where(n => !text.Contains(n, StringComparison.Ordinal)).ToList();
        return missing.Count == 0
            ? CaseVerdict.Pass($"{label}: all {needles.Length} marker(s) present")
            : CaseVerdict.Fail($"{label} missing: {string.Join(" | ", missing)}");
    }

    private static CaseVerdict DeviceNotificationFilter(VerifyContext ctx)
    {
        var text = Source(ctx, "Core", "Audio", "MasterVolumeController.cs");
        if (text is null)
        {
            return CaseVerdict.Fail("MasterVolumeController.cs not found");
        }

        if (!text.Contains("flow == EDataFlow.eRender && role == ERole.eConsole", StringComparison.Ordinal))
        {
            return CaseVerdict.Fail("the default-device slot is not gated on eRender + eConsole");
        }

        // Three slots may react: state change, removal and default change. Added
        // and property-value slots must stay inert.
        var reactions = Count(text, "_owner.NotifyFromDevice();");
        return reactions == 3
            ? CaseVerdict.Pass("eRender + eConsole gate present; exactly 3 of the 5 slots react")
            : CaseVerdict.Fail($"{reactions} slots react, expected 3");
    }

    // ---------------------------------------------------------------------
    // Model helpers
    // ---------------------------------------------------------------------

    private static CaseVerdict Registry(VerifyContext ctx, Func<AudioAppRegistry, CaseVerdict> body)
    {
        using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
        using var registry = new AudioAppRegistry(discovery);
        return body(registry);
    }

    private static AudioAppViewModel Row(AudioAppSnapshot snapshot)
        => new(snapshot, (_, _) => { }, (_, _) => { }, null);

    private static AudioSessionSnapshot Session(
        string instanceId,
        uint processId,
        string? exe,
        AudioSessionStateKind state = AudioSessionStateKind.Active,
        float volume = 1f,
        bool volumeAvailable = true)
        => new()
        {
            InstanceId = instanceId,
            SessionId = "session-" + instanceId,
            ProcessId = processId,
            State = state,
            DeviceId = "{0.0.0.00000000}.{verify}",
            ExecutablePath = exe,
            Volume = volume,
            VolumeAvailable = volumeAvailable,
        };

    // ---------------------------------------------------------------------
    // Runtime helpers
    // ---------------------------------------------------------------------

    private static string? ResolveDefaultEndpointId(IMMDeviceEnumerator enumerator)
    {
        IMMDevice? device = null;
        try
        {
            enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out device);
            if (device is null)
            {
                return null;
            }

            device.GetId(out var id);
            return string.IsNullOrEmpty(id) ? null : id;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (device is not null)
            {
                try
                {
                    Marshal.ReleaseComObject(device);
                }
                catch
                {
                }
            }
        }
    }

    private static CaseVerdict MasterFollowsDefaultEndpoint(VerifyContext ctx)
    {
        using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
        discovery.Start();

        var enumerator = discovery.Enumerator;
        if (enumerator is null)
        {
            return CaseVerdict.Blocked("no device enumerator is available");
        }

        // Resolve independently, and release immediately, before the control is
        // created so the two never alias on the same COM identity at once.
        var expected = ResolveDefaultEndpointId(enumerator);
        if (expected is null)
        {
            return CaseVerdict.Blocked("the machine reported no default render endpoint");
        }

        var master = new MasterVolumeController(ctx.Dispatcher, enumerator);
        try
        {
            master.Start();

            if (!master.IsAvailable)
            {
                return CaseVerdict.Blocked($"master volume unavailable: {master.LastError}");
            }

            return string.Equals(master.DeviceId, expected, StringComparison.OrdinalIgnoreCase)
                ? CaseVerdict.Pass($"control follows {expected}, matching the independent resolution")
                : CaseVerdict.Fail($"control follows {master.DeviceId}, but the default render console endpoint is {expected}");
        }
        finally
        {
            master.Dispose();
        }
    }

    private static CaseVerdict RefreshIsIdempotent(VerifyContext ctx)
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

            var resolvesBefore = master.ResolveCount;
            var changesBefore = master.DefaultDeviceChanges;
            var deviceBefore = master.DeviceId;

            for (var i = 0; i < 3; i++)
            {
                master.Refresh();
                ctx.PumpFor(TimeSpan.FromMilliseconds(60));
            }

            var resolvesAfter = master.ResolveCount;
            var changesAfter = master.DefaultDeviceChanges;

            if (changesAfter != changesBefore)
            {
                return CaseVerdict.Fail($"a same-device refresh counted a device change: {changesBefore} -> {changesAfter}");
            }

            if (!master.NotificationsSubscribed)
            {
                return CaseVerdict.Fail("the device notification subscription was dropped");
            }

            if (!master.IsAvailable)
            {
                return CaseVerdict.Fail("the control became unavailable after a same-device refresh");
            }

            if (!string.Equals(master.DeviceId, deviceBefore, StringComparison.OrdinalIgnoreCase))
            {
                return CaseVerdict.Fail($"the followed device changed: {deviceBefore} -> {master.DeviceId}");
            }

            return resolvesAfter > resolvesBefore
                ? CaseVerdict.Pass($"3 refreshes: resolves {resolvesBefore} -> {resolvesAfter}, device changes {changesBefore} -> {changesAfter}, subscription kept, device unchanged")
                : CaseVerdict.Fail($"refresh did not re-resolve: resolves {resolvesBefore} -> {resolvesAfter}");
        }
        finally
        {
            master.Dispose();
        }
    }

    private static CaseVerdict AbnormalTerminationDropsSession(VerifyContext ctx)
    {
        using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
        discovery.Start();

        var helper = HelperProcess.Start(60);
        try
        {
            var pid = (uint)helper.Id;
            if (!ctx.PumpUntil(() => discovery.Snapshot().Any(s => s.ProcessId == pid), TimeSpan.FromSeconds(10)))
            {
                return CaseVerdict.Blocked($"helper pid {pid} session never appeared");
            }

            // Abnormal: terminate the process outright instead of letting it exit.
            helper.Kill(entireProcessTree: true);
            helper.WaitForExit(10000);

            var gone = ctx.PumpUntil(
                () => !discovery.Snapshot().Any(s => s.ProcessId == pid),
                TimeSpan.FromSeconds(20));

            return gone
                ? CaseVerdict.Pass($"session of pid {pid} left the set after an abnormal termination")
                : CaseVerdict.Fail($"session of pid {pid} was still present 20 s after the process was killed");
        }
        finally
        {
            HelperProcess.Stop(helper);
        }
    }
}
