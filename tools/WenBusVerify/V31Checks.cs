using WenAudioBus.Core.Apps;
using WenAudioBus.Core.Audio;
using WenAudioBus.ViewModels;

namespace WenBusVerify;

/// <summary>
/// V3-1: multi-session stops being a refusal.
/// </summary>
/// <remarks>
/// M3's rule was "exactly one live session, or the application is not controllable",
/// which left any application with two sessions — and System Sounds on any machine with
/// more than one output device — permanently unwritable. V3-0 measured the platform and
/// found no such limit: two sessions of one executable take a volume and a mute
/// independently and both survive a round trip. So the rule changed to "every session is
/// a row, and the application track writes the whole set". These cases hold that rule in
/// place, including the parts that must not regress: sessions are still never merged,
/// never duplicated, and a session that cannot be written still says why.
/// </remarks>
internal static class V31Checks
{
    private const string ExeA = @"C:\apps\alpha\player.exe";
    private const string ExeB = @"C:\apps\beta\player.exe";

    public static IEnumerable<TestCase> All()
    {
        yield return new TestCase(
            "V3-1-MOD-001",
            "Several sessions of one application are rows, not a refusal",
            CaseKind.Model,
            "None.",
            "Sync one application with two live sessions and read the track.",
            "One identity, two rows with the two instance ids, both writable, VolumeAvailable true.",
            ctx => Registry(ctx, registry =>
            {
                registry.Sync([Session("I-1", 100, ExeA), Session("I-2", 200, ExeA)]);
                var app = registry.Snapshot().Single();

                if (app.SessionRows.Count != 2)
                {
                    return CaseVerdict.Fail($"rows = {app.SessionRows.Count}, expected 2");
                }

                var ids = app.SessionRows.Select(row => row.InstanceId).OrderBy(id => id, StringComparer.Ordinal).ToList();
                if (ids[0] != "I-1" || ids[1] != "I-2")
                {
                    return CaseVerdict.Fail($"rows are [{string.Join(", ", ids)}], expected I-1 and I-2");
                }

                if (app.ControllableSessionCount != 2)
                {
                    return CaseVerdict.Fail($"controllable = {app.ControllableSessionCount}, expected 2");
                }

                if (!app.VolumeAvailable || !app.IsMultiSession)
                {
                    return CaseVerdict.Fail($"VolumeAvailable = {app.VolumeAvailable}, IsMultiSession = {app.IsMultiSession}");
                }

                return CaseVerdict.Pass($"1 track, rows {string.Join(" + ", ids)}, both writable");
            }));

        yield return new TestCase(
            "V3-1-MOD-002",
            "The application track writes every session, and a row writes only its own",
            CaseKind.Model,
            "None.",
            "Build a two-session track, move the track's fader, then move one row's fader.",
            "The track's move goes out once for the whole application; the row's move names only that session.",
            _ =>
            {
                var writes = new List<string>();
                var row = Row(MultiSessionSnapshot(), writes);

                row.Volume = 0.40f;
                var appWrite = writes.SingleOrDefault();
                if (appWrite != "all app:two 0.4")
                {
                    return CaseVerdict.Fail($"track write = '{appWrite}' of [{string.Join(" | ", writes)}]");
                }

                writes.Clear();
                var first = row.SessionRows[0];
                first.Volume = 0.65f;
                var sessionWrite = writes.SingleOrDefault();
                if (sessionWrite != "session I-1 0.65")
                {
                    return CaseVerdict.Fail($"row write = '{sessionWrite}' of [{string.Join(" | ", writes)}]");
                }

                return CaseVerdict.Pass("track -> every session; row -> only its own");
            });

        yield return new TestCase(
            "V3-1-MOD-003",
            "Muting one session leaves its sibling alone",
            CaseKind.Model,
            "None.",
            "Mute the second row of a two-session track and read what was written.",
            "Exactly one write, naming the second session and nothing else.",
            _ =>
            {
                var writes = new List<string>();
                var row = Row(MultiSessionSnapshot(), writes);

                row.SessionRows[1].Mute = true;

                if (writes.Count != 1 || writes[0] != "mute I-2 True")
                {
                    return CaseVerdict.Fail($"writes = [{string.Join(" | ", writes)}]");
                }

                if (row.SessionRows[0].Mute)
                {
                    return CaseVerdict.Fail("muting the second row also muted the first");
                }

                return CaseVerdict.Pass("one write, second session only");
            });

        yield return new TestCase(
            "V3-1-MOD-004",
            "A session that cannot be written still appears, with the reason",
            CaseKind.Model,
            "None.",
            "Sync an application with one writable and one volume-less session.",
            "Two rows: the writable one is controllable, the other is not and carries a reason.",
            ctx => Registry(ctx, registry =>
            {
                registry.Sync([
                    Session("I-1", 100, ExeA),
                    Session("I-2", 200, ExeA, volumeAvailable: false),
                ]);

                var app = registry.Snapshot().Single();
                if (app.SessionRows.Count != 2)
                {
                    return CaseVerdict.Fail($"rows = {app.SessionRows.Count}");
                }

                var broken = app.SessionRows.SingleOrDefault(r => r.InstanceId == "I-2");
                if (broken is null)
                {
                    return CaseVerdict.Fail("the volume-less session is not shown at all");
                }

                if (broken.IsControllable || string.IsNullOrEmpty(broken.UnavailableReason))
                {
                    return CaseVerdict.Fail($"row I-2: controllable={broken.IsControllable}, reason='{broken.UnavailableReason}'");
                }

                if (app.ControllableSessionCount != 1 || !app.VolumeAvailable)
                {
                    return CaseVerdict.Fail($"controllable={app.ControllableSessionCount}, available={app.VolumeAvailable}");
                }

                return CaseVerdict.Pass($"both rows shown; I-2 says '{broken.UnavailableReason}'");
            }));

        yield return new TestCase(
            "V3-1-MOD-005",
            "An expired session is shown but never counted as live",
            CaseKind.Model,
            "None.",
            "Sync one live and one expired session of the same application.",
            "The expired row is present and marked, and the track still reports one live session.",
            ctx => Registry(ctx, registry =>
            {
                registry.Sync([
                    Session("I-1", 100, ExeA),
                    Session("I-2", 200, ExeA, state: AudioSessionStateKind.Expired),
                ]);

                var app = registry.Snapshot().Single();
                var expired = app.SessionRows.SingleOrDefault(r => r.InstanceId == "I-2");

                if (expired is null || expired.IsLive || expired.IsControllable)
                {
                    return CaseVerdict.Fail($"expired row: {expired?.IsLive}/{expired?.IsControllable}");
                }

                if (app.ControllableSessionCount != 1)
                {
                    return CaseVerdict.Fail($"controllable = {app.ControllableSessionCount}, expected 1");
                }

                return CaseVerdict.Pass("expired row shown, not counted as live");
            }));

        yield return new TestCase(
            "V3-1-MOD-006",
            "System Sounds with a session per device is controllable again",
            CaseKind.Model,
            "None.",
            "Sync three system-sound sessions, one per endpoint, as this machine really has.",
            "One identity with three rows, writable — which M3 refused outright.",
            ctx => Registry(ctx, registry =>
            {
                registry.Sync([
                    Session("S-1", 0, exe: null, isSystemSounds: true),
                    Session("S-2", 0, exe: null, isSystemSounds: true),
                    Session("S-3", 0, exe: null, isSystemSounds: true),
                ]);

                var app = registry.Snapshot().Single();
                if (app.SessionRows.Count != 3)
                {
                    return CaseVerdict.Fail($"rows = {app.SessionRows.Count}, expected 3");
                }

                if (!app.VolumeAvailable || app.ControllableSessionCount != 3)
                {
                    return CaseVerdict.Fail($"available={app.VolumeAvailable}, controllable={app.ControllableSessionCount}");
                }

                return CaseVerdict.Pass($"System Sounds: 1 track, 3 rows, writable");
            }));

        yield return new TestCase(
            "V3-1-MOD-007",
            "Sessions of different applications are never mixed into one track",
            CaseKind.Model,
            "None.",
            "Sync two applications with two sessions each.",
            "Two tracks of two rows, and no row appears under both.",
            ctx => Registry(ctx, registry =>
            {
                registry.Sync([
                    Session("I-1", 100, ExeA), Session("I-2", 100, ExeA),
                    Session("J-1", 200, ExeB), Session("J-2", 200, ExeB),
                ]);

                var apps = registry.Snapshot();
                if (apps.Count != 2)
                {
                    return CaseVerdict.Fail($"{apps.Count} tracks");
                }

                var all = apps.SelectMany(a => a.SessionRows).Select(r => r.InstanceId).ToList();
                if (all.Count != all.Distinct(StringComparer.Ordinal).Count())
                {
                    return CaseVerdict.Fail($"duplicated rows: {string.Join(", ", all)}");
                }

                return apps.All(a => a.SessionRows.Count == 2)
                    ? CaseVerdict.Pass("2 tracks of 2 rows, no row shared")
                    : CaseVerdict.Fail($"row counts: {string.Join(", ", apps.Select(a => a.SessionRows.Count))}");
            }));
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private static AudioSessionSnapshot Session(
        string instanceId,
        uint processId,
        string? exe,
        string? processName = null,
        AudioSessionStateKind state = AudioSessionStateKind.Active,
        bool volumeAvailable = true,
        bool isSystemSounds = false,
        float volume = 1f)
        => new()
        {
            InstanceId = instanceId,
            SessionId = "session-" + instanceId,
            ProcessId = processId,
            State = state,
            DeviceId = "{0.0.0.00000000}.{verify}",
            ExecutablePath = exe,
            ProcessName = processName,
            IsSystemSounds = isSystemSounds,
            VolumeAvailable = volumeAvailable,
            Volume = volume,
        };

    private static AudioAppSnapshot MultiSessionSnapshot()
        => new(
            "app:two",
            "Two Sessions",
            ExeA,
            "player",
            AppState.Playing,
            2,
            100,
            DateTime.UtcNow,
            DateTime.UtcNow,
            VolumeControlAvailability.MultipleSessions,
            "I-1",
            1f,
            false,
            true,
            [
                new AudioSessionRow("I-1", 100, AudioSessionStateKind.Active, 1f, false, true, null, null),
                new AudioSessionRow("I-2", 200, AudioSessionStateKind.Active, 1f, false, true, null, null),
            ]);

    private static AudioAppViewModel Row(AudioAppSnapshot snapshot, List<string> writes)
        => new(
            snapshot,
            (id, volume) => writes.Add($"session {id} {volume:0.##}"),
            (id, mute) => writes.Add($"mute {id} {mute}"),
            null,
            null,
            null,
            (key, volume) => writes.Add($"all {key} {volume:0.##}"),
            (key, mute) => writes.Add($"all-mute {key} {mute}"));

    private static CaseVerdict Registry(VerifyContext ctx, Func<AudioAppRegistry, CaseVerdict> body)
    {
        using var discovery = new AudioSessionDiscovery(ctx.Dispatcher);
        using var registry = new AudioAppRegistry(discovery);
        return body(registry);
    }
}
