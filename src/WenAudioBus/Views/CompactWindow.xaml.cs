using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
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
    /// <summary>
    /// What one channel strip needs besides its fader: the icon, the name, the reading, the
    /// insert cells, solo, mute, and the margins between them.
    /// </summary>
    /// <remarks>
    /// A constant rather than a measurement, because measuring it would mean laying the strip out
    /// twice — once to find out how tall it is and once to decide which form to draw. The rows
    /// it covers are all fixed in the template, and if they change this number has to change with
    /// them; it is only ever compared against a threshold, so being ten pixels out moves the
    /// switch by ten pixels of window height and nothing else.
    /// </remarks>
    private const double ChannelOverhead = 150.0;

    /// <summary>Guards <see cref="OnSnapshotPicked"/> against the selection reset it performs.</summary>
    private bool _snapshotPicking;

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
    private void OnSnapshots(object sender, RoutedEventArgs e) => App.RequestSnapshots();

    /// <summary>Recalls the snapshot the user just picked, then drops the selection again.</summary>
    /// <remarks>
    /// Dropping the selection is what makes the same snapshot pickable twice, which matters
    /// because recalling one is how whatever was changed since gets undone. It also raises this
    /// handler a second time, hence the guard.
    /// </remarks>
    private void OnSnapshotPicked(object sender, SelectionChangedEventArgs e)
    {
        if (_snapshotPicking)
        {
            return;
        }

        if (sender is not ComboBox picker || DataContext is not MixerViewModel model)
        {
            return;
        }

        if (picker.SelectedItem is not MixerSnapshotItemViewModel item)
        {
            return;
        }

        _snapshotPicking = true;
        try
        {
            model.Snapshots.Recall(item.Id);
            picker.SelectedIndex = -1;
        }
        finally
        {
            _snapshotPicking = false;
        }
    }

    /// <summary>Settings, from the compact panel: the one place a preference can be changed.</summary>
    private void OnSettings(object sender, RoutedEventArgs e) => App.RequestSettings();

    private void OnOpenFullMixer(object sender, RoutedEventArgs e) => App.RequestFullMixer();

    /// <summary>
    /// Decides whether the channel faders stand or lie down, from the height the panel has.
    /// </summary>
    /// <remarks>
    /// The area is a <c>*</c> row, so its height comes from the window and not from what is drawn
    /// inside it. That is what makes this safe to answer on every size change: laying a fader down
    /// makes the strip shorter, but it cannot make the area taller, so the answer cannot flip back
    /// and forth.
    /// </remarks>
    private void OnChannelAreaSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ChannelStrip is null)
        {
            return;
        }

        FaderLayout.Update(this, ChannelStrip.ActualHeight - ChannelOverhead);
    }
}
