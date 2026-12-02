using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace WenUiShot;

/// <summary>
/// Saves a picture of every window whose title matches, so a claim about the UI can be checked
/// against what was actually on screen.
/// </summary>
/// <remarks>
/// Not part of the product and not shipped. It exists because "the compact panel cannot add a
/// plugin" is a claim about pixels, and the only honest answer to it is a picture of the compact
/// panel. It copies from the screen rather than asking the window to draw itself, so what it saves
/// is what a user would have seen, including anything clipped, hidden or drawn over.
/// </remarks>
internal static class Program
{
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern int GetWindowText(IntPtr handle, StringBuilder text, int capacity);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr handle, out Rect rectangle);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr handle, int command);

    private delegate bool EnumWindowsProc(IntPtr handle, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private const int ShowRestored = 9;

    private static int Main(string[] args)
    {
        string wanted = args.Length > 0 ? args[0] : "WEN Audio Bus";
        string outDir = args.Length > 1 ? args[1] : @"E:\Temp\v3-ui";
        Directory.CreateDirectory(outDir);

        // The whole desktop, for the one question a per-window picture cannot answer: where the
        // frame actually sits relative to everything else, and what is drawn over it.
        if (string.Equals(wanted, "--screen", StringComparison.Ordinal))
        {
            var area = System.Windows.Forms.SystemInformation.VirtualScreen;
            using var shot = new Bitmap(area.Width, area.Height);
            using (var graphics = Graphics.FromImage(shot))
            {
                graphics.CopyFromScreen(area.Left, area.Top, 0, 0, new Size(area.Width, area.Height));
            }

            var screenPath = Path.Combine(outDir, $"screen-{DateTime.Now:HHmmss}.png");
            shot.Save(screenPath, ImageFormat.Png);
            Console.WriteLine($"{area.Width}x{area.Height} -> {screenPath}");
            return 0;
        }

        int saved = 0;

        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle))
            {
                return true;
            }

            int length = GetWindowTextLength(handle);
            if (length == 0)
            {
                return true;
            }

            var text = new StringBuilder(length + 1);
            GetWindowText(handle, text, text.Capacity);

            if (!text.ToString().Contains(wanted, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            GetWindowRect(handle, out var rectangle);
            int width = rectangle.Right - rectangle.Left;
            int height = rectangle.Bottom - rectangle.Top;

            if (width < 8 || height < 8)
            {
                return true;
            }

            // A window that is behind another one copies as whatever is on top of it, which is a
            // picture of the wrong thing. Bring it forward first and give it a moment to paint.
            ShowWindow(handle, ShowRestored);
            SetForegroundWindow(handle);
            Thread.Sleep(400);

            using var bitmap = new Bitmap(width, height);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen(rectangle.Left, rectangle.Top, 0, 0, new Size(width, height));
            }

            var path = Path.Combine(outDir, $"win-{handle}-{DateTime.Now:HHmmss}.png");
            bitmap.Save(path, ImageFormat.Png);

            Console.WriteLine($"{text}  {width}x{height}  ->  {path}");
            saved++;
            return true;
        }, IntPtr.Zero);

        if (saved == 0)
        {
            Console.WriteLine($"no visible window whose title contains '{wanted}'");
        }

        return saved == 0 ? 1 : 0;
    }
}
