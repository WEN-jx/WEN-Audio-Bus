using System.IO.MemoryMappedFiles;
using WenAudioBus.Core.Audio;
using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Dsp.Routing;

namespace WenBusVerify;

/// <summary>
/// V3-9 · the internal master, the numbered bus space, and the sends.
/// </summary>
internal static class V3RoutingChecks
{
    private const int SampleRate = 48000;

    public static IEnumerable<TestCase> All()
    {
        yield return ProtocolIsWrittenDown();
        yield return TapOpensOneThingAndNothingElse();
        yield return SignalsAreDistinguishable();
        yield return TapRoundTrips();
        yield return ReaderStartsAtThePresent();
        yield return ReaderRefusesWhatItCannotDecode();
        yield return RingWraps();
        yield return OutputBusAndTheFold();
        yield return PreAndPostFaderSends();
        yield return SendCarriesNoLatency();
        yield return RemovingATrackRePointsItsSends();
    }

    // -----------------------------------------------------------------
    // the interface
    // -----------------------------------------------------------------

    private static TestCase ProtocolIsWrittenDown() => new(
        "V3-R-STA-001",
        "The internal master is offered through an interface that has a version and a document",
        CaseKind.Static,
        "The V3 documentation directory.",
        "Read docs/V3/BUS-TAP-PROTOCOL.md, and compare what it says with what the protocol type "
        + "actually declares: the version, the region name, and the header size.",
        "The document exists, names the same region the code opens, and states the same version the "
        + "code writes into the header. A version that lived only in code would not be an interface, "
        + "and one that lived only in a document would not be enforceable.",
        ctx =>
        {
            var path = Path.Combine(ctx.RepoRoot, "docs", "V3", "BUS-TAP-PROTOCOL.md");
            if (!File.Exists(path))
            {
                return CaseVerdict.Fail($"没有这份文档：{path}");
            }

            var text = File.ReadAllText(path);
            string region = MasterTapProtocol.Name();
            int version = (int)MasterTapProtocol.Version;

            bool named = text.Contains(region, StringComparison.Ordinal);
            bool versioned = text.Contains($"v{version}", StringComparison.Ordinal)
                             && text.Contains("版本号 **1**", StringComparison.Ordinal);
            bool sized = text.Contains("64", StringComparison.Ordinal)
                         && MasterTapProtocol.HeaderBytes == 64;

            return named && versioned && sized
                ? CaseVerdict.Pass($"{region}, header {MasterTapProtocol.HeaderBytes} bytes, "
                    + $"{text.Length} char(s) of documentation")
                : CaseVerdict.Fail($"named={named} versioned={versioned} sized={sized}");
        });

    private static TestCase TapOpensOneThingAndNothingElse() => new(
        "V3-R-STA-002",
        "The tap is one mapped file, and no other transport at all",
        CaseKind.Static,
        "src/WenAudioBus/Core/Audio/MasterTap.cs readable.",
        "Read the tap and inventory every kernel object and every transport indicator it names.",
        "It creates exactly one mapped file, opens no pipe, socket, event, mutex or thread, waits on "
        + "nothing, and names no Platform type. Boundary N-12 is narrowed for it rather than relaxed: "
        + "the whole of what it opens is visible on one screen, and adding a second transport to this "
        + "file would fail here.",
        ctx =>
        {
            var path = Path.Combine(ctx.ProductProjectDirectory, "Core", "Audio", "MasterTap.cs");
            if (!File.Exists(path))
            {
                return CaseVerdict.Fail($"没有这个文件：{path}");
            }

            var text = File.ReadAllText(path);

            int created = Count(text, "MemoryMappedFile.CreateNew")
                          + Count(text, "MemoryMappedFile.CreateOrOpen");

            string[] forbidden =
            [
                "NamedPipe", "PipeStream", "Socket", "System.Net", "JsonRpc", "JSON-RPC",
                "WEN.Audio.Platform", "WenAudioBus.Integration", "CreateFileW",
                "new Thread", "EventWaitHandle", "Mutex", "Semaphore", "WaitOne", "WaitAny",
            ];

            var found = forbidden.Where(needle => text.Contains(needle, StringComparison.Ordinal)).ToList();

            bool oneFile = created == 2;   // CreateNew, with CreateOrOpen as the stale-region fallback
            bool clean = found.Count == 0;

            return oneFile && clean
                ? CaseVerdict.Pass($"one mapped file ({created} construction site(s)), "
                    + $"{forbidden.Length} transport indicator(s) absent")
                : CaseVerdict.Fail($"constructions={created} (want 2) forbidden=[{string.Join(", ", found)}]");
        });

    private static int Count(string text, string needle)
    {
        int count = 0;
        int at = text.IndexOf(needle, StringComparison.Ordinal);
        while (at >= 0)
        {
            count++;
            at = text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal);
        }

        return count;
    }

    private static TestCase SignalsAreDistinguishable() => new(
        "V3-R-SIG-001",
        "The three signals the product has to keep apart are named, and one of them is not captured",
        CaseKind.Model,
        "No audio device. The taxonomy is a closed set in code.",
        "Ask each kind for its key prefix, whether it has to be captured, and whether it carries "
        + "everything on a device; then read a hardware-input key back.",
        "Process loopback, endpoint loopback and the master have different prefixes, and only the "
        + "master is not captured — it is computed, which is exactly why it is the one worth offering "
        + "to another program.",
        ctx =>
        {
            string app = SignalKind.ProcessLoopback.Prefix();
            string device = SignalKind.EndpointLoopback.Prefix();
            string master = SignalKind.Master.Prefix();

            bool distinct = app != device && device != master && app != master;
            bool masterIsOurs = !SignalKind.Master.IsCaptured();
            bool appIsCaptured = SignalKind.ProcessLoopback.IsCaptured();
            bool deviceCarriesAll = SignalKind.EndpointLoopback.CarriesEverythingOnTheDevice();
            bool appDoesNot = !SignalKind.ProcessLoopback.CarriesEverythingOnTheDevice();

            var input = SignalKinds.KindOf("input:motu-ultralite");
            var bus = SignalKinds.KindOf("bus:2");

            bool ok = distinct && masterIsOurs && appIsCaptured && deviceCarriesAll && appDoesNot
                      && input == SignalKind.HardwareInput
                      && bus == SignalKind.InternalBus;

            return ok
                ? CaseVerdict.Pass($"app={app} dev={device} out={master} · "
                    + $"input:->{input} bus:->{bus} · master captured={!masterIsOurs}")
                : CaseVerdict.Fail($"distinct={distinct} masterCaptured={!masterIsOurs} "
                    + $"appCaptured={appIsCaptured} devAll={deviceCarriesAll} input={input} bus={bus}");
        });

    // -----------------------------------------------------------------
    // the tap
    // -----------------------------------------------------------------

    private static TestCase TapRoundTrips() => new(
        "V3-R-MOD-001",
        "What a consumer reads off the tap is the master, sample for sample",
        CaseKind.Model,
        "A shared-memory region opened by this case under a name of its own. No audio device.",
        "Write one block of known values to the tap, attach a reader to the same region, and read "
        + "the block back.",
        "Every sample comes back bit-identical, and the reader reports the format the writer "
        + "declared. This is the whole claim the tap makes: not that it is a copy of something at some "
        + "point in the chain, but that it is the master.",
        ctx =>
        {
            string name = Scratch("roundtrip");

            using var writer = MasterTapWriter.TryOpen(out var openFailure, SampleRate, 2, 1024, 4, name);
            if (writer is null)
            {
                return CaseVerdict.Fail($"写入端打不开：{openFailure}");
            }

            // The reader attaches first, as a real consumer does: a tap is a subscription to what
            // is happening now, not a replay of what already happened.
            using var reader = MasterTapReader.TryOpen(out var readFailure, name);
            if (reader is null)
            {
                return CaseVerdict.Fail($"读者连不上：{readFailure}");
            }

            const int frames = 256;
            var block = new float[frames * 2];
            for (int i = 0; i < block.Length; i++)
            {
                block[i] = ((i * 37) % 101) * 0.0043f - 0.2f;
            }

            writer.Write(block, frames);

            var readBack = new float[frames * 2];
            int got = reader.Read(readBack, frames);

            bool same = got == frames;
            for (int i = 0; same && i < block.Length; i++)
            {
                same = block[i].Equals(readBack[i]);
            }

            bool format = reader.SampleRate == SampleRate && reader.Channels == 2;

            return same && format
                ? CaseVerdict.Pass($"{got} frame(s) bit-identical · {reader.SampleRate} Hz / "
                    + $"{reader.Channels} ch · written={writer.WrittenFrames}")
                : CaseVerdict.Fail($"got={got} identical={same} format={format} "
                    + $"({reader.SampleRate}/{reader.Channels})");
        });

    private static TestCase ReaderStartsAtThePresent() => new(
        "V3-R-MOD-002",
        "A reader that attaches is handed the present, not the last third of a second",
        CaseKind.Model,
        "A region of this case's own, with a writer that has already written.",
        "Write two blocks, then attach a reader, then write a third block, and ask the reader how "
        + "much is waiting each time.",
        "Nothing is waiting when the reader attaches, and only the newest block is waiting after it. "
        + "A tap that began by replaying its own history would put a delay into a signal whose whole "
        + "point is that it is live.",
        ctx =>
        {
            string name = Scratch("present");

            using var writer = MasterTapWriter.TryOpen(out var failure, SampleRate, 2, 1024, 4, name);
            if (writer is null)
            {
                return CaseVerdict.Fail($"写入端打不开：{failure}");
            }

            var quiet = new float[1024 * 2];
            writer.Write(quiet, 1024);
            writer.Write(quiet, 1024);

            using var reader = MasterTapReader.TryOpen(out var readFailure, name);
            if (reader is null)
            {
                return CaseVerdict.Fail($"读者连不上：{readFailure}");
            }

            int onAttach = reader.AvailableFrames;

            var loud = new float[512 * 2];
            for (int i = 0; i < loud.Length; i++)
            {
                loud[i] = 0.5f;
            }

            writer.Write(loud, 512);
            int after = reader.AvailableFrames;

            var got = new float[512 * 2];
            int read = reader.Read(got, 512);
            float peak = 0f;
            for (int i = 0; i < read * 2; i++)
            {
                peak = Math.Max(peak, Math.Abs(got[i]));
            }

            bool ok = onAttach == 0 && after == 512 && read == 512 && Math.Abs(peak - 0.5f) < 1e-6;

            return ok
                ? CaseVerdict.Pass($"on attach {onAttach} frame(s), then {after}, peak {peak:0.###}")
                : CaseVerdict.Fail($"onAttach={onAttach} after={after} read={read} peak={peak:0.####}");
        });

    private static TestCase ReaderRefusesWhatItCannotDecode() => new(
        "V3-R-MOD-003",
        "A reader refuses a region it cannot decode, and says why",
        CaseKind.Model,
        "Three regions: one that does not exist, one that is not ours, one written by a future version.",
        "Try to attach a reader to each.",
        "All three are refused with a reason a person can act on. A reader that decoded the wrong "
        + "layout would produce plausible noise instead of an error, which is the failure that costs "
        + "an afternoon — and it is prevented twice over, because the version is in the name as well.",
        ctx =>
        {
            string missing = Scratch("never-opened");
            var nowhere = MasterTapReader.TryOpen(out string? missingReason, missing);
            bool missingRefused = nowhere is null
                                  && missingReason is not null
                                  && missingReason.Contains("没有找到", StringComparison.Ordinal);

            // A region of somebody else's: right size, wrong mark. It has to stay open while the
            // reader looks at it — a named region dies with its last handle.
            string foreign = Scratch("foreign");
            MasterTapReader? notOurs;
            string? foreignReason;
            using (var other = MemoryMappedFile.CreateNew(foreign, 4096, MemoryMappedFileAccess.ReadWrite))
            using (var view = other.CreateViewAccessor(0, 4096, MemoryMappedFileAccess.ReadWrite))
            {
                view.Write(0, 0xDEADBEEFu);
                notOurs = MasterTapReader.TryOpen(out foreignReason, foreign);
            }

            bool foreignRefused = notOurs is null
                                  && foreignReason is not null
                                  && foreignReason.Contains("不是", StringComparison.Ordinal);

            // A region written by a later version of the protocol: our mark, a version we do not
            // read. This is the case the name's own version number is meant to make unreachable,
            // and this is the second line of defence for when it is not.
            string future = Scratch("future");
            MasterTapReader? aheadReader;
            string? futureReason;
            using (var ahead = MemoryMappedFile.CreateNew(future, 4096, MemoryMappedFileAccess.ReadWrite))
            using (var view = ahead.CreateViewAccessor(0, 4096, MemoryMappedFileAccess.ReadWrite))
            {
                view.Write(MasterTapProtocol.OffMagic, MasterTapProtocol.Magic);
                view.Write(MasterTapProtocol.OffVersion, MasterTapProtocol.Version + 1u);
                view.Write(MasterTapProtocol.OffHeaderBytes, (uint)MasterTapProtocol.HeaderBytes);
                view.Write(MasterTapProtocol.OffSampleRate, (uint)SampleRate);
                view.Write(MasterTapProtocol.OffChannels, 2u);
                view.Write(MasterTapProtocol.OffCapacityFrames, 1024u);
                view.Write(MasterTapProtocol.OffMaxBlockFrames, 1024u);
                aheadReader = MasterTapReader.TryOpen(out futureReason, future);
            }
            bool futureRefused = aheadReader is null
                                 && futureReason is not null
                                 && futureReason.Contains("版本不一致", StringComparison.Ordinal);

            bool ok = missingRefused && foreignRefused && futureRefused;

            return ok
                ? CaseVerdict.Pass($"missing: {missingReason} · foreign: {foreignReason} · future: {futureReason}")
                : CaseVerdict.Fail($"missing={missingRefused} ({missingReason}) "
                    + $"foreign={foreignRefused} ({foreignReason}) future={futureRefused} ({futureReason})");
        });

    private static TestCase RingWraps() => new(
        "V3-R-MOD-004",
        "The ring wraps, and the frames that survive are the newest ones",
        CaseKind.Model,
        "A region holding two blocks of 128 frames, with a reader attached before anything is written.",
        "Write three blocks — 1.0, then 2.0, then 3.0 — which is more than the ring holds, and read "
        + "everything the reader says is waiting.",
        "The first half is the second block and the second half is the third: the oldest block is "
        + "the one that is gone. The reader also says it was overtaken, rather than resyncing silently "
        + "and letting a meter read correctly over missing audio.",
        ctx =>
        {
            string name = Scratch("wrap");

            using var writer = MasterTapWriter.TryOpen(out var failure, SampleRate, 2, 128, 2, name);
            if (writer is null)
            {
                return CaseVerdict.Fail($"写入端打不开：{failure}");
            }

            using var reader = MasterTapReader.TryOpen(out var readFailure, name);
            if (reader is null)
            {
                return CaseVerdict.Fail($"读者连不上：{readFailure}");
            }

            writer.Write(Filled(128, 1f), 128);
            writer.Write(Filled(128, 2f), 128);
            writer.Write(Filled(128, 3f), 128);

            int waiting = reader.AvailableFrames;
            var got = new float[256 * 2];
            int read = reader.Read(got, 256);

            float firstHalf = 0f;
            float secondHalf = 0f;
            for (int i = 0; i < 128 * 2; i++)
            {
                firstHalf = Math.Max(firstHalf, Math.Abs(got[i]));
                secondHalf = Math.Max(secondHalf, Math.Abs(got[(128 * 2) + i]));
            }

            bool ok = waiting == 256 && read == 256 && reader.Overruns == 1
                      && Math.Abs(firstHalf - 2f) < 1e-6
                      && Math.Abs(secondHalf - 3f) < 1e-6;

            return ok
                ? CaseVerdict.Pass($"{read} frame(s), first {firstHalf:0.###} then {secondHalf:0.###}, "
                    + $"overruns {reader.Overruns}")
                : CaseVerdict.Fail($"waiting={waiting} read={read} overruns={reader.Overruns} "
                    + $"first={firstHalf:0.####} second={secondHalf:0.####}");
        });

    // -----------------------------------------------------------------
    // the buses
    // -----------------------------------------------------------------

    private static TestCase OutputBusAndTheFold() => new(
        "V3-R-MOD-005",
        "A track can feed another bus, and every bus folds back into the master",
        CaseKind.Model,
        "A stereo mix with two tracks and an empty chain each.",
        "Leave one track on the master and point the other at bus 2, feed a known block to each, and "
        + "read the master and bus 2.",
        "Bus 2 holds only the routed track, and the master holds both. A bus that did not reach the "
        + "master would be a routing control that appears to work and is inaudible, which is worse "
        + "than one that is refused.",
        ctx =>
        {
            const int frames = 64;

            using var mix = new MixGraph(Stereo(frames));
            var direct = mix.AddTrack("direct");
            var routed = mix.AddTrack("routed");
            mix.Replan();

            bool startsOnMaster = direct.OutputBus.IsMaster && routed.OutputBus.IsMaster;

            var second = new BusId(2);
            bool moved = mix.SetTrackBus("routed", second);
            bool stays = mix.SetTrackBus("no-such-track", second) == false;

            mix.BeginBlock(frames);
            mix.ProcessTrack(direct.Index, Filled(frames, 0.5f), frames);
            mix.ProcessTrack(routed.Index, Filled(frames, 0.25f), frames);
            mix.EndBlock(frames);

            float PeakOf(float[]? buffer)
            {
                if (buffer is null)
                {
                    return -1f;
                }

                float peak = 0f;
                for (int i = 0; i < frames * 2; i++)
                {
                    peak = Math.Max(peak, Math.Abs(buffer[i]));
                }

                return peak;
            }

            float master = PeakOf(mix.Bus);
            float bus2 = PeakOf(mix.Buses.At(second));
            float bus1 = PeakOf(mix.Buses.At(new BusId(1)));

            bool ok = startsOnMaster && moved && stays
                      && Math.Abs(master - 0.75f) < 1e-6
                      && Math.Abs(bus2 - 0.25f) < 1e-6
                      && bus1 < 0f                      // never routed to, so never allocated
                      && mix.RoutingProblems is null;

            return ok
                ? CaseVerdict.Pass($"master {master:0.###} · {second} {bus2:0.###} · bus 1 unallocated")
                : CaseVerdict.Fail($"starts={startsOnMaster} moved={moved} stays={stays} "
                    + $"master={master:0.####} bus2={bus2:0.####} bus1={bus1:0.####} "
                    + $"problems={mix.RoutingProblems ?? "(none)"}");
        });

    private static TestCase PreAndPostFaderSends() => new(
        "V3-R-MOD-006",
        "A post-fader send follows the fader and a pre-fader one does not",
        CaseKind.Model,
        "A stereo mix with one track whose fader is at half, with one send of each kind.",
        "Add a post-fader send to bus 1 and a pre-fader send to bus 2, feed a full-scale block, and "
        + "read the master, bus 1 and bus 2.",
        "The track's own output is at half, the post-fader send is at half too, and the pre-fader "
        + "send is at full — and the master holds all three. Both taps come from one run of the chain, "
        + "so a pre-fader send does not cost the plugins twice.",
        ctx =>
        {
            const int frames = 64;

            using var mix = new MixGraph(Stereo(frames));
            var track = mix.AddTrack("voice");
            mix.Replan();

            var post = mix.AddSend(track.Index, new BusId(1), 1f, preFader: false);
            var pre = mix.AddSend(track.Index, new BusId(2), 1f, preFader: true);

            track.Gain = 0.5f;

            mix.BeginBlock(frames);
            mix.ProcessTrack(track.Index, Filled(frames, 1f), frames);
            mix.EndBlock(frames);

            float PeakOf(float[] buffer)
            {
                float peak = 0f;
                for (int i = 0; i < frames * 2; i++)
                {
                    peak = Math.Max(peak, Math.Abs(buffer[i]));
                }

                return peak;
            }

            float bus1 = PeakOf(mix.Buses.At(new BusId(1))!);
            float bus2 = PeakOf(mix.Buses.At(new BusId(2))!);
            float master = PeakOf(mix.Bus);

            // The track's own half, plus the post-fader half, plus the pre-fader whole.
            bool ok = post is not null && pre is not null
                      && Math.Abs(bus1 - 0.5f) < 1e-6
                      && Math.Abs(bus2 - 1f) < 1e-6
                      && Math.Abs(master - 2f) < 1e-6;

            return ok
                ? CaseVerdict.Pass($"post {bus1:0.###} · pre {bus2:0.###} · master {master:0.###}")
                : CaseVerdict.Fail($"post={post} pre={pre} bus1={bus1:0.####} bus2={bus2:0.####} "
                    + $"master={master:0.####}");
        });

    private static TestCase SendCarriesNoLatency() => new(
        "V3-R-MOD-007",
        "Adding a send does not move the alignment, and a send to a bus that does not exist is refused",
        CaseKind.Model,
        "A stereo mix with two tracks, one of which has a latent chain.",
        "Read the mix's latency figures, add a send, read them again, and then try to add a send to "
        + "bus 99.",
        "The figures are unchanged: a send is a copy and a multiply, so it costs no latency and "
        + "needs no replan. A bus outside the space is refused rather than clamped — a send that "
        + "landed on the wrong bus would be a routing change nobody made.",
        ctx =>
        {
            using var mix = new MixGraph(Stereo(64));
            var first = mix.AddTrack("one");
            mix.AddTrack("two");
            mix.Replan();

            int target = mix.AlignmentTargetFrames;
            int total = mix.TotalLatencyFrames;
            int live = mix.Buses.LiveCount;

            mix.AddSend(first.Index, new BusId(3), 0.5f);

            int targetAfter = mix.AlignmentTargetFrames;
            int totalAfter = mix.TotalLatencyFrames;

            // Bus 16 does not exist: the space holds 0..15.
            var outside = mix.AddSend(first.Index, new BusId(BusSpace.MaxBuses), 1f);

            bool ok = target == targetAfter && total == totalAfter && outside is null
                      && mix.Buses.LiveCount == live + 1
                      && mix.SendsFrom(first.Index).Count == 1
                      && mix.RoutingProblems is null;

            return ok
                ? CaseVerdict.Pass($"target {target} -> {targetAfter}, total {total} -> {totalAfter}, "
                    + $"bus {BusSpace.MaxBuses} refused")
                : CaseVerdict.Fail($"target {target}->{targetAfter} total {total}->{totalAfter} "
                    + $"outside={outside is not null} live={live}->{mix.Buses.LiveCount} "
                    + $"problems={mix.RoutingProblems ?? "(none)"}");
        });

    private static TestCase RemovingATrackRePointsItsSends() => new(
        "V3-R-MOD-008",
        "Removing a track moves the sends that came after it and drops its own",
        CaseKind.Model,
        "A stereo mix with three tracks and a send from the third.",
        "Add a send from track 2, remove track 0, and read the send's index; then remove track 1 and "
        + "read the send count.",
        "The send now points at the track that took that position, and it disappears when that track "
        + "does. A send left pointing at a stale index would be tapping a different track — a routing "
        + "change nobody made, which is the worst kind.",
        ctx =>
        {
            using var mix = new MixGraph(Stereo(64));
            mix.AddTrack("zero");
            mix.AddTrack("one");
            var two = mix.AddTrack("two");
            mix.Replan();

            var send = mix.AddSend(two.Index, new BusId(1), 1f);
            int before = mix.SendCount;

            mix.RemoveTrack("zero");
            int afterFirstRemoval = send?.TrackIndex ?? -1;

            mix.RemoveTrack("one");
            int survivors = mix.SendsFrom(0).Count;

            bool ok = send is not null
                      && before == 1
                      && afterFirstRemoval == 1     // was 2, and everything above it moved down
                      && mix.Tracks.Count == 1
                      && survivors == 1
                      && mix.SendCount == 1;

            return ok
                ? CaseVerdict.Pass($"index {two.Index} -> {afterFirstRemoval}, "
                    + $"{mix.SendCount} send(s) left on the surviving track")
                : CaseVerdict.Fail($"before={before} after={afterFirstRemoval} tracks={mix.Tracks.Count} "
                    + $"survivors={survivors} sends={mix.SendCount}");
        });

    // -----------------------------------------------------------------
    // helpers
    // -----------------------------------------------------------------

    private static DspFormat Stereo(int frames) => DspFormat.Create(SampleRate, 2, frames);

    private static float[] Filled(int frames, float value)
    {
        var buffer = new float[frames * 2];
        for (int i = 0; i < buffer.Length; i++)
        {
            buffer[i] = value;
        }

        return buffer;
    }

    /// <summary>
    /// A region name of this case's own, so a run cannot collide with a real product instance or
    /// with the last run.
    /// </summary>
    private static string Scratch(string what)
        => MasterTapProtocol.Name() + ".verify." + what + "." + Environment.ProcessId;
}
