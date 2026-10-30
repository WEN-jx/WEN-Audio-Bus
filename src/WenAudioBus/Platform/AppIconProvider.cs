using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WenAudioBus.Platform;

/// <summary>
/// Resolves the icon an application shows for itself, with a small in-memory
/// cache.
/// </summary>
/// <remarks>
/// <para>
/// Two routes, in order of quality.
/// </para>
/// <para>
/// <b>The executable.</b> Shell icon of the file, which is what Explorer shows and
/// what the application put in its resources. This is the good one, and it is
/// usually enough.
/// </para>
/// <para>
/// <b>The window.</b> Some applications cannot be asked for their path at all: a
/// process protected by an anti-cheat driver refuses
/// <see cref="System.Diagnostics.Process.MainModule"/> no matter what rights the
/// caller holds. Reading the path is one way to find an icon; the other is that
/// the application is already drawing one - its top-level window answers
/// <c>WM_GETICON</c>, and user32 will hand that handle over without the caller
/// needing to touch the other process at all. That is how a game client gets its
/// own logo instead of the speaker that stands for "no icon found".
/// </para>
/// <para>
/// The cache is deliberately memory-only. Nothing about an icon is written to
/// disk, to a database, or to a settings store.
/// </para>
/// </remarks>
internal static class AppIconProvider
{
    private const uint ShgfiIcon = 0x00000100;
    private const uint ShgfiLargeIcon = 0x00000000;

    private const int WmGetIcon = 0x007F;
    private const int IconSmall = 0;
    private const int IconBig = 1;
    private const int IconSmall2 = 2;
    private const int GclpHicon = -14;
    private const int GclpHiconsm = -34;

    /// <summary>
    /// How long a failed window lookup is remembered.
    /// </summary>
    /// <remarks>
    /// A window appears after the process does, so "not yet" is not the same answer
    /// as "never" and must not be cached for the rest of the run. Five seconds is
    /// shorter than a user notices and longer than a refresh cycle, which is the
    /// window that matters: the first time the strip is drawn it may be a speaker,
    /// and the next time the mixer refreshes it is the application's own mark.
    /// </remarks>
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(5);

    private static readonly Dictionary<string, ImageSource?> PathCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<int, (ImageSource? Icon, DateTime At)> ProcessCache = [];

    /// <summary>Icon of the application, or null when it cannot be resolved.</summary>
    /// <param name="executablePath">Image path, when the process would tell us.</param>
    /// <param name="processId">Owning process, for the window fallback. Zero skips it.</param>
    public static ImageSource? Get(string? executablePath, int processId = 0)
    {
        var fromFile = FromExecutable(executablePath);
        if (fromFile is not null)
        {
            return fromFile;
        }

        return processId > 0 ? FromWindow(processId) : null;
    }

    private static ImageSource? FromExecutable(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return null;
        }

        if (PathCache.TryGetValue(executablePath, out var cached))
        {
            return cached;
        }

        ImageSource? result = null;

        try
        {
            var info = new ShFileInfo();
            var size = (uint)Marshal.SizeOf<ShFileInfo>();
            var done = SHGetFileInfo(executablePath, 0, ref info, size, ShgfiIcon | ShgfiLargeIcon);

            if (done != IntPtr.Zero && info.hIcon != IntPtr.Zero)
            {
                try
                {
                    result = Convert(info.hIcon);
                }
                finally
                {
                    DestroyIcon(info.hIcon);
                }
            }
        }
        catch (Exception)
        {
            // An icon is a convenience; never let it break discovery.
        }

        PathCache[executablePath] = result;
        return result;
    }

    private static ImageSource? FromWindow(int processId)
    {
        lock (ProcessCache)
        {
            if (ProcessCache.TryGetValue(processId, out var known))
            {
                if (known.Icon is not null || DateTime.UtcNow - known.At < RetryAfter)
                {
                    return known.Icon;
                }
            }
        }

        ImageSource? result;

        try
        {
            result = FromWindowCore(processId);

            // Some products split the thing that plays sound from the thing that has a window: the
            // session belongs to a service or a stub, and the window - the one carrying the mark -
            // belongs to its sibling in the same install. Asking the family is cheaper than
            // shipping a table of product names that would be wrong by next year.
            if (result is null)
            {
                foreach (var sibling in Siblings(processId))
                {
                    result = FromWindowCore(sibling);
                    if (result is not null)
                    {
                        break;
                    }
                }
            }
        }
        catch (Exception)
        {
            // Best effort, as above.
            result = null;
        }

        lock (ProcessCache)
        {
            ProcessCache[processId] = (result, DateTime.UtcNow);
        }

        return result;
    }

    /// <summary>
    /// Processes that look like the same product as this one, from their executable names.
    /// </summary>
    /// <remarks>
    /// "LeagueClient" and "LeagueClientUx" are one client; "RiotClientServices" and "RiotClientUx"
    /// likewise. Eight characters of common stem is long enough to mean a product and short enough
    /// to survive a suffix, and the length guard keeps a short name from matching half a shortcut.
    /// </remarks>
    private static List<int> Siblings(int processId)
    {
        var siblings = new List<int>();
        string? name;

        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(processId);
            name = process.ProcessName;
        }
        catch (Exception)
        {
            return siblings;
        }

        if (string.IsNullOrEmpty(name) || name.Length < 8)
        {
            return siblings;
        }

        try
        {
            foreach (var candidate in System.Diagnostics.Process.GetProcesses())
            {
                try
                {
                    if (candidate.Id == processId)
                    {
                        continue;
                    }

                    var other = candidate.ProcessName;
                    if (other.Length < 8 || Math.Abs(other.Length - name.Length) > 8)
                    {
                        continue;
                    }

                    if (CommonPrefix(name, other) >= 8)
                    {
                        siblings.Add(candidate.Id);
                    }
                }
                catch (Exception)
                {
                    // A process that left between the enumeration and this line.
                }
                finally
                {
                    candidate.Dispose();
                }
            }
        }
        catch (Exception)
        {
            // Enumeration itself can fail; a missing icon is still only a missing icon.
        }

        return siblings;
    }

    private static int CommonPrefix(string left, string right)
    {
        var limit = Math.Min(left.Length, right.Length);
        var index = 0;

        while (index < limit && char.ToLowerInvariant(left[index]) == char.ToLowerInvariant(right[index]))
        {
            index++;
        }

        return index;
    }

    private static ImageSource? FromWindowCore(int processId)
    {
        var windows = new List<nint>();

        EnumWindows((handle, parameter) =>
        {
            _ = parameter;
            _ = GetWindowThreadProcessId(handle, out var owner);
            if (owner == (uint)processId)
            {
                windows.Add(handle);
            }

            return true;
        }, 0);

        if (windows.Count == 0)
        {
            return null;
        }

        // The big icon first: an application that has a proper application icon answers ICON_BIG,
        // and the corner of a toolbox window would only give the sixteen-pixel one.
        foreach (var handle in windows)
        {
            if (FromHandle(handle, iconBig: true) is { } icon)
            {
                return icon;
            }
        }

        foreach (var handle in windows)
        {
            if (FromHandle(handle, iconBig: false) is { } icon)
            {
                return icon;
            }
        }

        return null;
    }

    private static ImageSource? FromHandle(nint handle, bool iconBig)
    {
        // WM_GETICON hands back the icon the window set for itself - the application's own mark.
        var asked = SendMessage(handle, WmGetIcon, iconBig ? IconBig : IconSmall2, 0);
        if (asked == IntPtr.Zero)
        {
            asked = SendMessage(handle, WmGetIcon, iconBig ? IconBig : IconSmall, 0);
        }

        if (asked != IntPtr.Zero)
        {
            // Owned by the window: converting copies the pixels, and destroying it here would leave
            // the window without its icon.
            return Convert(asked);
        }

        // Many windows never set WM_GETICON and rely on the class icon instead, which is where a
        // Win32 application's resource icon actually lives.
        var classIcon = GetClassLongPtr(handle, iconBig ? GclpHicon : GclpHiconsm);
        return classIcon != IntPtr.Zero ? Convert(classIcon) : null;
    }

    private static ImageSource? Convert(IntPtr handle)
    {
        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(
                handle,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());

            source.Freeze();
            return source;
        }
        catch (Exception)
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    private delegate bool EnumWindowsProc(nint handle, nint parameter);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint fileAttributes, ref ShFileInfo info, uint infoSize, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint parameter);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint handle, out uint processId);

    [DllImport("user32.dll")]
    private static extern nint SendMessage(nint handle, int message, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
    private static extern nint GetClassLongPtr(nint handle, int index);
}
