using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WenAudioBus.ViewModels;

namespace WenAudioBus.Views;

/// <summary>
/// Picks one scanned plugin and puts it on the chain of the strip that asked for it.
/// </summary>
/// <remarks>
/// The window owns no state worth keeping: it is a view over the rack's catalog, and every decision
/// (what a scan means, what an insert does to latency and to the output compressor) belongs to the
/// rack view model. Closing it without inserting changes nothing.
/// </remarks>
public partial class PluginPickerWindow : Window
{
    private readonly PluginPickerViewModel _model;

    internal PluginPickerWindow(PluginRackViewModel rack, string trackKey, string trackName)
    {
        InitializeComponent();

        _model = new PluginPickerViewModel(rack, trackKey, trackName);
        DataContext = _model;

        Closed += (_, _) => _model.Detach();
        Loaded += (_, _) => FilterBox.Focus();
    }

    private void OnFilterChanged(object sender, TextChangedEventArgs e) =>
        _model.FilterText = FilterBox.Text;

    private void OnScan(object sender, RoutedEventArgs e) => _model.Scan();

    private void OnInsert(object sender, RoutedEventArgs e) => Insert();

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e) => Insert();

    /// <summary>
    /// Inserts the selection and closes only when it worked.
    /// </summary>
    /// <remarks>
    /// A failed insert keeps the window open with the rack's reason in the status line, because
    /// closing on failure would leave the user with a plugin that did not arrive and no message.
    /// </remarks>
    private void Insert()
    {
        if (_model.Insert())
        {
            DialogResult = true;
        }
    }
}
