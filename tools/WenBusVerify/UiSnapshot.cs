using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WenAudioBus.Core.Settings;
using WenAudioBus.ViewModels;

namespace WenBusVerify;

/// <summary>
/// Renders the full mixer to a PNG, so a layout can be looked at without a person clicking
/// through it.
/// </summary>
/// <remarks>
/// <para>
/// A window laid out is not a window looked at: every check in this harness reads a property, and
/// none of them can tell whether a column is a wall of rows. Rendering the window off-screen with
/// the real view model is the only honest way to see what the user sees, and it needs no screen
/// capture - WPF draws the visual tree itself.
/// </para>
/// <para>
/// The model runs against a throwaway data directory on purpose: reading the user's settings
/// would open their chains, and a chain in this process could pin their applications' volume while
/// the product is running.
/// </para>
/// </remarks>
internal static class UiSnapshot
{
    public static int Run(string outputPath, int width, int height, string kind = "mixer", double scale = 1.0)
    {
        var dataDirectory = Path.Combine(Path.GetTempPath(), "wenbus-snapshot-data");
        Directory.CreateDirectory(dataDirectory);
        Environment.SetEnvironmentVariable(SettingsStore.DirectoryOverrideVariable, dataDirectory);

        var thread = new Thread(() => Capture(outputPath, width, height, kind, scale));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        return File.Exists(outputPath) ? 0 : 1;
    }

    private static void Capture(string outputPath, int width, int height, string kind, double scale)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var finished = new ManualResetEventSlim(false);

        dispatcher.BeginInvoke(new Action(() =>
        {
            Window? window = null;

            try
            {
                ProductTheme.Ensure();

                var store = SettingsStore.Load(dispatcher, SettingsStore.ResolveDirectory());
                var model = new MixerViewModel(dispatcher, store);
                model.Start();

                window = kind.Equals("compact", StringComparison.OrdinalIgnoreCase)
                    ? new WenAudioBus.Views.CompactWindow()
                    : new WenAudioBus.Views.MixerWindow();
                if (width > 0)
                {
                    window.Width = width;
                }

                if (height > 0)
                {
                    window.Height = height;
                }
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = -32000;
                window.Top = -32000;
                window.ShowInTaskbar = false;
                window.DataContext = model;

                window.Show();

                // The session discovery is asynchronous by design, so the screenshot waits for it
                // the way a person would: a moment after the window is up.
                var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(1500),
                };

                timer.Tick += (_, _) =>
                {
                    timer.Stop();

                    try
                    {
                        window.UpdateLayout();
                        Save(window, outputPath, scale);
                        Console.WriteLine($"rendered {width}x{height} to {outputPath}");
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"{ex.GetType().Name}: {ex.Message}");
                    }
                    finally
                    {
                        try
                        {
                            window.Hide();
                        }
                        catch (Exception)
                        {
                            // Nothing to do about a window that will not hide.
                        }

                        finished.Set();
                        dispatcher.InvokeShutdown();
                    }
                };

                timer.Start();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"{ex.GetType().Name}: {ex.Message}");
                finished.Set();
                dispatcher.InvokeShutdown();
            }
        }));

        Dispatcher.Run();
        finished.Wait();
    }

    private static void Save(Window window, string outputPath, double scale)
    {
        var content = window.Content as FrameworkElement ?? window;

        // The root element sits inside the window's padding, and Render draws it at that offset:
        // rendering only its own size would clip the right and bottom edges by exactly the padding,
        // which reads as a broken layout that is not there.
        var margin = content.Margin;
        var w = (int)Math.Ceiling(content.ActualWidth + margin.Left + margin.Right);
        var h = (int)Math.Ceiling(content.ActualHeight + margin.Top + margin.Bottom);

        double dpi = 96.0 * Math.Clamp(scale, 0.5, 4.0);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(w * dpi / 96.0), (int)Math.Ceiling(h * dpi / 96.0), dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(content);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

        using var stream = File.Create(outputPath);
        encoder.Save(stream);
    }
}
