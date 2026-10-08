using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using WenAudioBus.Core.Apps;

namespace WenAudioBus.ViewModels;

/// <summary>
/// Observable presentation row for one observed application.
/// </summary>
/// <remarks>
/// <para>
/// Mutable on purpose: the row instance is kept alive across model updates so
/// that a Slider the user is currently dragging is never replaced underneath
/// the pointer.
/// </para>
/// <para>
/// Contains no audio API surface. Volume/mute writes are delegated upward, so
/// the View and ViewModel never touch Core Audio directly.
/// </para>
/// </remarks>
internal sealed class AudioAppViewModel : INotifyPropertyChanged
{
    private static readonly Brush PlayingBrush = Freeze("#FF6FCF97");
    private static readonly Brush InactiveBrush = Freeze("#FFD9A441");
    private static readonly Brush IdleBrush = Freeze("#FF8A8A8A");
    private static readonly Brush ExitedBrush = Freeze("#FF5C5C5C");
    private static readonly Brush EnabledBrush = Freeze("#FFCFCFCF");
    private static readonly Brush DisabledBrush = Freeze("#FF5C5C5C");

    private readonly Action<string?, float> _setVolume;
    private readonly Action<string?, bool> _setMute;

    /// <summary>True while the model is being pushed into this row (prevents write-back).</summary>
    private bool _applyingModel;

    private string _displayName = "Unknown";
    private string _stateText = "Idle";
    private string _glyph = "\u25CB";
    private Brush _stateBrush = IdleBrush;
    private string _diagnosticText = string.Empty;
    private bool _isPlaying;
    private bool _volumeAvailable;
    private string _controlNote = string.Empty;
    private float _volume = 1f;
    private bool _mute;

    public AudioAppViewModel(AudioAppSnapshot snapshot, Action<string?, float> setVolume, Action<string?, bool> setMute)
    {
        Key = snapshot.Key;
        _setVolume = setVolume;
        _setMute = setMute;
        Apply(snapshot);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Key { get; }

    /// <summary>Instance id of the single controllable session, or null.</summary>
    public string? SessionInstanceId { get; private set; }

    public string DisplayName
    {
        get => _displayName;
        private set => Set(ref _displayName, value);
    }

    public string StateText
    {
        get => _stateText;
        private set => Set(ref _stateText, value);
    }

    public string Glyph
    {
        get => _glyph;
        private set => Set(ref _glyph, value);
    }

    public Brush StateBrush
    {
        get => _stateBrush;
        private set => Set(ref _stateBrush, value);
    }

    public string DiagnosticText
    {
        get => _diagnosticText;
        private set => Set(ref _diagnosticText, value);
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        private set => Set(ref _isPlaying, value);
    }

    public bool VolumeAvailable
    {
        get => _volumeAvailable;
        private set
        {
            if (Set(ref _volumeAvailable, value))
            {
                Raise(nameof(VolumeBrush));
                Raise(nameof(VolumeText));
            }
        }
    }

    public string ControlNote
    {
        get => _controlNote;
        private set
        {
            if (Set(ref _controlNote, value))
            {
                Raise(nameof(HasControlNote));
            }
        }
    }

    public bool HasControlNote => _controlNote.Length > 0;

    public Brush VolumeBrush => _volumeAvailable ? EnabledBrush : DisabledBrush;

    /// <summary>Session volume in [0, 1]. Two-way bound to the slider.</summary>
    public float Volume
    {
        get => _volume;
        set
        {
            var clamped = Clamp(value);
            if (Math.Abs(_volume - clamped) < 0.0005f)
            {
                return;
            }

            _volume = clamped;
            Raise(nameof(Volume));
            Raise(nameof(VolumeText));

            if (!_applyingModel)
            {
                _setVolume(SessionInstanceId, clamped);
            }
        }
    }

    /// <summary>
    /// Percentage label for the row. When the application has no controllable
    /// session there is no volume to report — showing the slider's default
    /// position as a real percentage would be inventing a value, so the row
    /// reads "--" instead.
    /// </summary>
    public string VolumeText => VolumeAvailable ? $"{Math.Round(_volume * 100)}%" : "--";

    /// <summary>Session mute state. Two-way bound to the mute toggle.</summary>
    public bool Mute
    {
        get => _mute;
        set
        {
            if (_mute == value)
            {
                return;
            }

            _mute = value;
            Raise(nameof(Mute));
            Raise(nameof(MuteGlyph));

            if (!_applyingModel)
            {
                _setMute(SessionInstanceId, value);
            }
        }
    }

    /// <summary>
    /// Mute / unmute glyph from the Segoe MDL2 Assets icon font (E767 volume,
    /// E74F mute). Deliberately not an emoji: the colour-emoji glyphs have no
    /// coverage in the default UI font and render as a placeholder box.
    /// </summary>
    public string MuteGlyph => _mute ? "\uE74F" : "\uE767";

    /// <summary>Pushes a fresh model snapshot into this row without writing back to Windows.</summary>
    public void Apply(AudioAppSnapshot snapshot)
    {
        _applyingModel = true;
        try
        {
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

            SessionInstanceId = snapshot.PrimarySessionInstanceId;
            VolumeAvailable = snapshot.VolumeAvailable;
            ControlNote = DescribeUnavailability(snapshot);

            var volume = Clamp(snapshot.Volume);
            if (Math.Abs(_volume - volume) >= 0.0005f)
            {
                _volume = volume;
                Raise(nameof(Volume));
                Raise(nameof(VolumeText));
            }

            if (_mute != snapshot.Mute)
            {
                _mute = snapshot.Mute;
                Raise(nameof(Mute));
                Raise(nameof(MuteGlyph));
            }

            // Diagnostic only. Never part of identity, never persisted.
            DiagnosticText = snapshot.State == AppState.Exited
                ? $"PID {snapshot.ProcessId}  ·  sessions 0  ·  first {snapshot.FirstSeen:HH:mm:ss}  ·  last {snapshot.LastSeen:HH:mm:ss}"
                : $"PID {snapshot.ProcessId}  ·  sessions {snapshot.SessionCount}  ·  first {snapshot.FirstSeen:HH:mm:ss}  ·  last {snapshot.LastSeen:HH:mm:ss}";
        }
        finally
        {
            _applyingModel = false;
        }
    }

    private static string DescribeUnavailability(AudioAppSnapshot snapshot) => snapshot.VolumeAvailability switch
    {
        VolumeControlAvailability.Available => string.Empty,
        VolumeControlAvailability.MultipleSessions =>
            $"多 Session（{snapshot.SessionCount}）· 本阶段不支持控制（待产品确认聚合规则）",
        VolumeControlAvailability.SessionHasNoVolume => "该 Session 未提供音量控制",
        _ => "无活动 Session",
    };

    /// <summary>Clamps to [0, 1]; defends against NaN / Infinity.</summary>
    private static float Clamp(float value)
    {
        if (float.IsNaN(value) || float.IsInfinity(value))
        {
            return 0f;
        }

        if (value < 0f)
        {
            return 0f;
        }

        return value > 1f ? 1f : value;
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        Raise(name);
        return true;
    }

    private void Raise(string? propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private static Brush Freeze(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
