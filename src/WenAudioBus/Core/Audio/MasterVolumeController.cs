using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace WenAudioBus.Core.Audio;

/// <summary>
/// The system master volume: the volume of the current <b>default output
/// device</b>, which is what the Windows taskbar slider and the media keys
/// drive.
/// </summary>
/// <remarks>
/// <para>
/// Scope is one endpoint, not the machine: WEN follows whatever device Windows
/// currently considers the default render endpoint, and it never changes which
/// device that is. Choosing a default device is not a V1 capability
/// (docs/Product Constitution.md §4.1.1).
/// </para>
/// <para>
/// Both directions of the sync come from one place. WEN's writes carry
/// <see cref="SessionVolumeControl.WenEventContext"/> and Windows reports every
/// change — its own and everyone else's — through
/// <c>IAudioEndpointVolumeCallback</c>. The event context says who wrote it, so
/// no event bus, no correlation table and no polling timer is needed.
/// </para>
/// <para>
/// Threading follows the rest of the audio layer: the endpoint is opened on the
/// owning dispatcher thread, and the callback is marshalled back onto it, so
/// every state change happens on one thread and no locking is required.
/// </para>
/// <para>
/// The device enumerator is <b>borrowed</b> from <see cref="AudioSessionDiscovery"/>
/// and is never released here; only the objects this type opened itself are.
/// </para>
/// </remarks>
internal sealed class MasterVolumeController : IDisposable
{
    /// <summary>
    /// <c>eConsole</c>. This is the role the taskbar volume slider and the
    /// hardware volume keys act on, so it is the one the user means by
    /// "the system volume".
    /// </summary>
    private const int DefaultDeviceRole = 0;

    private readonly Dispatcher _dispatcher;
    private readonly IMMDeviceEnumerator? _enumerator;
    private IMMDevice? _device;
    private EndpointVolumeControl? _control;
    private EndpointVolumeCallbackSink? _sink;
    private bool _disposed;

    public MasterVolumeController(Dispatcher dispatcher, IMMDeviceEnumerator? enumerator)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _enumerator = enumerator;
    }

    /// <summary>Raised (on the dispatcher thread) when the observed state changed.</summary>
    public event Action? Changed;

    /// <summary>False when there is no usable default output device right now.</summary>
    public bool IsAvailable { get; private set; }

    /// <summary>Master volume of the default output device, in [0, 1].</summary>
    public float Volume { get; private set; } = 1f;

    public bool Mute { get; private set; }

    /// <summary>Why the endpoint is unavailable, when it is. Diagnostics only.</summary>
    public string? LastError { get; private set; }

    /// <summary>Changes whose event context was WEN's own (echo of our own write).</summary>
    public int SelfOriginatedChanges { get; private set; }

    /// <summary>Changes that came from outside WEN (taskbar slider, media keys, another app).</summary>
    public int ExternalChanges { get; private set; }

    /// <summary>
    /// Opens the current default output device and reads its state once. Does
    /// nothing at all when there is no enumerator to ask.
    /// </summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_enumerator is null)
        {
            // Audio discovery could not start, so there is no default endpoint to
            // follow. The product keeps working; only this control is absent.
            LastError = "no device enumerator";
            return;
        }

        try
        {
            _enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, DefaultDeviceRole, out var device);
            _device = device;

            _control = EndpointVolumeControl.TryCreate(device);
            if (_control is not { IsAvailable: true })
            {
                LastError = "default endpoint offers no volume control";
                return;
            }

            _sink = new EndpointVolumeCallbackSink(this);
            _control.TrySubscribe(_sink);

            if (_control.TryRead(out var volume, out var mute))
            {
                Volume = volume;
                Mute = mute;
                IsAvailable = true;
            }
            else
            {
                LastError = "endpoint volume could not be read";
            }
        }
        catch (COMException ex)
        {
            // No default endpoint, or it disappeared between the two calls.
            // Degrade quietly: this control reports itself unavailable and the
            // rest of the mixer is untouched.
            IsAvailable = false;
            LastError = ex.GetType().Name + ": " + ex.Message;
        }
    }

    /// <summary>Writes the endpoint volume. Returns whether it reached Windows.</summary>
    public bool TrySetVolume(float level)
    {
        if (_disposed || _control is not { IsAvailable: true } control || !control.TrySetVolume(level))
        {
            return false;
        }

        // Apply locally at once so the slider follows the pointer without waiting
        // for the callback; the callback that follows carries the same value and
        // is then a no-op.
        Volume = EndpointVolumeControl.Clamp01(level);
        Changed?.Invoke();
        return true;
    }

    /// <summary>Writes the endpoint mute state. Returns whether it reached Windows.</summary>
    public bool TrySetMute(bool mute)
    {
        if (_disposed || _control is not { IsAvailable: true } control || !control.TrySetMute(mute))
        {
            return false;
        }

        Mute = mute;
        Changed?.Invoke();
        return true;
    }

    // ---------------------------------------------------------------------
    // Callback (invoked by COM, then marshalled onto the dispatcher thread)
    // ---------------------------------------------------------------------

    private void OnEndpointNotification(IntPtr pNotify)
    {
        if (_disposed || pNotify == IntPtr.Zero)
        {
            return;
        }

        var data = Marshal.PtrToStructure<AudioVolumeNotificationData>(pNotify);
        Dispatch(() => Apply(data.EventContext, data.MasterVolume, data.Muted));
    }

    private void Apply(Guid eventContext, float volume, bool mute)
    {
        if (_disposed)
        {
            return;
        }

        if (eventContext == SessionVolumeControl.WenEventContext)
        {
            SelfOriginatedChanges++;
        }
        else
        {
            ExternalChanges++;
        }

        if (!float.IsFinite(volume))
        {
            return;
        }

        var sanitized = EndpointVolumeControl.Clamp01(volume);

        if (IsAvailable && Math.Abs(Volume - sanitized) < 0.0005f && Mute == mute)
        {
            return;
        }

        IsAvailable = true;
        Volume = sanitized;
        Mute = mute;
        Changed?.Invoke();
    }

    private void Dispatch(Action action)
    {
        if (_disposed)
        {
            return;
        }

        if (_dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _dispatcher.BeginInvoke(action);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Unregisters the callback before the sink reference is dropped.
        _control?.Release();
        _control = null;
        _sink = null;

        // The device came from GetDefaultAudioEndpoint and belongs to this type;
        // the enumerator does not and is deliberately left alone.
        SafeRelease(_device);
        _device = null;
    }

    private static void SafeRelease(object? comObject)
    {
        if (comObject is null)
        {
            return;
        }

        try
        {
            Marshal.ReleaseComObject(comObject);
        }
        catch (ArgumentException)
        {
        }
        catch (InvalidComObjectException)
        {
        }
    }

    private sealed class EndpointVolumeCallbackSink : IAudioEndpointVolumeCallback
    {
        private readonly MasterVolumeController _owner;

        public EndpointVolumeCallbackSink(MasterVolumeController owner) => _owner = owner;

        [PreserveSig]
        public int OnNotify(IntPtr pNotify)
        {
            try
            {
                _owner.OnEndpointNotification(pNotify);
            }
            catch
            {
                // A notification callback must never throw into the audio service.
            }

            return 0; // S_OK
        }
    }
}
