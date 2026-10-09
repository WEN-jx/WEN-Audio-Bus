using System.ComponentModel;
using System.Windows;

namespace WenAudioBus.Views;

/// <summary>
/// The compact mixer panel.
/// </summary>
/// <remarks>
/// Closing it hides it. That is the whole point of the window: WEN stays
/// resident in the tray and keeps controlling volume, and only the tray's Exit
/// command ends the process.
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
}
