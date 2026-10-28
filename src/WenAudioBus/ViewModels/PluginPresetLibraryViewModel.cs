using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Plugins;
using WenAudioBus.Core.Settings;

namespace WenAudioBus.ViewModels;

/// <summary>One preset in the list, with the bits the list shows.</summary>
internal sealed class PluginPresetItemViewModel
{
    public PluginPresetItemViewModel(PluginPreset preset)
    {
        Preset = preset;
    }

    public PluginPreset Preset { get; }

    public string Id => Preset.Id;

    public string Name => Preset.Name;

    public string PluginName => Preset.DisplayName ?? "(未命名插件)";

    public string SizeText => Preset.StateBytes < 1024
        ? $"{Preset.StateBytes} B"
        : $"{Preset.StateBytes / 1024} KB";

    public string UpdatedText => Preset.UpdatedUtc.ToLocalTime().ToString("MM-dd HH:mm");
}

/// <summary>
/// One plugin's presets: save the way it is set now, put one back, rename, delete, import, export.
/// </summary>
/// <remarks>
/// <para>
/// This is the layer a plugin has wanted since the chain existed. The settings remember whatever
/// the rack was when the process ended, and a named snapshot remembers a whole mixer; neither is a
/// way to take one plugin's sound and put it somewhere else. That is what a preset is for.
/// </para>
/// <para>
/// <b>A preset never disturbs a snapshot.</b> Editing or deleting a preset cannot change what a
/// saved snapshot restores, because a snapshot records the plugin's actual parameters inline rather
/// than the name of a preset it once pointed at. Recording the name would be cheaper to write and
/// wrong to restore: a preset edited afterwards would silently change what the snapshot means.
/// </para>
/// <para>
/// <b>An import never overwrites.</b> A preset whose name is taken arrives beside the existing one
/// under a new name. Replacing work the user saved is the one thing an import must not do.
/// </para>
/// </remarks>
internal sealed class PluginPresetLibraryViewModel : INotifyPropertyChanged
{
    private readonly PluginPresetStore _store;
    private readonly PluginRackViewModel _rack;
    private string _statusText = string.Empty;
    private PluginPresetItemViewModel? _selected;

    public PluginPresetLibraryViewModel(PluginRackViewModel rack, PluginPresetStore store)
    {
        _rack = rack;
        _store = store;
        Refresh();
    }

    public ObservableCollection<PluginPresetItemViewModel> Items { get; } = [];

    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (_statusText == value)
            {
                return;
            }

            _statusText = value;
            Raise();
            Raise(nameof(HasStatus));
        }
    }

    public bool HasStatus => _statusText.Length > 0;

    public bool IsEmpty => Items.Count == 0;

    public PluginPresetItemViewModel? Selected
    {
        get => _selected;
        set
        {
            if (_selected == value)
            {
                return;
            }

            _selected = value;
            Raise();
            Raise(nameof(HasSelection));
        }
    }

    public bool HasSelection => _selected is not null;

    /// <summary>The plugin this window is for, or null when no slot is being edited.</summary>
    public PluginSlotViewModel? Slot { get; private set; }

    public string PluginText => Slot is null ? string.Empty : $"{Slot.Name}";

    public bool CanSave => Slot is not null && Slot.Stage is IPluginStateStage;

    /// <summary>
    /// Points the library at one slot. Presets for other plugins are still listed — they are the
    /// user's library — but only this plugin's can be saved to or put back.
    /// </summary>
    public void Show(PluginSlotViewModel? slot)
    {
        Slot = slot;
        Raise(nameof(PluginText));
        Raise(nameof(CanSave));

        Selected = null;
        foreach (var item in Items)
        {
            if (slot is not null && item.Preset.Matches(slot.BinaryPath, slot.ClassId))
            {
                Selected = item;
                break;
            }
        }
    }

    public void Refresh()
    {
        Items.Clear();
        foreach (var preset in _store.Presets)
        {
            Items.Add(new PluginPresetItemViewModel(preset));
        }

        Raise(nameof(IsEmpty));
    }

    /// <summary>Saves the way this plugin is set right now, under a name.</summary>
    public bool SaveAs(string? name)
    {
        if (Slot is null || Slot.Stage is not IPluginStateStage stateful)
        {
            StatusText = "这个插件不能保存预设（没有提供可序列化的状态）";
            return false;
        }

        var payload = stateful.CaptureState();
        if (payload is null || payload.Length == 0)
        {
            StatusText = "这个插件没有交出任何预设数据";
            return false;
        }

        var preset = new PluginPreset
        {
            Name = PluginPresetStore.Text(name) ?? DefaultName(),
            BinaryPath = stateful.PluginBinaryPath ?? string.Empty,
            ClassId = stateful.PluginClassId,
            DisplayName = Slot.Name,
            StateBase64 = Convert.ToBase64String(payload),
            StateBytes = payload.Length,
        };

        var ok = _store.Save(preset);
        Refresh();
        Selected = Items.FirstOrDefault(item => item.Id == preset.Id);

        StatusText = ok
            ? $"已保存「{preset.Name}」（{preset.StateBytes} 字节）"
            : _store.LastSaveError ?? "预设未能保存";

        return ok;
    }

    /// <summary>Puts a preset back on this plugin.</summary>
    public bool Apply(string id)
    {
        var preset = _store.Find(id);
        if (preset is null)
        {
            StatusText = "没有这个预设";
            return false;
        }

        if (Slot is null || Slot.Stage is not IPluginStateStage stateful)
        {
            StatusText = "这里没有可以接收预设的插件";
            return false;
        }

        if (!preset.Matches(stateful.PluginBinaryPath ?? string.Empty, stateful.PluginClassId))
        {
            StatusText = $"「{preset.Name}」是给 {preset.DisplayName ?? "另一个插件"} 的，不是给 {Slot.Name} 的";
            return false;
        }

        var payload = PluginSnapshotSanitizer.TryDecode(preset.StateBase64);
        if (payload is null || payload.Length == 0)
        {
            StatusText = $"「{preset.Name}」的预设数据读不出来";
            return false;
        }

        bool ok = stateful.RestoreState(payload);
        if (ok)
        {
            // The chain's own notice: the settings record and the rack's own display both follow it.
            _rack.NoteChainEdited();
            Slot.RefreshState();
        }

        StatusText = ok ? $"已调用「{preset.Name}」" : $"{Slot.Name} 拒绝了这个预设";
        return ok;
    }

    public bool Rename(string id, string? name)
    {
        // An empty or whitespace name is not a rename: it would leave the preset findable only by
        // its id, which is not a thing a user ever sees.
        if (string.IsNullOrWhiteSpace(name))
        {
            StatusText = "名字不能为空";
            return false;
        }

        return After(_store.Rename(id, name), $"已重命名为「{name}」");
    }

    public bool Delete(string id)
    {
        var name = _store.Find(id)?.Name;
        var ok = _store.Delete(id);
        Refresh();
        Selected = null;
        StatusText = ok ? $"已删除「{name}」" : "没有这个预设";
        return ok;
    }

    public bool Export(string id, string path) =>
        After(_store.Export(id, path), $"已导出到 {path}");

    public bool Import(string path)
    {
        var result = _store.Import(path);
        Refresh();

        var parts = new List<string>();
        if (result.Added > 0)
        {
            parts.Add($"导入 {result.Added} 个");
        }

        if (result.Renamed > 0)
        {
            parts.Add($"{result.Renamed} 个因重名另存");
        }

        if (result.Skipped > 0)
        {
            parts.Add($"{result.Skipped} 个读不出");
        }

        StatusText = string.Join(" · ", parts) + (result.Error is null ? string.Empty : " · " + result.Error);
        return result.Added > 0;
    }

    private bool After(bool ok, string message)
    {
        Refresh();
        StatusText = ok ? message : _store.LastSaveError ?? "操作未能完成";
        return ok;
    }

    private string DefaultName()
    {
        int index = Items.Count + 1;
        string name;
        do
        {
            name = $"预设 {index}";
            index++;
        }
        while (_store.Presets.Any(p => string.Equals(p.Name, name, StringComparison.Ordinal)));

        return name;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
