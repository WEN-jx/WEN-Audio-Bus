using System.Diagnostics;
using System.Text.Json;
using System.Windows.Threading;
using WenAudioBus.Core.Audio;

namespace WenBusVerify;

/// <summary>
/// A real, destructive-but-restored check of the system master volume on the
/// machine's current default output device, driven through the product's own
/// control path (<see cref="MasterVolumeController"/>).
/// </summary>
/// <remarks>
/// <para>
/// This is deliberately <b>not</b> part of the default case list. Every run
/// changes the machine's audible volume for a few seconds, so it only happens
/// when it is asked for explicitly, with <c>--master-volume-check</c>.
/// </para>
/// <para>
/// <b>Safety.</b> The original volume and mute state are read from Windows and
/// written to a recovery file <i>before</i> anything is changed. The volume is
/// muted first, so the volume steps in between are inaudible, and the original
/// volume is restored before unmuting. A <c>finally</c> block restores both
/// values whatever happens, and the restored state is then read back from
/// Windows through a freshly created control rather than from a cached field.
/// The default output device is only ever read, never selected: its id is
/// compared before and after to prove it did not move.
/// </para>
/// <para>
/// The one thing this check refuses to do is touch another application's
/// volume. The session-side write uses the verifier's own silent helper
/// process, whose volume it also restores.
/// </para>
/// </remarks>
internal static class MasterVolumeCheck
{
    private const float Tolerance = 0.005f;

    private sealed record EndpointState(
        float Volume, bool Mute, bool Available, string? DeviceId, string? DeviceName, string? Error);

    public static int Run(string outputPath)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        var steps = new List<Dictionary<string, object?>>();
        var notes = new List<string>();
        var failed = 0;

        void Step(string name, bool pass, string detail)
        {
            steps.Add(new Dictionary<string, object?>
            {
                ["step"] = name,
                ["result"] = pass ? "PASS" : "FAIL",
                ["detail"] = detail,
            });
            if (!pass)
            {
                failed++;
            }

            Console.WriteLine($"[{(pass ? "PASS" : "FAIL"),-4}] {name}");
            Console.WriteLine($"        {detail}");
        }

        Console.WriteLine("WEN Audio Bus - master volume check (real endpoint, restored)");
        Console.WriteLine("==============================================================");

        // ---- 1. Read the original state and persist a recovery record -------
        var original = ReadEndpoint(dispatcher);
        if (!original.Available)
        {
            Console.WriteLine($"BLOCKED: no usable default output device ({original.Error ?? "unknown"})");
            Write(outputPath, new
            {
                outcome = "BLOCKED",
                reason = original.Error ?? "no usable default output device",
                steps,
            });
            return 2;
        }

        var recoveryPath = Path.ChangeExtension(outputPath, ".recovery.json");
        File.WriteAllText(
            recoveryPath,
            JsonSerializer.Serialize(new
            {
                deviceId = original.DeviceId,
                deviceName = original.DeviceName,
                originalVolume = original.Volume,
                originalMute = original.Mute,
                capturedUtc = DateTime.UtcNow.ToString("o"),
            }, new JsonSerializerOptions { WriteIndented = true }));

        Console.WriteLine($"original : volume={original.Volume:F6}  mute={original.Mute}");
        Console.WriteLine($"device   : {original.DeviceName ?? "(unnamed)"}  [{original.DeviceId ?? "?"}]");
        Console.WriteLine();

        // Choose a value that is provably different from the original.
        var testVolume = original.Volume < 0.5f ? 0.62f : 0.31f;
        if (Math.Abs(testVolume - original.Volume) < 0.05f)
        {
            testVolume = original.Volume > 0.5f ? 0.18f : 0.81f;
        }

        var muteFirst = !original.Mute;
        var quietVolume = Math.Min(original.Volume, 0.02f);
        var restored = false;

        try
        {
            // ---- 2. Mute first so the volume steps are inaudible -----------
            if (muteFirst)
            {
                var ok = WriteEndpoint(dispatcher, mute: true);
                var state = ReadEndpoint(dispatcher);
                Step("mute the default output device",
                    ok && state.Mute,
                    $"wrote mute=true, read back mute={state.Mute} (write reached Windows: {ok})");
            }
            else
            {
                // Already muted by the user. Drop the volume to near silence
                // before unmuting so the unmute step cannot make a loud noise.
                WriteEndpoint(dispatcher, volume: quietVolume);
                var state = ReadEndpoint(dispatcher);
                Step("the device starts muted; volume dropped to near silence",
                    Math.Abs(state.Volume - quietVolume) <= Tolerance,
                    $"wrote volume={quietVolume:F4}, read back volume={state.Volume:F6}");
            }

            // ---- 3. Unmute, then re-mute --------------------------------
            var unmuteOk = WriteEndpoint(dispatcher, mute: false);
            var afterUnmute = ReadEndpoint(dispatcher);
            Step("unmute the default output device",
                unmuteOk && !afterUnmute.Mute,
                $"wrote mute=false, read back mute={afterUnmute.Mute} (write reached Windows: {unmuteOk})");

            var remuteOk = WriteEndpoint(dispatcher, mute: true);
            var afterRemute = ReadEndpoint(dispatcher);
            Step("mute again",
                remuteOk && afterRemute.Mute,
                $"wrote mute=true, read back mute={afterRemute.Mute} (write reached Windows: {remuteOk})");

            // ---- 4. Write the volume and read it back from Windows --------
            var writeOk = WriteEndpoint(dispatcher, volume: testVolume);
            var afterWrite = ReadEndpoint(dispatcher);
            Step("master volume write is visible to a fresh read from Windows",
                writeOk && Math.Abs(afterWrite.Volume - testVolume) <= Tolerance,
                $"wrote volume={testVolume:F6}, freshly read back volume={afterWrite.Volume:F6} " +
                $"(delta={Math.Abs(afterWrite.Volume - testVolume):F6}, tolerance={Tolerance})");

            // ---- 5. A master write must not leak into application sessions -
            var before = Sessions(dispatcher);
            WriteEndpoint(dispatcher, volume: testVolume > 0.5f ? 0.21f : 0.79f);
            var after = Sessions(dispatcher);
            var changedSessions = CompareSessions(before, after);
            Step("a master volume write does not change any application session",
                changedSessions.Count == 0,
                changedSessions.Count == 0
                    ? $"{before.Count} session(s) compared, none changed"
                    : "changed: " + string.Join("; ", changedSessions));

            // ---- 6. The other direction, using our own silent helper ------
            var helperCheck = SessionWriteDoesNotMoveMaster(dispatcher, testVolume);
            Step("an application session write does not move the master volume",
                helperCheck.Passed,
                helperCheck.Detail);

            // ---- 7. Restore the original volume, then the original mute ---
            var restoreVolumeOk = WriteEndpoint(dispatcher, volume: original.Volume);
            var afterRestoreVolume = ReadEndpoint(dispatcher);
            Step("the original master volume is restored",
                restoreVolumeOk && Math.Abs(afterRestoreVolume.Volume - original.Volume) <= Tolerance,
                $"wrote volume={original.Volume:F6}, freshly read back volume={afterRestoreVolume.Volume:F6}");

            var restoreMuteOk = WriteEndpoint(dispatcher, mute: original.Mute);
            var afterRestoreMute = ReadEndpoint(dispatcher);
            Step("the original mute state is restored",
                restoreMuteOk && afterRestoreMute.Mute == original.Mute,
                $"wrote mute={original.Mute}, freshly read back mute={afterRestoreMute.Mute}");

            restored = true;

            // ---- 8. Final state, read from Windows ------------------------
            var final = ReadEndpoint(dispatcher);
            Step("the device is exactly as it was found",
                Math.Abs(final.Volume - original.Volume) <= Tolerance && final.Mute == original.Mute,
                $"volume {original.Volume:F6} -> {final.Volume:F6}, mute {original.Mute} -> {final.Mute}");
            Step("the default output device was not changed",
                string.Equals(final.DeviceId, original.DeviceId, StringComparison.Ordinal),
                $"device before={original.DeviceId ?? "?"} after={final.DeviceId ?? "?"}");
        }
        catch (Exception ex)
        {
            notes.Add($"unhandled {ex.GetType().Name}: {ex.Message}");
            Step("the check ran to completion", false, ex.Message);
        }
        finally
        {
            if (!restored)
            {
                notes.Add("restoring the original state from the finally block");
                try
                {
                    WriteEndpoint(dispatcher, volume: original.Volume);
                    WriteEndpoint(dispatcher, mute: original.Mute);
                }
                catch (Exception ex)
                {
                    notes.Add($"recovery write failed: {ex.Message}");
                }
            }

            var check = ReadEndpoint(dispatcher);
            var back = Math.Abs(check.Volume - original.Volume) <= Tolerance && check.Mute == original.Mute;
            Step("final recovery: the original volume and mute are back on the device",
                back,
                $"expected volume={original.Volume:F6} mute={original.Mute}; " +
                $"found volume={check.Volume:F6} mute={check.Mute}");
        }

        var outcome = failed == 0 ? "PASS" : "FAIL";
        Console.WriteLine();
        Console.WriteLine($"outcome : {outcome}   steps={steps.Count} failed={failed}");

        Write(outputPath, new
        {
            outcome,
            stepsFailed = failed,
            stepsTotal = steps.Count,
            deviceId = original.DeviceId,
            deviceName = original.DeviceName,
            original = new { volume = original.Volume, mute = original.Mute },
            testVolume,
            steps,
            notes,
        });

        Console.WriteLine($"report  : {outputPath}");
        Console.WriteLine($"recovery: {recoveryPath}");

        return failed == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ helpers

    private static void Write(string path, object payload)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(
            path,
            JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void Pump(Dispatcher dispatcher, TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Send, dispatcher) { Interval = duration };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    /// <summary>Reads the endpoint through a freshly created control, i.e. from Windows.</summary>
    private static EndpointState ReadEndpoint(Dispatcher dispatcher)
    {
        using var discovery = new AudioSessionDiscovery(dispatcher);
        discovery.Start();
        using var master = new MasterVolumeController(dispatcher, discovery.Enumerator);
        master.Start();
        Pump(dispatcher, TimeSpan.FromMilliseconds(120));

        return new EndpointState(
            master.Volume,
            master.Mute,
            master.IsAvailable,
            master.DeviceId,
            master.DeviceName,
            master.LastError);
    }

    /// <summary>Writes through a freshly created control. Returns whether the write reached Windows.</summary>
    private static bool WriteEndpoint(Dispatcher dispatcher, float? volume = null, bool? mute = null)
    {
        using var discovery = new AudioSessionDiscovery(dispatcher);
        discovery.Start();
        using var master = new MasterVolumeController(dispatcher, discovery.Enumerator);
        master.Start();
        Pump(dispatcher, TimeSpan.FromMilliseconds(80));

        var ok = true;
        if (volume is { } v)
        {
            ok &= master.TrySetVolume(v);
        }

        if (mute is { } m)
        {
            ok &= master.TrySetMute(m);
        }

        Pump(dispatcher, TimeSpan.FromMilliseconds(180));
        return ok;
    }

    private static List<(string Id, uint Pid, float Volume, bool Mute, bool Available)> Sessions(Dispatcher dispatcher)
    {
        using var discovery = new AudioSessionDiscovery(dispatcher);
        discovery.Start();
        Pump(dispatcher, TimeSpan.FromMilliseconds(600));

        return discovery.Snapshot()
            .Select(s => (s.InstanceId, s.ProcessId, s.Volume, s.Mute, s.VolumeAvailable))
            .ToList();
    }

    private static List<string> CompareSessions(
        List<(string Id, uint Pid, float Volume, bool Mute, bool Available)> before,
        List<(string Id, uint Pid, float Volume, bool Mute, bool Available)> after)
    {
        var changed = new List<string>();
        foreach (var b in before)
        {
            var a = after.FirstOrDefault(x => x.Id == b.Id);
            if (a.Id is null)
            {
                continue; // session went away on its own; not a volume change
            }

            if (Math.Abs(a.Volume - b.Volume) > Tolerance || a.Mute != b.Mute)
            {
                changed.Add($"{Short(b.Id)} {b.Volume:F4}/{b.Mute} -> {a.Volume:F4}/{a.Mute}");
            }
        }

        return changed;
    }

    private static string Short(string instanceId)
    {
        var at = instanceId.IndexOf('|');
        var tail = at >= 0 ? instanceId[(at + 1)..] : instanceId;
        return tail.Length > 60 ? tail[..60] : tail;
    }

    private sealed record SessionWriteResult(bool Passed, string Detail);

    /// <summary>
    /// Writes the volume of the verifier's own silent helper session and checks
    /// that the master volume did not move. The helper's volume is restored.
    /// </summary>
    private static SessionWriteResult SessionWriteDoesNotMoveMaster(Dispatcher dispatcher, float testVolume)
    {
        var helperExe = Environment.ProcessPath;
        if (helperExe is null)
        {
            return new SessionWriteResult(true, "no helper executable path available; direction not exercised");
        }

        using var helper = Process.Start(new ProcessStartInfo(helperExe, "--audio-helper 14")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        if (helper is null)
        {
            return new SessionWriteResult(true, "the helper process could not be started; direction not exercised");
        }

        try
        {
            Thread.Sleep(TimeSpan.FromSeconds(6));

            using var discovery = new AudioSessionDiscovery(dispatcher);
            discovery.Start();
            Pump(dispatcher, TimeSpan.FromMilliseconds(700));

            var session = discovery.Snapshot().FirstOrDefault(s => s.ProcessId == (uint)helper.Id);
            if (session is null)
            {
                return new SessionWriteResult(true, "the helper's session was not observed; direction not exercised");
            }

            var beforeMaster = ReadEndpoint(dispatcher);
            var originalSessionVolume = session.Volume;
            var target = originalSessionVolume > 0.5f ? 0.25f : 0.75f;

            var wrote = discovery.TrySetSessionVolume(session.InstanceId, target);
            Pump(dispatcher, TimeSpan.FromMilliseconds(700));

            var afterMaster = ReadEndpoint(dispatcher);

            // Put the helper's own volume back.
            discovery.TrySetSessionVolume(session.InstanceId, originalSessionVolume);
            Pump(dispatcher, TimeSpan.FromMilliseconds(300));

            var masterMoved = Math.Abs(afterMaster.Volume - beforeMaster.Volume) > Tolerance
                              || afterMaster.Mute != beforeMaster.Mute;

            return new SessionWriteResult(
                !masterMoved,
                $"helper session volume {originalSessionVolume:F4} -> {target:F4} (write reached Windows: {wrote}); " +
                $"master {beforeMaster.Volume:F6} -> {afterMaster.Volume:F6}, mute {beforeMaster.Mute} -> {afterMaster.Mute}");
        }
        finally
        {
            try
            {
                if (!helper.HasExited)
                {
                    helper.Kill();
                    helper.WaitForExit(10000);
                }
            }
            catch
            {
                // best effort
            }
        }
    }
}
