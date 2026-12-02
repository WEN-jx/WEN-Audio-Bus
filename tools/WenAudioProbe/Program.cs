using System.Diagnostics;
using System.Runtime.InteropServices;
using WenAudioBus.Core.Audio;

namespace WenAudioProbe;

/// <summary>
/// Answers one question with a measurement: does process-loopback capture carry a
/// process's audio while that process's Windows session is muted or at volume 0?
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this must be measured.</b> WEN's plan is to take one application's audio, run it
/// through its plugin chain and play the result itself. That only works if the original can be
/// silenced without silencing the copy being read. Windows documents loopback as the audio that
/// is about to be heard, but the process-tree variant taps at a different point, and no document
/// says whether the session's own volume/mute is applied before or after that tap. Guessing here
/// would produce either silence or doubled audio on the user's machine.
/// </para>
/// <para>
/// <b>What each answer means.</b> Capture unchanged by mute/volume means the tap is pre-session
/// volume: WEN can mute the original, apply the whole 0-200% itself, and lose nothing. Capture
/// falling to zero means the tap is post-volume: muting and capturing cannot coexist, and the
/// design has to keep the original audible (or find another isolation point).
/// </para>
/// <para>
/// Not part of the product. It opens a capture stream, mutes the target's sessions for a couple of
/// seconds and restores them before exiting, including on failure.
/// </para>
/// </remarks>
internal static class Program
{
    private static readonly Guid Context = new("6F1B9A24-5C3E-4B77-9E1D-2A8C4D6E0F31");

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern bool PlaySound(byte[]? data, IntPtr module, uint flags);

    private const uint SoundAsync = 0x0001;
    private const uint SoundNoDefault = 0x0002;
    private const uint SoundMemory = 0x0004;
    private const uint SoundLoop = 0x0008;

    private static int Main(string[] args)
    {
        if (args.Any(a => a.Equals("--tone", StringComparison.OrdinalIgnoreCase)))
        {
            int toneSeconds = ReadInt(args, "--tone", 20);
            byte[] wav = BuildTone(48000, 2.0, 440.0, 0.08);
            PlaySound(wav, IntPtr.Zero, SoundAsync | SoundMemory | SoundNoDefault | SoundLoop);
            Console.WriteLine($"tone playing pid={Environment.ProcessId} seconds={toneSeconds}");
            Thread.Sleep(toneSeconds * 1000);
            PlaySound(null, IntPtr.Zero, 0);
            return 0;
        }
        if (args.Any(a => a.Equals("--channels-all", StringComparison.OrdinalIgnoreCase)))
        {
            float level = 1f;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i].Equals("--channels-all", StringComparison.OrdinalIgnoreCase))
                {
                    float.TryParse(args[i + 1], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out level);
                }
            }

            RestoreAllChannels(level);
            return 0;
        }
        if (args.Any(a => a.Equals("--set-volume", StringComparison.OrdinalIgnoreCase)))
        {
            // --set-volume --pid <id> --level <0..1>: puts one application's session volume back.
            // Written after a capture-left-silent incident, so a stuck session can be repaired
            // without touching the Windows mixer by hand.
            uint owner = 0;
            float level = 1f;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i].Equals("--pid", StringComparison.OrdinalIgnoreCase))
                {
                    uint.TryParse(args[i + 1], out owner);
                }
                else if (args[i].Equals("--level", StringComparison.OrdinalIgnoreCase))
                {
                    float.TryParse(args[i + 1], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out level);
                }
            }

            return SetSessionVolume(owner, Math.Clamp(level, 0f, 1f));
        }

        if (args.Any(a => a.Equals("--sessions", StringComparison.OrdinalIgnoreCase)))
        {
            // Read-only: every session on every active render endpoint with its Windows volume.
            // Written to answer what the product cannot report about itself after it has exited:
            // which sliders are sitting on WEN's pin, and whose they are.
            DumpSessions();
            return 0;
        }

        uint pid = ResolvePid(args, out string? pidFailure);
        if (pid == 0)
        {
            Console.WriteLine(pidFailure ?? "usage: WenAudioProbe --pid <id> | --name <process name> [--seconds 2] | --sessions");
            return 2;
        }

        int seconds = ReadInt(args, "--seconds", 2);

        Console.WriteLine($"target pid {pid} ({SafeName(pid)})");

        if (args.Any(a => a.Equals("--meter", StringComparison.OrdinalIgnoreCase)))
        {
            Meter(pid, ReadInt(args, "--seconds", 3));
            return 0;
        }

        if (args.Any(a => a.Equals("--channel-test", StringComparison.OrdinalIgnoreCase)))
        {
            return ChannelTest(pid);
        }

        if (args.Any(a => a.Equals("--repair", StringComparison.OrdinalIgnoreCase)))
        {
            var target = SessionsOf(pid);
            Console.WriteLine($"sessions: {target.Count}");
            foreach (var session in target)
            {
                session.Volume?.TrySetVolume(1f, out _);
                session.Volume?.TrySetMute(false, out _);
                session.Channels?.TrySetAll(1f, out _);
            }

            Console.WriteLine($"read-back: {ReadBack(target)}  channels=[{string.Join("; ", target.Select(s => s.ChannelText))}]");
            return 0;
        }

        var format = GetDefaultFormat(out string? formatFailure);
        if (format is null)
        {
            Console.WriteLine("mix format unavailable: " + formatFailure);
            return 3;
        }

        Console.WriteLine($"device format: {format.Describe()}");

        var endpoint = ReadEndpoint(out string? endpointFailure);
        Console.WriteLine(endpoint is null
            ? "endpoint volume: unreadable (" + endpointFailure + ")"
            : $"endpoint volume: {endpoint.Value.Volume:0.00} mute={endpoint.Value.Mute}"
              + $"  id={endpoint.Value.Id}  state={endpoint.Value.State}");

        var sessions = SessionsOf(pid);
        Console.WriteLine($"sessions: {sessions.Count}");
        foreach (var session in sessions)
        {
            Console.WriteLine($"  {session.State,-8} volume={session.Volume0:0.00} mute={session.Mute} channels=[{session.ChannelText}]  {session.Id}");
        }

        if (sessions.Count == 0)
        {
            Console.WriteLine("the process has no audio session right now; play something in it first");
            return 4;
        }

        var client = ProcessLoopback.Activate(pid, out string? activationFailure);
        if (client is null)
        {
            Console.WriteLine("capture activation failed: " + activationFailure);
            return 5;
        }

        IAudioCaptureClient? capture = null;
        IAudioCaptureClient? deviceCapture = null;
        try
        {
            int hr = client.Initialize(
                StreamConst.AUDCLNT_SHAREMODE_SHARED,
                StreamConst.AUDCLNT_STREAMFLAGS_LOOPBACK,
                200 * StreamConst.HnsPerMillisecond,
                0,
                format.Raw,
                IntPtr.Zero);

            if (hr < 0)
            {
                Console.WriteLine($"capture Initialize failed: 0x{hr:X8}");
                return 6;
            }

            capture = OpenCapture(client, out hr);
            if (capture is null)
            {
                Console.WriteLine($"capture service failed: 0x{hr:X8}");
                return 6;
            }

            hr = client.Start();
            if (hr < 0)
            {
                Console.WriteLine($"capture Start failed: 0x{hr:X8}");
                return 6;
            }

            // The control: the device's own loopback is the audio that is actually about to be
            // heard, so it must go silent when the session is muted. If it does and the process
            // capture stays loud, the tap points are proven to be on opposite sides of the volume.
            var deviceClient = GetDeviceClient(out hr);
            if (deviceClient is not null)
            {
                int deviceHr = deviceClient.Initialize(
                    StreamConst.AUDCLNT_SHAREMODE_SHARED,
                    StreamConst.AUDCLNT_STREAMFLAGS_LOOPBACK,
                    200 * StreamConst.HnsPerMillisecond,
                    0,
                    format.Raw,
                    IntPtr.Zero);

                if (deviceHr >= 0)
                {
                    deviceCapture = OpenCapture(deviceClient, out _);
                    if (deviceCapture is not null && deviceClient.Start() >= 0)
                    {
                        Console.WriteLine("device loopback: open (control)");
                    }
                }

                if (deviceCapture is null)
                {
                    Console.WriteLine($"device loopback unavailable: 0x{deviceHr:X8}");
                }
            }

            Thread.Sleep(400);

            var baseline = Measure("baseline", capture, deviceCapture, format);
            if (Level(baseline) < 0.0005)
            {
                Console.WriteLine("the capture heard nothing: play audio in the target first");
                return 7;
            }

            // Everything is put back from here on, whatever happens.
            var saved = sessions.Select(s => (s.Volume, s.Volume0, s.Mute)).ToArray();

            try
            {
                // 1. The mute question: does silencing the session silence the capture?
                bool muteOk = SetMute(sessions, true);
                Console.WriteLine($"  mute read-back: {ReadBack(sessions)}{(muteOk ? string.Empty : "  (a write failed)")}");
                Thread.Sleep(200);
                Console.WriteLine($"  with mute:      {MeasureLine("process", capture, format)}");
                if (deviceCapture is not null)
                {
                    Console.WriteLine($"  with mute:      {MeasureLine("device ", deviceCapture, format)}");
                }

                SetMute(sessions, false);
                Thread.Sleep(200);
                Console.WriteLine($"  after unmute:   {MeasureLine("process", capture, format)}");

                // 3. The curve: is the capture simply the session volume as a scale factor?
                foreach (float volume in new[] { 0.5f, 0.1f, 0.01f, 0.001f, 0.0003f, 0.0001f, 0.00003f, 0f })
                {
                    bool ok = SetVolume(sessions, volume);
                    Thread.Sleep(200);
                    double level = Level(Drain(capture, format, 700));
                    double deviceLevel = deviceCapture is null ? 0 : Level(Drain(deviceCapture, format, 700));
                    Console.WriteLine(
                        $"  volume {volume:0.000}: process={Db(level),7:0.0} dBFS "
                        + $"({level / Level(baseline):0.00000}x)  device={Db(deviceLevel),7:0.0} dBFS"
                        + (ok ? string.Empty : "  (a write failed)"));
                }
            }
            finally
            {
                foreach (var (volume, original, mute) in saved)
                {
                    volume?.TrySetVolume(original, out _);
                    volume?.TrySetMute(mute, out _);
                }

                foreach (var channel in sessions.Select(s => s.Channels).Where(c => c is not null))
                {
                    channel!.TryRestore(out _);
                }
            }

            Thread.Sleep(250);
            Console.WriteLine($"  after restore:  {MeasureLine("process", capture, format)}");
            Console.WriteLine();
            Console.WriteLine("VERDICT: read the ratio column. 1.0 = the capture is pre-volume;");
            Console.WriteLine("the session volume multiplying the capture = the capture is post-volume.");
            return 0;
        }
        finally
        {
            if (deviceCapture is not null)
            {
                Marshal.ReleaseComObject(deviceCapture);
            }

            try
            {
                client.Stop();
            }
            catch
            {
                // Stopping a stream that never started is not an error worth reporting.
            }

            if (capture is not null)
            {
                Marshal.ReleaseComObject(capture);
            }

            Marshal.ReleaseComObject(client);
            format.Free();
        }
    }

    private static Reading Measure(
        string label,
        IAudioCaptureClient capture,
        IAudioCaptureClient? device,
        DeviceFormat format)
    {
        var reading = Drain(capture, format, 900);
        Console.WriteLine($"  {label,-12} process {Db(Level(reading)),7:0.0} dBFS");
        if (device is not null)
        {
            var control = Drain(device, format, 900);
            Console.WriteLine($"  {label,-12} device  {Db(Level(control)),7:0.0} dBFS");
        }

        return reading;
    }

    private static string MeasureLine(string label, IAudioCaptureClient capture, DeviceFormat format) =>
        $"{label} {Db(Level(Drain(capture, format, 700))),7:0.0} dBFS";

    private static bool SetMute(List<SessionInfo> sessions, bool mute)
    {
        bool all = true;
        foreach (var session in sessions)
        {
            if (session.Volume is null)
            {
                all = false;
                continue;
            }

            if (!session.Volume.TrySetMute(mute, out string? failure))
            {
                all = false;
                Console.WriteLine("  mute write failed: " + failure);
            }
        }

        return all;
    }

    private static bool SetVolume(List<SessionInfo> sessions, float volume)
    {
        bool all = true;
        foreach (var session in sessions)
        {
            if (session.Volume is null)
            {
                all = false;
                continue;
            }

            if (!session.Volume.TrySetVolume(volume, out string? failure))
            {
                all = false;
                Console.WriteLine("  volume write failed: " + failure);
            }
        }

        return all;
    }

    private static void Report(string label, Reading reading) =>
        Console.WriteLine(
            $"{label} frames={reading.Frames,6}  rms={Level(reading):0.000000} "
            + $"({Db(Level(reading)),7:0.0} dBFS)  peak={reading.Peak:0.000}  silent={reading.SilentShare:0.0%}");

    private static double Level(Reading reading) => reading.Frames == 0
        ? 0
        : Math.Sqrt(reading.SumSquares / (reading.Frames * reading.Channels));

    private static double Db(double level) => level > 0 ? 20.0 * Math.Log10(level) : -120.0;

    private readonly record struct Reading(long Frames, int Channels, double SumSquares, float Peak, long SilentFrames)
    {
        public double SilentShare => Frames == 0 ? 0 : (double)SilentFrames / Frames;
    }

    private static Reading Drain(IAudioCaptureClient capture, DeviceFormat format, int milliseconds)
    {
        var clock = Stopwatch.StartNew();
        float[] buffer = new float[8192];
        long frames = 0;
        long silent = 0;
        double sum = 0;
        float peak = 0;

        while (clock.ElapsedMilliseconds < milliseconds)
        {
            int hr = capture.GetNextPacketSize(out uint packet);
            if (hr < 0)
            {
                break;
            }

            if (packet == 0)
            {
                Thread.Sleep(4);
                continue;
            }

            while (packet > 0)
            {
                hr = capture.GetBuffer(out IntPtr data, out uint available, out uint flags, out _, out _);
                if (hr < 0 || available == 0)
                {
                    break;
                }

                int samples = (int)available * format.Channels;
                if ((flags & StreamConst.BUFFERFLAGS_SILENT) != 0 || data == IntPtr.Zero)
                {
                    silent += available;
                }
                else
                {
                    if (buffer.Length < samples)
                    {
                        buffer = new float[samples];
                    }

                    if (format.IsFloat && format.ContainerBits == 32)
                    {
                        Marshal.Copy(data, buffer, 0, samples);
                        for (int i = 0; i < samples; i++)
                        {
                            float value = buffer[i];
                            sum += (double)value * value;
                            if (Math.Abs(value) > peak)
                            {
                                peak = Math.Abs(value);
                            }
                        }
                    }
                    else
                    {
                        Console.WriteLine($"unsupported sample layout: {format.Describe()}");
                    }
                }

                capture.ReleaseBuffer(available);
                frames += available;

                if (capture.GetNextPacketSize(out packet) < 0)
                {
                    break;
                }
            }
        }

        return new Reading(frames, format.Channels, sum, peak, silent);
    }

    private static byte[] BuildTone(int sampleRate, double seconds, double frequency, double amplitude)
    {
        int frames = (int)(sampleRate * seconds);
        var bytes = new byte[44 + frames * 2];
        void Text(int offset, string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                bytes[offset + i] = (byte)text[i];
            }
        }

        Text(0, "RIFF");
        BitConverter.GetBytes(36 + frames * 2).CopyTo(bytes, 4);
        Text(8, "WAVEfmt ");
        BitConverter.GetBytes(16).CopyTo(bytes, 16);
        BitConverter.GetBytes((short)1).CopyTo(bytes, 20);
        BitConverter.GetBytes((short)1).CopyTo(bytes, 22);
        BitConverter.GetBytes(sampleRate).CopyTo(bytes, 24);
        BitConverter.GetBytes(sampleRate * 2).CopyTo(bytes, 28);
        BitConverter.GetBytes((short)2).CopyTo(bytes, 32);
        BitConverter.GetBytes((short)16).CopyTo(bytes, 34);
        Text(36, "data");
        BitConverter.GetBytes(frames * 2).CopyTo(bytes, 40);

        for (int i = 0; i < frames; i++)
        {
            short value = (short)(Math.Sin(2 * Math.PI * frequency * i / sampleRate) * amplitude * short.MaxValue);
            BitConverter.GetBytes(value).CopyTo(bytes, 44 + i * 2);
        }

        return bytes;
    }

    /// <summary>
    /// Puts every session's per-channel volumes back to a given level.
    /// </summary>
    /// <remarks>
    /// Written as a repair after the probe measured what the per-channel stage does: on this
    /// build, writing zero through <c>IChannelAudioVolume</c> silenced the whole endpoint and the
    /// value survived into sessions created afterwards, so the write has to be undone through the
    /// same surface rather than by restarting the applications.
    /// </remarks>
    private static void RestoreAllChannels(float level)
    {
        try
        {
            var type = Type.GetTypeFromCLSID(CoreAudioGuids.MMDeviceEnumerator);
            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type!)!;
            enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out var device);

            var managerIid = CoreAudioGuids.IAudioSessionManager2;
            device.Activate(ref managerIid, 0x17, IntPtr.Zero, out object rawManager);
            var manager = (IAudioSessionManager2)rawManager;
            manager.GetSessionEnumerator(out var sessions);
            sessions.GetCount(out int count);
            Console.WriteLine($"sessions on the default endpoint: {count}");

            for (int i = 0; i < count; i++)
            {
                sessions.GetSession(i, out var control);
                control.GetProcessId(out uint owner);

                if (control as IChannelAudioVolume is not { } channels)
                {
                    Console.WriteLine($"  pid {owner,6}  no IChannelAudioVolume");
                    continue;
                }

                channels.GetChannelCount(out uint channelCount);
                var context = Context;
                int hr = 0;
                for (uint channel = 0; channel < channelCount; channel++)
                {
                    hr = channels.SetChannelVolume(channel, level, ref context);
                }

                var read = new float[channelCount];
                for (uint channel = 0; channel < channelCount; channel++)
                {
                    channels.GetChannelVolume(channel, out float one);
                    read[channel] = one;
                }

                Console.WriteLine(
                    $"  pid {owner,6}  channels={channelCount}  set=0x{hr:X8}  "
                    + $"now=[{string.Join(",", read.Select(v => v.ToString("0.00")))}]");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("channel restore failed: " + ex.Message);
        }
    }

    /// <summary>
    /// Puts one application's session volume back to a given level.
    /// </summary>
    /// <remarks>
    /// A repair, not a measurement: it exists because a bug once left a session at the pinned
    /// near-zero level after a clean exit, and the only other way to fix that is the Windows volume
    /// mixer. Multiple sessions of the same process are all written, and the result is read back.
    /// </remarks>
    private static int SetSessionVolume(uint owner, float level)
    {
        try
        {
            var type = Type.GetTypeFromCLSID(CoreAudioGuids.MMDeviceEnumerator);
            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type!)!;
            enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out var device);

            var managerIid = CoreAudioGuids.IAudioSessionManager2;
            device.Activate(ref managerIid, 0x17, IntPtr.Zero, out object rawManager);
            var manager = (IAudioSessionManager2)rawManager;
            manager.GetSessionEnumerator(out var sessions);
            sessions.GetCount(out int count);

            int changed = 0;
            for (int i = 0; i < count; i++)
            {
                sessions.GetSession(i, out var control);
                control.GetProcessId(out uint pid);
                if (owner != 0 && pid != owner)
                {
                    continue;
                }

                if (control as ISimpleAudioVolume is not { } simple)
                {
                    continue;
                }

                var context = Context;
                simple.SetMasterVolume(level, ref context);
                simple.GetMasterVolume(out float now);
                simple.GetMute(out bool mute);
                Console.WriteLine($"  pid {pid,6}  volume={now:0.####}  mute={mute}");
                changed++;
            }

            Console.WriteLine($"set {changed} session(s) to {level:0.####}");
            return changed > 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine("set-volume failed: " + ex.Message);
            return 1;
        }
    }

    /// <summary>
    /// Asks one question: is the per-channel volume stage before or after the capture tap?
    /// </summary>
    /// <remarks>
    /// It matters because a stage after the tap would let the original be made inaudible without
    /// touching the session volume the user sees in the Windows mixer. The measurement restores
    /// every channel volume it writes, including when it fails.
    /// </remarks>
    private static int ChannelTest(uint pid)
    {
        var format = GetDefaultFormat(out string? formatFailure);
        if (format is null)
        {
            Console.WriteLine("mix format unavailable: " + formatFailure);
            return 3;
        }

        var sessions = SessionsOf(pid);
        Console.WriteLine($"sessions: {sessions.Count}  channels=[{string.Join("; ", sessions.Select(s => s.ChannelText))}]");
        if (sessions.Count == 0)
        {
            Console.WriteLine("the process has no audio session right now");
            return 4;
        }

        var processClient = ProcessLoopback.Activate(pid, out string? activationFailure);
        if (processClient is null)
        {
            Console.WriteLine("capture activation failed: " + activationFailure);
            return 5;
        }

        var deviceClient = GetDeviceClient(out _);
        if (deviceClient is null)
        {
            Console.WriteLine("device client unavailable");
            return 5;
        }

        IAudioCaptureClient? process = null;
        IAudioCaptureClient? device = null;

        try
        {
            int hr = processClient.Initialize(StreamConst.AUDCLNT_SHAREMODE_SHARED,
                StreamConst.AUDCLNT_STREAMFLAGS_LOOPBACK,
                200 * StreamConst.HnsPerMillisecond, 0, format.Raw, IntPtr.Zero);
            if (hr < 0)
            {
                Console.WriteLine($"process Initialize 0x{hr:X8}");
                return 6;
            }

            process = OpenCapture(processClient, out hr);
            if (process is null || processClient.Start() < 0)
            {
                Console.WriteLine($"process start 0x{hr:X8}");
                return 6;
            }

            hr = deviceClient.Initialize(StreamConst.AUDCLNT_SHAREMODE_SHARED,
                StreamConst.AUDCLNT_STREAMFLAGS_LOOPBACK,
                200 * StreamConst.HnsPerMillisecond, 0, format.Raw, IntPtr.Zero);
            if (hr < 0)
            {
                Console.WriteLine($"device Initialize 0x{hr:X8}");
                return 6;
            }

            device = OpenCapture(deviceClient, out hr);
            if (device is null || deviceClient.Start() < 0)
            {
                Console.WriteLine($"device start 0x{hr:X8}");
                return 6;
            }

            Thread.Sleep(400);

            Console.WriteLine($"baseline    process {Db(Level(Drain(process, format, 800))),7:0.0} dBFS"
                + $"   device {Db(Level(Drain(device, format, 800))),7:0.0} dBFS");

            var writers = sessions.Select(s => s.Channels).Where(c => c is not null).Cast<ChannelWriter>().ToList();
            try
            {
                foreach (var writer in writers)
                {
                    if (!writer.TrySetAll(0f, out string? failure))
                    {
                        Console.WriteLine("  channel write failed: " + failure);
                    }
                }

                // Let the 200 ms capture buffer turn over completely before measuring, otherwise the
                // window still carries audio from before the write and the result is ambiguous.
                Thread.Sleep(1200);
                Drain(device, format, 400);
                Drain(process, format, 400);
                var quietDevice = Drain(device, format, 800);
                var quietProcess = Drain(process, format, 800);
                Console.WriteLine($"channels 0  process {Db(Level(quietProcess)),7:0.0} dBFS"
                    + $"   device {Db(Level(quietDevice)),7:0.0} dBFS");

                Console.WriteLine();
                Console.WriteLine("VERDICT");
                if (Level(quietDevice) < 0.0005 && Level(quietProcess) > 0.0005)
                {
                    Console.WriteLine("  the channel stage is AFTER the tap: the original can be silenced without");
                    Console.WriteLine("  touching the session volume the user sees.");
                }
                else if (Level(quietDevice) < 0.0005)
                {
                    Console.WriteLine("  the channel stage is BEFORE the tap too: silencing it also silences the capture.");
                }
                else
                {
                    Console.WriteLine("  the channel volume did not silence the device: the test proves nothing.");
                }
            }
            finally
            {
                foreach (var writer in writers)
                {
                    writer.TryRestore(out _);
                }
            }

            Thread.Sleep(250);
            Console.WriteLine($"restored    process {Db(Level(Drain(process, format, 800))),7:0.0} dBFS"
                + $"   device {Db(Level(Drain(device, format, 800))),7:0.0} dBFS");

            return 0;
        }
        finally
        {
            try
            {
                processClient.Stop();
            }
            catch
            {
            }

            try
            {
                deviceClient?.Stop();
            }
            catch
            {
            }

            if (process is not null)
            {
                Marshal.ReleaseComObject(process);
            }

            if (device is not null)
            {
                Marshal.ReleaseComObject(device);
            }

            Marshal.ReleaseComObject(processClient);
            if (deviceClient is not null)
            {
                Marshal.ReleaseComObject(deviceClient);
            }

            format.Free();
        }
    }

    private static void Meter(uint pid, int seconds)
    {
        IAudioMeterInformation? endpoint = null;
        var sessions = new List<IAudioMeterInformation>();

        try
        {
            var type = Type.GetTypeFromCLSID(CoreAudioGuids.MMDeviceEnumerator);
            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type!)!;
            enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out var device);

            var endpointIid = new Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064");
            device.Activate(ref endpointIid, 0x17, IntPtr.Zero, out object rawEndpoint);
            endpoint = rawEndpoint as IAudioMeterInformation;

            var managerIid = CoreAudioGuids.IAudioSessionManager2;
            device.Activate(ref managerIid, 0x17, IntPtr.Zero, out object rawManager);
            var manager = (IAudioSessionManager2)rawManager;
            manager.GetSessionEnumerator(out var list);
            list.GetCount(out int count);

            for (int i = 0; i < count; i++)
            {
                list.GetSession(i, out var control);
                control.GetProcessId(out uint owner);
                if (owner != pid)
                {
                    continue;
                }

                if (control as IAudioMeterInformation is { } meter)
                {
                    sessions.Add(meter);
                }
            }

            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < seconds * 1000)
            {
                var parts = sessions.Select(m => m.GetPeakValue().ToString("0.0000"));
                Console.WriteLine(
                    $"endpoint {(endpoint is null ? "n/a" : endpoint.GetPeakValue().ToString("0.0000"))}"
                    + $"   session [{string.Join(", ", parts)}]");
                Thread.Sleep(200);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("meter failed: " + ex.Message);
        }
    }

    private static (float Volume, bool Mute, string Id, DeviceState State)? ReadEndpoint(out string? failure)
    {
        failure = null;

        try
        {
            var type = Type.GetTypeFromCLSID(CoreAudioGuids.MMDeviceEnumerator);
            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type!)!;
            try
            {
                enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out var device);
                try
                {
                    var iid = CoreAudioGuids.IAudioEndpointVolume;
                    device.Activate(ref iid, 0x17, IntPtr.Zero, out object raw);
                    var volume = (IAudioEndpointVolume)raw;
                    try
                    {
                        volume.GetMasterVolumeLevelScalar(out float level);
                        volume.GetMute(out bool mute);
                        device.GetId(out string id);
                        device.GetState(out DeviceState state);
                        return (level, mute, id, state);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(volume);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(device);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
        catch (Exception ex)
        {
            failure = ex.Message;
            return null;
        }
    }

    private static IAudioCaptureClient? OpenCapture(IAudioClient client, out int hr)
    {
        var captureIid = StreamConst.IID_IAudioCaptureClient;
        hr = client.GetService(ref captureIid, out IntPtr raw);
        if (hr < 0 || raw == IntPtr.Zero)
        {
            return null;
        }

        var capture = (IAudioCaptureClient)Marshal.GetObjectForIUnknown(raw);
        Marshal.Release(raw);
        return capture;
    }

    private static IAudioClient? GetDeviceClient(out int hr)
    {
        hr = unchecked((int)0x80004005);

        try
        {
            var type = Type.GetTypeFromCLSID(CoreAudioGuids.MMDeviceEnumerator);
            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type!)!;
            try
            {
                enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out var device);
                try
                {
                    var iid = StreamConst.IID_IAudioClient;
                    device.Activate(ref iid, 0x17, IntPtr.Zero, out object raw);
                    hr = 0;
                    return (IAudioClient)raw;
                }
                finally
                {
                    Marshal.ReleaseComObject(device);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("device client failed: " + ex.Message);
            return null;
        }
    }

    private static string ReadBack(List<SessionInfo> sessions)
    {
        var parts = new List<string>(sessions.Count);
        foreach (var session in sessions)
        {
            parts.Add(session.Volume is not null && session.Volume.TryRead(out float volume, out bool mute)
                ? $"volume={volume:0.00} mute={mute}"
                : "unreadable");
        }

        return string.Join("; ", parts);
    }

    // ------------------------------------------------------------------
    // Sessions
    // ------------------------------------------------------------------

    private sealed record SessionInfo(
        string Id,
        AudioSessionStateKind State,
        float Volume0,
        bool Mute,
        VolumeWriter? Volume,
        ChannelWriter? Channels)
    {
        public string ChannelText => Channels is null
            ? "n/a"
            : string.Join(",", Channels.Original.Select(v => v.ToString("0.00")));
    }

    /// <summary>Per-channel volume of one session, with the values to put back.</summary>
    private sealed class ChannelWriter
    {
        private readonly IChannelAudioVolume _volume;
        private readonly uint _count;

        public ChannelWriter(IChannelAudioVolume volume, uint count, float[] original)
        {
            _volume = volume;
            _count = count;
            Original = original;
        }

        public float[] Original { get; }

        public bool TrySetAll(float level, out string? failure)
        {
            failure = null;

            try
            {
                var context = Context;
                for (uint channel = 0; channel < _count; channel++)
                {
                    int hr = _volume.SetChannelVolume(channel, level, ref context);
                    if (hr < 0)
                    {
                        failure = $"channel {channel}: 0x{hr:X8}";
                        return false;
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                failure = ex.Message;
                return false;
            }
        }

        public bool TryRestore(out string? failure)
        {
            failure = null;

            try
            {
                var context = Context;
                for (uint channel = 0; channel < _count && channel < Original.Length; channel++)
                {
                    int hr = _volume.SetChannelVolume(channel, Original[channel], ref context);
                    if (hr < 0)
                    {
                        failure = $"channel {channel}: 0x{hr:X8}";
                        return false;
                    }
                }

                return true;
            }
            catch (Exception ex)
            {
                failure = ex.Message;
                return false;
            }
        }
    }


    /// <summary>Runs a session control's writes, remembering what was there before.</summary>
    private sealed class VolumeWriter
    {
        private readonly ISimpleAudioVolume _volume;

        public VolumeWriter(ISimpleAudioVolume volume) => _volume = volume;

        public bool TrySetMute(bool mute, out string? failure)
        {
            failure = null;
            try
            {
                var context = Context;
                _volume.SetMute(mute, ref context);
                return true;
            }
            catch (Exception ex)
            {
                failure = ex.Message;
                return false;
            }
        }

        public bool TrySetVolume(float volume, out string? failure)
        {
            failure = null;
            try
            {
                var context = Context;
                _volume.SetMasterVolume(volume, ref context);
                return true;
            }
            catch (Exception ex)
            {
                failure = ex.Message;
                return false;
            }
        }

        public bool TryRead(out float volume, out bool mute)
        {
            volume = 1f;
            mute = false;

            try
            {
                _volume.GetMasterVolume(out volume);
                _volume.GetMute(out mute);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Prints every audio session on every active render endpoint, once, writing nothing.
    /// </summary>
    /// <remarks>
    /// <c>--sessions</c>. A pin is a real Windows volume of 0.01%, so it is indistinguishable from a
    /// user's decision in the mixer at a glance and there is no API that says who wrote it. This
    /// dump is how a run is judged after the fact: the level, the decibels it means, and the
    /// process that owns it, for every endpoint at once.
    /// </remarks>
    private static void DumpSessions()
    {
        var type = Type.GetTypeFromCLSID(CoreAudioGuids.MMDeviceEnumerator);
        if (type is null)
        {
            Console.WriteLine("MMDeviceEnumerator is not registered");
            return;
        }

        var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
        enumerator.EnumAudioEndpoints(EDataFlow.eRender, DeviceState.Active, out var devices);
        devices.GetCount(out int deviceCount);
        Console.WriteLine($"active render endpoints: {deviceCount}");

        for (int d = 0; d < deviceCount; d++)
        {
            devices.Item(d, out var device);
            device.GetId(out string deviceId);
            Console.WriteLine($"endpoint {d}: {deviceId}");

            var managerIid = CoreAudioGuids.IAudioSessionManager2;
            device.Activate(ref managerIid, 0x17, IntPtr.Zero, out object raw);
            var manager = (IAudioSessionManager2)raw;

            manager.GetSessionEnumerator(out var sessions);
            sessions.GetCount(out int count);
            Console.WriteLine($"  sessions: {count}");

            for (int i = 0; i < count; i++)
            {
                sessions.GetSession(i, out var control);
                control.GetProcessId(out uint owner);
                control.GetState(out var state);

                float volume = 1f;
                bool mute = false;
                if (control as ISimpleAudioVolume is { } simple)
                {
                    simple.GetMasterVolume(out volume);
                    simple.GetMute(out mute);
                }

                double db = volume > 0f ? 20.0 * Math.Log10(volume) : double.NegativeInfinity;
                string level = double.IsNegativeInfinity(db) ? "  -inf dB" : $"{db,7:0.0} dB";
                Console.WriteLine($"    pid {owner,6} {SafeName(owner),-34} {state,-9} {volume:0.00000} {level} mute={mute}");
            }

            Marshal.ReleaseComObject(sessions);
        }
    }

    private static List<SessionInfo> SessionsOf(uint pid)
    {        var found = new List<SessionInfo>();

        try
        {
            var type = Type.GetTypeFromCLSID(CoreAudioGuids.MMDeviceEnumerator);
            if (type is null)
            {
                return found;
            }

            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
            try
            {
                enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out var device);
                try
                {
                    var managerIid = CoreAudioGuids.IAudioSessionManager2;
                    device.Activate(ref managerIid, 0x17, IntPtr.Zero, out object raw);
                    var manager = (IAudioSessionManager2)raw;

                    manager.GetSessionEnumerator(out var sessions);
                    try
                    {
                        sessions.GetCount(out int count);
                        for (int i = 0; i < count; i++)
                        {
                            sessions.GetSession(i, out var control);

                            // Not released here: the ISimpleAudioVolume the probe writes through is
                            // the same COM object, and releasing the control would separate the
                            // writer from its underlying RCW before the measurement runs. The
                            // process is short-lived; finalizers handle the rest.
                            control.GetProcessId(out uint owner);
                            if (owner != pid)
                            {
                                continue;
                            }

                            control.GetState(out var state);
                            control.GetSessionInstanceIdentifier(out string id);

                            var simple = control as ISimpleAudioVolume;
                            float volume = 1f;
                            bool mute = false;
                            if (simple is not null)
                            {
                                simple.GetMasterVolume(out volume);
                                simple.GetMute(out mute);
                            }

                            ChannelWriter? channelWriter = null;
                            if (control as IChannelAudioVolume is { } channelVolume)
                            {
                                channelVolume.GetChannelCount(out uint channels);
                                if (channels > 0 && channels <= 64)
                                {
                                    var levels = new float[channels];
                                    bool readable = true;
                                    for (uint channel = 0; channel < channels; channel++)
                                    {
                                        if (channelVolume.GetChannelVolume(channel, out float one) < 0)
                                        {
                                            readable = false;
                                            break;
                                        }

                                        levels[channel] = one;
                                    }

                                    if (readable)
                                    {
                                        channelWriter = new ChannelWriter(channelVolume, channels, levels);
                                    }
                                }
                            }

                            found.Add(new SessionInfo(
                                id ?? string.Empty,
                                state,
                                volume,
                                mute,
                                simple is null ? null : new VolumeWriter(simple),
                                channelWriter));
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(sessions);
                    }

                    Marshal.ReleaseComObject(manager);
                }
                finally
                {
                    Marshal.ReleaseComObject(device);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("session enumeration failed: " + ex.Message);
        }

        return found;
    }

    // ------------------------------------------------------------------
    // Device format
    // ------------------------------------------------------------------

    private static DeviceFormat? GetDefaultFormat(out string? failure)
    {
        failure = null;

        try
        {
            var type = Type.GetTypeFromCLSID(CoreAudioGuids.MMDeviceEnumerator);
            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type!)!;
            try
            {
                enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out var device);
                try
                {
                    var iid = StreamConst.IID_IAudioClient;
                    device.Activate(ref iid, 0x17, IntPtr.Zero, out object raw);
                    var client = (IAudioClient)raw;
                    try
                    {
                        int hr = client.GetMixFormat(out IntPtr ptr);
                        if (hr < 0 || ptr == IntPtr.Zero)
                        {
                            failure = $"GetMixFormat 0x{hr:X8}";
                            return null;
                        }

                        try
                        {
                            return DeviceFormat.FromPtr(ptr);
                        }
                        finally
                        {
                            Marshal.FreeCoTaskMem(ptr);
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(client);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(device);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
        catch (Exception ex)
        {
            failure = ex.Message;
            return null;
        }
    }

    // ------------------------------------------------------------------
    // Arguments
    // ------------------------------------------------------------------

    private static uint ResolvePid(string[] args, out string? failure)
    {
        failure = null;

        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--pid", StringComparison.OrdinalIgnoreCase)
                && uint.TryParse(args[i + 1], out uint pid))
            {
                return pid;
            }
        }

        for (int i = 0; i < args.Length - 1; i++)
        {
            if (!args[i].Equals("--name", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string name = args[i + 1];
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^4];
            }

            var matches = Process.GetProcessesByName(name);
            if (matches.Length == 0)
            {
                failure = $"no running process named '{name}'";
                return 0;
            }

            // The one that owns an audio session is the one worth probing.
            foreach (var process in matches)
            {
                if (SessionsOf((uint)process.Id).Count > 0)
                {
                    return (uint)process.Id;
                }
            }

            failure = $"'{name}' is running but owns no audio session";
            return 0;
        }

        return 0;
    }

    private static int ReadInt(string[] args, string name, int fallback)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(args[i + 1], out int value))
            {
                return value;
            }
        }

        return fallback;
    }

    private static string SafeName(uint pid)
    {
        try
        {
            return Process.GetProcessById((int)pid).ProcessName;
        }
        catch
        {
            return "?";
        }
    }
}



