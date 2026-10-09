using System.ComponentModel;
using System.Windows;

namespace WenAudioBus.Views;

/// <summary>
/// The full mixer window.
/// </summary>
/// <remarks>
/// Closing it hides it, exactly like the compact panel: WEN is a resident
/// program, and only the tray's Exit command ends it.
/// </remarks>
public partial class MixerWindow : Window
{
    public MixerWindow() => InitializeComponent();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!App.IsShuttingDown)
        {
            e.Cancel = true;
            Hide();
        }

        base.OnClosing(e);
    }
}
