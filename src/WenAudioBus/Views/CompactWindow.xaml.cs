using System.ComponentModel;
using System.Windows;
using WenAudioBus.ViewModels;

namespace WenAudioBus.Views;

/// <summary>
/// The compact mixer panel.
/// </summary>
/// <remarks>
/// <para>
/// Closing it hides it. That is the whole point of the window: WEN stays
/// resident in the tray and keeps controlling volume, and only the tray's Exit
/// command ends the process.
/// </para>
/// <para>
/// The panel also disappears when the user clicks somewhere else. That is
/// handled by the composition root, which owns both the panel and the tray icon
/// and is therefore the only place that can tell "clicked away" apart from
/// "pressed the tray icon".
/// </para>
/// </remarks>
public partial class CompactWindow : Window
{
    public CompactWindow() => InitializeComponent();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!App.IsShuttingDown)
        {
            e.Cancel = true;
            Hide();
        }

        base.OnClosing(e);
    }

    /// <summary>
    /// Opens the full mixer. The panel does not do this itself — it asks the
    /// composition root, which owns the window.
    /// </summary>
    private void OnOpenFullMixer(object sender, RoutedEventArgs e) => App.RequestFullMixer();

    /// <summary>
    /// Opens one channel's plugin chain, without going through the full mixer.
    /// </summary>
    /// <remarks>
    /// The channel is the one whose button was clicked, and the chain is the app's own: a channel
    /// that is not playing yet still has a chain, which is exactly the case where adding a plugin
    /// before the app makes a sound matters.
    /// </remarks>
    private void OnOpenChainPlugins(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AudioAppViewModel channel)
        {
            App.RequestChainPlugins(channel.Key);
        }
    }
}
