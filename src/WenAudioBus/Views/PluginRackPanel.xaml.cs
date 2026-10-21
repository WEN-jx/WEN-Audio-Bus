using System.Windows;
using System.Windows.Controls;
using WenAudioBus.Core.Dsp;
using WenAudioBus.ViewModels;

namespace WenAudioBus.Views;

/// <summary>
/// The plugin rack panel.
/// </summary>
/// <remarks>
/// The handlers are deliberately thin: every one of them forwards to the view model and does no
/// work of its own. Anything that decides what an edit means — replanning the alignment, ending a
/// plugin's child process, recording the presets — belongs to the view model, so the same rules
/// hold whether the edit came from a click or from a test.
/// </remarks>
public partial class PluginRackPanel : UserControl
{
    public PluginRackPanel() => InitializeComponent();

    private PluginRackViewModel? Rack => DataContext as PluginRackViewModel;

    private static PluginSlotViewModel? SlotOf(object sender) =>
        (sender as FrameworkElement)?.DataContext as PluginSlotViewModel;

    /// <summary>
    /// Reads the standard VST3 folders.
    /// </summary>
    /// <remarks>
    /// The view model runs this on a worker and reads each module in a child process, so this
    /// handler stays instant even when a module is broken. See <see cref="PluginRackViewModel.BeginScan"/>.
    /// </remarks>
    private void OnScan(object sender, RoutedEventArgs e) => Rack?.BeginScan();

    /// <summary>Adds the picked plugin to the selected chain.</summary>
    private void OnAddPlugin(object sender, RoutedEventArgs e) => Rack?.AddSelected();

    private void OnMoveUp(object sender, RoutedEventArgs e) => SlotOf(sender)?.MoveUp();

    private void OnMoveDown(object sender, RoutedEventArgs e) => SlotOf(sender)?.MoveDown();

    /// <summary>
    /// Removes a plugin through the rack rather than through the row, so the child process that
    /// carried it is ended as well. A removed plugin must not leave a process behind.
    /// </summary>
    private void OnRemovePlugin(object sender, RoutedEventArgs e)
    {
        if (SlotOf(sender) is { } slot)
        {
            Rack?.Remove(slot.InstanceKey);
        }
    }

    /// <summary>Asks the host to show the plugin's own window.</summary>
    private void OnOpenEditor(object sender, RoutedEventArgs e) => SlotOf(sender)?.OpenEditor();

    /// <summary>Output compression off.</summary>
    private void OnOutputOff(object sender, RoutedEventArgs e) =>
        SetOutputMode(OutputCompressorMode.Off);

    /// <summary>Hands the output to WEN's built-in compressor.</summary>
    private void OnOutputNative(object sender, RoutedEventArgs e) =>
        SetOutputMode(OutputCompressorMode.Native);

    /// <summary>Hands the output to a compressor plugin on the master chain.</summary>
    private void OnOutputPlugin(object sender, RoutedEventArgs e) =>
        SetOutputMode(OutputCompressorMode.Plugin);

    /// <summary>Adds the first compressor the scan found to the master chain and hands the output to it.</summary>
    private void OnAddCompressorPlugin(object sender, RoutedEventArgs e) =>
        Rack?.AddSuggestedCompressor();

    /// <summary>Turns on the built-in compressor to answer the balance hint.</summary>
    private void OnApplyLevelHint(object sender, RoutedEventArgs e) =>
        Rack?.ApplyLevelHint();

    private void SetOutputMode(OutputCompressorMode mode)
    {
        if (Rack is { } rack)
        {
            rack.OutputMode = mode;
        }
    }
}
