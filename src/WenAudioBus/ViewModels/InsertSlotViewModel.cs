using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace WenAudioBus.ViewModels;

/// <summary>
/// One insert cell on a channel strip: either a place to put a plugin, or the plugin that is there.
/// </summary>
/// <remarks>
/// <para>
/// A cell is not a copy of the chain and holds no plugin state. It carries two things the strip
/// needs: the plugin's instance key, so a click can open that plugin's own window, and its name, so
/// the cell can say what is in it. Both are filled from the chain on the refresh the mixer already
/// runs.
/// </para>
/// <para>
/// The object is reused for the life of the row. A strip whose cells were replaced on every refresh
/// would drop the click the user is making on one of them, and the refresh runs on a tick.
/// </para>
/// </remarks>
internal sealed class InsertSlotViewModel : INotifyPropertyChanged
{
    /// <summary>What an empty cell reads as. A cell, not a button: the whole cell is the target.</summary>
    public const string EmptyLabel = "+";

    private string? _instanceKey;
    private string _label = EmptyLabel;
    private int _hidden;

    public InsertSlotViewModel(int index, string trackKey)
    {
        Index = index;
        TrackKey = trackKey;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Position in the strip, from the top.</summary>
    public int Index { get; }

    /// <summary>The channel this cell belongs to.</summary>
    public string TrackKey { get; }

    /// <summary>Stable id for the UI automation tree: one cell, one index, one channel.</summary>
    public string AutomationId => $"WenInsertSlot{Index}";

    /// <summary>The plugin in this cell, or null when the cell is empty or stands for several.</summary>
    public string? InstanceKey => _instanceKey;

    /// <summary>True when this cell is a place to insert something.</summary>
    public bool IsEmpty => _instanceKey is null && _hidden == 0;

    /// <summary>True when this cell stands for plugins the strip has no cell left to name.</summary>
    public bool IsOverflow => _hidden > 0;

    /// <summary>What the cell reads as.</summary>
    public string Label => _label;

    public string Tooltip => IsEmpty
        ? "点一下插一个插件"
        : IsOverflow
            ? $"这条链上还有 {_hidden} 个插件：点一下打开完整列表"
            : $"点一下打开 {_label} 的窗口调参数";

    /// <summary>Fills the cell with the plugin at this position.</summary>
    internal void Fill(string instanceKey, string name) => Set(instanceKey, 0, name);

    /// <summary>
    /// Turns the cell into a count of what the strip cannot name.
    /// </summary>
    /// <remarks>
    /// A chain longer than the strip must not silently lose its tail: the last cell says how many
    /// are past it, and opens the chain itself when clicked.
    /// </remarks>
    internal void FillOverflow(int hidden) => Set(null, hidden, $"还有 {hidden} 个…");

    /// <summary>Empties the cell.</summary>
    internal void Clear() => Set(null, 0, EmptyLabel);

    private void Set(string? instanceKey, int hidden, string label)
    {
        bool structure = !string.Equals(_instanceKey, instanceKey, StringComparison.Ordinal) || _hidden != hidden;
        bool text = !string.Equals(_label, label, StringComparison.Ordinal);

        if (!structure && !text)
        {
            return;
        }

        _instanceKey = instanceKey;
        _hidden = hidden;
        _label = label;

        if (structure)
        {
            Raise(nameof(InstanceKey));
            Raise(nameof(IsEmpty));
            Raise(nameof(IsOverflow));
        }

        Raise(nameof(Label));
        Raise(nameof(Tooltip));
    }

    private void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
