using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using WenAudioBus.Controls;
using WenAudioBus.Core.Dsp;
using WenAudioBus.ViewModels;

namespace WenAudioBus.Views;

/// <summary>
/// The full mixer window.
/// </summary>
/// <remarks>
/// <para>
/// Closing it hides it, exactly like the compact panel: WEN is a resident program, and only the
/// tray's Exit command ends it.
/// </para>
/// <para>
/// Every handler here is thin on purpose — it names what the user did and forwards it to the view
/// model. The output handlers mirror the rack panel's to the letter, because both are places that
/// reach the same value: one compressor, one mode, whichever view set it.
/// </para>
/// </remarks>
public partial class MixerWindow : Window
{
    public MixerWindow()
    {
        InitializeComponent();

        // The input waveforms are streams, and a stream is only worth holding while the console is
        // on screen. Hiding the window (which is what closing it does) gives them back.
        IsVisibleChanged += (_, _) => Model?.SetInputMetering(IsVisible);
        Closed += (_, _) => Model?.SetInputMetering(false);
    }

    private MixerViewModel? Model => DataContext as MixerViewModel;

    /// <summary>Opens the named snapshot library. The library is the mixer's own.</summary>
    private void OnSnapshots(object sender, RoutedEventArgs e) => App.RequestSnapshots();

    /// <summary>
    /// Recalls the snapshot whose mark was pressed, in one gesture.
    /// </summary>
    /// <remarks>
    /// That is the whole point of the strip. A snapshot is a state the user wants back, and
    /// wanting it back used to take opening a list, reading it, and picking from it - three
    /// gestures for the one thing that should be one. The toolbar's 快照 button is still the way
    /// into the library, which is where the parts that genuinely need a window live: naming,
    /// renaming, icons and deleting.
    /// </remarks>
    private void OnSnapshotChip(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MixerSnapshotItemViewModel item })
        {
            Model?.Snapshots.Recall(item.Id);
        }
    }

    /// <summary>Settings, from the mixer's own header.</summary>
    private void OnSettings(object sender, RoutedEventArgs e) => App.RequestSettings();

    /// <summary>
    /// Windows' own sound settings, where the default output device is actually chosen.
    /// </summary>
    private void OnOpenSoundSettings(object sender, RoutedEventArgs e) =>
        MixerViewModel.OpenWindowsSoundSettings();

    /// <summary>
    /// Quick add for the master chain, from the output column.
    /// </summary>
    /// <remarks>
    /// A channel's own cells go through the same picker (see <see cref="InsertSlotStrip"/>); the
    /// output column is not a channel, so it keeps its own button, and both end in one place.
    /// </remarks>
    private void OnQuickAddMasterPlugin(object sender, RoutedEventArgs e) =>
        App.RequestPluginPicker(PluginRackViewModel.MasterKey, Core.Localization.Strings.Current["Label.OutputMasterChain"]);

    /// <summary>Output compression off.</summary>
    private void OnOutputOff(object sender, RoutedEventArgs e) =>
        SetOutputMode(OutputCompressorMode.Off);

    /// <summary>Hands the output to WEN's built-in compressor.</summary>
    private void OnOutputNative(object sender, RoutedEventArgs e) =>
        SetOutputMode(OutputCompressorMode.Native);

    /// <summary>Hands the output to a compressor plugin on the master chain.</summary>
    private void OnOutputPlugin(object sender, RoutedEventArgs e) =>
        SetOutputMode(OutputCompressorMode.Plugin);

    /// <summary>Turns on the built-in compressor to answer the balance hint.</summary>
    private void OnApplyLevelHint(object sender, RoutedEventArgs e) =>
        Model?.Plugins.ApplyLevelHint();

    private void SetOutputMode(OutputCompressorMode mode)
    {
        if (Model is { } model)
        {
            model.Plugins.OutputMode = mode;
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
