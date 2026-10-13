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
/// Both directions of the volume sync come from one place. WEN's writes carry
/// <see cref="SessionVolumeControl.WenEventContext"/> and Windows reports every
/// change — its own and everyone else's — through
/// <c>IAudioEndpointVolumeCallback</c>. The event context says who wrote it, so
/// no event bus, no correlation table and no polling timer is needed.
/// </para>
/// <para>
/// <b>M9 — minimum device safety behaviour.</b> The one thing M7 could not do
/// was notice that the device it was holding had stopped being the default one.
/// M9 adds exactly that: an <c>IMMNotificationClient</c> that says when the
/// default output device changed or the tracked device went away, and a
/// re-acquisition path that keeps the control pointed at the device Windows
/// actually means. This is <b>not</b> a device lifecycle manager — there is no
/// device list, no device selection, no hot-plug handling, and the control is
/// simply reported unavailable when there is nothing usable to bind to
/// (docs/Product Constitution.md §4.4).
/// </para>
/// <para>
/// Threading follows the rest of the audio layer: the endpoint is opened on the
/// owning dispatcher thread, and both callbacks are marshalled back onto it, so
/// every state change happens on one thread and no locking is required.
/// </para>
/// <para>
/// The device enumerator is <b>borrowed</b> from <see cref="AudioSessionDiscovery"/>
/// and is never released here; only the objects this type opened itself are.
/// Because both the notification subscription and the endpoint subscription live
/// on the enumerator, <see cref="Dispose"/> must run before the discovery object
/// releases it.
/// </para>
/// </remarks>
internal sealed class MasterVolumeController : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly IMMDeviceEnumerator? _enumerator;
    private EndpointVolumeControl? _control;
    private EndpointVolumeCallbackSink? _sink;
    private DeviceNotificationSink? _notificationSink;
    private bool _notificationsRegistered;
    private bool _disposed;

    /// <summary>
    /// The device id Windows last reported as the default output endpoint,
    /// whether or not it offered a volume control. Deliberately <b>not</b>
    /// cleared when the endpoint is dropped: it is what lets a device
    /// notification tell whether it concerns the device WEN follows, and what
    /// lets a re-acquisition recognise the same device and avoid reporting a
    /// spurious device change.
    /// </summary>
    private string? _deviceId;

    /// <summary>
    /// Friendly name of the device the control is following, as Windows shows it
    /// ("Speakers (Realtek(R) Audio)"). Read once per device change from the
    /// device's property store. Null when Windows could not supply one, in which
    /// case the UI falls back to a generic label rather than showing nothing.
    /// </summary>
    private string? _deviceName;

    // Note: no IMMDevice is retained. The device proxy is only needed to
    // activate the volume interface; the activated object has its own COM
    // reference, so the proxy is released as soon as it has been used. Holding
    // it would alias with the proxy of the next resolution (the CLR hands back
    // the same RCW for the same device) and make the reference count impossible
    // to attribute.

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
    /// Id of the device Windows last reported as the default output endpoint.
    /// Diagnostics only; may be null when there is no enumerator.
    /// </summary>
    public string? DeviceId => _deviceId;

    /// <summary>
    /// Friendly name of the followed device, or null when Windows did not
    /// supply one. Display only: nothing in the control plane depends on it.
    /// </summary>
    public string? DeviceName => _deviceName;

    /// <summary>
    /// How many times the followed device was found to be a different one than
    /// before. Diagnostics only.
    /// </summary>
    public int DefaultDeviceChanges { get; private set; }

    /// <summary>How many times the default endpoint was resolved. Diagnostics only.</summary>
    public int ResolveCount { get; private set; }

    /// <summary>
    /// True once the device notification subscription is in place. Kept separate
    /// from <see cref="LastError"/> because a failed subscription is not an
    /// endpoint failure: the volume still works, only the automatic follow of a
    /// device change is lost. Diagnostics only.
    /// </summary>
    public bool NotificationsSubscribed => _notificationsRegistered;

    /// <summary>
    /// Subscribes to device notifications and opens the current default output
    /// device, reading its state once. Does nothing at all when there is no
    /// enumerator to ask.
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

        // Subscribe first: a device could change between resolving and
        // subscribing, and the subscription is what would have told us.
        TryRegisterNotifications();
        ResolveDefaultEndpoint(initial: true);
    }

    /// <summary>
    /// Re-resolves the default output device and re-reads its state. Called from
    /// the device notifications and after a failed write; never on a timer.
    /// </summary>
    public void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        ResolveDefaultEndpoint(initial: false);
    }

    /// <summary>Writes the endpoint volume. Returns whether it reached Windows.</summary>
    public bool TrySetVolume(float level)
    {
        if (_disposed || !float.IsFinite(level))
        {
            return false;
        }

        if (_control is not { IsAvailable: true } control)
        {
            return false;
        }

        if (!control.TrySetVolume(level))
        {
            // The endpoint object has gone stale (device removed, audio service
            // restarted). This write is reported as failed, and the control
            // re-acquires once so the next interaction lands on a live object.
            RecoverAfterWriteFailure();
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
        if (_disposed)
        {
            return false;
        }

        if (_control is not { IsAvailable: true } control)
        {
            return false;
        }

        if (!control.TrySetMute(mute))
        {
            RecoverAfterWriteFailure();
            return false;
        }

        Mute = mute;
        Changed?.Invoke();
        return true;
    }

    // ---------------------------------------------------------------------
    // Endpoint resolution (M9)
    // ---------------------------------------------------------------------

    /// <summary>
    /// Asks Windows for the current default render endpoint and makes the control
    /// follow it. Keeps the existing control and subscription when the answer is
    /// the device already followed, so a notification that changes nothing does
    /// not churn the COM objects.
    /// </summary>
    /// <param name="initial">
    /// True for the first resolution of a session, which cannot be a "device
    /// change" because there was no previous device to change from.
    /// </param>
    private void ResolveDefaultEndpoint(bool initial)
    {
        if (_disposed)
        {
            return;
        }

        ResolveCount++;

        if (_enumerator is null)
        {
            LastError = "no device enumerator";
            SetUnavailable();
            return;
        }

        IMMDevice? device = null;
        try
        {
            _enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out device);

            if (device is null)
            {
                LastError = "no default output endpoint";
                DropEndpoint();
                SetUnavailable();
                return;
            }

            var previousId = _deviceId;
            var id = TryGetDeviceId(device);
            var sameDevice = id is not null
                             && string.Equals(id, previousId, StringComparison.OrdinalIgnoreCase);

            // Remember what Windows says the default is, even when the device
            // offers nothing to control: that is what a later notification is
            // matched against.
            if (id is not null)
            {
                _deviceId = id;
            }

            if (sameDevice && _control is { IsAvailable: true })
            {
                // Same device, still bound: keep the existing control and
                // subscription and just re-read, so an external change is picked
                // up without churning any COM object.
                ReadState();
                return;
            }

            if (!initial && !sameDevice && id is not null && previousId is not null)
            {
                DefaultDeviceChanges++;
            }

            BindEndpoint(device, id);
        }
        catch (COMException ex)
        {
            // No default endpoint, or it disappeared between the two calls.
            // Degrade quietly: this control reports itself unavailable and the
            // rest of the mixer is untouched.
            LastError = ex.GetType().Name + ": " + ex.Message;
            DropEndpoint();
            SetUnavailable();
        }
        catch (InvalidComObjectException ex)
        {
            // The enumerator itself has gone away.
            LastError = ex.GetType().Name + ": " + ex.Message;
            DropEndpoint();
            SetUnavailable();
        }
        finally
        {
            // The proxy is only needed to activate the volume interface, and the
            // activated object carries its own reference, so this one is always
            // released — including on the paths that bind nothing.
            SafeRelease(device);
        }
    }

    /// <summary>
    /// Binds the control to a freshly resolved device, replacing whatever was
    /// bound before. A device that offers no volume control is not bound: the
    /// control goes unavailable rather than holding a dead endpoint.
    /// </summary>
    private void BindEndpoint(IMMDevice device, string? id)
    {
        // The name is read from the same device proxy the volume control is
        // activated from, so it costs one property lookup per device change and
        // never runs on a timer.
        _deviceName = TryGetFriendlyName(device);

        var control = EndpointVolumeControl.TryCreate(device);
        if (control is not { IsAvailable: true })
        {
            LastError = "default endpoint offers no volume control";
            DropEndpoint();
            SetUnavailable();
            return;
        }

        DropEndpoint();

        _control = control;
        _sink = new EndpointVolumeCallbackSink(this);
        control.TrySubscribe(_sink);

        LastError = null;
        ReadState();
    }

    /// <summary>
    /// Releases the bound endpoint. Does not touch <see cref="_deviceId"/>, which
    /// survives so a later resolution can tell whether the device changed.
    /// </summary>
    private void DropEndpoint()
    {
        // Unregisters the endpoint callback before the sink reference is dropped.
        _control?.Release();
        _control = null;
        _sink = null;
    }

    /// <summary>
    /// Re-reads the bound endpoint. A read that fails is reported as unavailable
    /// — never as 0, which would claim the machine had been silenced.
    /// </summary>
    private void ReadState()
    {
        if (_disposed)
        {
            return;
        }

        if (_control is not { IsAvailable: true } control)
        {
            SetUnavailable();
            return;
        }

        if (!control.TryRead(out var volume, out var mute))
        {
            LastError = "endpoint volume could not be read";
            SetUnavailable();
            return;
        }

        LastError = null;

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

    /// <summary>
    /// A write failed, so the bound endpoint is suspect. Drop it, report
    /// unavailable (the UI shows <c>--</c> instead of a value that no longer
    /// applies), and try once to bind to a live endpoint.
    /// </summary>
    private void RecoverAfterWriteFailure()
    {
        LastError = "endpoint write failed; re-acquiring";
        SetUnavailable();
        DropEndpoint();
        ResolveDefaultEndpoint(initial: false);
    }

    private void SetUnavailable()
    {
        if (!IsAvailable)
        {
            return;
        }

        IsAvailable = false;
        Changed?.Invoke();
    }

    private static string? TryGetDeviceId(IMMDevice device)
    {
        try
        {
            device.GetId(out var id);
            return string.IsNullOrEmpty(id) ? null : id;
        }
        catch (COMException)
        {
            return null;
        }
        catch (InvalidComObjectException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads the device's friendly name from its read-only property store.
    /// </summary>
    /// <remarks>
    /// Purely presentational: any failure — a device that has gone away, a store
    /// that will not open, a value of an unexpected type — is answered with null
    /// and the UI falls back to a generic label. Nothing here can make the
    /// volume control unavailable, and nothing here writes to the device.
    /// </remarks>
    private static string? TryGetFriendlyName(IMMDevice device)
    {
        IPropertyStore? store = null;
        try
        {
            device.OpenPropertyStore(Stgm.Read, out store);

            if (store is null)
            {
                return null;
            }

            var key = DevicePropertyKeys.FriendlyName;
            store.GetValue(ref key, out var value);

            try
            {
                if (value.VarType != PropVariantType.LpwStr || value.Value1 == IntPtr.Zero)
                {
                    return null;
                }

                var name = Marshal.PtrToStringUni(value.Value1);
                return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
            }
            finally
            {
                // VT_LPWSTR payloads are allocated with CoTaskMemAlloc.
                if (value.Value1 != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(value.Value1);
                }
            }
        }
        catch (COMException)
        {
            return null;
        }
        catch (InvalidComObjectException)
        {
            return null;
        }
        finally
        {
            SafeRelease(store);
        }
    }

    // ---------------------------------------------------------------------
    // Device notifications (M9)
    // ---------------------------------------------------------------------

    private void TryRegisterNotifications()
    {
        if (_notificationsRegistered || _enumerator is null)
        {
            return;
        }

        try
        {
            var sink = new DeviceNotificationSink(this);
            _enumerator.RegisterEndpointNotificationCallback(sink);
            _notificationSink = sink;
            _notificationsRegistered = true;
        }
        catch (COMException ex)
        {
            // Not fatal: without the subscription the control still works, it just
            // cannot follow a device change until the next write or reconcile.
            _notificationSink = null;
            LastError = ex.GetType().Name + ": " + ex.Message;
        }
        catch (InvalidComObjectException ex)
        {
            _notificationSink = null;
            LastError = ex.GetType().Name + ": " + ex.Message;
        }
    }

    private void UnregisterNotifications()
    {
        var sink = _notificationSink;
        _notificationSink = null;
        _notificationsRegistered = false;

        if (sink is null || _enumerator is null)
        {
            return;
        }

        try
        {
            _enumerator.UnregisterEndpointNotificationCallback(sink);
        }
        catch (COMException)
        {
        }
        catch (InvalidComObjectException)
        {
        }
    }

    /// <summary>True when the id is the device this control is following.</summary>
    private bool IsTrackedDevice(string? deviceId)
        => deviceId is not null
           && _deviceId is not null
           && string.Equals(deviceId, _deviceId, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Called by the device notification sink on a COM thread. Marshals the
    /// refresh onto the dispatcher thread and never lets anything escape.
    /// </summary>
    private void NotifyFromDevice()
    {
        try
        {
            Dispatch(Refresh);
        }
        catch
        {
            // A notification callback must never throw into the audio service.
        }
    }

    // ---------------------------------------------------------------------
    // Endpoint volume callback (invoked by COM, then marshalled)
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

        // Both unregister calls talk to the borrowed enumerator, so they have to
        // happen before AudioSessionDiscovery releases it.
        UnregisterNotifications();
        DropEndpoint();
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

    /// <summary>
    /// Device notifications, narrowed to the one thing WEN cares about: the
    /// default output device. Two of the five slots are deliberately no-ops.
    /// </summary>
    private sealed class DeviceNotificationSink : IMMNotificationClient
    {
        private readonly MasterVolumeController _owner;

        public DeviceNotificationSink(MasterVolumeController owner) => _owner = owner;

        public void OnDeviceStateChanged(string pwstrDeviceId, DeviceState dwNewState)
        {
            // Only matters when it is the device being followed; another device
            // going active or disabled cannot move the volume control.
            if (_owner.IsTrackedDevice(pwstrDeviceId))
            {
                _owner.NotifyFromDevice();
            }
        }

        public void OnDeviceAdded(string pwstrDeviceId)
        {
            // A new device does not become the default by being added, so there is
            // nothing to follow here.
        }

        public void OnDeviceRemoved(string pwstrDeviceId)
        {
            if (_owner.IsTrackedDevice(pwstrDeviceId))
            {
                _owner.NotifyFromDevice();
            }
        }

        public void OnDefaultDeviceChanged(EDataFlow flow, ERole role, string pwstrDefaultDeviceId)
        {
            // Render + console is the pair the taskbar slider and the media keys
            // drive, i.e. the one WEN means by "the system volume".
            if (flow == EDataFlow.eRender && role == ERole.eConsole)
            {
                _owner.NotifyFromDevice();
            }
        }

        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
        {
            // Friendly name, icon, form factor: none of these move the volume.
        }
    }
}
