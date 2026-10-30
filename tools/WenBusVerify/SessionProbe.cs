using System.Diagnostics;
using System.Windows.Threading;
using WenAudioBus.Core;
using WenAudioBus.Core.Audio;

namespace WenBusVerify;

/// <summary>
/// Reads, and only reads, what Windows is handing out for audio sessions right now.
/// </summary>
/// <remarks>
/// <para>
/// The takeover question is not "does the product work" but "can this application be taken
/// over": a session whose volume Windows does not hand out cannot be pinned near silence, so
/// the original keeps playing alongside the processed copy and the plugin appears to do
/// nothing. Nothing on a screen answers that - a fact about the machine does.
/// </para>
/// <para>
/// Every write below is avoided on purpose: this mode changes no volume, mutes nothing and
/// opens no window. It exists so the question can be answered without asking the user to click
/// through anything.
/// </para>
/// </remarks>
internal static class SessionProbe
{
    public static int Run()
    {
        var thread = new Thread(Read);
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return 0;
    }

    private static void Read()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var finished = new ManualResetEventSlim(false);

        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                Report(dispatcher);
            }
            finally
            {
                finished.Set();
                dispatcher.InvokeShutdown();
            }
        }));

        Dispatcher.Run();
        finished.Wait();
    }

    private static void Report(Dispatcher dispatcher)
    {
        using var discovery = new AudioSessionDiscovery(dispatcher);
        discovery.Start();
        Pump(dispatcher, TimeSpan.FromMilliseconds(600));

        var sessions = discovery.Snapshot().ToList();

        Console.WriteLine();
        Console.WriteLine("sessions Windows is handing out right now (read-only)");
        Console.WriteLine("---------------------------------------------------------------");

        var rows = new List<(string App, uint Pid, string Volume, string Mute, string Available)>();

        foreach (var session in sessions)
        {
            var app = ProcessName(session.ProcessId);
            rows.Add((
                app,
                session.ProcessId,
                session.Volume.ToString("0.###"),
                session.Mute ? "muted" : "-",
                session.VolumeAvailable ? "yes" : "NO"));
        }

        foreach (var row in rows.OrderBy(r => r.App, StringComparer.Ordinal))
        {
            Console.WriteLine($"  {row.App,-24} pid {row.Pid,-8} volume {row.Volume,-6} "
                              + $"mute {row.Mute,-6} writable {row.Available}");
        }

        var total = rows.Count;
        var writable = rows.Count(r => r.Available == "yes");
        var apps = rows.Select(r => (r.App, r.Pid)).Distinct().Count();

        Console.WriteLine();
        Console.WriteLine($"  sessions {total}, applications {apps}, writable {writable}, "
                          + $"not writable {total - writable}");
        Console.WriteLine();
        Console.WriteLine("  an application with no row here is not producing an audio session at all:");
        Console.WriteLine("  it is either not playing, or it holds the device in exclusive mode, and");
        Console.WriteLine("  neither case can be carried.");
        Console.WriteLine();
    }

    private static string ProcessName(uint processId)
    {
        if (processId == 0)
        {
            return "(system sounds)";
        }

        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName;
        }
        catch (Exception)
        {
            return $"(pid {processId})";
        }
    }

    private static void Pump(Dispatcher dispatcher, TimeSpan duration)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Send, dispatcher) { Interval = duration };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
        };
        timer.Start();
        Dispatcher.Run();
    }
}
