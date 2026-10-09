using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WenAudioBus.Platform;

/// <summary>
/// Resolves the shell icon of an application executable, with a small in-memory
/// cache.
/// </summary>
/// <remarks>
/// The cache is deliberately memory-only. Nothing about an icon is written to
/// disk, to a database, or to a settings store, and the shell is asked at most
/// once per executable per run — a refresh must never re-read icons from disk.
/// </remarks>
internal static class AppIconProvider
{
    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiLargeIcon = 0x000000000;

    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Icon of the executable, or null when it cannot be resolved.</summary>
    public static ImageSource? Get(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return null;
        }

        if (Cache.TryGetValue(executablePath, out var cached))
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
                    var source = Imaging.CreateBitmapSourceFromHIcon(
                        info.hIcon,
                        Int32Rect.Empty,
                        BitmapSizeOptions.FromEmptyOptions());

                    source.Freeze();
                    result = source;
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

        Cache[executablePath] = result;
        return result;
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

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint fileAttributes, ref ShFileInfo info, uint infoSize, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr icon);
}
