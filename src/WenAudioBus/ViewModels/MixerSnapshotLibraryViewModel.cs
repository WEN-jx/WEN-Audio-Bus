using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using WenAudioBus.Core.Plugins;
using WenAudioBus.Core.Settings;

namespace WenAudioBus.ViewModels;

/// <summary>
/// One entry in the named snapshot library, as the UI shows it.
/// </summary>
internal sealed class MixerSnapshotItemViewModel : INotifyPropertyChanged
{
    private string _name;
    private string _icon;

    public MixerSnapshotItemViewModel(MixerSnapshot snapshot)
    {
        Snapshot = snapshot;
        _name = snapshot.Name;
        _icon = snapshot.Icon;
    }

    /// <summary>The record this row stands for. Re-read on every save, so it is never a copy.</summary>
    public MixerSnapshot Snapshot { get; }

    public string Id => Snapshot.Id;

    public string Name
    {
        get => _name;
        set
        {
            if (_name == value)
            {
                return;
            }

            _name = value;
            Raise();
            Raise(nameof(Summary));
        }
    }

    public string Icon
    {
        get => _icon;
        set
        {
            if (_icon == value)
            {
                return;
            }

            _icon = value;
            Raise();
        }
    }

    /// <summary>What the snapshot holds, in words the user can check before recalling it.</summary>
    public string Summary
    {
        get
        {
            int plugins = 0;
            foreach (var chain in Snapshot.Chains)
            {
                plugins += chain.Plugins.Count;
            }

            var parts = new List<string>(3);
            parts.Add($"{Snapshot.Apps.Count} 个应用");
            if (Snapshot.Sessions.Count > 0)
            {
                parts.Add($"{Snapshot.Sessions.Count} 个会话");
            }

            parts.Add($"{plugins} 个插件");
            return string.Join(" · ", parts);
        }
    }

    public string UpdatedText => Snapshot.UpdatedUtc.ToLocalTime().ToString("MM-dd HH:mm");

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// One icon a snapshot may carry: the code point, and the word for what it shows.
/// </summary>
internal sealed record SnapshotIconChoice(string Glyph, string Name);

/// <summary>
/// The named mixer snapshots: save, overwrite, rename, re-icon, delete, recall.
/// </summary>
/// <remarks>
/// <para>
/// This is the layer the product was missing. The settings already carried a <i>crash record</i> —
/// whatever the mixer happened to be when the process ended — and that is the right thing to restore
/// on startup but the wrong thing to call on purpose. A named snapshot is a decision the user made:
/// "this is how I want it when I record", "this is how I want it when I take a call". Recalling one
/// is expected to put the mixer back to that moment, not to whatever happened last.
/// </para>
/// <para>
/// <b>Both surfaces share one library.</b> The compact panel and the full mixer are the same rows
/// (V3-1), so there is nothing to keep in sync here: whichever one the user is looking at is reading
/// the same <see cref="MixerSnapshotStore"/> and the same <see cref="MixerViewModel"/>.
/// </para>
/// <para>
/// <b>A recall that cannot do everything still does everything it can, and says what it could
/// not.</b> A plugin that has been uninstalled since the snapshot was taken is not a reason to
/// abandon the faders — it is a reason to restore the faders and name the plugin. Silence here is
/// what made V2-7's half-loaded chain look like success.
/// </para>
/// </remarks>
internal sealed class MixerSnapshotLibraryViewModel : INotifyPropertyChanged
{
    private readonly MixerViewModel _mixer;
    private readonly MixerSnapshotStore _store;
    private MixerSnapshotItemViewModel? _selected;
    private string _statusText = string.Empty;

    public MixerSnapshotLibraryViewModel(MixerViewModel mixer, MixerSnapshotStore store)
    {
        _mixer = mixer;
        _store = store;
        Refresh();

        if (store.LoadState is MixerSnapshotLoadState.Corrupt or MixerSnapshotLoadState.Unreadable)
        {
            _statusText = "快照库无法读取，已从空库开始（原文件未改动）";
        }
    }

    public ObservableCollection<MixerSnapshotItemViewModel> Items { get; } = [];

    /// <summary>What the last action did, and what it could not do.</summary>
    public ObservableCollection<string> Problems { get; } = [];

    public bool HasProblems => Problems.Count > 0;

    public string ProblemsText => string.Join("；", Problems);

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
        }
    }

    public bool HasStatus => _statusText.Length > 0;

    /// <summary>The icons a snapshot may carry, exposed so the UI cannot invent one.</summary>
    public static IReadOnlyList<string> Icons => MixerSnapshotCaps.Icons;

    /// <summary>
    /// The icons with the word for each, for the picker.
    /// </summary>
    /// <remarks>
    /// A picture and a word together, because the picker is the one place the meaning has to be
    /// unmistakable: a headphone and a headset are two pixels apart at this size.
    /// </remarks>
    public static IReadOnlyList<SnapshotIconChoice> IconChoices { get; } =
        [.. MixerSnapshotCaps.Icons.Select(icon => new SnapshotIconChoice(icon, MixerSnapshotCaps.NameOf(icon)))];

    public MixerSnapshotItemViewModel? Selected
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

    public bool IsEmpty => Items.Count == 0;

    /// <summary>True when there is a snapshot to put on the strip. One per name, all in a row.</summary>
    public bool HasItems => Items.Count > 0;

    /// <summary>Re-reads the library from the store, keeping the selection where it can.</summary>
    public void Refresh()
    {
        var keepId = _selected?.Id;

        Items.Clear();
        foreach (var snapshot in _store.Snapshots)
        {
            Items.Add(new MixerSnapshotItemViewModel(snapshot));
        }

        _selected = null;
        Selected = keepId is null ? null : Items.FirstOrDefault(item => item.Id == keepId);
        Raise(nameof(IsEmpty));
        Raise(nameof(HasItems));
    }

    /// <summary>
    /// Records the mixer as it stands, as a new snapshot or over an existing one.
    /// </summary>
    /// <param name="name">The name to save under.</param>
    /// <param name="id">The snapshot to overwrite, or null for a new one.</param>
    /// <param name="icon">One of <see cref="Icons"/>, or null for the default.</param>
    public bool Save(string? name, string? id, string? icon)
    {
        var snapshot = id is not null && _store.Find(id) is { } existing
            ? existing
            : new MixerSnapshot { CreatedUtc = DateTime.UtcNow };

        var text = MixerSnapshotSanitizer.Text(name);
        if (!string.IsNullOrEmpty(text))
        {
            snapshot.Name = text;
        }
        else if (snapshot.Name.Length == 0)
        {
            snapshot.Name = DefaultName();
        }

        if (icon is not null)
        {
            snapshot.Icon = MixerSnapshotSanitizer.Icon(icon);
        }
        else if (id is null)
        {
            // A new snapshot with no icon chosen takes the next picture in the set. Four snapshots
            // that are all headphones are four snapshots the user cannot tell apart at a glance,
            // and telling them apart at a glance is the only reason the marks are there.
            snapshot.Icon = MixerSnapshotCaps.Icons[Items.Count % MixerSnapshotCaps.Icons.Length];
        }

        Capture(snapshot);
        return Commit(snapshot, saved: true);
    }

    /// <summary>Renames a snapshot that is already saved.</summary>
    public bool Rename(string id, string? name)
    {
        var text = MixerSnapshotSanitizer.Text(name);
        if (text is null)
        {
            StatusText = "名称不能为空";
            return false;
        }

        var same = _store.FindByName(text);
        if (same is not null && !string.Equals(same.Id, id, StringComparison.Ordinal))
        {
            StatusText = $"已经有名为「{text}」的快照";
            return false;
        }

        var ok = _store.Rename(id, text);
        Refresh();
        StatusText = ok ? $"已重命名为「{text}」" : (_store.LastSaveError ?? "重命名失败");
        return ok;
    }

    public bool SetIcon(string id, string? icon)
    {
        var ok = _store.SetIcon(id, icon ?? MixerSnapshotCaps.DefaultIcon);
        Refresh();
        if (!ok)
        {
            StatusText = _store.LastSaveError ?? "图标未能保存";
        }

        return ok;
    }

    public bool Delete(string id)
    {
        var name = _store.Find(id)?.Name;
        var ok = _store.Delete(id);
        Refresh();
        StatusText = ok ? $"已删除「{name}」" : "没有这个快照";
        return ok;
    }

    /// <summary>
    /// Puts a saved snapshot back on the mixer.
    /// </summary>
    public bool Recall(string id)
    {
        var snapshot = _store.Find(id);
        if (snapshot is null)
        {
            StatusText = "没有这个快照";
            return false;
        }

        Problems.Clear();

        int apps = 0;
        int sessions = 0;
        int missingApps = 0;

        var rows = _mixer.MixerChannels.ToDictionary(row => row.Key, StringComparer.Ordinal);

        // Levels first: they are what the user hears, and they do not depend on a plugin loading.
        foreach (var saved in snapshot.Apps)
        {
            if (!rows.TryGetValue(saved.Key, out var row))
            {
                Problems.Add($"{saved.Name ?? saved.Key}：现在没有这个应用");
                missingApps++;
                continue;
            }

            if (!row.VolumeAvailable)
            {
                // Not a failure to restore, but not a restoration either: the row has no level to
                // write, and it is already saying so in the mixer. Counting it as restored would be
                // the same silence that made a half-loaded chain look like success.
                Problems.Add($"{saved.Name ?? saved.Key}：现在无法写入音量");
                missingApps++;
                continue;
            }

            row.Volume = saved.Volume;
            row.Mute = saved.Mute;
            apps++;
        }

        foreach (var saved in snapshot.Sessions)
        {
            if (!rows.TryGetValue(saved.AppKey, out var row))
            {
                continue;
            }

            var sessionRow = row.SessionRows.FirstOrDefault(
                candidate => string.Equals(candidate.InstanceId, saved.InstanceId, StringComparison.Ordinal));
            if (sessionRow is null)
            {
                // A session id only lasts as long as the session does. Not finding it is normal
                // after a restart, and the application-level value above has already covered it.
                continue;
            }

            if (!sessionRow.VolumeAvailable)
            {
                // A session that cannot be written is not one that failed to restore; it is one that
                // never had a level to restore, and the row already says so where the user can see it.
                continue;
            }

            sessionRow.Volume = saved.Volume;
            sessionRow.Mute = saved.Mute;
            sessions++;
        }

        // Then the plugins, which are the part that can fail.
        bool pluginsOk = _mixer.Plugins.ApplyMixerSnapshot(snapshot.Chains, snapshot.Output);
        foreach (var problem in _mixer.Plugins.SnapshotProblems)
        {
            Problems.Add(problem);
        }

        Raise(nameof(HasProblems));
        Raise(nameof(ProblemsText));

        var parts = new List<string>();
        parts.Add($"应用 {apps}/{snapshot.Apps.Count}");
        if (snapshot.Sessions.Count > 0)
        {
            parts.Add($"会话 {sessions}/{snapshot.Sessions.Count}");
        }

        StatusText = Problems.Count == 0
            ? $"已调用「{snapshot.Name}」（{string.Join(" · ", parts)}）"
            : $"已调用「{snapshot.Name}」，{Problems.Count} 项未能恢复：{ProblemsText}";

        return missingApps == 0 && pluginsOk;
    }

    /// <summary>Reads the mixer into a snapshot, without saving it.</summary>
    private void Capture(MixerSnapshot snapshot)
    {
        snapshot.UpdatedUtc = DateTime.UtcNow;
        snapshot.Apps.Clear();
        snapshot.Sessions.Clear();

        foreach (var row in _mixer.MixerChannels)
        {
            snapshot.Apps.Add(new MixerAppSnapshot
            {
                Key = row.Key,
                Name = row.DisplayName,
                Volume = row.Volume,
                Mute = row.Mute,
            });

            // Only recorded when the application actually has several: a single session duplicates
            // the application's own value, and restoring both would be two writes racing.
            if (row.SessionRows.Count > 1)
            {
                foreach (var session in row.SessionRows)
                {
                    snapshot.Sessions.Add(new MixerSessionSnapshot
                    {
                        AppKey = row.Key,
                        InstanceId = session.InstanceId,
                        Volume = session.Volume,
                        Mute = session.Mute,
                    });
                }
            }
        }

        snapshot.Chains = _mixer.Plugins.CaptureChainsNow();
        snapshot.Output = _mixer.Plugins.CaptureOutputNow();
    }

    private bool Commit(MixerSnapshot snapshot, bool saved)
    {
        var ok = _store.Save(snapshot);
        Refresh();
        Selected = Items.FirstOrDefault(item => item.Id == snapshot.Id);

        StatusText = ok
            ? saved ? $"已保存「{snapshot.Name}」" : $"已更新「{snapshot.Name}」"
            : _store.LastSaveError ?? "快照未能保存";

        return ok;
    }

    private string DefaultName()
    {
        int index = Items.Count + 1;
        string name;
        do
        {
            name = $"快照 {index}";
            index++;
        }
        while (_store.FindByName(name) is not null);

        return name;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
