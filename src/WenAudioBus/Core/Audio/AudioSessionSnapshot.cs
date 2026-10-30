using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace WenAudioBus.Core.Audio;

/// <summary>
/// An immutable observation of one Windows audio session at a point in time.
/// This is raw Discovery output only — it carries no control surface.
/// </summary>
/// <remarks>
/// M2 scope: read-only. <see cref="ProcessId"/> is recorded for diagnostics and
/// for grouping sessions that belong to the same process instance; it is NOT
/// used as a long-lived application identity (see AudioAppRegistry).
/// </remarks>
internal sealed class AudioSessionSnapshot
{
    /// <summary>Per-instance session id (GetSessionInstanceIdentifier). Unique per session instance.</summary>
    public required string InstanceId { get; init; }

    /// <summary>Session id (GetSessionIdentifier). More stable than the instance id, used only as a key fallback.</summary>
    public required string SessionId { get; init; }

    public required uint ProcessId { get; init; }

    public required AudioSessionStateKind State { get; init; }

    /// <summary>Endpoint id of the render device this session lives on (diagnostic only).</summary>
    public required string DeviceId { get; init; }

    public bool IsSystemSounds { get; init; }

    /// <summary>Session display name reported by Core Audio. Often empty for Win32 apps.</summary>
    public string? SessionDisplayName { get; init; }

    // --- Resolved once per session instance, then carried forward ---
    public string? ExecutablePath { get; init; }
    public string? ProcessName { get; init; }
    public string? FileDescription { get; init; }

    // --- M3: observed per-session volume / mute (Control Plane, read side) ---
    /// <summary>Observed session volume in [0, 1]. Always 1 when unavailable.</summary>
    public float Volume { get; init; } = 1f;

    /// <summary>Observed session mute state. Always false when unavailable.</summary>
    public bool Mute { get; init; }

    /// <summary>True when this session exposes ISimpleAudioVolume.</summary>
    public bool VolumeAvailable { get; init; }

    public AudioSessionSnapshot WithState(AudioSessionStateKind state) => new()
    {
        InstanceId = InstanceId,
        SessionId = SessionId,
        ProcessId = ProcessId,
        State = state,
        DeviceId = DeviceId,
        IsSystemSounds = IsSystemSounds,
        SessionDisplayName = SessionDisplayName,
        ExecutablePath = ExecutablePath,
        ProcessName = ProcessName,
        FileDescription = FileDescription,
        Volume = Volume,
        Mute = Mute,
        VolumeAvailable = VolumeAvailable,
    };

    /// <summary>
    /// Applies a successfully read volume/mute. A successful read implies the
    /// session really does expose volume control, so availability becomes true.
    /// </summary>
    public AudioSessionSnapshot WithVolume(float volume, bool mute) => new()
    {
        InstanceId = InstanceId,
        SessionId = SessionId,
        ProcessId = ProcessId,
        State = State,
        DeviceId = DeviceId,
        IsSystemSounds = IsSystemSounds,
        SessionDisplayName = SessionDisplayName,
        ExecutablePath = ExecutablePath,
        ProcessName = ProcessName,
        FileDescription = FileDescription,
        Volume = volume,
        Mute = mute,
        VolumeAvailable = true,
    };
}

/// <summary>
/// Resolves the minimum process facts needed to build an application identity.
/// Every step is best-effort: elevated or protected processes may refuse to
/// reveal their module path, and a process may exit between two calls.
/// </summary>
internal static class ProcessFacts
{
    /// <summary>The right that is enough to ask a process for its own file name.</summary>
    private const uint QueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    public static (string? ExecutablePath, string? ProcessName, string? FileDescription) Resolve(uint processId)
    {
        if (processId == 0)
        {
            return (null, null, null);
        }

        try
        {
            using var process = Process.GetProcessById((int)processId);

            string? executablePath = null;
            try
            {
                executablePath = process.MainModule?.FileName;
            }
            catch
            {
                // Access denied (elevated / protected process). Best-effort only.
            }

            // A game client that ships its own anti-cheat refuses the module list to anything but
            // itself - it is why a channel used to fall back to a speaker. The path of the
            // executable is a much smaller secret than its modules and is answered under the
            // limited-information right, so the icon can still be the application's own.
            executablePath ??= ImagePath(processId);

            string? processName = null;
            try
            {
                processName = process.ProcessName;
            }
            catch
            {
            }

            string? description = null;
            if (!string.IsNullOrEmpty(executablePath))
            {
                try
                {
                    description = FileVersionInfo.GetVersionInfo(executablePath).FileDescription;
                    if (string.IsNullOrWhiteSpace(description))
                    {
                        description = null;
                    }
                }
                catch
                {
                }
            }

            return (executablePath, processName, description);
        }
        catch
        {
            // Process already gone.
            return (null, null, null);
        }
    }

    /// <summary>
    /// The full path of a process's executable, asked through a handle opened for the smallest
    /// right that answers it.
    /// </summary>
    private static string? ImagePath(uint processId)
    {
        var handle = OpenProcess(QueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var buffer = new StringBuilder(1024);
            var length = buffer.Capacity;

            return QueryFullProcessImageName(handle, 0, buffer, ref length) && length > 0
                ? buffer.ToString(0, length)
                : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }
}
