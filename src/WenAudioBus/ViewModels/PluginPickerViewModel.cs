using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Data;
using WenAudioBus.Core.Localization;
using WenAudioBus.Core.Plugins;

namespace WenAudioBus.ViewModels;

/// <summary>
/// One category row in a two-step (Pro Tools-style) plugin picker.
/// </summary>
internal sealed record PluginCategoryOptionViewModel(string Key, string Label, int Count)
{
    public string DisplayText => $"{Label} ({Count})";

    public override string ToString() => DisplayText;
}

/// <summary>
/// The quick picker the console strip opens: pick category first, then pick the plugin — Pro Tools style.
/// </summary>
internal sealed class PluginPickerViewModel : INotifyPropertyChanged
{
    private readonly PluginRackViewModel _rack;
    private string _filter = string.Empty;
    private string _selectedCategoryKey = PluginCategoryClassifier.All;
    private PluginCategoryOptionViewModel? _selectedCategory;
    private PluginCatalogRowViewModel? _selected;
    private bool _insertTried;

    public PluginPickerViewModel(PluginRackViewModel rack, string trackKey, string trackName)
    {
        _rack = rack ?? throw new ArgumentNullException(nameof(rack));
        TrackKey = trackKey ?? throw new ArgumentNullException(nameof(trackKey));
        TrackName = trackName;

        // A view of its own, not the collection's default view: the default view is shared with
        // whatever else binds to Available, so a filter typed here never disturbs the rack dropdown.
        Items = new ListCollectionView(rack.Available) { Filter = Matches };
        Categories = new ObservableCollection<PluginCategoryOptionViewModel>();

        _rack.Available.CollectionChanged += OnAvailableChanged;
        _rack.PropertyChanged += OnRackPropertyChanged;
        Strings.Current.PropertyChanged += OnLanguageChanged;

        RebuildCategories();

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

    /// <summary>Categories available for two-step selection, each with live matching count.</summary>
    public ObservableCollection<PluginCategoryOptionViewModel> Categories { get; }

    /// <summary>The rack's catalog, filtered by <see cref="SelectedCategory"/> and <see cref="FilterText"/>.</summary>
    public ICollectionView Items { get; }

    public PluginCategoryOptionViewModel? SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (value is null || ReferenceEquals(_selectedCategory, value))
            {
                return;
            }

            _selectedCategory = value;
            _selectedCategoryKey = value.Key;
            Raise(nameof(SelectedCategory));
            Items.Refresh();
            if (_selected is not null && !Matches(_selected))
            {
                Selected = null;
            }

            Raise(nameof(EmptyHint));
            Raise(nameof(IsEmpty));
            Raise(nameof(DetailHeaderText));
        }
    }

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
            RebuildCategories();
            Items.Refresh();
            if (_selected is not null && !Matches(_selected))
            {
                Selected = null;
            }

            Raise(nameof(FilterText));
            Raise(nameof(EmptyHint));
            Raise(nameof(IsEmpty));
            Raise(nameof(DetailHeaderText));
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

    /// <summary>Header summarizing the active category and count of matching plugins.</summary>
    public string DetailHeaderText
    {
        get
        {
            var categoryName = PluginCategoryClassifier.LabelFor(_selectedCategoryKey);
            int count = _rack.Available.Count(Matches);
            return $"{Strings.Current["Label.PluginDetail"]} · {categoryName} ({count})";
        }
    }

    /// <summary>The scan's own progress line, so the picker can start a scan itself.</summary>
    public string ScanText => _rack.ScanText;

    /// <summary>Which folders were searched and which modules refused, for the hover.</summary>
    public string ScanTooltip => _rack.ScanTooltip;

    /// <summary>Why an insert did not happen, when the rack knows.</summary>
    public string StatusText => _insertTried ? _rack.StatusText : string.Empty;

    public bool CanInsert => _selected is not null;

    /// <summary>True when the filtered list has nothing to show.</summary>
    public bool IsEmpty => Items.IsEmpty;

    /// <summary>What to show when the list is empty: never an empty box.</summary>
    public string EmptyHint =>
        _rack.Available.Count == 0
            ? Strings.Current["Picker.EmptyNoScan"]
            : Strings.Current["Picker.EmptyFiltered"];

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
        Strings.Current.PropertyChanged -= OnLanguageChanged;
    }

    private void RebuildCategories()
    {
        var textMatches = _rack.Available.Where(MatchesSearch).ToList();
        var counts = textMatches
            .GroupBy(r => r.CategoryKey, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        Categories.Clear();
        Categories.Add(new PluginCategoryOptionViewModel(
            PluginCategoryClassifier.All,
            PluginCategoryClassifier.LabelFor(PluginCategoryClassifier.All),
            textMatches.Count));

        foreach (var key in PluginCategoryClassifier.OrderedKeys)
        {
            if (counts.TryGetValue(key, out int count) && count > 0)
            {
                Categories.Add(new PluginCategoryOptionViewModel(
                    key,
                    PluginCategoryClassifier.LabelFor(key),
                    count));
            }
        }

        var next = Categories.FirstOrDefault(c => string.Equals(c.Key, _selectedCategoryKey, StringComparison.Ordinal))
            ?? Categories.FirstOrDefault();

        _selectedCategory = next;
        _selectedCategoryKey = next?.Key ?? PluginCategoryClassifier.All;
        Raise(nameof(SelectedCategory));
        Raise(nameof(DetailHeaderText));
    }

    private bool Matches(object item)
    {
        if (item is not PluginCatalogRowViewModel row)
        {
            return false;
        }

        if (!string.Equals(_selectedCategoryKey, PluginCategoryClassifier.All, StringComparison.Ordinal)
            && !string.Equals(row.CategoryKey, _selectedCategoryKey, StringComparison.Ordinal))
        {
            return false;
        }

        return MatchesSearch(row);
    }

    private bool MatchesSearch(PluginCatalogRowViewModel row)
    {
        if (string.IsNullOrWhiteSpace(_filter))
        {
            return true;
        }

        return row.DisplayName.Contains(_filter, StringComparison.OrdinalIgnoreCase)
            || row.Descriptor.FileName.Contains(_filter, StringComparison.OrdinalIgnoreCase)
            || row.VendorText.Contains(_filter, StringComparison.OrdinalIgnoreCase)
            || row.CategoryText.Contains(_filter, StringComparison.OrdinalIgnoreCase);
    }

    private void OnAvailableChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RebuildCategories();
        Items.Refresh();
        Raise(nameof(EmptyHint));
        Raise(nameof(IsEmpty));
        Raise(nameof(DetailHeaderText));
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

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        RebuildCategories();
        Raise(nameof(EmptyHint));
        Raise(nameof(DetailHeaderText));
        Items.Refresh();
    }

    private void Raise(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
