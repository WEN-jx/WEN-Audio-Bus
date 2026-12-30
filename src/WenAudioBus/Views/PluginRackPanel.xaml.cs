using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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

    private bool _catalogRequested;

    /// <summary>
    /// Fills the plugin list the first time the panel is shown.
    /// </summary>
    /// <remarks>
    /// The scan used to run only when the user pressed its button, so the dropdown was empty until
    /// then and adding a plugin took two deliberate steps in a fixed order. Nothing about that was
    /// a requirement: the index on disk already knows every module, so the first scan answers from
    /// it in a fraction of a second, and the panel can be ready before the user asks.
    /// A machine whose index is empty pays for a real scan once — on a worker, with the progress
    /// line showing — which is still less work than the press it replaces.
    /// </remarks>
    private void OnPanelLoaded(object sender, RoutedEventArgs e) => RequestCatalog();

    /// <summary>The dropdown was opened; if nothing has filled it yet, fill it now.</summary>
    private void OnPluginComboOpened(object? sender, EventArgs e) => RequestCatalog();

    private void RequestCatalog()
    {
        if (_catalogRequested)
        {
            return;
        }

        _catalogRequested = true;

        if (Rack is { } rack && rack.Available.Count == 0)
        {
            rack.BeginScan(false);
        }
    }

    private static PluginSlotViewModel? SlotOf(object sender) =>
        (sender as FrameworkElement)?.DataContext as PluginSlotViewModel;

    /// <summary>
    /// Reads the standard VST3 folders.
    /// </summary>
    /// <remarks>
    /// The view model runs this on a worker and reads each module in a child process, so this
    /// handler stays instant even when a module is broken. See <see cref="PluginRackViewModel.BeginScan"/>.
    /// </remarks>
    private void OnScan(object sender, RoutedEventArgs e) => Rack?.BeginScan(false);

    /// <summary>
    /// Scans again and reads every module, ignoring what the last scan remembered.
    /// </summary>
    /// <remarks>
    /// The ordinary scan answers unchanged modules from the index, which is what makes a second
    /// launch quick. The one question that cannot answer is whether a file was replaced without
    /// changing its length or its timestamp; this is how a user asks it.
    /// </remarks>
    private void OnRescan(object sender, RoutedEventArgs e) => Rack?.BeginScan(true);

    /// <summary>Adds the picked plugin to the selected chain.</summary>
    private void OnAddPlugin(object sender, RoutedEventArgs e) => Rack?.AddSelected();

    /// <summary>
    /// Takes a source out of the list.
    /// </summary>
    /// <remarks>
    /// <b>The one question this handler asks.</b> A removal deletes the chain that was saved for the
    /// source, plugins and parameters included, and there is no undo — so when there is something to
    /// lose, it is named before it goes. When there is not, asking would be noise: a row with no
    /// plugins on it is the clutter the list is being cleared of.
    /// </remarks>
    private void OnRemoveSource(object sender, RoutedEventArgs e)
    {
        if (Rack is null)
        {
            return;
        }

        if ((sender as FrameworkElement)?.DataContext is not RackTrackViewModel row)
        {
            return;
        }

        // The click must not double as a selection: removing the row the user meant to open would
        // be the same gesture doing two opposite things.
        e.Handled = true;

        if (row.RemovalCostsWork)
        {
            var answer = MessageBox.Show(
                $"移除「{row.DisplayName}」会同时删掉它保存的 {row.PluginCount} 个插件和这些插件当前的参数，删掉之后找不回来。\n\n确定要移除吗？",
                "移除音源",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);

            if (answer != MessageBoxResult.Yes)
            {
                return;
            }
        }

        if (!Rack.RemoveSource(row, out var reason))
        {
            MessageBox.Show(reason ?? "这个音源移除不了。", "移除音源",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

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

    /// <summary>
    /// Opens this plugin's own presets.
    /// </summary>
    /// <remarks>
    /// A plugin's settings are worth keeping separately from a mixer: the same compressor on another
    /// track, the same EQ on another machine. The library belongs to the rack, so a window opened
    /// here is the same one the mixer would open.
    /// </remarks>
    private void OnPresets(object sender, RoutedEventArgs e)
    {
        if (SlotOf(sender) is { } slot)
        {
            App.RequestPluginPresets(slot.InstanceKey);
        }
    }

    /// <summary>
    /// Shows the plugin's own interface, embedded in this panel when the plugin runs in the host
    /// child and offers a window, and as a separate window when it does not.
    /// </summary>
    /// <remarks>
    /// The embedded pane is the default because it is what every mixing console does: the editor
    /// belongs to the channel you are working on, not to the desktop. The floating window stays as
    /// the fallback for in-process stages and for plugins that refuse to be a child window.
    /// </remarks>
    private void OnOpenEditor(object sender, RoutedEventArgs e)
    {
        if (SlotOf(sender) is { } slot)
        {
            OpenEditorFor(slot.InstanceKey);
        }
    }

    /// <summary>
    /// Opens a plugin's own interface from a press anywhere on its row.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The row is what the eye lands on, so it is the control. The alternative — a small button
    /// among six others — made the panel look like every plugin had the same fixed interface,
    /// because the only thing on screen was the generic slider list underneath.
    /// </para>
    /// <para>
    /// A press on one of the row's buttons never arrives here: <see cref="ButtonBase"/> captures
    /// the mouse and marks the event handled, which is exactly the behaviour wanted. The same is
    /// true of the sliders in the parameter list and of the latency text box.
    /// </para>
    /// </remarks>
    private void OnPluginRowClicked(object sender, MouseButtonEventArgs e)
    {
        if (SlotOf(sender) is not { } slot)
        {
            return;
        }

        // Already showing this one. Pressing it again is not a request to tear the interface down
        // and build it again, which would also throw away anything typed into it.
        if (ReferenceEquals(_embeddedSlot, slot) && EditorPane.Visibility == Visibility.Visible)
        {
            e.Handled = true;
            return;
        }

        OpenEditorFor(slot.InstanceKey);
        e.Handled = true;
    }

    /// <summary>
    /// Opens one plugin of the selected chain, the same way the row's own button does.
    /// </summary>
    /// <remarks>
    /// Used when a channel strip's insert cell is clicked: the cell knows which plugin, not how a
    /// window is built, and every rule about embedding belongs to this panel. Returns false when the
    /// plugin is no longer on the chain, so the caller can say nothing rather than open a blank pane.
    /// </remarks>
    public bool OpenEditorFor(string instanceKey)
    {
        var slot = Rack?.SelectedChain?.Chain.Slots
            .FirstOrDefault(s => string.Equals(s.InstanceKey, instanceKey, StringComparison.Ordinal));

        if (slot is null)
        {
            return false;
        }

        if (!TryOpenEmbedded(slot))
        {
            slot.OpenEditor();
        }

        return true;
    }

    private PluginSlotViewModel? _embeddedSlot;

    private bool TryOpenEmbedded(PluginSlotViewModel slot)
    {
        var stage = slot.RemoteStage;
        if (stage is null)
        {
            return false;
        }

        // Replace mode is the panel's old behaviour and the console convention: the pane holds the
        // channel being worked on. With the target switch off, the editor already in the pane is
        // displaced into its own window first — displaced, not closed, because "keep them all" is
        // the only reason to turn the switch off, and a pane can only hold one.
        var previous = _embeddedSlot;

        if (previous is not null && !ReferenceEquals(previous, slot)
            && Rack is { SingleEditorTarget: false })
        {
            CloseEmbeddedEditor();
            previous.OpenEditor();
        }
        else
        {
            CloseEmbeddedEditor();

            // Replace mode also governs the windows the pane does not hold: an editor floated
            // earlier, before the switch was turned back on, is still an editor on screen. The
            // pane's own book only knows about the one it was showing.
            Rack?.CloseOtherEditors(slot.InstanceKey);
        }

        var surface = new PluginSurfaceHost(
            host => stage.AttachRemoteEditor(host),
            () => stage.CloseRemoteEditor());

        _embeddedSlot = slot;

        // The pane's window is built during the next render pass, so the attach answer arrives
        // after this method returns. A plugin without an editor takes the pane away again and the
        // old path reports why, in the plugin's own words.
        surface.AttachFailed += (_, _) =>
        {
            if (!ReferenceEquals(EditorSurface.Child, surface))
            {
                return;
            }

            EditorSurface.Child = null;
            EditorPane.Visibility = Visibility.Collapsed;
            _embeddedSlot = null;

            // The press asked for this plugin's interface and there is none, so the row opens the
            // list that can still do the job. Without this the click lands on an empty panel and
            // the only explanation is a status line further up the row.
            slot.ShowParameters = true;
            slot.OpenEditor();
        };

        EditorTitle.Text = slot.Name;
        EditorSurface.Child = surface;
        EditorPane.Visibility = Visibility.Visible;
        return true;
    }

    private void OnCloseEmbeddedEditor(object sender, RoutedEventArgs e) => CloseEmbeddedEditor();

    /// <summary>Opens the same plugin as a window, for an interface that does not fit the pane.</summary>
    private void OnFloatEmbeddedEditor(object sender, RoutedEventArgs e)
    {
        var slot = _embeddedSlot;
        CloseEmbeddedEditor();
        slot?.OpenEditor();
    }

    private void CloseEmbeddedEditor()
    {
        if (_embeddedSlot is not null)
        {
            Rack?.CaptureSoon();
        }

        if (EditorSurface.Child is PluginSurfaceHost surface)
        {
            // Clearing the child runs DestroyWindowCore, which asks the child process to take the
            // editor down before the pane's window goes away.
            EditorSurface.Child = null;
            _ = surface;
        }

        EditorPane.Visibility = Visibility.Collapsed;
        _embeddedSlot = null;
    }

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
