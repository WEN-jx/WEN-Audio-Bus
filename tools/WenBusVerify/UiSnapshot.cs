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
    public static int Run(
        string outputPath,
        int width,
        int height,
        string kind = "mixer",
        double scale = 1.0,
        WenAudioBus.Core.Theming.AppTheme theme = WenAudioBus.Core.Theming.AppTheme.Dark)
    {
        var dataDirectory = Path.Combine(Path.GetTempPath(), "wenbus-snapshot-data");
        Directory.CreateDirectory(dataDirectory);
        Environment.SetEnvironmentVariable(SettingsStore.DirectoryOverrideVariable, dataDirectory);

        var thread = new Thread(() => Capture(outputPath, width, height, kind, scale, theme));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        return File.Exists(outputPath) ? 0 : 1;
    }

    /// <summary>
    /// The desktop frame, built the way the composition root builds it.
    /// </summary>
    /// <remarks>
    /// It is a second window over the same view model with no chrome of its own, so rendering it
    /// means asking for that form first - otherwise this would draw the tray panel and call it the
    /// frame.
    /// </remarks>
    private static WenAudioBus.Views.CompactWindow BuildFrame()
    {
        var frame = new WenAudioBus.Views.CompactWindow();
        frame.UseFrameChrome(restoreSize: false);
        return frame;
    }

    /// <summary>
    /// The frame's menu, item for item, so its template can be seen.
    /// </summary>
    /// <remarks>
    /// The headers come from the same string table the product reads, so this cannot disagree with
    /// the real menu about a word - only about which items are in it, which is why the list is kept
    /// in the same order as <c>CompactWindow.BuildFrameMenu</c>. One item is checkable here because
    /// a tick that is never drawn is a part of the template nobody has looked at.
    /// </remarks>
    private static System.Windows.Controls.ContextMenu BuildMenu()
    {
        var menu = new System.Windows.Controls.ContextMenu();

        menu.Items.Add(new System.Windows.Controls.MenuItem { Header = WenAudioBus.Core.Localization.Strings.Current["Menu.FullMixer"] });
        menu.Items.Add(new System.Windows.Controls.MenuItem { Header = WenAudioBus.Core.Localization.Strings.Current["Menu.FitFrame"] });
        menu.Items.Add(new System.Windows.Controls.MenuItem
        {
            Header = WenAudioBus.Core.Localization.Strings.Current["Menu.Settings"],
            IsCheckable = true,
            IsChecked = true,
        });
        menu.Items.Add(new System.Windows.Controls.Separator());
        menu.Items.Add(new System.Windows.Controls.MenuItem { Header = WenAudioBus.Core.Localization.Strings.Current["Menu.CloseFrame"] });

        return menu;
    }

    private static void Capture(
        string outputPath,
        int width,
        int height,
        string kind,
        double scale,
        WenAudioBus.Core.Theming.AppTheme theme)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var finished = new ManualResetEventSlim(false);

        dispatcher.BeginInvoke(new Action(() =>
        {
            Window? window = null;

            try
            {
                ProductTheme.Ensure();
                WenAudioBus.Core.Theming.ThemeManager.Apply(theme, force: true);

                // A menu is not a window and is never shown by this harness: it is measured and
                // arranged by hand, which is enough to see what its template draws. Nothing here
                // opens it, so the frame's own menu can be looked at without a pointer over it.
                if (kind.Equals("menu", StringComparison.OrdinalIgnoreCase))
                {
                    var menu = BuildMenu();
                    try
                    {
                        menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        menu.Arrange(new Rect(new Point(0, 0), menu.DesiredSize));
                        menu.UpdateLayout();
                        Save(menu, outputPath, scale, backdrop: true);
                        Console.WriteLine($"rendered the menu to {outputPath}");
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine(ex.ToString());
                    }

                    finished.Set();
                    dispatcher.InvokeShutdown();
                    return;
                }

                var store = SettingsStore.Load(dispatcher, SettingsStore.ResolveDirectory());
                store.Settings.Theme = theme;
                var model = new MixerViewModel(dispatcher, store);
                model.Start();

                window = kind.ToLowerInvariant() switch
                {
                    "compact" => new WenAudioBus.Views.CompactWindow(),
                    "frame" => BuildFrame(),
                    "settings" => new WenAudioBus.Views.SettingsWindow
                    {
                        DataContext = new WenAudioBus.ViewModels.SettingsViewModel(store),
                        DataDirectory = store.DataDirectory,
                    },
                    "rack" => new WenAudioBus.Views.PluginRackWindow(model.Plugins, PluginRackViewModel.MasterKey),
                    "picker" => new WenAudioBus.Views.PluginPickerWindow(model.Plugins, PluginRackViewModel.MasterKey, WenAudioBus.Core.Localization.Strings.Current["Label.OutputMasterChain"]),
                    "snapshots" => new WenAudioBus.Views.MixerSnapshotWindow(model.Snapshots),
                    "presets" => new WenAudioBus.Views.PluginPresetWindow(model.Plugins.Presets),
                    _ => new WenAudioBus.Views.MixerWindow(),
                };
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

                // Dialogs that manage their own DataContext in the constructor must keep it.
                if (kind.Equals("mixer", StringComparison.OrdinalIgnoreCase)
                    || kind.Equals("compact", StringComparison.OrdinalIgnoreCase)
                    || kind.Equals("frame", StringComparison.OrdinalIgnoreCase))
                {
                    window.DataContext = model;
                }

                // The frame sizes itself from its channels, so it has to be asked after the model
                // is attached - the same order the composition root uses.
                if (window is WenAudioBus.Views.CompactWindow frame && kind.Equals("frame", StringComparison.OrdinalIgnoreCase))
                {
                    frame.EnsureFitsChannels();
                }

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
        var margin = content.Margin;
        var w = (int)Math.Ceiling(content.ActualWidth + margin.Left + margin.Right);
        var h = (int)Math.Ceiling(content.ActualHeight + margin.Top + margin.Bottom);

        double dpi = 96.0 * Math.Clamp(scale, 0.5, 4.0);
        int pw = (int)Math.Ceiling(w * dpi / 96.0);
        int ph = (int)Math.Ceiling(h * dpi / 96.0);

        // Paint the window's own Background behind content so off-screen snapshots match
        // what the user actually sees instead of rendering Window.Content over transparency.
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            if (window.Background is not null && window.Background != Brushes.Transparent)
            {
                dc.DrawRectangle(window.Background, null, new Rect(0, 0, w, h));
            }
        }

        var bitmap = new RenderTargetBitmap(pw, ph, dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Render(content);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

        using var stream = File.Create(outputPath);
        encoder.Save(stream);
    }

    private static void Save(FrameworkElement content, string outputPath, double scale, bool backdrop)
    {
        // The root element sits inside the window's padding, and Render draws it at that offset:
        // rendering only its own size would clip the right and bottom edges by exactly the padding,
        // which reads as a broken layout that is not there.
        var margin = content.Margin;
        var w = (int)Math.Ceiling(content.ActualWidth + margin.Left + margin.Right);
        var h = (int)Math.Ceiling(content.ActualHeight + margin.Top + margin.Bottom);

        double dpi = 96.0 * Math.Clamp(scale, 0.5, 4.0);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(w * dpi / 96.0), (int)Math.Ceiling(h * dpi / 96.0), dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(content);

        BitmapSource final = bitmap;

        if (backdrop)
        {
            // A menu is a rounded plane with nothing outside it, which a PNG reader draws as a hole
            // on white. A neutral grey behind it is what shows the corner radius and the border.
            const double pad = 12;
            var width = bitmap.Width + (pad * 2);
            var height = bitmap.Height + (pad * 2);

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(
                    new SolidColorBrush(Color.FromRgb(0x6E, 0x74, 0x7D)),
                    null,
                    new Rect(0, 0, width, height));
                dc.DrawImage(bitmap, new Rect(pad, pad, bitmap.Width, bitmap.Height));
            }

            var framed = new RenderTargetBitmap(
                (int)Math.Ceiling(width * dpi / 96.0),
                (int)Math.Ceiling(height * dpi / 96.0),
                dpi,
                dpi,
                PixelFormats.Pbgra32);
            framed.Render(visual);
            final = framed;
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(final));

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

        using var stream = File.Create(outputPath);
        encoder.Save(stream);
    }
}
