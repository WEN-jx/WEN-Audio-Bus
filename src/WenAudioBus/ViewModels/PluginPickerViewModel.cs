using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Data;
using WenAudioBus.Core.Plugins;

namespace WenAudioBus.ViewModels;

/// <summary>
/// The quick picker the console strip opens: scan, search, insert — without leaving the console.
/// </summary>
/// <remarks>
/// <para>
/// It is a view over the rack's own catalog, not a second scanner. The strip and the rack must
/// never disagree about what was found, and a second scan path would be a second place for the
/// "is it safe to run on the UI thread" question to be answered wrongly.
/// </para>
/// <para>
/// The insert itself goes through <see cref="PluginRackViewModel.AddPluginToChain"/>, so the
/// latency replan, the output-compressor hand-over and the chain save all happen exactly as they
/// do when the same plugin is added from the rack.
/// </para>
/// </remarks>
internal sealed class PluginPickerViewModel : INotifyPropertyChanged
{
    private readonly PluginRackViewModel _rack;
    private string _filter = string.Empty;
    private PluginCatalogRowViewModel? _selected;
    private bool _insertTried;

    public PluginPickerViewModel(PluginRackViewModel rack, string trackKey, string trackName)
    {
        _rack = rack ?? throw new ArgumentNullException(nameof(rack));
        TrackKey = trackKey ?? throw new ArgumentNullException(nameof(trackKey));
        TrackName = trackName;

        // A view of its own, not the collection's default view: the default view is shared with
        // whatever else binds to Available, so a filter typed here would silently filter the rack's
        // own dropdown too, and it would stay filtered after this window closed.
        Items = new ListCollectionView(rack.Available) { Filter = Matches };

        _rack.Available.CollectionChanged += OnAvailableChanged;
        _rack.PropertyChanged += OnRackPropertyChanged;

        // The rack panel fills its dropdown the first time it is shown, but this window can be the
        // first thing a user opens on a fresh install (the console strip, before ever visiting the
        // rack). An empty list here used to mean "stop and press the scan button first", which was
        // the same two deliberate steps in a fixed order the rack no longer asks for. The scan
        // answers unchanged modules from the index, so on any machine that has been started once
        // this fills the list before the finger leaves the mouse.
        if (_rack.Available.Count == 0)
        {
            _rack.BeginScan();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The chain the picker inserts into.</summary>
    public string TrackKey { get; }

    /// <summary>The strip's name, shown in the title so the target is never in doubt.</summary>
    public string TrackName { get; }

    /// <summary>The rack's catalog, filtered by <see cref="FilterText"/>.</summary>
    public ICollectionView Items { get; }

    public string FilterText
    {
        get => _filter;
        set
        {
            if (string.Equals(_filter, value, StringComparison.Ordinal))
            {
                return;
            }

            _filter = value ?? string.Empty;
            Items.Refresh();
            Raise(nameof(FilterText));
            Raise(nameof(EmptyHint));
            Raise(nameof(IsEmpty));
        }
    }

    public PluginCatalogRowViewModel? Selected
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(_selected, value))
            {
                return;
            }

            _selected = value;
            Raise(nameof(Selected));
            Raise(nameof(CanInsert));
        }
    }

    /// <summary>The scan's own progress line, so the picker can start a scan itself.</summary>
    public string ScanText => _rack.ScanText;

    /// <summary>Which folders were searched and which modules refused, for the hover.</summary>
    public string ScanTooltip => _rack.ScanTooltip;

    /// <summary>Why an insert did not happen, when the rack knows.</summary>
    /// <remarks>
    /// Empty until this picker has actually tried an insert. The rack's status line is about the
    /// rack, and showing its last message here would greet the user with a sentence about
    /// something he did not do on this screen.
    /// </remarks>
    public string StatusText => _insertTried ? _rack.StatusText : string.Empty;

    public bool CanInsert => _selected is not null;

    /// <summary>True when the filtered list has nothing to show.</summary>
    public bool IsEmpty => Items.IsEmpty;

    /// <summary>What to show when the list is empty: never an empty box.</summary>
    public string EmptyHint =>
        _rack.Available.Count == 0
            ? "还没有扫描到插件。点“扫描 VST3”，扫描完成后在这里选一个插入。"
            : "没有插件匹配这个筛选。";

    public void Scan() => _rack.BeginScan();

    /// <summary>Inserts the selected plugin into the strip's chain.</summary>
    public bool Insert()
    {
        if (_selected is null)
        {
            return false;
        }

        bool added = _rack.AddPluginToChain(TrackKey, _selected);
        _insertTried = true;
        Raise(nameof(StatusText));
        return added;
    }

    public void Detach()
    {
        _rack.Available.CollectionChanged -= OnAvailableChanged;
        _rack.PropertyChanged -= OnRackPropertyChanged;
    }

    private bool Matches(object item)
    {
        if (item is not PluginCatalogRowViewModel row)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(_filter))
        {
            return true;
        }

        return row.DisplayName.Contains(_filter, StringComparison.OrdinalIgnoreCase)
            || row.Descriptor.FileName.Contains(_filter, StringComparison.OrdinalIgnoreCase)
            || row.VendorText.Contains(_filter, StringComparison.OrdinalIgnoreCase);
    }

    private void OnAvailableChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // The scan finishes while the picker is open, so the list has to catch up by itself.
        Items.Refresh();
        Raise(nameof(EmptyHint));
        Raise(nameof(IsEmpty));
        Raise(nameof(ScanText));
        Raise(nameof(ScanTooltip));
    }

    private void OnRackPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PluginRackViewModel.ScanText) or nameof(PluginRackViewModel.StatusText))
        {
            Raise(nameof(ScanText));
            Raise(nameof(ScanTooltip));
            Raise(nameof(StatusText));
        }
    }

    private void Raise(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
