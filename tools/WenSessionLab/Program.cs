using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using WenAudioBus.Core.Apps;
using WenAudioBus.Core.Audio;

namespace WenSessionLab;

/// <summary>
/// V3-0's measuring instrument: it drives the product's own discovery and control types
/// against real applications and prints what actually happened, as evidence rather than opinion.
/// </summary>
/// <remarks>
/// <para>
/// Not part of the product and not shipped. It exists because the V3 requirement "every valid
/// session is controlled independently" cannot be answered by reading code: Windows itself
/// decides how many sessions an application creates, whether they survive a restart, and
/// whether a session's own volume is writable. This tool asks the machine.
/// </para>
/// <para>
/// Modes: <c>--list</c> (group sessions into applications), <c>--watch N</c> (record session
/// creation and destruction over N seconds), <c>--control</c> (write one session's volume and
/// another's mute, read both back, restore), <c>--restore</c> (put a process name's sessions back
/// to full volume and unmuted).
/// </para>
/// </remarks>
internal static class Program
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        try
        {
            return Run(args);
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAILED: " + ex);
            return 2;
        }
    }

    private static int Run(string[] args)
    {
        string mode = args.Length == 0 ? "--list" : args[0].ToLowerInvariant();
        string filter = Option(args, "--name") ?? "cloudmusic";
        int seconds = ReadInt(args, "--seconds", 10);
        string outDir = Option(args, "--out") ?? @"E:\Temp\v3-lab";
        Directory.CreateDirectory(outDir);

        var dispatcher = Dispatcher.CurrentDispatcher;
        using var discovery = new AudioSessionDiscovery(dispatcher);
        using var registry = new AudioAppRegistry(discovery);
        discovery.Start();

        // Let the first enumeration and the event registrations settle before measuring: the
        // discovery is event-driven and its first pass is deliberately not synchronous.
        Pump(dispatcher, TimeSpan.FromSeconds(2.5));

        switch (mode)
        {
            case "--list":
                return List(discovery, registry, filter, outDir);
            case "--watch":
                return Watch(discovery, registry, dispatcher, filter, seconds, outDir);
            case "--control":
                return Control(discovery, dispatcher, filter, outDir);
            case "--restore":
                return Restore(discovery, filter, outDir);
            case "--appwrite":
                return AppWrite(registry, dispatcher, filter, outDir);
            case "--datadir":
                Console.WriteLine("override variable = " + WenAudioBus.Core.Settings.SettingsStore.DirectoryOverrideVariable);
                Console.WriteLine("fixed dir         = " + WenAudioBus.Core.Settings.SettingsStore.DirectoryPath);
                Console.WriteLine("resolved dir      = " + WenAudioBus.Core.Settings.SettingsStore.ResolveDirectory());
                return 0;
            default:
                Console.WriteLine("usage: WenSessionLab [--list | --watch N | --control | --restore] [--name exe] [--out dir]");
                return 1;
        }
    }

    // ------------------------------------------------------------------
    // --list : how many sessions does each application really have?
    // ------------------------------------------------------------------
    private static int List(AudioSessionDiscovery discovery, AudioAppRegistry registry, string filter, string outDir)
    {
        var sessions = discovery.Snapshot();
        var rows = sessions.Select(Describe).ToList();

        Console.WriteLine($"sessions={rows.Count} tracked={discovery.TrackedSessionCount} "
            + $"devices={discovery.TrackedDeviceCount} reconcile={discovery.ReconcileCount} "
            + $"byEvent={discovery.SessionsDiscoveredByEvent} byReconcile={discovery.SessionsDiscoveredByReconcile}");
        Console.WriteLine();
        Console.WriteLine("PID     EXE            STATE     VOL   MUTE  VOLCTL  DEVICE        INSTANCE");
        foreach (var s in sessions.OrderBy(s => s.ProcessName).ThenBy(s => s.ProcessId))
        {
            Console.WriteLine($"{s.ProcessId,-7} {Cut(s.ProcessName, 14),-14} {s.State,-9} "
                + $"{s.Volume.ToString("0.00", CultureInfo.InvariantCulture),-5} "
                + $"{(s.Mute ? "MUTE" : "-"),-5} {(s.VolumeAvailable ? "yes" : "no"),-7} "
                + $"{Cut(Device(s.DeviceId), 13),-13} {Short(s.InstanceId)}");
        }

        Console.WriteLine();
        Console.WriteLine("=== 应用轨（AudioAppRegistry 的当前判定）===");
        var apps = registry.Snapshot();
        foreach (var app in apps.OrderBy(a => a.DisplayName))
        {
            bool hit = app.ProcessName.Contains(filter, StringComparison.OrdinalIgnoreCase);
            Console.WriteLine($"{(hit ? "*" : " ")} {Cut(app.DisplayName, 28),-28} sessions={app.SessionCount} "
                + $"state={app.State,-8} ctl={app.VolumeAvailability,-16} vol={app.Volume:0.00} "
                + $"mute={(app.Mute ? "MUTE" : "-"),-4} primary={(app.PrimarySessionInstanceId is null ? "none" : Short(app.PrimarySessionInstanceId))} "
                + $"mixer={(app.IsMixerEligible ? "yes" : "no")}");
        }

        Console.WriteLine();
        Console.WriteLine($"multiSessionApps={registry.MultiSessionAppCount} eligible={registry.EligibleAppCount} "
            + $"known={registry.KnownAppCount} suppressed={registry.SuppressedAppCount} lastError={discovery.LastError ?? "none"}");

        Write(outDir, "list", new
        {
            mode = "list",
            at = DateTime.Now.ToString("O"),
            counts = new
            {
                sessions = rows.Count,
                tracked = discovery.TrackedSessionCount,
                devices = discovery.TrackedDeviceCount,
                reconcile = discovery.ReconcileCount,
                byEvent = discovery.SessionsDiscoveredByEvent,
                byReconcile = discovery.SessionsDiscoveredByReconcile,
                multiSessionApps = registry.MultiSessionAppCount,
                eligible = registry.EligibleAppCount,
            },
            sessions = rows,
            apps = apps.Select(a => new
            {
                a.Key,
                a.DisplayName,
                a.ProcessName,
                a.SessionCount,
                state = a.State.ToString(),
                control = a.VolumeAvailability.ToString(),
                a.Volume,
                a.Mute,
                a.PrimarySessionInstanceId,
                a.IsMixerEligible,
            }),
        });

        return 0;
    }

    // ------------------------------------------------------------------
    // --watch : does the session set stay honest while the app comes and goes?
    // ------------------------------------------------------------------
    private static int Watch(AudioSessionDiscovery discovery, AudioAppRegistry registry, Dispatcher dispatcher,
        string filter, int seconds, string outDir)
    {
        var timeline = new List<object>();
        var known = new Dictionary<string, string>(StringComparer.Ordinal);
        var clock = Stopwatch.StartNew();
        var deadline = TimeSpan.FromSeconds(seconds);
        var lastFlap = 0;

        Console.WriteLine($"watching {seconds}s, filter={filter}");
        while (clock.Elapsed < deadline)
        {
            var current = discovery.Snapshot()
                .Where(s => s.ProcessName?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true)
                .ToList();

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in current)
            {
                seen.Add(s.InstanceId);
                if (!known.ContainsKey(s.InstanceId))
                {
                    known[s.InstanceId] = Short(s.InstanceId);
                    timeline.Add(new
                    {
                        t = clock.Elapsed.TotalSeconds,
                        ev = "added",
                        pid = s.ProcessId,
                        instance = Short(s.InstanceId),
                        state = s.State.ToString(),
                        volume = s.Volume,
                        mute = s.Mute,
                    });
                    Console.WriteLine($"{clock.Elapsed.TotalSeconds,6:0.00}s + {Short(s.InstanceId)} pid={s.ProcessId} "
                        + $"state={s.State} vol={s.Volume:0.00} mute={s.Mute}");
                }
            }

            foreach (var gone in known.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                timeline.Add(new { t = clock.Elapsed.TotalSeconds, ev = "removed", instance = known[gone] });
                Console.WriteLine($"{clock.Elapsed.TotalSeconds,6:0.00}s - {known[gone]}");
                known.Remove(gone);
            }

            // A session that is created and destroyed repeatedly is a real defect, not noise,
            // so the count of such events is reported rather than smoothed away.
            int flapping = discovery.Snapshot().Count(s =>
                s.ProcessName?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true
                && s.State == AudioSessionStateKind.Expired);
            if (flapping != lastFlap)
            {
                lastFlap = flapping;
                timeline.Add(new { t = clock.Elapsed.TotalSeconds, ev = "expired", count = flapping });
            }

            Pump(dispatcher, TimeSpan.FromMilliseconds(500));
        }

        var apps = registry.Snapshot().Where(a => a.ProcessName.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
        Console.WriteLine();
        foreach (var app in apps)
        {
            Console.WriteLine($"app {app.DisplayName} sessions={app.SessionCount} ctl={app.VolumeAvailability} mixer={app.IsMixerEligible}");
        }

        Console.WriteLine($"reconcilePasses={discovery.ReconcileCount} byEvent={discovery.SessionsDiscoveredByEvent} "
            + $"byReconcile={discovery.SessionsDiscoveredByReconcile} lastError={discovery.LastError ?? "none"}");

        Write(outDir, "watch", new
        {
            mode = "watch",
            seconds,
            filter,
            reconcilePasses = discovery.ReconcileCount,
            byEvent = discovery.SessionsDiscoveredByEvent,
            byReconcile = discovery.SessionsDiscoveredByReconcile,
            lastError = discovery.LastError,
            timeline,
            apps = apps.Select(a => new { a.DisplayName, a.SessionCount, control = a.VolumeAvailability.ToString(), a.IsMixerEligible }),
        });

        return 0;
    }

    // ------------------------------------------------------------------
    // --control : write one session, and prove the other one did not move
    // ------------------------------------------------------------------
    private static int Control(AudioSessionDiscovery discovery, Dispatcher dispatcher, string filter, string outDir)
    {
        var before = Pick(discovery, filter);
        if (before.Count < 2)
        {
            Console.WriteLine($"NEED TWO LIVE SESSIONS for '{filter}', found {before.Count}. "
                + "Start a second instance of the application (or use --name on one that has two).");
            Write(outDir, "control", new { mode = "control", filter, ok = false, reason = "fewer than two sessions", count = before.Count });
            return 3;
        }

        var a = before[0];
        var b = before[1];
        Console.WriteLine($"A={Short(a.InstanceId)} pid={a.ProcessId} vol={a.Volume:0.00} mute={a.Mute}");
        Console.WriteLine($"B={Short(b.InstanceId)} pid={b.ProcessId} vol={b.Volume:0.00} mute={b.Mute}");

        const float targetVolume = 0.35f;
        bool wroteVolume = discovery.TrySetSessionVolume(a.InstanceId, targetVolume);
        bool wroteMute = discovery.TrySetSessionMute(b.InstanceId, true);
        Pump(dispatcher, TimeSpan.FromSeconds(1.5));

        var after = discovery.Snapshot();
        var a2 = after.FirstOrDefault(s => s.InstanceId == a.InstanceId);
        var b2 = after.FirstOrDefault(s => s.InstanceId == b.InstanceId);

        bool volumeHeld = a2 is not null && Math.Abs(a2.Volume - targetVolume) < 0.02f && !a2.Mute;
        bool muteHeld = b2 is not null && b2.Mute;
        // Independence is the whole point: writing A must not move B, and writing B's mute must
        // not move its volume away from where it was.
        bool bVolumeUnmoved = b2 is not null && Math.Abs(b2.Volume - b.Volume) < 0.02f;
        bool aMuteUnmoved = a2 is not null && a2.Mute == a.Mute;

        Console.WriteLine($"wrote volume={wroteVolume} mute={wroteMute}");
        Console.WriteLine($"A after: vol={a2?.Volume:0.00} mute={a2?.Mute} -> held={volumeHeld} aMuteUnmoved={aMuteUnmoved}");
        Console.WriteLine($"B after: vol={b2?.Volume:0.00} mute={b2?.Mute} -> held={muteHeld} bVolumeUnmoved={bVolumeUnmoved}");

        // Restore, then read back: a control that cannot be undone is worse than no control.
        bool restoredA = discovery.TrySetSessionVolume(a.InstanceId, a.Volume);
        bool restoredAMute = discovery.TrySetSessionMute(a.InstanceId, a.Mute);
        bool restoredB = discovery.TrySetSessionVolume(b.InstanceId, b.Volume);
        bool restoredBMute = discovery.TrySetSessionMute(b.InstanceId, b.Mute);
        Pump(dispatcher, TimeSpan.FromSeconds(1.2));

        var final = discovery.Snapshot();
        var a3 = final.FirstOrDefault(s => s.InstanceId == a.InstanceId);
        var b3 = final.FirstOrDefault(s => s.InstanceId == b.InstanceId);
        bool aRestored = a3 is not null && Math.Abs(a3.Volume - a.Volume) < 0.02f && a3.Mute == a.Mute;
        bool bRestored = b3 is not null && Math.Abs(b3.Volume - b.Volume) < 0.02f && b3.Mute == b.Mute;

        Console.WriteLine($"restore writes: a={restoredA}/{restoredAMute} b={restoredB}/{restoredBMute}");
        Console.WriteLine($"restored: A={aRestored} (vol={a3?.Volume:0.00} mute={a3?.Mute}), "
            + $"B={bRestored} (vol={b3?.Volume:0.00} mute={b3?.Mute})");

        // Two applications, one session each, are equally a multi-session question: the rule
        // ">=2 live sessions is not controllable" is per application, so this is the negative case.
        var registry = new AudioAppRegistry(discovery);
        registry.Sync(discovery.Snapshot());
        var app = registry.Snapshot().FirstOrDefault(a0 => a0.ProcessName.Contains(filter, StringComparison.OrdinalIgnoreCase));
        Console.WriteLine($"app rule now: {app?.DisplayName} sessions={app?.SessionCount} ctl={app?.VolumeAvailability}");

        bool ok = wroteVolume && wroteMute && volumeHeld && muteHeld && bVolumeUnmoved && aMuteUnmoved && aRestored && bRestored;
        Console.WriteLine(ok ? "RESULT PASS" : "RESULT FAIL");

        Write(outDir, "control", new
        {
            mode = "control",
            filter,
            ok,
            a = Snapshot(a),
            b = Snapshot(b),
            afterA = a2 is null ? null : Snapshot(a2),
            afterB = b2 is null ? null : Snapshot(b2),
            finalA = a3 is null ? null : Snapshot(a3),
            finalB = b3 is null ? null : Snapshot(b3),
            wroteVolume,
            wroteMute,
            volumeHeld,
            muteHeld,
            bVolumeUnmoved,
            aMuteUnmoved,
            aRestored,
            bRestored,
        });

        return ok ? 0 : 4;
    }

    // ------------------------------------------------------------------
    // --appwrite : the application track's fader must move every session
    // ------------------------------------------------------------------
    private static int AppWrite(AudioAppRegistry registry, Dispatcher dispatcher, string filter, string outDir)
    {
        var apps = registry.Snapshot()
            .Where(a => a.ProcessName.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (apps.Count == 0)
        {
            Console.WriteLine($"no application matching '{filter}'");
            return 3;
        }

        var app = apps[0];
        Console.WriteLine($"app {app.DisplayName} rows={app.SessionRows.Count} "
            + $"controllable={app.ControllableSessionCount} available={app.VolumeAvailable} "
            + $"disagree={app.SessionsDisagree}");

        foreach (var row in app.SessionRows)
        {
            Console.WriteLine($"   row {Short(row.InstanceId)} pid={row.ProcessId} vol={row.Volume:0.00} "
                + $"mute={row.Mute} writable={row.IsControllable} {row.UnavailableReason ?? string.Empty}");
        }

        if (app.ControllableSessionCount < 2)
        {
            Console.WriteLine("NEED TWO WRITABLE SESSIONS to prove the track writes the whole set.");
            return 4;
        }

        var original = app.SessionRows.Where(r => r.IsControllable)
            .Select(r => (r.InstanceId, r.Volume)).ToList();
        var before = original.Select(o => o.Volume).ToList();
        const float target = 0.45f;

        int written = registry.SetAppVolume(app.Key, target);
        Pump(dispatcher, TimeSpan.FromSeconds(1.5));

        var after = registry.Snapshot().First(a => a.Key == app.Key);
        var afterRows = after.SessionRows.Where(r => r.IsControllable).ToList();

        bool allMoved = afterRows.Count >= 2 && afterRows.All(r => Math.Abs(r.Volume - target) < 0.02f);
        Console.WriteLine($"SetAppVolume -> {written} write(s); rows now: "
            + string.Join(", ", afterRows.Select(r => $"{Short(r.InstanceId)}={r.Volume:0.00}")));

        // Put each session back where it was, then confirm the set is really back.
        foreach (var (id, level) in original)
        {
            registry.TrySetSessionVolume(id, level);
        }

        Pump(dispatcher, TimeSpan.FromSeconds(1.2));
        var final = registry.Snapshot().First(a => a.Key == app.Key);
        bool restored = final.SessionRows.Where(r => r.IsControllable)
            .All(r => original.Any(o => o.InstanceId == r.InstanceId && Math.Abs(o.Volume - r.Volume) < 0.02f));

        Console.WriteLine($"after restore: " + string.Join(", ",
            final.SessionRows.Select(r => $"{Short(r.InstanceId)}={r.Volume:0.00}")) + $" -> restored={restored}");

        bool ok = allMoved && written >= 2 && restored;
        Console.WriteLine(ok ? "RESULT PASS" : "RESULT FAIL");
        Write(outDir, "appwrite", new
        {
            mode = "appwrite",
            filter,
            app = app.Key,
            rows = app.SessionRows.Count,
            controllable = app.ControllableSessionCount,
            target,
            written,
            before,
            after = afterRows.Select(r => r.Volume),
            ok,
        });

        return ok ? 0 : 4;
    }

    // ------------------------------------------------------------------
    // --restore : put an application's sessions back the way Windows expects
    // ------------------------------------------------------------------
    private static int Restore(AudioSessionDiscovery discovery, string filter, string outDir)
    {
        var sessions = discovery.Snapshot()
            .Where(s => s.ProcessName?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true)
            .ToList();

        int unmuted = 0, volumes = 0;
        foreach (var s in sessions)
        {
            if (discovery.TrySetSessionMute(s.InstanceId, false))
            {
                unmuted++;
            }

            if (discovery.TrySetSessionVolume(s.InstanceId, 1f))
            {
                volumes++;
            }
        }

        Console.WriteLine($"restored {sessions.Count} session(s): volume={volumes} unmute={unmuted}");
        Write(outDir, "restore", new { mode = "restore", filter, count = sessions.Count, volumes, unmuted });
        return 0;
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------
    private static List<AudioSessionSnapshot> Pick(AudioSessionDiscovery discovery, string filter)
        => discovery.Snapshot()
            .Where(s => s.ProcessName?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true)
            .Where(s => s.State != AudioSessionStateKind.Expired && s.VolumeAvailable)
            .OrderByDescending(s => s.State == AudioSessionStateKind.Active)
            .ThenBy(s => s.ProcessId)
            .ToList();

    private static object Describe(AudioSessionSnapshot s) => new
    {
        instance = s.InstanceId,
        s.SessionId,
        s.ProcessId,
        s.ProcessName,
        s.ExecutablePath,
        s.FileDescription,
        s.SessionDisplayName,
        state = s.State.ToString(),
        s.DeviceId,
        s.IsSystemSounds,
        s.Volume,
        s.Mute,
        s.VolumeAvailable,
    };

    private static object Snapshot(AudioSessionSnapshot s) => new
    {
        instance = Short(s.InstanceId),
        s.ProcessId,
        state = s.State.ToString(),
        s.Volume,
        s.Mute,
        s.VolumeAvailable,
    };

    private static string Short(string? id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return "none";
        }

        // Session instance ids are "{0.0.0.00000000}.{guid}"; the tail is the part that
        // differs between two sessions of the same application.
        return id.Length <= 12 ? id : "…" + id[^12..];
    }

    private static string Device(string? id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return "-";
        }

        int brace = id.LastIndexOf('}');
        return brace >= 0 && brace + 1 < id.Length ? id[(brace + 1)..].TrimStart('.') : id;
    }

    private static string Cut(string? text, int width)
        => string.IsNullOrEmpty(text) ? "-" : text.Length <= width ? text : text[..(width - 1)] + "…";

    private static string? Option(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    private static int ReadInt(string[] args, string name, int fallback)
        => int.TryParse(Option(args, name), out int value) ? value : fallback;

    /// <summary>Runs the dispatcher for a while so events and their handlers can actually run.</summary>
    private static void Pump(Dispatcher dispatcher, TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = duration };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void Write(string outDir, string mode, object payload)
    {
        string path = Path.Combine(outDir, $"{mode}-{DateTime.Now:HHmmss}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(payload, Json), new UTF8Encoding(false));
        Console.WriteLine("wrote " + path);
    }
}
