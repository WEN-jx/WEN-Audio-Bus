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

    /// <summary>
    /// Targeted notification for a single session's volume/mute change
    /// (instanceId, volume, mute). Deliberately separate from
    /// <see cref="SessionsChanged"/> so an external volume change never causes a
    /// device/session re-enumeration.
    /// </summary>
    public event Action<string, float, bool>? SessionVolumeChanged;

    /// <summary>
    /// The same observation as <see cref="SessionVolumeChanged"/>, raised on the thread the session
    /// callback arrived on, before the dispatcher sees it.
    /// </summary>
    /// <param name="external">
    /// False when the write was WEN's own (its event context marks the pin writes), true for
    /// everything else — the application's own slider, the Windows volume mixer, a snapshot.
    /// The distinction is the whole point of the parameter: a carried application's volume
    /// gesture is the user asking for a level, while WEN's own echo is the pin coming back.
    /// They must not be handled the same way.
    /// </param>
    /// <remarks>
    /// <para>
    /// <b>Why a second event rather than a faster dispatcher.</b> A carried application's session
    /// volume is the number the audio path divides its capture by. When the application takes that
    /// level back — the volume mixer, or a slider inside the app — the capture level changes on the
    /// same callback. Any delay before the engine learns the new divisor is a block whose gain is
    /// wrong by up to eighty decibels, and a user dragging a slider produces a stream of them.
    /// </para>
    /// <para>
    /// The dispatcher hops to the UI thread and runs at a lower priority than the work that hop
    /// queues behind, so it is not the right shape for this. Carrying only an instance id, a
    /// number and the origin keeps the handler free of the model: it looks the id up and assigns
    /// floats.
    /// </para>
    /// </remarks>
    public event Action<string, float, bool>? SessionVolumeObserved;

    /// <summary>
    /// Raised (on the dispatcher thread) after every reconcile pass, whether or
    /// not anything changed.
    /// </summary>
    /// <remarks>
    /// A perfectly stable session set can still need re-examining: an
    /// application that has gone quiet keeps its session, so nothing about the
    /// session set changes while it slowly stops deserving a mixer channel. This
    /// exposes the existing low-frequency reconcile tick for that re-examination,
    /// so no second timer and no extra audio work are introduced.
    /// </remarks>
    public event Action? ReconcilePassed;

    // ---- Diagnostics (used by the stage reports; not part of the product model) ----

    public int TrackedSessionCount => _sessions.Count;
    public int TrackedDeviceCount => _devices.Count;

    /// <summary>
    /// The shared device enumerator, exposed so the endpoint (master) volume
    /// controller can reach the default output device without opening a second
    /// enumerator of its own. Null until <see cref="Start"/> has run.
    /// </summary>
    /// <remarks>
    /// Borrowed, not transferred: the enumerator stays owned by this instance
    /// and is released by <see cref="Dispose"/>. Discovery itself is unchanged
    /// by M7 — this property is the whole of the diff.
    /// </remarks>
    internal IMMDeviceEnumerator? Enumerator => _enumerator;

    public int SessionsDiscoveredByEvent { get; private set; }
    public int SessionsDiscoveredByReconcile { get; private set; }
    public int ReconcileCount { get; private set; }
    public DateTime? LastSessionEventUtc { get; private set; }
    public string? LastError { get; private set; }

    /// <summary>Volume changes whose event context was WEN's own (echo of our own write).</summary>
    public int SelfOriginatedVolumeChanges { get; private set; }

    /// <summary>Volume changes that came from outside WEN (Windows Volume Mixer, other apps).</summary>
    public int ExternalVolumeChanges { get; private set; }

    /// <summary>
    /// Number of full device/session enumeration passes performed.
    /// </summary>
    /// <remarks>
    /// Diagnostics only, but load-bearing for the M3 stage contract: a targeted
    /// volume/mute change must NOT trigger a re-scan. An external volume change
    /// therefore has to leave this counter untouched.
    /// </remarks>
    public int EnumerationPassCount { get; private set; }

    public IReadOnlyList<AudioSessionSnapshot> Snapshot()
        => _sessions.Values.Select(t => t.Snapshot).ToList();

    /// <summary>
    /// Reads the current peak level of every session that is playing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Read-only, and the only place in the product that looks at audio content rather than at a
    /// setting. It exists so the output balance hint can compare what the applications are actually
    /// doing instead of guessing from their volume settings; nothing in the audio path consumes it
    /// and no reading is ever stored.
    /// </para>
    /// <para>
    /// Deliberately separate from <see cref="Snapshot"/>: a peak changes many times a second, so
    /// folding it into the snapshot record would re-enumerate every channel on every reading. This
    /// is a pull, not a notification — the caller decides how often to ask.
    /// </para>
    /// <para>
    /// Called on the owning dispatcher thread, like every other Core Audio call here. Sessions whose
    /// endpoint offers no meter are simply absent from the result rather than reported as silence.
    /// </para>
    /// </remarks>
    public IReadOnlyList<SessionPeak> ReadSessionPeaks()
    {
        var peaks = new List<SessionPeak>();

        if (_disposed)
        {
            return peaks;
        }

        foreach (var tracked in _sessions.Values)
        {
            if (tracked.Snapshot.State != AudioSessionStateKind.Active
                || tracked.Meter is not { } meter
                || !meter.TryReadPeak(out var peak))
            {
                continue;
            }

            peaks.Add(new SessionPeak(DisplayNameOf(tracked.Snapshot), peak));
        }

        return peaks;
    }

    /// <summary>The friendliest name a snapshot can offer, for the hint's sentence.</summary>
    private static string DisplayNameOf(AudioSessionSnapshot snapshot)
    {
        if (!string.IsNullOrWhiteSpace(snapshot.FileDescription))
        {
            return snapshot.FileDescription;
        }

        if (!string.IsNullOrWhiteSpace(snapshot.ProcessName))
        {
            return snapshot.ProcessName;
        }

        return string.IsNullOrWhiteSpace(snapshot.SessionDisplayName)
            ? "一个软件"
            : snapshot.SessionDisplayName;
    }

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
        EnumerationPassCount++;
        var changed = false;

        try
        {
            SyncDevices();

            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var device in _devices.Values.ToList())
            {
                IAudioSessionEnumerator? sessionEnumerator = null;
                try
                {
                    device.Manager.GetSessionEnumerator(out sessionEnumerator);
                    sessionEnumerator.GetCount(out var count);

                    for (var i = 0; i < count; i++)
                    {
                        IAudioSessionControl2? control = null;
                        var retained = false;
                        try
                        {
                            sessionEnumerator.GetSession(i, out control);
                            var existing = FindTracked(control);
                            var snapshot = ReadSession(control, device.DeviceId, existing?.Snapshot);
                            if (snapshot is null)
                            {
                                continue;
                            }

                            seen.Add(snapshot.InstanceId);
                            if (Upsert(snapshot, control, existing, fromEvent: false))
                            {
                                changed = true;
                            }

                            // A tracked session keeps its control alive (needed to
                            // unregister the sink and to write volume). Everything
                            // else is transient: the audio service hands us a fresh
                            // proxy per enumeration and, left alone, each one parks
                            // an OS handle until a garbage collection. Releasing it
                            // here keeps the idle handle count flat instead of
                            // sawtoothing between collections.
                            retained = existing is null || ReferenceEquals(control, existing.Control);
                        }
                        catch (COMException ex)
                        {
                            RecordError(ex);
                        }
                        finally
                        {
                            if (!retained && control is not null)
                            {
                                SafeRelease(control);
                            }
                        }
                    }
                }
                catch (COMException ex)
                {
                    RecordError(ex);
                }
                finally
                {
                    if (sessionEnumerator is not null)
                    {
                        SafeRelease(sessionEnumerator);
                    }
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

        ReconcilePassed?.Invoke();
    }

    private TrackedSession? FindTracked(IAudioSessionControl2 control)
    {
        // Cheap identity probe: the instance id is stable for a session instance,
        // so a known session can reuse its already-resolved process facts and its
        // existing volume-control object (no repeated QueryInterface).
        try
        {
            control.GetSessionInstanceIdentifier(out var instanceId);
            if (!string.IsNullOrEmpty(instanceId) && _sessions.TryGetValue(instanceId, out var tracked))
            {
                return tracked;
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

        try
        {
            collection.GetCount(out var count);

            var current = new HashSet<string>(StringComparer.Ordinal);

            for (var i = 0; i < count; i++)
            {
                IMMDevice? device = null;
                var retained = false;
                try
                {
                    collection.Item(i, out device);

                    var deviceId = string.Empty;
                    device.GetId(out deviceId);
                    if (string.IsNullOrEmpty(deviceId))
                    {
                        continue;
                    }

                    current.Add(deviceId);
                    if (_devices.TryGetValue(deviceId, out var tracked))
                    {
                        // Steady state: this endpoint is already tracked.
                        //
                        // The IMMDevice the collection just handed us owns an OS
                        // handle. Dropping the reference and waiting for a garbage
                        // collection made the handle count climb steadily between
                        // GCs (measured: ~3 per enumeration pass, one per render
                        // endpoint, ~19/min while idle). Releasing it here closes
                        // the handle immediately.
                        //
                        // The reference check guards the case where the CLR hands
                        // back the very RCW we already hold — releasing that one
                        // would break the tracked device.
                        retained = ReferenceEquals(device, tracked.Device);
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

                    retained = true;
                }
                catch (COMException ex)
                {
                    RecordError(ex);
                }
                finally
                {
                    if (!retained && device is not null)
                    {
                        SafeRelease(device);
                    }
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

                SafeRelease(context.Manager);
                SafeRelease(context.Device);
                _devices.Remove(deviceId);
            }
        }
        finally
        {
            // The collection is a fresh proxy per pass; holding it open parks a
            // handle per enumeration just like the endpoints it hands out.
            SafeRelease(collection);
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

    private bool Upsert(AudioSessionSnapshot snapshot, IAudioSessionControl2 control, TrackedSession? existing, bool fromEvent)
    {
        if (existing is not null)
        {
            // Re-read volume through the control object we already hold, so no
            // new COM object chain is created per enumeration.
            if (existing.VolumeControl is { IsAvailable: true } volumeControl
                && volumeControl.TryRead(out var volume, out var mute))
            {
                snapshot = snapshot.WithVolume(volume, mute);
            }

            var changed = existing.Snapshot.State != snapshot.State
                          || !string.Equals(existing.Snapshot.SessionDisplayName, snapshot.SessionDisplayName, StringComparison.Ordinal)
                          || existing.Snapshot.VolumeAvailable != snapshot.VolumeAvailable
                          || Math.Abs(existing.Snapshot.Volume - snapshot.Volume) > 0.0005f
                          || existing.Snapshot.Mute != snapshot.Mute;

            existing.Snapshot = snapshot;
            return changed;
        }

        var tracked = new TrackedSession(this, control, snapshot)
        {
            VolumeControl = SessionVolumeControl.TryCreate(control),
            Meter = SessionMeter.TryCreate(control),
        };

        if (tracked.VolumeControl is { IsAvailable: true } newVolumeControl
            && newVolumeControl.TryRead(out var newVolume, out var newMute))
        {
            snapshot = snapshot.WithVolume(newVolume, newMute);
            tracked.Snapshot = snapshot;
        }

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

        // Drop the control references so a dead session is never written to or read again.
        tracked.VolumeControl?.Release();
        tracked.VolumeControl = null;
        tracked.Meter?.Release();
        tracked.Meter = null;
    }

    // ---------------------------------------------------------------------
    // M3 control entry points (write side). Observation lives in the snapshot.
    // ---------------------------------------------------------------------

    /// <summary>Sets the volume of one session. Returns false if it is not controllable.</summary>
    public bool TrySetSessionVolume(string instanceId, float level)
    {
        if (_disposed || !_sessions.TryGetValue(instanceId, out var tracked))
        {
            return false;
        }

        return tracked.VolumeControl?.TrySetVolume(level) ?? false;
    }

    /// <summary>Sets the mute state of one session. Returns false if it is not controllable.</summary>
    public bool TrySetSessionMute(string instanceId, bool mute)
    {
        if (_disposed || !_sessions.TryGetValue(instanceId, out var tracked))
        {
            return false;
        }

        return tracked.VolumeControl?.TrySetMute(mute) ?? false;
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
                var existing = FindTracked(control);
                var snapshot = ReadSession(control, deviceId, existing?.Snapshot);
                if (snapshot is null)
                {
                    return;
                }

                if (Upsert(snapshot, control, existing, fromEvent: true))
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

    /// <summary>
    /// Windows reports a per-session volume/mute change.
    /// </summary>
    /// <remarks>
    /// The event context tells WEN's own echo apart from an external change
    /// (Windows Volume Mixer or another program) without any event bus.
    /// Either way the observation is updated; only the diagnostic counter differs.
    /// This path performs NO re-enumeration of devices or sessions.
    /// </remarks>
    internal void OnSimpleVolumeChangedFromCom(string instanceId, float volume, bool mute, Guid? eventContext)
    {
        var sanitized = SessionVolumeControl.Sanitize(volume);

        // Raised here, before the dispatcher is asked to look at it, and on whichever thread the
        // session callback arrived on. Whoever is carrying this session needs the new number
        // before the next block: it is the divisor that undoes the capture's own scaling, and a
        // block divided by the old value is wrong by however far the two differ.
        //
        // The origin travels with it: WEN's own pin writes carry WenEventContext, and everything
        // else — an application's slider, the volume mixer — is the user asking for a level.
        SessionVolumeObserved?.Invoke(
            instanceId, sanitized, eventContext != SessionVolumeControl.WenEventContext);

        Dispatch(() =>
        {
            if (_disposed || !_sessions.TryGetValue(instanceId, out var tracked))
            {
                return;
            }

            LastSessionEventUtc = DateTime.UtcNow;

            if (eventContext == SessionVolumeControl.WenEventContext)
            {
                SelfOriginatedVolumeChanges++;
            }
            else
            {
                ExternalVolumeChanges++;
            }

            if (tracked.Snapshot.VolumeAvailable
                && Math.Abs(tracked.Snapshot.Volume - sanitized) < 0.0005f
                && tracked.Snapshot.Mute == mute)
            {
                return;
            }

            tracked.Snapshot = tracked.Snapshot.WithVolume(sanitized, mute);
            // Targeted notification: the app model updates just this session.
            SessionVolumeChanged?.Invoke(instanceId, sanitized, mute);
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

    /// <summary>
    /// Releases a COM object we own, tolerating the two cases that are not
    /// errors: a null reference, and an object already released elsewhere.
    /// </summary>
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

            SafeRelease(context.Manager);
            SafeRelease(context.Device);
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

            tracked.VolumeControl?.Release();
            tracked.VolumeControl = null;
            tracked.Meter?.Release();
            tracked.Meter = null;
        }

        _sessions.Clear();
        SafeRelease(_enumerator);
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

        /// <summary>M3 control side. Null when the session offers no volume control.</summary>
        public SessionVolumeControl? VolumeControl { get; set; }

        /// <summary>V2 observation side. Null when the session offers no peak meter.</summary>
        public SessionMeter? Meter { get; set; }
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

        public void OnDisplayNameChanged(string newDisplayName, IntPtr eventContext)
        {
        }

        public void OnIconPathChanged(string newIconPath, IntPtr eventContext)
        {
        }

        public void OnSimpleVolumeChanged(float newVolume, bool newMute, IntPtr eventContext)
        {
            try
            {
                // Windows passes NULL when the writer supplied no event context.
                var context = eventContext == IntPtr.Zero
                    ? (Guid?)null
                    : Marshal.PtrToStructure<Guid>(eventContext);

                _owner.OnSimpleVolumeChangedFromCom(_instanceId, newVolume, newMute, context);
            }
            catch
            {
            }
        }

        public void OnChannelVolumeChanged(uint channelCount, IntPtr newChannelVolumeArray, uint changedChannel, IntPtr eventContext)
        {
        }

        public void OnGroupingParamChanged(IntPtr newGroupingParam, IntPtr eventContext)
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
