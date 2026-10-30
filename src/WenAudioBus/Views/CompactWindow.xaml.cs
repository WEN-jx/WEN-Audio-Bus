using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WenAudioBus.Controls;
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
    /// <summary>
    /// Opens the master chain — output compression and whatever is on the master bus.
    /// </summary>
    /// <remarks>
    /// The compact panel is the surface people actually use, and reaching the output from it used to
    /// mean opening the full mixer first. It is the same rack panel over the same view model, so a
    /// plugin put on the master here is on the master in the mixer.
    /// </remarks>
    private void OnOutput(object sender, RoutedEventArgs e) =>
        App.RequestChainPlugins(PluginRackViewModel.MasterKey);

    /// <summary>Opens the named snapshot library — the same one the full mixer opens.</summary>
    /// <summary>
    /// The snapshot shelf: the box itself, pressed where there is no mark under the pointer.
    /// </summary>
    /// <remarks>
    /// One press, one destination - the library - because the shelf is a place the snapshots live
    /// and not a control that produces them. The mark under the pointer swallows its own press, so
    /// recalling a snapshot never opens the library by accident.
    /// </remarks>
    private void OnSnapshotShelfPress(object sender, MouseButtonEventArgs e) => App.RequestSnapshots();

    /// <summary>
    /// Recalls the snapshot whose mark was pressed.
    /// </summary>
    /// <remarks>
    /// One press, one recall: the panel no longer asks the user to open a list first. The same mark
    /// can be pressed again straight away, which matters because recalling one is how whatever has
    /// been changed since gets undone.
    /// </remarks>
    private void OnSnapshotChip(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MixerSnapshotItemViewModel item }
            && DataContext is MixerViewModel model)
        {
            model.Snapshots.Recall(item.Id);
        }
    }

    /// <summary>Settings, from the compact panel: the one place a preference can be changed.</summary>
    private void OnSettings(object sender, RoutedEventArgs e) => App.RequestSettings();

    private void OnOpenFullMixer(object sender, RoutedEventArgs e) => App.RequestFullMixer();
}
