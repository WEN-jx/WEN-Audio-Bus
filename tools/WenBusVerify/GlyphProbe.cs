using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WenBusVerify;

/// <summary>
/// Draws a grid of icon-font code points to a PNG, so a glyph can be chosen by looking at it.
/// </summary>
/// <remarks>
/// A code point in an icon font is not a picture: the same number in the wrong font is an empty
/// box, and a box is exactly what a snapshot chip must never be. Guessing one from a cheat sheet
/// and shipping it is how the mute button ended up blank once already, so the set is picked by
/// rendering it first.
/// </remarks>
internal static class GlyphProbe
{
    private static readonly int[] Candidates =
    [
        0xE7F6, 0xE767, 0xE720, 0xE7FC, 0xE714, 0xE717, 0xE8D6, 0xE8B2,
        0xE93E, 0xE7F4, 0xE9D9, 0xE7F5, 0xEA8F, 0xE8A7, 0xE9CE, 0xE7C8,
        0xE8E1, 0xE9E9, 0xE9F5, 0xE95B, 0xE8D4, 0xEA37, 0xE71F, 0xEC4F,
        0xE7F0, 0xE9D2, 0xE8B8, 0xE8C8, 0xE7B8, 0xE950, 0xE7E7, 0xE8F1,
    ];

    public static int Run(string outputPath)
    {
        var thread = new Thread(() => Draw(outputPath));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return File.Exists(outputPath) ? 0 : 1;
    }

    private static void Draw(string outputPath)
    {
        const int columns = 8;
        const int cell = 96;
        int rows = (Candidates.Length + columns - 1) / columns;

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(24, 26, 30)), null,
                new Rect(0, 0, columns * cell, rows * cell));

            for (int i = 0; i < Candidates.Length; i++)
            {
                int code = Candidates[i];
                double x = (i % columns) * cell;
                double y = (i / columns) * cell;

                var glyph = new FormattedText(
                    char.ConvertFromUtf32(code),
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface("Segoe MDL2 Assets"),
                    30,
                    Brushes.White,
                    1.0);

                var label = new FormattedText(
                    $"U+{code:X4}",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface("Consolas"),
                    11,
                    new SolidColorBrush(Color.FromRgb(150, 160, 170)),
                    1.0);

                dc.DrawText(glyph, new Point(x + 30, y + 16));
                dc.DrawText(label, new Point(x + 22, y + 68));
            }
        }

        var bitmap = new RenderTargetBitmap(columns * cell, rows * cell, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        using var stream = File.Create(outputPath);
        encoder.Save(stream);
        Console.WriteLine($"glyphs -> {outputPath}");
    }
}
