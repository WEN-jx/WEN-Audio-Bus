using System.ComponentModel;
using System.Windows.Media;
using WenAudioBus.Core.Audio;

using WenAudioBus.Core.Theming;

namespace WenAudioBus.ViewModels;

/// <summary>
/// One hardware input: a capture device, drawn as a channel of its own.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this is not an <see cref="AudioAppViewModel"/>.</b> An application row is one identity
/// with sessions underneath it, and its fader is a Windows session volume being written back. An
/// input has none of that: there is no session, nothing is pinned, and nothing has to be restored
/// when the product exits. Forcing it into the application row would mean giving it a process id it
/// does not have, which is exactly the confusion the acceptance criterion rules out — an input must
/// never be mistakable for a session row.
/// </para>
/// <para>
/// <b>The key is the device id under <c>input:</c></b>, so it can never collide with an
/// application's key whatever that application is called.
/// </para>
/// <para>
/// <b>Disconnecting is a state, not an error.</b> A device that has gone away keeps its row with a
/// note saying so — the user's routing and their plugins are still there, and a panel that deleted
/// the channel would lose them. Only the audio stops.
/// </para>
/// </remarks>
internal sealed class InputChannelViewModel : INotifyPropertyChanged
{
    private static SolidColorBrush PresentBrush => PaletteBrushes.For("TextBrush");
    private static SolidColorBrush GoneBrush => PaletteBrushes.For("FaintTextBrush");

    private float _volume = 1f;
    private bool _mute;
    private float _balance;
    private bool _solo;
    private bool _carried;
    private object? _meter;
    private DeviceState _state = DeviceState.Active;

    public InputChannelViewModel(InputDevice device)
    {
        Device = device;
        Name = device.Name;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The device behind this channel, as Windows last described it.</summary>
    public InputDevice Device { get; private set; }

    /// <summary>The track key. Fixed for the life of the device id.</summary>
    public string Key => Device.Key;

    /// <summary>The device id, which is what a capture stream is opened with.</summary>
    public string DeviceId => Device.Id;

    public string Name { get; private set; }

    /// <summary>Whether Windows currently calls this the default capture device.</summary>
    public bool IsDefault => Device.IsDefault;

    /// <summary>
    /// The device's own peak meter, handed over by the mixer, or null when there is none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The channel does not own a clock: the waveform control reads this whenever it draws, which is
    /// what keeps "how loud is it right now" out of the view model entirely.
    /// </para>
    /// <para>
    /// Typed as <see cref="object"/> so a public property can carry an internal interface — the only
    /// consumer is the waveform, and a binding only needs the reference.
    /// </para>
    /// </remarks>
    public object? Meter
    {
        get => _meter;
        set
        {
            if (ReferenceEquals(_meter, value))
            {
                return;
            }

            ReleaseMeter();
            _meter = value;
            Raise(nameof(Meter));
        }
    }

    /// <summary>Releases the meter's stream, so a device that went away is not read again.</summary>
    public void ReleaseMeter()
    {
        if (_meter is IDisposable disposable)
        {
            disposable.Dispose();
        }

        _meter = null;
    }

    public DeviceState State => _state;

    /// <summary>True when the device is there and can be captured.</summary>
    public bool IsPresent => _state == DeviceState.Active;

    /// <summary>Why it cannot, or null when it can.</summary>
    public string? Note => IsPresent ? null : (Device.Note ?? "已断开");

    /// <summary>True once the engine has this input's capture open.</summary>
    public bool IsCarried
    {
        get => _carried;
        set
        {
            if (_carried == value)
            {
                return;
            }

            _carried = value;
            Raise(null);
        }
    }

    public Brush NameBrush => IsPresent ? PresentBrush : GoneBrush;

    /// <summary>
    /// The channel's level, 0..1. Unlike an application's fader this is WEN's own gain: a hardware
    /// input has no Windows session to write to.
    /// </summary>
    public float Volume
    {
        get => _volume;
        set
        {
            float clamped = Math.Clamp(value, 0f, 1f);
            if (Math.Abs(_volume - clamped) < 0.0005f)
            {
                return;
            }

            _volume = clamped;
            Raise(null);
        }
    }

    public string VolumeText => $"{Math.Round(_volume * 100)}%";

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
            Raise(null);
        }
    }

    /// <summary>Stereo balance, -1..1. A mono device has nothing to lean.</summary>
    public float Balance
    {
        get => _balance;
        set
        {
            float clamped = Math.Clamp(value, -1f, 1f);
            if (Math.Abs(_balance - clamped) < 0.0005f)
            {
                return;
            }

            _balance = clamped;
            Raise(null);
        }
    }

    public string BalanceText => _balance switch
    {
        > 0.0005f => $"R{Math.Round(_balance * 100)}",
        < -0.0005f => $"L{Math.Round(-_balance * 100)}",
        _ => "C",
    };

    public bool Solo
    {
        get => _solo;
        set
        {
            if (_solo == value)
            {
                return;
            }

            _solo = value;
            Raise(null);
        }
    }

    /// <summary>
    /// Whether this channel needs WEN's audio path at all: a chain, a solo, a balance, or a fader
    /// above unity. Same answer as an application's, for the same reason.
    /// </summary>
    public bool WantsWen => HasInserts || _solo || Math.Abs(_balance) > 0.0005f;

    /// <summary>Set by the mixer when this channel has a plugin chain.</summary>
    public bool HasInserts { get; set; }

    /// <summary>Re-points the channel at the device Windows now reports.</summary>
    public void Refresh(InputDevice device)
    {
        Device = device;
        Name = device.Name;
        _state = device.State;
        Raise(null);
    }

    /// <summary>Marks the device as no longer there, keeping the row and everything on it.</summary>
    public void MarkGone()
    {
        _state = DeviceState.NotPresent;

        // Nothing can be captured from a device that is not there, so the channel is no longer
        // carried. Leaving the flag up would be a strip that claims to be processed while it is
        // contributing nothing — the one thing the product must never say.
        _carried = false;
        ReleaseMeter();
        Raise(null);
    }

    private void Raise(string? propertyName)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

}
