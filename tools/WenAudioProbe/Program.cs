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

    private static int Main(string[] args)
    {
        uint pid = ResolvePid(args, out string? pidFailure);
        if (pid == 0)
        {
            Console.WriteLine(pidFailure ?? "usage: WenAudioProbe --pid <id> | --name <process name> [--seconds 2]");
            return 2;
        }

        int seconds = ReadInt(args, "--seconds", 2);

        Console.WriteLine($"target pid {pid} ({SafeName(pid)})");

        var format = GetDefaultFormat(out string? formatFailure);
        if (format is null)
        {
            Console.WriteLine("mix format unavailable: " + formatFailure);
            return 3;
        }

        Console.WriteLine($"device format: {format.Describe()}");

        var sessions = SessionsOf(pid);
        Console.WriteLine($"sessions: {sessions.Count}");
        foreach (var session in sessions)
        {
            Console.WriteLine($"  {session.State,-8} volume={session.Volume0:0.00} mute={session.Mute}  {session.Id}");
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

                // 2. The curve: is the capture simply the session volume as a scale factor?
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
        VolumeWriter? Volume);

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

    private static List<SessionInfo> SessionsOf(uint pid)
    {
        var found = new List<SessionInfo>();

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

                            found.Add(new SessionInfo(
                                id ?? string.Empty,
                                state,
                                volume,
                                mute,
                                simple is null ? null : new VolumeWriter(simple)));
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
