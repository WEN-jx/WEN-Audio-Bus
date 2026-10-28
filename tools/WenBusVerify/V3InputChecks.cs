using WenAudioBus.Core.Audio;
using WenAudioBus.Core.Dsp.Routing;
using WenAudioBus.ViewModels;

namespace WenBusVerify;

/// <summary>
/// V3-8 · hardware inputs.
/// </summary>
internal static class V3InputChecks
{
    public static IEnumerable<TestCase> All()
    {
        yield return KeysNeverMeet();
        yield return NoStackIsAnAnswer();
        yield return GoneDeviceKeepsItsRow();
        yield return ChannelCountsAreAdapted();
        yield return NothingResamples();
        yield return EngineOpensAnEndpointForADevice();
    }

    private static TestCase KeysNeverMeet() => new(
        "V3-H-MOD-001",
        "A hardware input's key can never be an application's",
        CaseKind.Model,
        "No audio device. The rule is in the key, not in a check at runtime.",
        "Build an input key from a device id, and ask the taxonomy and the input list what each of "
        + "an application's keys and an input's key are.",
        "An input key carries the input: prefix, an application's keys do not, and the device id "
        + "comes back out of the key unchanged. Two namespaces that cannot overlap is a stronger "
        + "guarantee than a runtime check that they do not.",
        ctx =>
        {
            string deviceId = "{0.0.1.00000000}.{8f31c2a0-1111-4222-8333-444455556666}";
            string key = InputDevice.KeyFor(deviceId);

            bool prefixed = key.StartsWith("input:", StringComparison.Ordinal);
            bool roundTrips = string.Equals(InputDevice.DeviceIdOf(key), deviceId, StringComparison.Ordinal);
            bool classified = SignalKinds.KindOf(key) == SignalKind.HardwareInput;

            // The keys applications actually carry today, none of which may ever parse as an input.
            string[] appKeys = ["exe:c:\\windows\\explorer.exe", "proc:firefox", "sid:1", "inst:abc", "sys:sounds"];
            bool noneIsInput = appKeys.All(candidate => !InputDevice.IsInputKey(candidate));
            bool noDeviceId = appKeys.All(candidate => InputDevice.DeviceIdOf(candidate) is null);

            bool ok = prefixed && roundTrips && classified && noneIsInput && noDeviceId;

            return ok
                ? CaseVerdict.Pass($"{key} -> {classified}; {appKeys.Length} application key(s) "
                    + "are not inputs")
                : CaseVerdict.Fail($"prefixed={prefixed} roundTrips={roundTrips} "
                    + $"classified={classified} noneIsInput={noneIsInput} noDeviceId={noDeviceId}");
        });

    private static TestCase NoStackIsAnAnswer() => new(
        "V3-H-MOD-002",
        "A machine with no audio stack gives an empty input list, not a failure",
        CaseKind.Model,
        "No enumerator at all, which is what a machine without Core Audio looks like from here.",
        "Ask for the capture devices with a null enumerator, and for the default capture device.",
        "Both come back empty rather than throwing. A product that crashed because a machine had no "
        + "capture device would be a product that cannot run on a desktop with no microphone.",
        ctx =>
        {
            var devices = InputDeviceList.Enumerate(null, null);
            string? fallback = InputDeviceList.DefaultId(null);

            bool ok = devices.Count == 0 && fallback is null;

            return ok
                ? CaseVerdict.Pass("no enumerator -> no devices, no default, no exception")
                : CaseVerdict.Fail($"devices={devices.Count} default={fallback ?? "(null)"}");
        });

    private static TestCase GoneDeviceKeepsItsRow() => new(
        "V3-H-MOD-003",
        "A device that goes away keeps its channel, and says so",
        CaseKind.Model,
        "One input channel built from a device Windows reported as active.",
        "Read the channel while it is present, then mark the device gone, and read it again.",
        "The key and the name do not change, the channel stops being present, it is no longer "
        + "carried, and there is a note saying why. Deleting the row would take the user's chain "
        + "and their routing with it, and a microphone unplugged for a minute is not a reason to "
        + "lose either.",
        ctx =>
        {
            string id = "{0.0.1.00000000}.{aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee}";
            var device = new InputDevice(id, "MOTU UltraLite", DeviceState.Active) { IsDefault = true };
            var channel = new InputChannelViewModel(device);

            string keyBefore = channel.Key;
            bool presentBefore = channel.IsPresent;
            string? noteBefore = channel.Note;

            channel.IsCarried = true;
            channel.MarkGone();

            bool ok = channel.Key == keyBefore
                      && channel.Name == "MOTU UltraLite"
                      && presentBefore
                      && noteBefore is null
                      && !channel.IsPresent
                      && channel.Note is { Length: > 0 }
                      && !channel.IsCarried;

            return ok
                ? CaseVerdict.Pass($"key kept, note 「{channel.Note}」, carried={channel.IsCarried}")
                : CaseVerdict.Fail($"before: present={presentBefore} note={noteBefore ?? "(null)"} · "
                    + $"after: present={channel.IsPresent} note={channel.Note ?? "(null)"} "
                    + $"carried={channel.IsCarried} keySame={channel.Key == keyBefore}");
        });

    private static TestCase ChannelCountsAreAdapted() => new(
        "V3-H-MOD-004",
        "A mono microphone becomes a stereo signal, and a multi-channel interface loses nothing it needs",
        CaseKind.Model,
        "Synthetic blocks: one channel, six channels, and two channels.",
        "Map each into a two-channel block and read what came out.",
        "Mono puts the same sample on both sides; six channels contribute their first two; two "
        + "channels come through untouched. Filling the missing channel with silence would turn a "
        + "working microphone into half a signal.",
        ctx =>
        {
            const int frames = 8;

            // Mono: every frame carries one value.
            var mono = new float[frames];
            for (int f = 0; f < frames; f++)
            {
                mono[f] = (f + 1) * 0.1f;
            }

            var stereoFromMono = new float[frames * 2];
            ChannelMap.Map(mono, 1, stereoFromMono, 2, frames);

            bool monoOk = true;
            for (int f = 0; f < frames && monoOk; f++)
            {
                monoOk = Math.Abs(stereoFromMono[f * 2] - mono[f]) < 1e-6
                         && Math.Abs(stereoFromMono[(f * 2) + 1] - mono[f]) < 1e-6;
            }

            // Six channels: the mix takes the first two and never reaches for a third.
            var six = new float[frames * 6];
            for (int f = 0; f < frames; f++)
            {
                six[(f * 6) + 0] = 0.5f;
                six[(f * 6) + 1] = 0.25f;
                six[(f * 6) + 2] = 0.125f;
            }

            var stereoFromSix = new float[frames * 2];
            ChannelMap.Map(six, 6, stereoFromSix, 2, frames);

            bool sixOk = true;
            for (int f = 0; f < frames && sixOk; f++)
            {
                sixOk = Math.Abs(stereoFromSix[f * 2] - 0.5f) < 1e-6
                        && Math.Abs(stereoFromSix[(f * 2) + 1] - 0.25f) < 1e-6;
            }

            // Two into two is the identity: not a copy of a copy, the same samples.
            var stereo = new float[frames * 2];
            for (int i = 0; i < stereo.Length; i++)
            {
                stereo[i] = i * 0.01f;
            }

            var same = new float[frames * 2];
            ChannelMap.Map(stereo, 2, same, 2, frames);

            bool identity = true;
            for (int i = 0; i < stereo.Length && identity; i++)
            {
                identity = stereo[i].Equals(same[i]);
            }

            bool ok = monoOk && sixOk && identity;

            return ok
                ? CaseVerdict.Pass($"mono -> both channels, 6ch -> first two, 2ch identical")
                : CaseVerdict.Fail($"mono={monoOk} six={sixOk} identity={identity}");
        });

    private static TestCase NothingResamples() => new(
        "V3-H-STA-001",
        "The product owns no resampler, and says so instead",
        CaseKind.Static,
        "src/ readable.",
        "Search the product source for a resampler, and read what the endpoint capture does when the "
        + "device's rate differs from the mix's.",
        "There is no resampler anywhere in the product, and a rate mismatch is refused with both rates "
        + "named. Inventing a converter to make a mismatch disappear would put a silent second opinion "
        + "about audio quality into the path; a sentence the user can act on is the honest answer.",
        ctx =>
        {
            // Comments and documentation are allowed to say the word; code is not allowed to do it.
            // The claim is that no resampler is implemented, and a sentence explaining why there is
            // not one is not a resampler.
            var resamplers = new List<string>();
            foreach (var file in ctx.SourceFiles())
            {
                if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    var line = lines[i].TrimStart();
                    if (line.StartsWith("//", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (line.Contains("Resampl", StringComparison.OrdinalIgnoreCase))
                    {
                        resamplers.Add(Path.GetRelativePath(ctx.ProductProjectDirectory, file)
                            + ":" + (i + 1));
                        break;
                    }
                }
            }

            var streamPath = Path.Combine(
                ctx.ProductProjectDirectory, "Core", "Audio", "Wasapi", "WasapiStreams.cs");
            var stream = File.Exists(streamPath) ? File.ReadAllText(streamPath) : string.Empty;

            bool refuses = stream.Contains("deviceFormat.SampleRate != mixFormat.SampleRate", StringComparison.Ordinal)
                           && stream.Contains("WEN 不重采样", StringComparison.Ordinal);

            return resamplers.Count == 0 && refuses
                ? CaseVerdict.Pass("no resampler in the product; a rate mismatch is refused and named")
                : CaseVerdict.Fail($"resamplers=[{string.Join(", ", resamplers)}] refuses={refuses}");
        });

    private static TestCase EngineOpensAnEndpointForADevice() => new(
        "V3-H-STA-002",
        "A track that carries a device id is opened as an endpoint capture, and not as a loopback",
        CaseKind.Static,
        "Core/Audio/AudioEngine.cs readable.",
        "Read the engine's capture-opening path and the request it is handed.",
        "The request carries an optional device id, and the opener picks the endpoint capture when it "
        + "is set and the process loopback when it is not — one branch, on one field, in one place. "
        + "A hardware input must never be a loopback: that would be capturing the machine's own "
        + "playback and calling it a microphone.",
        ctx =>
        {
            var path = Path.Combine(ctx.ProductProjectDirectory, "Core", "Audio", "AudioEngine.cs");
            if (!File.Exists(path))
            {
                return CaseVerdict.Fail("AudioEngine.cs not found");
            }

            var text = File.ReadAllText(path);

            bool requestCarriesIt = text.Contains("string? DeviceId = null", StringComparison.Ordinal)
                                    && text.Contains("IsHardwareInput => DeviceId is not null", StringComparison.Ordinal);

            bool oneBranch = text.Contains("request.DeviceId is null", StringComparison.Ordinal)
                             && text.Contains("EndpointCaptureStream.Open(request.DeviceId", StringComparison.Ordinal)
                             && text.Contains("ProcessCaptureStream.Open(request.ProcessId", StringComparison.Ordinal);

            var streamPath = Path.Combine(
                ctx.ProductProjectDirectory, "Core", "Audio", "Wasapi", "WasapiStreams.cs");
            var stream = File.Exists(streamPath) ? File.ReadAllText(streamPath) : string.Empty;

            // A real capture is initialised with no loopback flag. This is the line that makes a
            // hardware input a microphone rather than a copy of what the machine is playing.
            bool notLoopback = stream.Contains("WasapiConstants.ShareModeShared,\n                0,", StringComparison.Ordinal);

            bool ok = requestCarriesIt && oneBranch && notLoopback;

            return ok
                ? CaseVerdict.Pass("device id on the request, one branch in the opener, no loopback flag")
                : CaseVerdict.Fail($"request={requestCarriesIt} branch={oneBranch} notLoopback={notLoopback}");
        });
}
