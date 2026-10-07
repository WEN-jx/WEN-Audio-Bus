using System.Windows.Media;
using WenAudioBus.Core.Apps;

namespace WenAudioBus.ViewModels;

/// <summary>
/// Immutable presentation row for one observed application.
/// Contains no audio API surface — it is a plain projection of a snapshot.
/// </summary>
internal sealed class AudioAppViewModel
{
    private static readonly Brush PlayingBrush = Freeze("#FF6FCF97");
    private static readonly Brush InactiveBrush = Freeze("#FFD9A441");
    private static readonly Brush IdleBrush = Freeze("#FF8A8A8A");
    private static readonly Brush ExitedBrush = Freeze("#FF5C5C5C");

    public AudioAppViewModel(AudioAppSnapshot snapshot)
    {
        Key = snapshot.Key;
        DisplayName = snapshot.DisplayName;
        IsPlaying = snapshot.State == AppState.Playing;

        StateText = snapshot.State switch
        {
            AppState.Playing => "Playing",
            AppState.Inactive => "Inactive",
            AppState.Idle => "Idle",
            AppState.Exited => "Exited",
            _ => snapshot.State.ToString(),
        };

        StateBrush = snapshot.State switch
        {
            AppState.Playing => PlayingBrush,
            AppState.Inactive => InactiveBrush,
            AppState.Idle => IdleBrush,
            _ => ExitedBrush,
        };

        // Filled dot for apps that are actually producing sound, hollow otherwise.
        Glyph = IsPlaying ? "\u25CF" : "\u25CB";

        // Diagnostic only. Never part of identity, never persisted.
        DiagnosticText = snapshot.State == AppState.Exited
            ? $"PID {snapshot.ProcessId}  ·  sessions 0  ·  first {snapshot.FirstSeen:HH:mm:ss}  ·  last {snapshot.LastSeen:HH:mm:ss}"
            : $"PID {snapshot.ProcessId}  ·  sessions {snapshot.SessionCount}  ·  first {snapshot.FirstSeen:HH:mm:ss}  ·  last {snapshot.LastSeen:HH:mm:ss}";
    }

    public string Key { get; }
    public string DisplayName { get; }
    public bool IsPlaying { get; }
    public string StateText { get; }
    public string Glyph { get; }
    public Brush StateBrush { get; }
    public string DiagnosticText { get; }

    private static Brush Freeze(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
