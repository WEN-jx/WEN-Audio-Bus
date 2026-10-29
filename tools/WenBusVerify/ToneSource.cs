using System.Diagnostics;

namespace WenBusVerify;

/// <summary>
/// A process that plays a tone, so the product has a real session to capture.
/// </summary>
/// <remarks>
/// <para>
/// Idle, the product keeps no audio thread and loads no real-time library - that is what being
/// idle means, and it is why one of the checks had to be reported as blocked for weeks. With
/// something playing there is a session to meter and carry, and the capture path is real.
/// </para>
/// <para>
/// The tone comes from WenAudioProbe, the instrument that has been playing test tones against this
/// product since V3-0: winmm in its own process, so what the product sees is an ordinary
/// application outputting sound, not a special case built for the test. It is quiet (0.08 of full
/// scale) and it stops when this object is disposed.
/// </para>
/// </remarks>
internal sealed class ToneSource : IDisposable
{
    private const double Level = 0.08;

    private readonly Process _process;
    private bool _disposed;

    private ToneSource(Process process) => _process = process;

    public int Id => _process.Id;

    /// <summary>Starts a tone for <paramref name="seconds"/>; the process exits by itself after that.</summary>
    public static ToneSource? Start(VerifyContext ctx, int seconds, out string? failure)
    {
        failure = null;

        var executable = FindProbe(ctx);
        if (executable is null)
        {
            failure = "WenAudioProbe was not built, so no tone could be played";
            return null;
        }

        try
        {
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(executable)!,
            };

            start.ArgumentList.Add("--tone");
            start.ArgumentList.Add(seconds.ToString());

            var process = Process.Start(start);
            if (process is null)
            {
                failure = "the tone process could not be started";
                return null;
            }

            return new ToneSource(process);
        }
        catch (Exception ex)
        {
            failure = $"{ex.GetType().Name}: {ex.Message}";
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(3000);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already gone.
        }

        _process.Dispose();
    }

    /// <summary>Says how loud the tone is, for an evidence line that means something.</summary>
    public static string Description => $"a {Level:P0} 440 Hz tone in its own process";

    private static string? FindProbe(VerifyContext ctx)
    {
        var root = Path.GetFullPath(Path.Combine(ctx.RepoRoot, "tools", "WenAudioProbe", "bin"));

        if (!Directory.Exists(root))
        {
            return null;
        }

        return Directory
            .EnumerateFiles(root, "WenAudioProbe.exe", SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }
}
