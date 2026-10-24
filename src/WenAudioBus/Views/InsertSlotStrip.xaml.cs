using System.Windows;
using System.Windows.Controls;
using WenAudioBus.ViewModels;

namespace WenAudioBus.Views;

/// <summary>
/// One channel's insert cells.
/// </summary>
/// <remarks>
/// <para>
/// The control is deliberately dumb. It knows which cell was clicked and nothing else: an empty cell
/// means "put the next plugin here", a filled one means "open this plugin", and a cell standing for
/// the tail of a long chain means "show me the chain". Every one of those is a window or a scan the
/// composition root owns, so the control asks it and does no work of its own.
/// </para>
/// <para>
/// The same control is used by the console strip and by the compact panel's channel, so a cell
/// behaves identically in both and tells the same story about the same chain.
/// </para>
/// </remarks>
public partial class InsertSlotStrip : UserControl
{
    public InsertSlotStrip() => InitializeComponent();

    private void OnCellClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not AudioAppViewModel channel
            || (sender as FrameworkElement)?.DataContext is not InsertSlotViewModel cell)
        {
            return;
        }

        if (cell.InstanceKey is { } instanceKey)
        {
            App.RequestPluginEditor(channel.Key, instanceKey);
        }
        else if (cell.IsOverflow)
        {
            App.RequestChainPlugins(channel.Key);
        }
        else
        {
            App.RequestPluginPicker(channel.Key, channel.DisplayName);
        }
    }

    /// <summary>
    /// The right-click menu's only item: the chain behind these cells.
    /// </summary>
    /// <remarks>
    /// A short chain has no overflow cell, so without this the rack would be unreachable exactly
    /// when it is needed most — one plugin added and no way to remove it again.
    /// </remarks>
    private void OnChainMenuClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is AudioAppViewModel channel)
        {
            App.RequestChainPlugins(channel.Key);
        }
    }
}
