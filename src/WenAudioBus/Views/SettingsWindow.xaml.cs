using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using WenAudioBus.Core.Localization;

namespace WenAudioBus.Views;

/// <summary>
/// The settings window. Three choices, written as they are made.
/// </summary>
/// <remarks>
/// The window holds no state of its own: it is handed a model built over the settings store, and
/// everything it shows is read back from there. Closing it is hiding it, so reopening it is
/// instant and never leaves a second copy of the same preference to argue with the first.
/// </remarks>
public partial class SettingsWindow : Window
{
    public SettingsWindow() => InitializeComponent();

    /// <summary>Where the product keeps what it owns, so the button knows what to open.</summary>
    internal string? DataDirectory { get; set; }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        // The list's rows are plain records whose text is read from the table when asked, so after
        // a switch every row has to be asked again - including the one that was just selected.
        LanguageBox.Items.Refresh();
        LanguageBox.SelectedItem = (DataContext as ViewModels.SettingsViewModel)?.SelectedLanguage;

        // The look list names itself in the same table, so it changes with the language too. It is
        // checked for null because selecting a language while the window is still being built can
        // reach this handler before the second list exists.
        if (ThemeBox is null)
        {
            return;
        }

        ThemeBox.Items.Refresh();
        ThemeBox.SelectedItem = (DataContext as ViewModels.SettingsViewModel)?.SelectedTheme;
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        // The palette has already been swapped by the model. Refreshing the list is only so the
        // selection stays on the row the user clicked while the rows redraw in the new colours.
        if (LanguageBox is not null)
        {
            LanguageBox.Items.Refresh();
        }

        ThemeBox.Items.Refresh();
        ThemeBox.SelectedItem = (DataContext as ViewModels.SettingsViewModel)?.SelectedTheme;
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(DataDirectory))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(DataDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                ex.Message,
                Strings.Current["Settings.Data"],
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Hide();
}
