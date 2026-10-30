using WenAudioBus.Core.Audio;
using WenAudioBus.Core.Audio.Wasapi;

namespace WenBusVerify;

/// <summary>
/// Reads every capture device's own meter, so "the waveform is empty" can be told apart from
/// "the device has no meter" and from "the device is silent".
/// </summary>
/// <remarks>
/// The product draws an input's waveform from its own shared-mode capture stream, because the
/// endpoint's meter reads zero on a capture device nobody is listening to. When that picture is a
/// dashed line, the cause is one of three things — no device, a device that cannot be opened in
/// the shared mix format, or a device that really is quiet — and they are indistinguishable from
/// the picture. This prints which one it is.
/// </remarks>
internal static class MeterProbe
{
    public static int Run()
    {
        IMMDeviceEnumerator enumerator;

        try
        {
            var type = Type.GetTypeFromCLSID(CoreAudioGuids.MMDeviceEnumerator);
            if (type is null)
            {
                Console.WriteLine("MMDeviceEnumerator CLSID could not be resolved.");
                return 1;
            }

            enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"enumerator: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }

        var devices = InputDeviceList.Enumerate(enumerator, InputDeviceList.DefaultId(enumerator));
        Console.WriteLine($"capture devices: {devices.Count}");

        foreach (var device in devices)
        {
            string? failure = null;
            var meter = device.IsPresent ? MeterStream.Open(device.Id, out failure) : null;

            if (meter is null)
            {
                Console.WriteLine($"{device.Name,-42} state={device.State,-11} meter=none ({failure ?? "not present"})");
                continue;
            }

            float loudest = 0f;
            bool read = false;

            for (int i = 0; i < 20; i++)
            {
                if (meter.TryReadPeak(out float peak))
                {
                    read = true;
                    loudest = Math.Max(loudest, peak);
                }

                Thread.Sleep(40);
            }

            Console.WriteLine($"{device.Name,-42} state={device.State,-11} meter=ok read={read} peak={loudest:0.0000}");
            meter.Dispose();
        }

        return 0;
    }
}
