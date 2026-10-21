using System.ComponentModel;
using System.Windows;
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
    public MixerWindow() => InitializeComponent();

    private MixerViewModel? Model => DataContext as MixerViewModel;

    /// <summary>Opens the rack on the chain of the column whose insert line was clicked.</summary>
    private void OnOpenChainForChannel(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AudioAppViewModel row)
        {
            Model?.OpenChain(row.Key);
        }
    }

    /// <summary>
    /// Quick add: opens the picker for this strip's chain without leaving the console.
    /// </summary>
    /// <remarks>
    /// The strip stays coarse on purpose. It shows what is inserted and offers one way to add
    /// something; choosing and editing belong to the picker and the rack.
    /// </remarks>
    private void OnQuickAddPlugin(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AudioAppViewModel row)
        {
            OpenPluginPicker(row.Key, row.DisplayName);
        }
    }

    /// <summary>Quick add for the master chain, from the output column.</summary>
    private void OnQuickAddMasterPlugin(object sender, RoutedEventArgs e) =>
        OpenPluginPicker(PluginRackViewModel.MasterKey, "输出（主链）");

    private void OpenPluginPicker(string key, string trackName)
    {
        if (Model?.Plugins is not { } rack)
        {
            return;
        }

        var picker = new PluginPickerWindow(rack, key, trackName) { Owner = this };
        picker.ShowDialog();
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
