using System.ComponentModel;
using System.Windows.Media;
using WenAudioBus.Core.Audio;

namespace WenAudioBus.ViewModels;

/// <summary>
/// Observable presentation row for the system master volume — the volume of the
/// current default output device.
/// </summary>
/// <remarks>
/// <para>
/// Deliberately its own type, separate from <see cref="AudioAppViewModel"/>: the
/// endpoint is the device and a channel is an application on it, and the two
/// surfaces must never be confused in the UI or in what they write to. See
/// docs/Product Constitution.md §4.3.
/// </para>
/// <para>
/// Mutable and long-lived, like a channel row, so the slider under the pointer is
/// never replaced. Contains no audio API surface: writes are delegated to
/// <see cref="MasterVolumeController"/>, which owns the COM object.
/// </para>
/// </remarks>
internal sealed class MasterVolumeViewModel : INotifyPropertyChanged, IMixerDragSink
{
    private static readonly Brush EnabledBrush = Freeze("#FFCFCFCF");
    private static readonly Brush DisabledBrush = Freeze("#FF5C5C5C");

    private readonly MasterVolumeController _controller;

    /// <summary>True while the model is being pushed into this row (prevents write-back).</summary>
    private bool _applyingModel;

    /// <summary>True while the user holds the master slider.</summary>
    private bool _userDragging;

    private bool _volumeAvailable;
    private string _controlNote = string.Empty;
    private float _volume = 1f;
    private bool _mute;

    public MasterVolumeViewModel(MasterVolumeController controller)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        Apply();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title => "系统主音量";

    /// <summary>
    /// Which output device this master volume belongs to, as Windows names it.
    /// </summary>
    /// <remarks>
    /// Display only. Falls back to a generic label when Windows supplies no
    /// friendly name, so the row never reads as if the device were unknown.
    /// </remarks>
    public string DeviceName => string.IsNullOrWhiteSpace(_controller.DeviceName)
        ? "默认输出设备"
        : _controller.DeviceName!;

    /// <summary>Connection state of the followed device, shown next to its name.</summary>
    public string DeviceStateText => _volumeAvailable ? "已连接" : "未连接";

    /// <summary>False when there is no usable default output device right now.</summary>
    public bool VolumeAvailable
    {
        get => _volumeAvailable;
        private set
        {
            if (Set(ref _volumeAvailable, value))
            {
                Raise(nameof(VolumeBrush));
                Raise(nameof(VolumeText));
                Raise(nameof(DeviceStateText));
            }
        }
    }

    public Brush VolumeBrush => _volumeAvailable ? EnabledBrush : DisabledBrush;

    /// <summary>
    /// Why the control is unavailable. Empty when it is usable, so the UI can
    /// hide the line instead of leaving a blank gap.
    /// </summary>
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

    /// <summary>
    /// Endpoint master volume in [0, 1]. Two-way bound to the slider.
    /// </summary>
    /// <remarks>
    /// A non-finite value is rejected rather than clamped: a slider can hand one
    /// back when its geometry cannot be measured, and turning "no reading" into
    /// 0 would silence the whole machine.
    /// </remarks>
    public float Volume
    {
        get => _volume;
        set
        {
            if (!float.IsFinite(value))
            {
                return;
            }

            var clamped = EndpointVolumeControl.Clamp01(value);
            if (Math.Abs(_volume - clamped) < 0.0005f)
            {
                return;
            }

            _volume = clamped;
            Raise(nameof(Volume));
            Raise(nameof(VolumeText));

            if (!_applyingModel)
            {
                _controller.TrySetVolume(clamped);
            }
        }
    }

    /// <summary>
    /// Percentage label. An endpoint with no readable volume reports "--" rather
    /// than the slider's default position.
    /// </summary>
    public string VolumeText => _volumeAvailable ? $"{Math.Round(_volume * 100)}%" : "--";

    /// <summary>Endpoint mute state. Two-way bound to the mute toggle.</summary>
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
                _controller.TrySetMute(value);
            }
        }
    }

    /// <summary>
    /// Mute / unmute glyph from the Segoe MDL2 Assets icon font (E767 volume,
    /// E74F mute), matching the channel rows.
    /// </summary>
    public string MuteGlyph => _mute ? "\uE74F" : "\uE767";

    public void BeginUserDrag()
    {
        _userDragging = true;
    }

    public void EndUserDrag()
    {
        if (!_userDragging)
        {
            return;
        }

        _userDragging = false;
        Apply();
    }

    /// <summary>Pushes the controller's current state into this row without writing back.</summary>
    public void Apply()
    {
        _applyingModel = true;
        try
        {
            VolumeAvailable = _controller.IsAvailable;
            ControlNote = _controller.IsAvailable
                ? string.Empty
                : $"不可用（{_controller.LastError ?? "未知原因"}）";

            // The device name follows the device the controller has resolved, so
            // it is refreshed here alongside the availability state.
            Raise(nameof(DeviceName));

            // User interaction wins: while a drag is in flight the pointer owns
            // the value, not the model.
            if (!_userDragging)
            {
                var volume = EndpointVolumeControl.Clamp01(_controller.Volume);
                if (Math.Abs(_volume - volume) >= 0.0005f)
                {
                    _volume = volume;
                    Raise(nameof(Volume));
                    Raise(nameof(VolumeText));
                }

                if (_mute != _controller.Mute)
                {
                    _mute = _controller.Mute;
                    Raise(nameof(Mute));
                    Raise(nameof(MuteGlyph));
                }
            }
        }
        finally
        {
            _applyingModel = false;
        }
    }

    private bool Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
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
