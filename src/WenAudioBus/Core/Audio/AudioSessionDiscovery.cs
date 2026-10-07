using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace WenAudioBus.Core.Audio;

/// <summary>
/// Read-only Windows Core Audio session discovery.
/// </summary>
/// <remarks>
/// <para>
/// M2 scope. This service observes only. It never renders, captures, loops back,
/// changes volume, mutes, or switches devices.
/// </para>
/// <para>
/// Threading model: every Core Audio call is made on the owning dispatcher
/// thread (the WPF UI thread, an STA). Notification sinks are created on that
/// same thread, so COM either delivers callbacks directly on it or the sinks
/// marshal them back. All model mutation therefore happens on one thread and
/// no locking is required.
/// </para>
/// </remarks>
internal sealed class AudioSessionDiscovery : IDisposable
{
    /// <summary>
    /// Low-frequency fallback reconcile. See docs / M2 report for the rationale.
    /// </summary>
    public static readonly TimeSpan ReconcileInterval = TimeSpan.FromSeconds(10);

    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<string, TrackedSession> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DeviceContext> _devices = new(StringComparer.Ordinal);

    private IMMDeviceEnumerator? _enumerator;
    private DispatcherTimer? _reconcileTimer;
    private bool _disposed;

    public AudioSessionDiscovery(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    /// <summary>Raised (on the dispatcher thread) whenever the observed session set or state changes.</summary>
    public event Action<IReadOnlyList<AudioSessionSnapshot>>? SessionsChanged;

    // ---- Diagnostics (used by the M2 report; not part of the product model) ----

    public int TrackedSessionCount => _sessions.Count;
    public int TrackedDeviceCount => _devices.Count;
    public int SessionsDiscoveredByEvent { get; private set; }
    public int SessionsDiscoveredByReconcile { get; private set; }
    public int ReconcileCount { get; private set; }
    public DateTime? LastSessionEventUtc { get; private set; }
    public string? LastError { get; private set; }

    public IReadOnlyList<AudioSessionSnapshot> Snapshot()
        => _sessions.Values.Select(t => t.Snapshot).ToList();

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var type = Type.GetTypeFromCLSID(CoreAudioGuids.MMDeviceEnumerator);
        if (type is null)
        {
            LastError = "MMDeviceEnumerator CLSID could not be resolved.";
            return;
        }

        _enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type)!;

        // Initial synchronization.
        Reconcile();

        _reconcileTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = ReconcileInterval,
        };
        _reconcileTimer.Tick += (_, _) => Reconcile();
        _reconcileTimer.Start();
    }

    // ---------------------------------------------------------------------
    // Enumeration
    // ---------------------------------------------------------------------

    private void Reconcile()
    {
        if (_disposed || _enumerator is null)
        {
            return;
        }

        ReconcileCount++;
        var changed = false;

        try
        {
            SyncDevices();

            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var device in _devices.Values.ToList())
            {
                try
                {
                    device.Manager.GetSessionEnumerator(out var sessionEnumerator);
                    sessionEnumerator.GetCount(out var count);

                    for (var i = 0; i < count; i++)
                    {
                        try
                        {
                            sessionEnumerator.GetSession(i, out var control);
                            var previous = FindPrevious(control);
                            var snapshot = ReadSession(control, device.DeviceId, previous);
                            if (snapshot is null)
                            {
                                continue;
                            }

                            seen.Add(snapshot.InstanceId);
                            if (Upsert(snapshot, control, fromEvent: false))
                            {
                                changed = true;
                            }
                        }
                        catch (COMException ex)
                        {
                            RecordError(ex);
                        }
                    }
                }
                catch (COMException ex)
                {
                    RecordError(ex);
                }
            }

            foreach (var instanceId in _sessions.Keys.ToList())
            {
                if (!seen.Contains(instanceId))
                {
                    RemoveSession(instanceId);
                    changed = true;
                }
            }
        }
        catch (Exception ex)
        {
            RecordError(ex);
        }

        if (changed)
        {
            RaiseChanged();
        }
    }

    private AudioSessionSnapshot? FindPrevious(IAudioSessionControl2 control)
    {
        // Cheap identity probe: the instance id is stable for a session instance,
        // so a known session can reuse its already-resolved process facts.
        try
        {
            control.GetSessionInstanceIdentifier(out var instanceId);
            if (!string.IsNullOrEmpty(instanceId) && _sessions.TryGetValue(instanceId, out var tracked))
            {
                return tracked.Snapshot;
            }
        }
        catch (COMException)
        {
        }

        return null;
    }

    private void SyncDevices()
    {
        if (_enumerator is null)
        {
            return;
        }

        _enumerator.EnumAudioEndpoints(EDataFlow.eRender, DeviceState.Active, out var collection);
        collection.GetCount(out var count);

        var current = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < count; i++)
        {
            try
            {
                IMMDevice? device = null;
                collection.Item(i, out device);

                var deviceId = string.Empty;
                device.GetId(out deviceId);
                if (string.IsNullOrEmpty(deviceId))
                {
                    continue;
                }

                current.Add(deviceId);
                if (_devices.ContainsKey(deviceId))
                {
                    continue;
                }

                var iid = CoreAudioGuids.IAudioSessionManager2;
                device.Activate(ref iid, ClsCtx.All, IntPtr.Zero, out var raw);
                var manager = (IAudioSessionManager2)raw;

                var sink = new SessionNotificationSink(this, deviceId);
                manager.RegisterSessionNotification(sink);

                _devices[deviceId] = new DeviceContext
                {
                    DeviceId = deviceId,
                    Device = device,
                    Manager = manager,
                    Sink = sink,
                };
            }
            catch (COMException ex)
            {
                RecordError(ex);
            }
        }

        foreach (var deviceId in _devices.Keys.ToList())
        {
            if (current.Contains(deviceId))
            {
                continue;
            }

            var context = _devices[deviceId];
            try
            {
                context.Manager.UnregisterSessionNotification(context.Sink);
            }
            catch (COMException)
            {
            }

            _devices.Remove(deviceId);
        }
    }

    private static AudioSessionSnapshot? ReadSession(
        IAudioSessionControl2 control,
        string deviceId,
        AudioSessionSnapshot? previous)
    {
        control.GetState(out var state);
        if (state == AudioSessionStateKind.Expired)
        {
            return null;
        }

        var instanceId = string.Empty;
        try
        {
            control.GetSessionInstanceIdentifier(out instanceId);
        }
        catch (COMException)
        {
        }

        if (string.IsNullOrEmpty(instanceId))
        {
            return null;
        }

        var sessionId = string.Empty;
        try
        {
            control.GetSessionIdentifier(out sessionId);
        }
        catch (COMException)
        {
        }

        uint processId = 0;
        try
        {
            control.GetProcessId(out processId);
        }
        catch (COMException)
        {
        }

        var isSystemSounds = false;
        try
        {
            isSystemSounds = control.IsSystemSoundsSession() == 0;
        }
        catch (COMException)
        {
        }

        string? displayName = null;
        try
        {
            control.GetDisplayName(out var name);
            if (!string.IsNullOrWhiteSpace(name))
            {
                displayName = name;
            }
        }
        catch (COMException)
        {
        }

        string? executablePath;
        string? processName;
        string? fileDescription;

        if (previous is not null && previous.ProcessId == processId)
        {
            executablePath = previous.ExecutablePath;
            processName = previous.ProcessName;
            fileDescription = previous.FileDescription;
        }
        else
        {
            (executablePath, processName, fileDescription) = ProcessFacts.Resolve(processId);
        }

        return new AudioSessionSnapshot
        {
            InstanceId = instanceId,
            SessionId = sessionId,
            ProcessId = processId,
            State = state,
            DeviceId = deviceId,
            IsSystemSounds = isSystemSounds,
            SessionDisplayName = displayName,
            ExecutablePath = executablePath,
            ProcessName = processName,
            FileDescription = fileDescription,
        };
    }

    private bool Upsert(AudioSessionSnapshot snapshot, IAudioSessionControl2 control, bool fromEvent)
    {
        if (_sessions.TryGetValue(snapshot.InstanceId, out var existing))
        {
            var changed = existing.Snapshot.State != snapshot.State
                          || !string.Equals(existing.Snapshot.SessionDisplayName, snapshot.SessionDisplayName, StringComparison.Ordinal);

            existing.Snapshot = snapshot;
            return changed;
        }

        var tracked = new TrackedSession(this, control, snapshot);
        try
        {
            control.RegisterAudioSessionNotification(tracked.Events);
        }
        catch (COMException ex)
        {
            RecordError(ex);
        }

        _sessions[snapshot.InstanceId] = tracked;

        if (fromEvent)
        {
            SessionsDiscoveredByEvent++;
        }
        else
        {
            SessionsDiscoveredByReconcile++;
        }

        return true;
    }

    private void RemoveSession(string instanceId)
    {
        if (!_sessions.Remove(instanceId, out var tracked))
        {
            return;
        }

        try
        {
            tracked.Control.UnregisterAudioSessionNotification(tracked.Events);
        }
        catch (COMException)
        {
        }
    }

    // ---------------------------------------------------------------------
    // Callbacks (invoked by COM, then marshalled onto the dispatcher thread)
    // ---------------------------------------------------------------------

    internal void OnSessionCreatedFromDevice(string deviceId, IAudioSessionControl2 control)
    {
        Dispatch(() =>
        {
            if (_disposed)
            {
                return;
            }

            LastSessionEventUtc = DateTime.UtcNow;

            try
            {
                var snapshot = ReadSession(control, deviceId, previous: null);
                if (snapshot is null)
                {
                    return;
                }

                if (Upsert(snapshot, control, fromEvent: true))
                {
                    RaiseChanged();
                }
            }
            catch (COMException ex)
            {
                RecordError(ex);
            }
        });
    }

    internal void OnSessionStateChangedFromCom(string instanceId, AudioSessionStateKind newState)
    {
        Dispatch(() =>
        {
            if (_disposed)
            {
                return;
            }

            LastSessionEventUtc = DateTime.UtcNow;

            if (!_sessions.TryGetValue(instanceId, out var tracked))
            {
                return;
            }

            if (newState == AudioSessionStateKind.Expired)
            {
                RemoveSession(instanceId);
                RaiseChanged();
                return;
            }

            if (tracked.Snapshot.State == newState)
            {
                return;
            }

            tracked.Snapshot = tracked.Snapshot.WithState(newState);
            RaiseChanged();
        });
    }

    internal void OnSessionDisconnectedFromCom(string instanceId)
    {
        Dispatch(() =>
        {
            if (_disposed)
            {
                return;
            }

            LastSessionEventUtc = DateTime.UtcNow;

            if (_sessions.Remove(instanceId, out var tracked))
            {
                try
                {
                    tracked.Control.UnregisterAudioSessionNotification(tracked.Events);
                }
                catch (COMException)
                {
                }

                RaiseChanged();
            }
        });
    }

    // ---------------------------------------------------------------------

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

    private void RaiseChanged() => SessionsChanged?.Invoke(Snapshot());

    private void RecordError(Exception ex) => LastError = ex.GetType().Name + ": " + ex.Message;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        _reconcileTimer?.Stop();
        _reconcileTimer = null;

        foreach (var context in _devices.Values)
        {
            try
            {
                context.Manager.UnregisterSessionNotification(context.Sink);
            }
            catch (COMException)
            {
            }
        }

        _devices.Clear();

        foreach (var tracked in _sessions.Values)
        {
            try
            {
                tracked.Control.UnregisterAudioSessionNotification(tracked.Events);
            }
            catch (COMException)
            {
            }
        }

        _sessions.Clear();
        _enumerator = null;
    }

    // ---------------------------------------------------------------------
    // Internal bookkeeping types
    // ---------------------------------------------------------------------

    private sealed class TrackedSession
    {
        public TrackedSession(AudioSessionDiscovery owner, IAudioSessionControl2 control, AudioSessionSnapshot snapshot)
        {
            Control = control;
            Snapshot = snapshot;
            Events = new SessionEventsSink(owner, snapshot.InstanceId);
        }

        public IAudioSessionControl2 Control { get; }
        public AudioSessionSnapshot Snapshot { get; set; }
        public SessionEventsSink Events { get; }
    }

    private sealed class DeviceContext
    {
        public required string DeviceId { get; init; }
        public required IMMDevice Device { get; init; }
        public required IAudioSessionManager2 Manager { get; init; }
        public required SessionNotificationSink Sink { get; init; }
    }

    private sealed class SessionNotificationSink : IAudioSessionNotification
    {
        private readonly AudioSessionDiscovery _owner;
        private readonly string _deviceId;

        public SessionNotificationSink(AudioSessionDiscovery owner, string deviceId)
        {
            _owner = owner;
            _deviceId = deviceId;
        }

        public void OnSessionCreated(IAudioSessionControl2 newSession)
        {
            try
            {
                _owner.OnSessionCreatedFromDevice(_deviceId, newSession);
            }
            catch
            {
                // A notification callback must never throw into COM.
            }
        }
    }

    private sealed class SessionEventsSink : IAudioSessionEvents
    {
        private readonly AudioSessionDiscovery _owner;
        private readonly string _instanceId;

        public SessionEventsSink(AudioSessionDiscovery owner, string instanceId)
        {
            _owner = owner;
            _instanceId = instanceId;
        }

        public void OnDisplayNameChanged(string newDisplayName, ref Guid eventContext)
        {
        }

        public void OnIconPathChanged(string newIconPath, ref Guid eventContext)
        {
        }

        // Present because IAudioSessionEvents mandates the slot. Never read, stored or acted on.
        public void OnSimpleVolumeChanged(float newVolume, bool newMute, ref Guid eventContext)
        {
        }

        public void OnChannelVolumeChanged(uint channelCount, IntPtr newChannelVolumeArray, uint changedChannel, ref Guid eventContext)
        {
        }

        public void OnGroupingParamChanged(ref Guid newGroupingParam, ref Guid eventContext)
        {
        }

        public void OnStateChanged(AudioSessionStateKind newState)
        {
            try
            {
                _owner.OnSessionStateChangedFromCom(_instanceId, newState);
            }
            catch
            {
            }
        }

        public void OnSessionDisconnected(AudioSessionDisconnectReasonKind disconnectReason)
        {
            try
            {
                _owner.OnSessionDisconnectedFromCom(_instanceId);
            }
            catch
            {
            }
        }
    }
}
