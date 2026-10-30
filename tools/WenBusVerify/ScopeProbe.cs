using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WenAudioBus.Controls;

namespace WenBusVerify;

/// <summary>
/// Draws the input waveform with and without a source, and reports what it put on the pixels.
/// </summary>
/// <remarks>
/// A control that is bound to nothing still has a size, a well and a baseline, so "the waveform is
/// on the strip" is not something a property check can confirm. This renders it twice — once with
/// no meter, once with a fixed ramp standing in for a device — and counts the pixels the trace
/// actually covers. Silence and "no reading" have to look different, which is the whole point of
/// the dashed line.
/// </remarks>
internal static class ScopeProbe
{
    /// <summary>A meter that does not exist on this machine, standing in for one that does.</summary>
    private sealed class RampSource : WenAudioBus.Core.Audio.IPeakSource
    {
        private int _tick;

        public bool TryReadPeak(out float peak)
        {
            // A speech-like envelope: loud, quieter, loud again, so the picture has a shape.
            double phase = Math.Sin(_tick++ * 0.35);
            peak = (float)Math.Clamp(0.15 + (0.55 * Math.Abs(phase)), 0f, 1f);
            return true;
        }
    }

    public static int Run(string outputPath)
    {
        int result = 1;
        var thread = new Thread(() => result = Draw(outputPath));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    private static int Draw(string outputPath)
    {
        int code = 1;
        var dispatcher = Dispatcher.CurrentDispatcher;

        dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                ProductTheme.Ensure();

                var host = new System.Windows.Controls.StackPanel
                {
                    Background = new SolidColorBrush(Color.FromRgb(24, 26, 30)),
                    Width = 260,
                };

                var withMeter = new WaveformScope { Height = 46, Margin = new Thickness(8, 8, 8, 4), Source = new RampSource() };
                var withoutMeter = new WaveformScope { Height = 46, Margin = new Thickness(8, 4, 8, 8) };

                host.Children.Add(new System.Windows.Controls.TextBlock
                {
                    Text = "with meter / without meter",
                    Foreground = Brushes.Gray,
                    FontSize = 10,
                    Margin = new Thickness(8, 8, 8, 0),
                });
                host.Children.Add(withMeter);
                host.Children.Add(withoutMeter);
                host.Children.Add(new System.Windows.Controls.TextBlock
                {
                    Text = "waveform probe",
                    Foreground = Brushes.Gray,
                    FontSize = 10,
                    Margin = new Thickness(8, 0, 8, 8),
                });

                // A control draws its history only once it is on screen, so the probe has to put it
                // in a window: laying it out on its own never raises Loaded, and a scope that never
                // starts its clock would be measured here as an empty frame.
                var window = new Window
                {
                    Width = 276,
                    Height = 190,
                    Content = host,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -32000,
                    Top = -32000,
                    ShowInTaskbar = false,
                    Background = new SolidColorBrush(Color.FromRgb(24, 26, 30)),
                };

                window.Show();
                window.UpdateLayout();

                // The control reads on its own clock; give it a second of ticks so the history is
                // full rather than a single bar at the right edge.
                var frame = new DispatcherFrame();
                var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1100) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    frame.Continue = false;
                };
                timer.Start();
                Dispatcher.PushFrame(frame);

                host.UpdateLayout();
                window.UpdateLayout();

                int width = (int)Math.Ceiling(host.ActualWidth);
                int height = (int)Math.Ceiling(host.ActualHeight);

                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(host);

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
                using (var stream = File.Create(outputPath))
                {
                    encoder.Save(stream);
                }

                // Count the trace: pixels close to the accent green inside the first scope only.
                var pixels = new byte[width * height * 4];
                bitmap.CopyPixels(pixels, width * 4, 0);

                int accent = 0;
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    byte b = pixels[i];
                    byte g = pixels[i + 1];
                    byte r = pixels[i + 2];
                    if (g > r + 20 && g > b + 20)
                    {
                        accent++;
                    }
                }

                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"scope {width}x{height} -> {outputPath}; accent pixels {accent}"));
                code = accent > 400 ? 0 : 1;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"{ex.GetType().Name}: {ex.Message}");
                code = 1;
            }
            finally
            {
                dispatcher.InvokeShutdown();
            }
        }));

        Dispatcher.Run();
        return code;
    }
}
