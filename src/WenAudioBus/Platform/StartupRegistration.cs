using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace WenAudioBus.Platform;

/// <summary>
/// Registers WEN to start when the current user signs in.
/// </summary>
/// <remarks>
/// <para>
/// This uses the user's own Startup folder and a plain shortcut — the mechanism
/// Windows documents for exactly this purpose. It needs no administrator rights,
/// creates no service, no scheduled task, no driver and no registry entry, and
/// it cannot affect another program's startup.
/// </para>
/// <para>
/// Only one file is ever written or deleted, and only when its name matches
/// WEN's own shortcut inside the Startup folder, so a disable can never remove
/// something the user put there.
/// </para>
/// <para>
/// The shortcut is created through <c>IShellLink</c> directly, keeping the
/// project's rule of hand-written COM with no third-party dependency.
/// </para>
/// </remarks>
internal static class StartupRegistration
{
    /// <summary>Name of WEN's shortcut inside the Startup folder.</summary>
    public const string ShortcutFileName = "WEN Audio Bus.lnk";

    /// <summary>Full path of the shortcut WEN owns.</summary>
    public static string ShortcutPath => Path.Combine(StartupFolder, ShortcutFileName);

    private static string StartupFolder =>
        Environment.GetFolderPath(Environment.SpecialFolder.Startup);

    /// <summary>Executable the shortcut should point at.</summary>
    private static string? ExecutablePath => Environment.ProcessPath;

    /// <summary>
    /// True when WEN's shortcut exists in the Startup folder and points at the
    /// running executable.
    /// </summary>
    public static bool IsEnabled()
    {
        var path = ShortcutPath;
        if (!File.Exists(path))
        {
            return false;
        }

        // The shortcut may exist from an earlier install at a different path.
        // If the target can be read and is stale, this reports "not enabled" so
        // the next enable repairs it rather than leaving a broken entry.
        if (TryReadTarget(path, out var target) && !string.IsNullOrEmpty(target))
        {
            var current = ExecutablePath;
            if (!string.IsNullOrEmpty(current)
                && !string.Equals(Path.GetFullPath(target), Path.GetFullPath(current), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Creates or repairs the shortcut. Reports why on failure.</summary>
    public static bool Enable(out string? error)
    {
        error = null;

        var target = ExecutablePath;
        if (string.IsNullOrEmpty(target))
        {
            error = "the running executable path could not be determined";
            return false;
        }

        var folder = StartupFolder;
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            error = "the per-user Startup folder was not found";
            return false;
        }

        object? link = null;

        try
        {
            link = new ShellLink();

            var shellLink = (IShellLinkW)link;
            shellLink.SetPath(target);
            shellLink.SetWorkingDirectory(Path.GetDirectoryName(target) ?? string.Empty);
            shellLink.SetDescription("WEN Audio Bus — resident volume mixer");
            shellLink.SetIconLocation(target, 0);

            ((IPersistFile)link).Save(ShortcutPath, true);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ": " + ex.Message;
            return false;
        }
        finally
        {
            if (link is not null)
            {
                try
                {
                    Marshal.FinalReleaseComObject(link);
                }
                catch
                {
                }
            }
        }
    }

    /// <summary>
    /// Removes WEN's own shortcut. Never touches anything else in the folder.
    /// </summary>
    public static bool Disable(out string? error)
    {
        error = null;

        var path = ShortcutPath;

        // Guard: this method may only ever remove the single file WEN owns.
        if (!string.Equals(Path.GetFileName(path), ShortcutFileName, StringComparison.Ordinal))
        {
            error = "refusing to remove a file that is not WEN's own shortcut";
            return false;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ": " + ex.Message;
            return false;
        }
    }

    /// <summary>Reads the target path out of a shortcut.</summary>
    private static bool TryReadTarget(string path, out string? target)
    {
        target = null;
        object? link = null;

        try
        {
            link = new ShellLink();
            var shellLink = (IShellLinkW)link;

            // Resolve first so a shortcut whose target moved still reports where
            // it actually points.
            shellLink.Resolve(IntPtr.Zero, SlrNoUi);

            var buffer = new StringBuilder(1024);
            shellLink.GetPath(buffer, buffer.Capacity, IntPtr.Zero, 0);

            if (buffer.Length == 0)
            {
                return false;
            }

            target = buffer.ToString();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            if (link is not null)
            {
                try
                {
                    Marshal.FinalReleaseComObject(link);
                }
                catch
                {
                }
            }
        }
    }

    private const uint SlrNoUi = 0x0001;

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink
    {
    }

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int maxPath, IntPtr findData, uint flags);

        void GetIDList(out IntPtr itemIdList);

        void SetIDList(IntPtr itemIdList);

        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int maxName);

        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);

        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder directory, int maxPath);

        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);

        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int maxPath);

        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);

        void GetHotkey(out short hotkey);

        void SetHotkey(short hotkey);

        void GetShowCmd(out int showCommand);

        void SetShowCmd(int showCommand);

        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder iconPath, int maxPath, out int iconIndex);

        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int iconIndex);

        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);

        void Resolve(IntPtr hwnd, uint flags);

        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid classId);

        [PreserveSig]
        int IsDirty();

        void Load([MarshalAs(UnmanagedType.LPWStr)] string fileName, uint mode);

        void Save([MarshalAs(UnmanagedType.LPWStr)] string? fileName, bool remember);

        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string fileName);

        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string fileName);
    }
}
