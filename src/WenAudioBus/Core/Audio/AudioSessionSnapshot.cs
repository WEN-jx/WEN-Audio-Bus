using System.Diagnostics;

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
    };
}

/// <summary>
/// Resolves the minimum process facts needed to build an application identity.
/// Every step is best-effort: elevated or protected processes may refuse to
/// reveal their module path, and a process may exit between two calls.
/// </summary>
internal static class ProcessFacts
{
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
}
