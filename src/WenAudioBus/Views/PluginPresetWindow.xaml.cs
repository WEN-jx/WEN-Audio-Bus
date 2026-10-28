using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using WenAudioBus.Core.Plugins;
using WenAudioBus.ViewModels;

namespace WenAudioBus.Views;

/// <summary>
/// One plugin's presets, in a window of its own.
/// </summary>
/// <remarks>
/// Bound to the rack's own preset library over the slot the user clicked, so this is a view of one
/// library rather than a second one. Closing hides it, like every other window here.
/// </remarks>
public partial class PluginPresetWindow : Window
{
    private bool _followingSelection;

    internal PluginPresetWindow(PluginPresetLibraryViewModel library)
    {
        InitializeComponent();

        DataContext = library;
        FollowSelection();
    }

    private PluginPresetLibraryViewModel? Library => DataContext as PluginPresetLibraryViewModel;

    /// <summary>Points the window at one slot. A second click re-uses the same window.</summary>
    internal void ShowSlot(PluginSlotViewModel? slot)
    {
        if (Library is { } library)
        {
            library.Show(slot);
        }

        FollowSelection();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => FollowSelection();

    private void FollowSelection()
    {
        if (_followingSelection || Library?.Selected is not { } item)
        {
            return;
        }

        _followingSelection = true;
        NameBox.Text = item.Name;
        _followingSelection = false;
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (Library is null)
        {
            return;
        }

        Library.SaveAs(NameBox.Text);
        FollowSelection();
    }

    private void OnApply(object sender, RoutedEventArgs e)
    {
        if (Library?.Selected is { } item)
        {
            Library.Apply(item.Id);
        }
    }

    private void OnRename(object sender, RoutedEventArgs e)
    {
        if (Library?.Selected is not { } item)
        {
            return;
        }

        if (Library.Rename(item.Id, NameBox.Text))
        {
            FollowSelection();
        }
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (Library?.Selected is not { } item)
        {
            return;
        }

        var answer = MessageBox.Show(
            this,
            $"删除预设「{item.Name}」？已保存的完整快照不受影响。",
            "插件预设",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (answer == MessageBoxResult.Yes)
        {
            Library.Delete(item.Id);
        }
    }

    private void OnExport(object sender, RoutedEventArgs e)
    {
        if (Library?.Selected is not { } item)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "导出预设",
            Filter = "WEN 预设 (*.wenpreset)|*.wenpreset",
            DefaultExt = PluginPresetStore.ExportExtension,
            FileName = item.Name + PluginPresetStore.ExportExtension,
        };

        if (dialog.ShowDialog(this) == true)
        {
            Library.Export(item.Id, dialog.FileName);
        }
    }

    private void OnImport(object sender, RoutedEventArgs e)
    {
        if (Library is null)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "导入预设",
            Filter = "WEN 预设 (*.wenpreset)|*.wenpreset|所有文件 (*.*)|*.*",
            DefaultExt = PluginPresetStore.ExportExtension,
        };

        if (dialog.ShowDialog(this) == true && File.Exists(dialog.FileName))
        {
            Library.Import(dialog.FileName);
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
