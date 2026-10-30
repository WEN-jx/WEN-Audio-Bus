using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using WenAudioBus.ViewModels;

namespace WenAudioBus.Views;

/// <summary>
/// The named mixer snapshot library, in a window of its own.
/// </summary>
/// <remarks>
/// <para>
/// Bound to the mixer's own <see cref="MixerSnapshotLibraryViewModel"/>, so this is a view of one
/// library rather than a second one. That is what makes the compact panel and the full mixer agree:
/// they do not synchronise, because there is nothing to synchronise.
/// </para>
/// <para>
/// Closing hides it, like every other window here.
/// </para>
/// </remarks>
public partial class MixerSnapshotWindow : Window
{
    private bool _followingSelection;

    /// <summary>The icon the next save, or the selected snapshot, is using.</summary>
    private string _icon = Core.Settings.MixerSnapshotCaps.DefaultIcon;

    internal MixerSnapshotWindow(MixerSnapshotLibraryViewModel library)
    {
        InitializeComponent();

        DataContext = library;
        FollowSelection();
    }

    private MixerSnapshotLibraryViewModel? Library => DataContext as MixerSnapshotLibraryViewModel;

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => FollowSelection();

    /// <summary>Puts the selected snapshot's name and icon in the editing row.</summary>
    private void FollowSelection()
    {
        if (_followingSelection || Library?.Selected is not { } item)
        {
            return;
        }

        _followingSelection = true;
        NameBox.Text = item.Name;
        _icon = item.Icon;
        _followingSelection = false;
    }

    /// <summary>
    /// Applies an icon to the selected snapshot, or keeps it for the next save.
    /// </summary>
    /// <remarks>
    /// No selection is not an error: the palette is also how a new snapshot is given its picture
    /// before it exists, so the choice is remembered and applied when it is saved.
    /// </remarks>
    private void OnIconClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: SnapshotIconChoice choice })
        {
            return;
        }

        _icon = choice.Glyph;

        if (Library?.Selected is { } item)
        {
            Library.SetIcon(item.Id, choice.Glyph);
        }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        Library?.Save(NameBox.Text, id: null, _icon);
    }

    private void OnOverwrite(object sender, RoutedEventArgs e)
    {
        if (Library?.Selected is not { } item)
        {
            return;
        }

        // The name box is left alone unless it holds something: overwriting is about the contents,
        // and silently renaming a snapshot the user addressed by its existing name would be a
        // surprise they did not ask for.
        var name = string.IsNullOrWhiteSpace(NameBox.Text) ? item.Name : NameBox.Text;
        Library.Save(name, id: item.Id, icon: _icon);
    }

    private void OnRename(object sender, RoutedEventArgs e)
    {
        if (Library?.Selected is not { } item)
        {
            return;
        }

        if (Library.Rename(item.Id, NameBox.Text))
        {
            Library.Refresh();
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
            $"删除快照「{item.Name}」？",
            "Mixer 快照",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (answer == MessageBoxResult.Yes)
        {
            Library.Delete(item.Id);
        }
    }

    private void OnRecall(object sender, RoutedEventArgs e)
    {
        if (Library?.Selected is not { } item)
        {
            return;
        }

        Library.Recall(item.Id);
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
