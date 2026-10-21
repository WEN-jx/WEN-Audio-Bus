using System.ComponentModel;
using System.Windows;
using WenAudioBus.ViewModels;

namespace WenAudioBus.Views;

/// <summary>
/// The plugin rack on one track's chain, in a window of its own.
/// </summary>
/// <remarks>
/// <para>
/// The panel inside is <see cref="PluginRackPanel"/> over the rack view model the mixer already
/// owns, so this window is a second view of one chain rather than a second chain. That is what
/// makes "add a plugin from the compact panel" safe: the edit follows the same path as an edit made
/// from the mixer, including the child process, the latency replan and the preset capture.
/// </para>
/// <para>
/// Closing it hides it, like every other window in this product: the resident program keeps
/// running, and a plugin's child process is not ended because a window was dismissed.
/// </para>
/// </remarks>
public partial class PluginRackWindow : Window
{
    internal PluginRackWindow(PluginRackViewModel rack, string trackKey)
    {
        InitializeComponent();

        DataContext = rack;
        ShowChain(trackKey);
    }

    /// <summary>Points the panel at another track's chain, without a new window.</summary>
    internal void ShowChain(string trackKey)
    {
        if (DataContext is not PluginRackViewModel rack)
        {
            return;
        }

        if (rack.FindRow(trackKey) is { } track)
        {
            rack.SelectedChain = track;
            Title = $"插件 · {track.DisplayName}";
        }
    }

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
