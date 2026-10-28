using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using WenAudioBus.Core.Apps;

namespace WenAudioBus.ViewModels;

/// <summary>
/// One Windows session underneath an application track — the sub-row V3-1 adds so that
/// an application with several sessions is not reduced to "uncontrollable".
/// </summary>
/// <remarks>
/// <para>
/// Each row writes its own session and nothing else. Measured on this machine, that is
/// exactly what Windows allows: one session's volume and another's mute are independent
/// and both survive a round trip, so there was never a platform reason to refuse.
/// </para>
/// <para>
/// A row that cannot be written still appears, with the reason beside it, so a single
/// silent session cannot make the rest of the application look broken.
/// </para>
/// </remarks>
internal sealed class AudioSessionRowViewModel : INotifyPropertyChanged
{
    private static readonly Brush EnabledBrush = Freeze("#FFCFCFCF");
    private static readonly Brush DisabledBrush = Freeze("#FF6A6A6A");

    private readonly Action<string?, float> _setVolume;
    private readonly Action<string?, bool> _setMute;

    private float _volume = 1f;
    private bool _mute;
    private string _instanceId;
    private uint _processId;
    private bool _volumeAvailable;
    private string _note = string.Empty;
    private bool _isLive;
    private bool _applyingModel;

    public AudioSessionRowViewModel(
        AudioSessionRow row,
        Action<string?, float> setVolume,
        Action<string?, bool> setMute)
    {
        _instanceId = row.InstanceId;
        _setVolume = setVolume;
        _setMute = setMute;
        Apply(row);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The session this row writes. Stable for the life of the session instance.</summary>
    public string InstanceId
    {
        get => _instanceId;
        private set => Set(ref _instanceId, value);
    }

    public uint ProcessId
    {
        get => _processId;
        private set => Set(ref _processId, value);
    }

    public string Label => ProcessId == 0 ? "系统声音" : $"#{ProcessId}";

    /// <summary>Session volume in [0, 1]. Two-way bound to this row's slider.</summary>
    public float Volume
    {
        get => _volume;
        set
        {
            if (!float.IsFinite(value) || !VolumeAvailable)
            {
                return;
            }

            var clamped = value < 0f ? 0f : value > 1f ? 1f : value;
            if (Math.Abs(_volume - clamped) < 0.0005f)
            {
                return;
            }

            _volume = clamped;
            Raise(nameof(Volume));
            Raise(nameof(VolumeText));

            if (!_applyingModel)
            {
                _setVolume(InstanceId, clamped);
            }
        }
    }

    public string VolumeText => VolumeAvailable ? $"{Math.Round(_volume * 100)}%" : "--";

    public bool Mute
    {
        get => _mute;
        set
        {
            if (_mute == value || !VolumeAvailable)
            {
                return;
            }

            _mute = value;
            Raise(nameof(Mute));

            if (!_applyingModel)
            {
                _setMute(InstanceId, value);
            }
        }
    }

    public bool VolumeAvailable
    {
        get => _volumeAvailable;
        private set => Set(ref _volumeAvailable, value);
    }

    public bool IsLive
    {
        get => _isLive;
        private set => Set(ref _isLive, value);
    }

    /// <summary>Why this row cannot be written, or empty when it can.</summary>
    public string Note
    {
        get => _note;
        private set => Set(ref _note, value);
    }

    public Brush VolumeBrush => VolumeAvailable ? EnabledBrush : DisabledBrush;

    public bool HasNote => _note.Length > 0;

    /// <summary>Pushes a fresh model row into this row without writing back to Windows.</summary>
    public void Apply(AudioSessionRow row)
    {
        _applyingModel = true;
        try
        {
            InstanceId = row.InstanceId;
            ProcessId = row.ProcessId;
            VolumeAvailable = row.IsControllable;
            IsLive = row.IsLive;
            Note = row.UnavailableReason ?? string.Empty;

            if (Math.Abs(_volume - row.Volume) >= 0.0005f)
            {
                _volume = row.Volume;
                Raise(nameof(Volume));
                Raise(nameof(VolumeText));
            }

            if (_mute != row.Mute)
            {
                _mute = row.Mute;
                Raise(nameof(Mute));
            }
        }
        finally
        {
            _applyingModel = false;
        }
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
        var brush = new SolidColorBrush((Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
