using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using WenAudioBus.Core.Audio.Wasapi;
using WenAudioBus.Core.Dsp;

namespace WenAudioBus.Core.Audio;

/// <summary>One application WEN is asked to carry through its mix graph.</summary>
/// <remarks>
/// A request is a statement of intent from the control plane, not a stream: the audio thread is
/// the only thing that opens anything, and it may refuse (a protected process, a device that
/// went away). <see cref="Muted"/> is handled here rather than by the chain, because a muted
/// track still has to be drained — otherwise its capture buffer would accumulate audio that
/// belongs to the past.
/// </remarks>
internal readonly record struct AudioTrackRequest(
    string Key,
    uint ProcessId,
    bool Muted,
    int Generation,
    float Volume,
    float SessionVolume,
    string? DeviceId = null)
{
    /// <summary>Whether this track is a hardware input rather than an application.</summary>
    /// <remarks>
    /// An input is captured from a device, not pinned and restored from a session, so the two kinds
    /// differ in how they are opened and in what their level means. Carrying that distinction here
    /// rather than sniffing the key keeps the audio path from having an opinion about naming.
    /// </remarks>
    public bool IsHardwareInput => DeviceId is not null;
}

/// <summary>
/// Carries the applications that have a chain (or a fader above unity) through the mix graph and
/// plays the result on the default output device.
/// </summary>
/// <remarks>
/// <para>
/// <b>One thread, one device, shared mode.</b> The thread waits on the render stream's event,
/// pulls each capture for the block the device asked for, runs the graph, and writes one block
/// back. It owns every COM object in the audio path: no other thread opens, reads or writes a
/// stream.
/// </para>
/// <para>
/// <b>Capture opening is not on that thread.</b> <c>ActivateAudioInterfaceAsync</c> is an
/// asynchronous call with a five-second ceiling, and the capture stream's <c>Initialize</c> can
/// wait on the device. Doing either inside the render loop stops the loop, which the device hears
/// as a gap — and it used to happen at exactly the moment a user changed something (a fader
/// crossing unity, a chain being switched on), which is the worst possible moment. A worker opens
/// the capture and hands the finished stream over; the render loop keeps writing silence until it
/// arrives, so the device never runs dry.
/// </para>
/// <para>
/// <b>The render stream outlives a momentary empty set.</b> Closing and reopening it costs the
/// device its buffer and the user a hole of a few hundred milliseconds. The set of carried
/// applications goes empty for a block or two for ordinary reasons, so the stream is kept running
/// on silence and only closed after <see cref="IdleCloseMs"/> with nothing to carry.
/// </para>
/// <para>
/// <b>Why the applications' own volume is pushed to almost zero.</b> Capture is taken after the
/// session's volume, mute and per-channel volume — measured on this machine, and the volume is an
/// exact linear scale factor down to 1e-5 — so the only way to stop the untouched original from
/// arriving twice is to leave the session at a level no one can hear (1e-4, -80 dB) and restore
/// the level exactly inside the graph. The control plane does that write and tells this class what
/// the session actually held, which is what makes the restore exact even on the block where an
/// application moved its own slider.
/// </para>
/// <para>
/// <b>What it deliberately does not do.</b> It does not choose a device, does not change the
/// device's format, does not use exclusive mode, and does not resample: capture and render both
/// use the device's own mix format, so a rate or channel mismatch cannot arise silently. The one
/// thing that is converted is the sample container — 16-bit integer, 24-bit, 32-bit float are all
/// written correctly, because the card's container is a property of the card and refusing it only
/// meant the product did not run on those machines. See <see cref="SampleCodec"/>.
/// </para>
/// </remarks>
internal sealed class AudioEngine : IDisposable
{
    /// <summary>
    /// The session level an application is left at while WEN carries it: -80 dB.
    /// </summary>
    /// <remarks>
    /// Not zero: zero silences the capture as well. Not 1e-3: -60 dB of the original is audible on
    /// quiet material. 1e-4 is inaudible in a normal room and still exact in float, which is what
    /// makes the restore a clean inverse.
    /// </remarks>
    public const float SessionCeiling = 0.0001f;

    /// <summary>The gain that restores a captured signal pinned at <see cref="SessionCeiling"/>: 1e4.</summary>
    public const float MakeupGain = 1f / SessionCeiling;

    /// <summary>Frames per graph block. The graph's own ceiling is 1024.</summary>
    /// <remarks>
    /// <para>
    /// <b>Why this is 512 and not the graph's ceiling.</b> A block is a unit of delay: a plugin in the
    /// bridge cannot answer before the block it is given is complete, so every stage of the chain
    /// costs the block it was handed. At 48 kHz the old 1024 was 21 ms per stage — on a chain of
    /// three that is most of the 100 ms a listener notices as sound trailing picture.
    /// </para>
    /// <para>
    /// <b>Why not lower.</b> Each block is one shared-memory exchange and one wake-up in the plugin
    /// child. 256 frames halves the delay again and doubles that traffic; measured on this machine
    /// the exchange stops being free long before the delay stops being noticeable, and an underrun
    /// costs far more than 5 ms of lip-sync. 512 is the point where the delay is halved and the
    /// handshake is still comfortably inside the period.
    /// </para>
    /// </remarks>
    public const int BlockFrames = 512;

    /// <summary>How much room the output stream asks the device for.</summary>
    /// <remarks>
    /// The device plays from this buffer, so its depth is heard directly: at the old 40 ms, sound
    /// arrived 40 ms after the moment it was produced, before a single plugin had run. 20 ms is one
    /// period of a typical shared-mode device — the shortest ask that does not turn a scheduling
    /// hiccup into a gap. Shared mode is allowed to give less; it is not allowed to give more than
    /// it needs, and <see cref="NoteWrite"/> records the writes that arrive late.
    /// </remarks>
    public const int RenderBufferMs = 20;

    /// <summary>
    /// How long a track that faulted is left out before it is tried again.
    /// </summary>
    /// <remarks>
    /// Long enough that a fault which repeats cannot become an audible stutter, short enough that
    /// a fault which does not repeat is back before the user reaches for the volume. A third of a
    /// second is also roughly how long the old whole-path failure spent frozen, so a contained
    /// fault is never worse for the track that caused it than the failure it replaced.
    /// </remarks>
    public const int FaultRetryMilliseconds = 333;

    /// <summary>
    /// Whether the master is published to shared memory for something outside this process to read.
    /// </summary>
    /// <remarks>
    /// On by default, because the alternative to offering the master is making the user go and
    /// capture a device — which brings in everything else playing on it. Publishing costs two memory
    /// copies per block and nothing else.
    /// </remarks>
    public bool MasterTapEnabled
    {
        get => Volatile.Read(ref _tapWanted) != 0;
        set
        {
            if (MasterTapEnabled == value)
            {
                return;
            }

            Volatile.Write(ref _tapWanted, value ? 1 : 0);
            _wake.Set();
        }
    }

    /// <summary>
    /// How long the render stream stays open with nothing to carry before it is closed.
    /// </summary>
    /// <remarks>
    /// Long enough to cover every ordinary reason the set goes empty for a moment — a fader
    /// crossing unity, a capture being reopened, a chain being switched on — and short enough that
    /// an idle product does not hold the device open indefinitely.
    /// </remarks>
    public const int IdleCloseMs = 3000;

    private readonly MixGraph _mix;
    private readonly Thread _thread;
    private readonly Thread _opener;
    private readonly ManualResetEventSlim _wake = new(false);
    private readonly AutoResetEvent _openSignal = new(false);

    /// <summary>Captures waiting to be opened, and the results coming back.</summary>
    private readonly ConcurrentQueue<PendingOpen> _openQueue = new();
    private readonly ConcurrentQueue<OpenedCapture> _opened = new();

    /// <summary>Keys whose capture is being opened right now. Guarded by itself.</summary>
    private readonly HashSet<string> _opening = new(StringComparer.Ordinal);

    /// <summary>The graph is the one object shared with the control plane, so edits and blocks meet here.</summary>
    private static object ProcessGate => DspProcessGate.Gate;

    private readonly Dictionary<string, ActiveTrack> _active = new(StringComparer.Ordinal);
    private readonly Dictionary<string, uint> _refused = new(StringComparer.Ordinal);
    private float[] _scratch = [];
    private float[] _output = [];

    private AudioTrackRequest[] _desired = [];
    private int _revision;
    private int _appliedRevision = -1;
    private int _deviceGeneration;
    private int _appliedDeviceGeneration = -1;

    private RenderStream? _render;

    /// <summary>
    /// The internal master tap, when it is published. Opened with the device and closed with it.
    /// </summary>
    private MasterTapWriter? _tap;

    /// <summary>Why the tap is not published, or null when it is.</summary>
    private volatile string? _tapFailure;

    /// <summary>
    /// What the control plane asked for, and what the audio thread has applied. The tap is opened
    /// and closed on the audio thread only, so the control plane writes a wish and wakes it.
    /// </summary>
    private int _tapWanted = 1;
    private int _tapApplied = -1;

    private long _blocks;
    private long _capturedFrames;
    private int _tracksWithSignal;
    private volatile float _busPeak;
    private volatile float _inputPeak;
    private volatile float _restoreGain;
    private int _writeFailures;
    private volatile bool _stop;
    private bool _disposed;

    private long _idleSince;
    private bool _idle;
    private long _lastWriteTicks;
    private double _periodMs;
    private long _stalls;
    private double _maxStallMs;

    private volatile string _status = "音频通路未启动";

    public AudioEngine(MixGraph mix)
    {
        _mix = mix ?? throw new ArgumentNullException(nameof(mix));
        UpdateSlewCoefficients(_sampleRate);

        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "WEN audio",
        };

        _opener = new Thread(OpenLoop)
        {
            IsBackground = true,
            Name = "WEN capture opener",
        };
    }

    /// <summary>Raised on the audio thread when one application's capture could not be opened.</summary>
    /// <remarks>
    /// The control plane has already lowered that application's session volume by the time this
    /// fires, so the handler must put it back — leaving it there would silence an application for
    /// no reason. The handler marshals to the UI thread itself.
    /// </remarks>
    public event Action<string, string>? TrackRefused;

    /// <summary>
    /// Raised on the audio thread when one track stops taking part because its own processing
    /// threw, and again with a null reason when its chain changes and it is let back in.
    /// </summary>
    /// <remarks>
    /// A null reason is the only "recovered" signal; there is no separate event, because a
    /// listener that handles one and not the other would leave a stale badge on a track that is
    /// already playing. The handler marshals to the UI thread itself.
    /// </remarks>
    public event Action<string, string?>? TrackFaulted;

    /// <summary>True while the audio thread is alive.</summary>
    public bool IsRunning => _thread.IsAlive;

    /// <summary>Frames the device's buffer holds, or zero when no stream is open.</summary>
    public uint BufferFrames => _render?.BufferFrames ?? 0;

    /// <summary>A one-line description for diagnostics.</summary>
    public string Status => _status;

    /// <summary>Why the master tap is not published, or null when it is.</summary>
    public string? MasterTapFailure => _tapFailure;

    /// <summary>Whether the master is being published right now.</summary>
    public bool MasterTapPublished => _tap is not null;

    /// <summary>The shared-memory region a consumer attaches to, whether or not it is open yet.</summary>
    public string MasterTapRegion => MasterTapProtocol.Name();

    /// <summary>Frames published to the tap since it opened.</summary>
    public long MasterTapFrames => _tap?.WrittenFrames ?? 0;

    /// <summary>
    /// Blocks too long for the tap's ring, which had their oldest frames cut.
    /// </summary>
    public int MasterTapTruncated => _tap?.TruncatedBlocks ?? 0;

    /// <summary>Blocks written to the device since the process started.</summary>
    public long Blocks => Interlocked.Read(ref _blocks);

    /// <summary>Frames the captures have delivered since the path opened.</summary>
    public long CapturedFrames => Interlocked.Read(ref _capturedFrames);

    /// <summary>Carried tracks whose capture has carried a non-zero sample.</summary>
    public int TracksWithSignal => Volatile.Read(ref _tracksWithSignal);

    /// <summary>Peak of the most recent block on the mix bus, in linear amplitude.</summary>
    public float BusPeak => _busPeak;

    /// <summary>
    /// Peak of the most recent block as the captures delivered it, before any restore.
    /// </summary>
    /// <remarks>
    /// The number that answers "is the plugin being handed real audio, and how much of it". A
    /// carried application's session sits on the pin, so this is expected to be quiet — the point
    /// is that it is non-zero and that it tracks the application's own level. Read together with
    /// <see cref="RestoreGain"/> and <see cref="BusPeak"/> it says where a level was lost: quiet in
    /// and quiet out with a gain of one means the pin was never compensated.
    /// </remarks>
    public float InputPeak => _inputPeak;

    /// <summary>
    /// The gain the last block was multiplied by to undo the pin, 1 when nothing was undone.
    /// </summary>
    /// <remarks>
    /// Measured, because the restore is a division by a level the control plane observed, and an
    /// observation that is stale or that came back as the pin itself makes the division come out at
    /// one — a restore that silently does nothing. This is the number that shows it.
    /// </remarks>
    public float RestoreGain => _restoreGain;

    /// <summary>
    /// How many times a block arrived later than the device could wait for it.
    /// </summary>
    /// <remarks>
    /// This is the number that answers "did the user hear a gap". A stall is counted when the
    /// interval between two writes exceeds two and a half device periods, which cannot happen
    /// while the loop is keeping up; the audio thread's own scheduling jitter is far below that.
    /// It is a measurement, not a claim: zero stalls over a session is evidence that the path did
    /// not drop out, and a non-zero count says exactly how bad the worst one was.
    /// </remarks>
    public long Stalls => Interlocked.Read(ref _stalls);

    /// <summary>The longest stall seen, in milliseconds. Zero when none was counted.</summary>
    public double MaxStallMs => Volatile.Read(ref _maxStallMs);

    /// <summary>Captures waiting to be opened or being opened right now.</summary>
    public int PendingOpens
    {
        get
        {
            lock (_opening)
            {
                return _opening.Count;
            }
        }
    }

    /// <summary>Applications currently captured, for the UI to mark a strip as carried.</summary>
    public bool IsCarrying(string key)
    {
        lock (_active)
        {
            return _active.ContainsKey(key);
        }
    }

    /// <summary>Starts the threads. Idempotent.</summary>
    public void Start()
    {
        if (_disposed)
        {
            return;
        }

        if (!_opener.IsAlive)
        {
            _opener.Start();
        }

        if (!_thread.IsAlive)
        {
            _thread.Start();
        }
    }

    /// <summary>
    /// Replaces the set of applications the engine should carry.
    /// </summary>
    /// <remarks>
    /// The audio thread reconciles on its next wake, so this is safe from the UI thread at any
    /// rate. It is called when the set actually changes — not on every fader pixel — because the
    /// generation counter is what makes a reconcile happen at all.
    /// </remarks>
    public void Configure(IReadOnlyList<AudioTrackRequest> tracks)
    {
        var next = new AudioTrackRequest[tracks.Count];
        for (int i = 0; i < tracks.Count; i++)
        {
            next[i] = tracks[i];
        }

        _desired = next;
        Interlocked.Increment(ref _revision);
        _wake.Set();
    }

    /// <summary>Tells the engine that the default device may have changed or gone away.</summary>
    public void InvalidateDevice()
    {
        Interlocked.Increment(ref _deviceGeneration);
        _wake.Set();
    }

    /// <summary>
    /// Records what an application's session volume now holds, for one carried track.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why this does not wait for the next configure pass.</b> The session volume is the divisor
    /// that undoes the capture's own scaling, and a session event is the exact moment an
    /// application takes its level back from WEN's pin. Between that moment and the configure pass
    /// there is at least one block in which the capture is scaled by the new number while the
    /// engine still divides by the old one; with a pin at 1e-4 that is eighty decibels of
    /// disagreement, and the block is either a bang or, once the peak cap engages, a hole. Taking
    /// the value here closes that window to the time it takes to assign a float.
    /// </para>
    /// <para>
    /// Called from the session-event thread, so it takes the same lock the audio thread takes when
    /// it walks the active set. That lock is already held across a block boundary elsewhere in this
    /// class; it is uncontended in the common case, and a brief contention is cheaper than a block
    /// of wrong gain.
    /// </para>
    /// </remarks>
    public void SetSessionVolume(string key, float volume)
    {
        float sanitized = Math.Clamp(volume, SessionCeiling, 1f);

        lock (_active)
        {
            if (_active.TryGetValue(key, out var track))
            {
                track.SessionVolume = sanitized;
            }
        }
    }

    /// <summary>
    /// Records the level an application asked for with its own volume control.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Called from the session-event thread, like <see cref="SetSessionVolume"/>. The level is
    /// what the application's slider says, and the graph carries the application at this level
    /// times its fader — so the slider works while the session sits on WEN's pin underneath.
    /// </para>
    /// <para>
    /// A level of zero is a real answer, not a refusal: the user dragged the application to zero,
    /// so the track is silent until they drag it back.
    /// </para>
    /// </remarks>
    public void SetExternalLevel(string key, float level)
    {
        float sanitized = Math.Clamp(level, 0f, 1f);

        lock (_active)
        {
            if (_active.TryGetValue(key, out var track))
            {
                track.ExternalLevel = sanitized;
            }
        }
    }

    /// <summary>
    /// Stands a track down while the pin write that follows an external level change is in flight.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The frames already in flight when the application took its level back carry a scale no one
    /// gain undoes: part of the block is at the pin, part at the application's new number. Any
    /// single gain for that block is a hole or a burst — the crackle a volume slider produces.
    /// Silence for the instant is the honest answer, because the application's own copy — at the
    /// level just adopted, through the session itself — carries the moment.
    /// </para>
    /// <para>
    /// The stand-down self-expires: a pin write that never lands must not silence a track
    /// forever. <see cref="ResumeAfterRepin"/> is the normal way out; the expiry is the backstop.
    /// </para>
    /// </remarks>
    public void SuppressForRepin(string key, int milliseconds = 120)
    {
        if (milliseconds <= 0)
        {
            return;
        }

        lock (_active)
        {
            if (_active.TryGetValue(key, out var track))
            {
                track.SuppressUntilTicks = Environment.TickCount64 + milliseconds;

                // A gesture cancels an open handoff: the slider has spoken again, and the window
                // it would have finished belongs to a level nobody asked for any more.
                track.HandoffFrom = 0f;
                track.HandoffPeak = 0f;
            }
        }
    }

    /// <summary>Ends a stand-down: the pin holds again, the processed copy comes back.</summary>
    public void ResumeAfterRepin(string key, int drainMilliseconds = 20)
    {
        lock (_active)
        {
            if (_active.TryGetValue(key, out var track))
            {
                // A fade in flight already owns the hand-back. Its last step writes the pin, and
                // the echo of that write arrives here — extending the stand-down on it would
                // silence the processed copy for the drain while the application's own copy is
                // already at the pin, which is the one stretch of a settle that would have nothing
                // playing in it. The fade ends on its own; the drain is for the other path.
                if (track.HandoffFrom > 0f)
                {
                    return;
                }

                // A fade that has just closed has already waited the frames out: its own exit
                // condition is the frames reaching the pin, so the capture holds nothing at the
                // old level any more. Draining again here is twenty milliseconds of nothing —
                // heard as the track catching for an instant right after the wheel stops.
                if (Environment.TickCount64 - track.HandoffEndedTicks < FadeSettledMilliseconds)
                {
                    return;
                }

                // Only a track that is standing down needs the drain. The pin's echo is the moment
                // the application's own copy went quiet; the capture keeps handing back frames
                // rendered at the application's level for as long as its buffer holds them, and a
                // frame like that divided by the pin is a burst. The drain is the price of waiting
                // those frames out, and it is only ever paid behind a stand-down.
                if (track.SuppressUntilTicks > Environment.TickCount64)
                {
                    track.SuppressUntilTicks = Environment.TickCount64 + Math.Max(0, drainMilliseconds);
                }
            }
        }
    }

    /// <summary>
    /// Ends a stand-down into a cross-fade: the processed copy climbs exactly as fast as the
    /// application's own copy is being walked down beneath it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why not <see cref="ResumeAfterRepin"/> alone.</b> That path waits for the pin's echo and
    /// then drains the capture before the gain is allowed back up, which is right when the session
    /// was cut in one write: the frames in flight are at the application's level and dividing them
    /// by the pin is a burst. A session being <i>walked</i> down never has a frame at a scale more
    /// than one step from the divisor, so there is nothing to drain — and waiting would leave a
    /// hole, because the application's copy is already fading while the processed copy is still
    /// silent. That hole is what a handoff used to sound like: a click, or a stutter.
    /// </para>
    /// <para>
    /// <b>Why the level and not a duration.</b> Two copies of the same audio have to sum to a
    /// constant through the cross-fade, so the processed copy's window is the exact complement of
    /// the application's, which is the session level: <c>1 − level ÷ start</c>. Anything shaped by
    /// time instead — an exponential climb, a slew — only matches at one rate and drifts into a
    /// dip or a bump whenever the ramp's own rate differs, which is why the handoff used to duck
    /// and then come back.
    /// </para>
    /// </remarks>
    /// <param name="key">The track carrying the application.</param>
    /// <param name="fromLevel">The session level the handoff starts from — the level the
    /// application's slider was left at.</param>
    public void ResumeForHandoff(string key, float fromLevel)
    {
        float start = float.IsFinite(fromLevel)
            ? Math.Clamp(fromLevel, SessionCeiling, 1f)
            : 1f;

        lock (_active)
        {
            if (_active.TryGetValue(key, out var track))
            {
                track.SuppressUntilTicks = 0;
                track.HandoffFrom = start;
                track.HandoffEndedTicks = 0;

                // The frames still carry the level the application left, so the envelope built
                // during the stand-down is the reference the handoff's ratios are taken against.
                track.HandoffPeak = track.Envelope;
                track.HandoffUntilTicks = Environment.TickCount64 + HandoffWindowMilliseconds;
            }
        }
    }

    /// <summary>How long a handoff window may stay open before it goes to unity on its own.</summary>
    /// <remarks>
    /// A backstop, not a budget. The walk itself is thirty milliseconds; this is four times that,
    /// which is enough to cover a fade whose measurement never quite reaches the pin and short
    /// enough that a stuck window is a blink rather than a second of two copies beating against
    /// each other.
    /// </remarks>
    private const int HandoffWindowMilliseconds = 120;

    /// <summary>
    /// How long after a fade has closed the pin's echo is told to leave the track alone.
    /// </summary>
    /// <remarks>
    /// The echo arrives a few milliseconds after the final write, and the fade's own exit is the
    /// frames reaching the pin. A quarter of a second is wider than any gap between the two, and
    /// narrow enough that an unrelated re-pin later on still gets its drain.
    /// </remarks>
    private const int FadeSettledMilliseconds = 250;

    private void Run()
    {
        // Request MMCSS Pro Audio scheduling when available; fall back gracefully if denied.
        IntPtr mmcssHandle = IntPtr.Zero;
        try
        {
            uint taskIndex = 0;
            mmcssHandle = AvSetMmThreadCharacteristicsW("Pro Audio", ref taskIndex);
        }
        catch
        {
            mmcssHandle = IntPtr.Zero;
        }

        try
        {
            while (!_stop)
            {
                try
                {
                    if (Volatile.Read(ref _revision) != _appliedRevision
                        || Volatile.Read(ref _deviceGeneration) != _appliedDeviceGeneration
                        || Volatile.Read(ref _tapWanted) != _tapApplied)
                    {
                        Reconcile();
                    }

                    DrainOpened();

                    if (_render is null)
                    {
                        _wake.Wait(200);
                        _wake.Reset();
                        continue;
                    }

                    if (ActiveCount() == 0 && PendingOpens == 0)
                    {
                        // Nothing to carry — but the stream stays open for a moment. A capture being
                        // opened, a fader crossing unity and a chain being switched on all make the
                        // set empty for a block or two, and tearing the device down for that is what
                        // a user hears as a gap.
                        if (IdleExpired())
                        {
                            CloseRender();
                            _status = "音频通路待机（没有需要处理的轨道）";
                            continue;
                        }
                    }
                    else
                    {
                        _idle = false;
                    }

                    // The device signals when its buffer has room. A timeout keeps the loop responsive
                    // to a stop request and to a device that stopped signalling.
                    WasapiNative.WaitForSingleObject(_render.EventHandle, 50);
                    Pump();
                }
                catch (Exception ex)
                {
                    Fail(ex);
                }
            }

            DrainQueueDiscarding();
            CloseStreams();
        }
        finally
        {
            if (mmcssHandle != IntPtr.Zero)
            {
                try
                {
                    AvRevertMmThreadCharacteristics(mmcssHandle);
                }
                catch
                {
                }
            }
        }
    }

    [DllImport("avrt.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr AvSetMmThreadCharacteristicsW(string taskName, ref uint taskIndex);

    [DllImport("avrt.dll", SetLastError = true)]
    private static extern bool AvRevertMmThreadCharacteristics(IntPtr avrtHandle);

    private int ActiveCount()
    {
        lock (_active)
        {
            return _active.Count;
        }
    }

    private bool IdleExpired()
    {
        if (!_idle)
        {
            _idle = true;
            _idleSince = Stopwatch.GetTimestamp();
            return false;
        }

        double ms = (Stopwatch.GetTimestamp() - _idleSince) * 1000.0 / Stopwatch.Frequency;
        return ms >= IdleCloseMs;
    }

    private void Pump()
    {
        if (_render is null)
        {
            return;
        }

        int available = _render.Available();
        while (available > 0 && !_stop)
        {
            int block = Math.Min(available, BlockFrames);
            if (!RenderBlock(block))
            {
                break;
            }

            available -= block;
        }
    }

    private bool RenderBlock(int frames)
    {
        int channels = _mix.Format.Channels;
        int samples = frames * channels;

        lock (ProcessGate)
        {
            _mix.BeginBlock(frames);

            float loudestIn = 0f;
            float loudestGain = 0f;

            lock (_active)
            {
                foreach (var pair in _active)
                {
                    var track = pair.Value;

                    // A track whose own processing threw waits out its cooldown before it is asked
                    // again. Asking it every block would turn one bad capture into a throw per
                    // block; the whole point of containing the fault is that it costs one track
                    // rather than the output.
                    TryRevive(pair.Key, track);
                    bool healthy = track.Fault is null;

                    // Always read: a muted track's capture has to be drained, or the audio it holds
                    // now would be heard when it is unmuted. A faulted one is drained for the same
                    // reason, and because a capture that is not read is a capture that stalls.
                    try
                    {
                        track.Capture.Read(_scratch, frames);
                    }
                    catch (Exception ex)
                    {
                        Contain(pair.Key, track, ex);
                        continue;
                    }

                    if (!healthy || track.Muted)
                    {
                        continue;
                    }

                    try
                    {
                        float inPeak = Peak(_scratch, samples);
                        float gain = Makeup(_scratch, frames, channels, track);

                        // The loudest capture and the largest restore of this block: with one track
                        // they are that track's numbers, and with several they are the ones a
                        // listener would notice first, which is what a diagnostic is for.
                        if (inPeak > loudestIn)
                        {
                            loudestIn = inPeak;
                        }

                        if (gain > loudestGain)
                        {
                            loudestGain = gain;
                        }

                        int index = track.Track.Index;
                        if (index >= 0 && index < _mix.TrackCount
                            && ReferenceEquals(_mix.Tracks[index], track.Track))
                        {
                            _mix.ProcessTrack(index, _scratch, frames);
                        }
                    }
                    catch (Exception ex)
                    {
                        Contain(pair.Key, track, ex);
                    }
                }
            }

            _mix.EndBlock(frames);
            Array.Copy(_mix.Bus, _output, samples);

            // Publish the master. This is the buffer the device is about to be handed, byte for
            // byte, so what a consumer reads is not a copy of the mix at some other point in the
            // chain — it is the mix. Two memory copies and two integer stores: no allocation, no
            // lock, no I/O, all of which are forbidden here.
            _tap?.Write(_output, frames);

            // Live evidence for the diagnostics line: how much the captures have delivered, how
            // many of them ever carried a non-zero sample, and what left the master bus. A silent
            // output with captured frames growing means the chain is what is silent, and the three
            // numbers say that without guessing.
            long captured = 0;
            int heard = 0;
            lock (_active)
            {
                foreach (var track in _active.Values)
                {
                    captured += track.Capture.FramesCaptured;
                    if (track.Capture.HeardAudio)
                    {
                        heard++;
                    }
                }
            }

            Interlocked.Exchange(ref _capturedFrames, captured);
            Volatile.Write(ref _tracksWithSignal, heard);
            _busPeak = Peak(_mix.Bus, samples);
            _inputPeak = loudestIn;
            _restoreGain = loudestGain;
        }

        if (_render is null)
        {
            return false;
        }

        if (!_render.Write(_output, frames, channels))
        {
            if (++_writeFailures >= 50)
            {
                // The device is gone or its format changed underneath us. Reopening is the only
                // recovery that does not need the user to restart the product.
                _writeFailures = 0;
                CloseRender();
                InvalidateDevice();
                return false;
            }

            return true;
        }

        _writeFailures = 0;
        Interlocked.Increment(ref _blocks);
        NoteWrite();
        return true;
    }

    /// <summary>Counts a write that came too late for the device to have had audio to play.</summary>
    private void NoteWrite()
    {
        long now = Stopwatch.GetTimestamp();
        long previous = _lastWriteTicks;
        _lastWriteTicks = now;

        if (previous == 0 || _periodMs <= 0)
        {
            return;
        }

        double gap = (now - previous) * 1000.0 / Stopwatch.Frequency;
        if (gap <= _periodMs * 2.5)
        {
            return;
        }

        Interlocked.Increment(ref _stalls);
        if (gap > _maxStallMs)
        {
            Volatile.Write(ref _maxStallMs, gap);
        }
    }

    /// <summary>
    /// Restores a carried application's level inside the graph.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Capture is taken after the session's own volume, so what arrives is the application's audio
    /// multiplied by whatever the session held at that instant — and the measured volume is an
    /// exact linear factor. Dividing by that factor therefore restores the level exactly, whether
    /// the session is sitting on WEN's pin (1e-4) or the application just wrote its own number.
    /// </para>
    /// <para>
    /// <b>Why the divisor is reported rather than assumed.</b> The previous version assumed the pin
    /// always held and multiplied by a constant 1e4. That is right for every block except the ones
    /// that matter: the block an application's own volume slider produces, where the captured level
    /// jumps by up to 80 dB and a constant multiplier turns the gesture into a clipped burst or,
    /// with the old binary guard, into a one-block hole. Using the volume the control plane actually
    /// observed makes both cases the same case.
    /// </para>
    /// <para>
    /// <b>The peak cap.</b> The reported volume is as fresh as the last observation, so a block can
    /// arrive whose level and divisor disagree. The cap bounds the damage of that disagreement to
    /// one block at +6 dBFS instead of an 80 dB burst; it never engages on a consistent block.
    /// </para>
    /// </remarks>
    private float Makeup(float[] buffer, int frames, int channels, ActiveTrack track)
    {
        int samples = frames * channels;

        // A handoff in flight: the frames between the application taking its level back and the
        // capture settling on the pin carry a scale no one gain undoes — the application's own
        // copy carries that moment, at the level just adopted. The stand-down is a fast ramp down
        // rather than a cut, so the seam where the application's copy takes over has no edge.
        bool standingDown = track.SuppressUntilTicks > Environment.TickCount64;

        // The block's peak is measured for two reasons only — the envelope a handoff reads the
        // frames by, and the cap on a restore that runs past unity — so it is measured only when
        // one of those is in play. On a track that is simply carrying, this is the pass that used
        // to not exist.
        float peakMeasured = -1f;

        float Peak()
        {
            if (peakMeasured >= 0f)
            {
                return peakMeasured;
            }

            float peak = 0f;

            for (int i = 0; i < samples; i++)
            {
                float value = Math.Abs(buffer[i]);
                if (value > peak)
                {
                    peak = value;
                }
            }

            peakMeasured = peak;
            return peak;
        }

        // The envelope the audio path measures for itself. Instant attack, because a level that has
        // just dropped must be seen on the block it dropped on.
        //
        // Before the fade opens it lets go slowly: what it is measuring there is the reference the
        // fade's ratio is taken against, and a reference that sags with the music makes the ratio
        // read high.
        //
        // Once the fade is open it does not let go at all — the envelope becomes the block's own
        // peak. It has to, because inside a thirty-millisecond fade the scale drops twenty-odd
        // decibels per block, and any release at all leaves the follower reading the level of two
        // blocks ago. The measured scale then stays far above the real one, the fade asks for a
        // gain that is far below the one it needs, and the processed copy never arrives: the track
        // is heard falling away to nothing and then snapping back — the dull "catch" at the end of
        // a wheel step.
        if (track.HandoffFrom > 0f)
        {
            track.Envelope = Peak();
        }
        else if (standingDown)
        {
            float blockMilliseconds = 1000f * frames / Math.Max(1, _sampleRate);
            float release = MathF.Exp(-blockMilliseconds / EnvelopeReleaseMilliseconds);
            track.Envelope = MathF.Max(Peak(), track.Envelope * release);
        }

        float target = 0f;

        if (!standingDown)
        {
            // The level is two wishes multiplied: WEN's fader (the number the control plane asks
            // for) and the application's own slider, adopted when it moved while carried.
            target = RestoreGainFor(track.Volume, track.ExternalLevel, track.SessionVolume);
        }

        // An open handoff window: the processed copy is the complement of the application's own
        // copy, so the two sum to whatever the track carried into the handoff — no hole where one
        // went quiet, no bump where they overlap.
        //
        // The complement is in amplitude, not in seconds and not in a fraction of the ask, and it
        // is taken against two different numbers: the application's own copy is at the session's
        // current volume, while the capture is at whatever scale its frames were rendered with.
        // Conflating the two is what made a fade duck: the frames lag the divisor by the mixer's
        // own working, and dividing the ask by the lagging scale alone leaves the sum short.
        bool handoff = false;

        if (track.HandoffFrom > 0f && !standingDown)
        {
            // What the application's own copy contributes this instant, and what the frames were
            // rendered at — measured, because the two are not the same number while a write is
            // still walking through the mixer.
            float appScale = Math.Clamp(track.SessionVolume, SessionCeiling, 1f);
            float frameScale = HandoffScaleFor(track.HandoffFrom, track.HandoffPeak, track.Envelope)
                ?? appScale;

            // A scale the frames cannot be at. The session only ever walks down through a fade, so
            // the frames are between where the session is now and where it started: below that
            // band the measurement is reading the music rather than the scale (a quiet bar inside
            // the fade), and the gain it would ask for is one the frames do not need — the only
            // direction a measurement can be loud in. Holding it to the band makes a misread a
            // dip, in both directions.
            float bandLow = MathF.Min(appScale, track.HandoffFrom);
            float bandHigh = MathF.Max(appScale, track.HandoffFrom);
            frameScale = Math.Clamp(frameScale, bandLow, bandHigh);

            if (frameScale <= SessionCeiling * 1.05f || Environment.TickCount64 > track.HandoffUntilTicks)
            {
                // The session has reached the pin, or the ramp never will: either way the window
                // is done and the track goes back to being restored normally. At this point the
                // two paths ask for the same gain, so the hand-back is not a step.
                track.HandoffFrom = 0f;
                track.HandoffPeak = 0f;
                track.HandoffEndedTicks = Environment.TickCount64;
            }
            else
            {
                target = HandoffGainFor(track.Volume, track.ExternalLevel, appScale, frameScale);
                handoff = true;
            }
        }


        // The peak cap, on whichever path produced the gain. A handoff's gain is derived from a
        // measurement of the frames, and a measurement that reads low asks for a gain that is
        // larger than the frames need — the one direction a bad envelope can be loud in. The cap
        // is what makes "a bad measurement is a dip, never a burst" true of the whole function
        // rather than of one branch of it.
        if (target > 1f)
        {
            float cap = MaxBlockPeak / MathF.Max(Peak(), 1e-12f);
            if (target > cap)
            {
                target = cap;
            }
        }


        // The asked-for gain arrives as steps — the three numbers behind it change on three
        // different clocks — and a step applied to a non-silent block is a click, which is what a
        // volume slider was turning into. So the applied gain slews: down fast, because a
        // stand-down is only useful if it is nearly immediate; up over a few milliseconds, so a
        // resume fades the track back in behind the application's copy going quiet. When the
        // numbers hold still the slew converges and the loop below degenerates to the constant
        // multiply it replaced.
        //
        // A handoff climbs faster than a resume. Its window is a matter of milliseconds — a
        // cross-fade between two copies of the same audio that any listener hears as an echo if
        // it lasts — so the climb has to be finished inside it. Slow it down to the resume's
        // eight milliseconds and the processed copy arrives long after the fade has closed, heard
        // as the track repeating itself.
        float gain = track.GainNow;
        float coefficient = target < gain
            ? _slewDownCoefficient
            : (handoff ? _handoffSlewCoefficient : _slewUpCoefficient);

        if (Math.Abs(target - gain) < 1e-4f)
        {
            for (int i = 0; i < samples; i++)
            {
                buffer[i] *= target;
            }

            track.GainNow = target;
            return target;
        }

        for (int i = 0; i < samples; i++)
        {
            gain += (target - gain) * coefficient;
            buffer[i] *= gain;
        }

        track.GainNow = gain;
        return gain;
    }

    /// <summary>Precomputed per-sample slew coefficients, refreshed only when sample rate changes.</summary>
    private float _slewDownCoefficient;
    private float _slewUpCoefficient;
    private float _handoffSlewCoefficient;

    private int _sampleRate = 48000;

    private void UpdateSlewCoefficients(int sampleRate)
    {
        float rate = Math.Max(1, sampleRate);
        // ~1.5 ms down (fast stand-down), ~8 ms up (smooth resume), ~1 ms during handoff cross-fade.
        _slewDownCoefficient = 1f - MathF.Exp(-1000f / (1.5f * rate));
        _slewUpCoefficient = 1f - MathF.Exp(-1000f / (8f * rate));
        _handoffSlewCoefficient = 1f - MathF.Exp(-1000f / (1f * rate));
    }

    /// <summary>The loudest a restored block is allowed to leave, so one stale divisor cannot clip.</summary>
    internal const float MaxBlockPeak = 2f;

    /// <summary>How fast the capture's peak follower lets go while the application's copy carries.</summary>
    /// <remarks>
    /// Slow on purpose. What is being measured here is the reference a handoff's ratio is taken
    /// against, so it has to be the level the track was really at, not the level the last note
    /// left it at; a reference that sags makes the ratio read high and the handoff arrive quiet.
    /// Once the fade opens there is no release at all — see <see cref="Makeup"/>.
    /// </remarks>
    private const float EnvelopeReleaseMilliseconds = 200f;

    /// <summary>
    /// The scale the captured frames actually carry, measured rather than assumed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A handoff knows two things about the frames it is about to process: the scale they carried
    /// when the handoff opened (<paramref name="startPeak"/>, the envelope built while the
    /// application's own copy was carrying) and the scale they carry now
    /// (<paramref name="peak"/>). Their ratio is how far the session has been walked down, so the
    /// frames' scale is <c>from × now ÷ start</c>.
    /// </para>
    /// <para>
    /// Returns null when the measurement cannot be trusted — silence on either end, or a value
    /// that is not a number — and the caller falls back to the control plane's own number. That
    /// fallback is right whenever the capture is not behind the write, which is most of the time;
    /// this measurement is what covers the times it is.
    /// </para>
    /// </remarks>
    internal static float? HandoffScaleFor(float fromLevel, float startPeak, float peak)
    {
        if (!(fromLevel > 0f) || !(startPeak > 0f) || !(peak > 0f))
        {
            return null;
        }

        if (!float.IsFinite(fromLevel) || !float.IsFinite(startPeak) || !float.IsFinite(peak))
        {
            return null;
        }

        float scale = fromLevel * (peak / startPeak);
        return float.IsFinite(scale) ? Math.Clamp(scale, 0f, 1f) : null;
    }

    /// <summary>
    /// The processed copy's gain for a handoff, given the two scales the moment actually has.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Two copies, two scales.</b> The application's own copy is in the output right now, at
    /// whatever the session holds <i>this instant</i> (<paramref name="appScale"/>). The processed
    /// copy is the capture, and the capture carries the scale of the frames it was rendered with
    /// (<paramref name="frameScale"/>) — normally the same number, but not while the application's
    /// write is still walking through the mixer. Their sum has to be the ask, so the processed
    /// amplitude is <c>ask − appScale</c> and the gain that produces it from frames scaled at
    /// <c>frameScale</c> is <c>(ask − appScale) ÷ frameScale</c>.
    /// </para>
    /// <para>
    /// <b>Why one scale would not do.</b> The previous shape divided the ask by the frames' scale
    /// alone, which is only right when the two numbers are equal. When the frames lag — the frames
    /// still at 0.5 while the session has already been walked to 0.3 — the app's own copy is
    /// contributing 0.3 and the processed one was asked for <c>0.5 ÷ 0.5 − 1 = 0</c>, so the sum
    /// fell to 0.3: a dip that deepened with every step, heard as the track ducking and then
    /// climbing back at the end of the fade.
    /// </para>
    /// <para>
    /// The result is self-limiting in the direction that matters: the amplitude it produces is
    /// <c>frameScale × gain = ask − appScale</c>, which cannot exceed the ask whatever the
    /// measurement says. A bad envelope can only make the handoff quiet, never loud.
    /// </para>
    /// </remarks>
    /// <param name="fader">WEN's own fader.</param>
    /// <param name="externalLevel">The application's level, adopted when its slider moved.</param>
    /// <param name="appScale">What the application's own copy is at right now — the session's
    /// current volume, which is the number the mixer is applying this very block.</param>
    /// <param name="frameScale">What the captured frames were rendered at, measured rather than
    /// assumed.</param>
    internal static float HandoffGainFor(float fader, float externalLevel, float appScale, float frameScale)
    {
        float ask = fader * externalLevel;

        if (!float.IsFinite(ask))
        {
            return 0f;
        }

        float own = Math.Clamp(float.IsFinite(appScale) ? appScale : 1f, 0f, 1f);
        float frames = Math.Clamp(float.IsFinite(frameScale) ? frameScale : SessionCeiling, SessionCeiling, 1f);

        // A gain cannot subtract: when the application's own copy is already louder than the ask,
        // the processed copy stays out and the walk down carries the difference.
        float gain = (ask - own) / frames;

        if (!float.IsFinite(gain))
        {
            return 0f;
        }

        return Math.Clamp(gain, 0f, MakeupGain);
    }

    /// <summary>
    /// The gain one block gets, from the three numbers that decide it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The level is two wishes multiplied — WEN's fader and the application's own slider, the
    /// latter adopted when the application moved it while carried — and the divisor is the scale
    /// the capture already carries: the pin while the pin holds, the application's number on the
    /// block its write won. Dividing restores the level exactly, which is why the pin can sit at
    /// −80 dB without the application arriving 80 dB down.
    /// </para>
    /// <para>
    /// Internal and static so the verify harness can drive it with synthetic numbers and no
    /// device: every failure this formula can make is a click or a silent block, and none of it
    /// is audible until it is violent.
    /// </para>
    /// </remarks>
    internal static float RestoreGainFor(float fader, float externalLevel, float sessionVolume)
    {
        // Math.Clamp lets NaN through — every comparison with it is false — and a NaN gain
        // reaches the device as samples no listener should meet. The control surfaces sanitize
        // before this point; this is the last line, and it treats a broken number the way the
        // rest of the path treats a zero: as the pin.
        if (float.IsNaN(sessionVolume) || float.IsInfinity(sessionVolume))
        {
            sessionVolume = SessionCeiling;
        }

        float wanted = Math.Clamp(fader, 0f, 1f) * Math.Clamp(externalLevel, 0f, 1f);
        float divisor = Math.Clamp(sessionVolume, SessionCeiling, 1f);
        return Math.Clamp(wanted / divisor, 0f, MakeupGain);
    }

    private static float Peak(float[] buffer, int samples)
    {
        float peak = 0f;
        for (int i = 0; i < samples; i++)
        {
            float value = Math.Abs(buffer[i]);
            if (value > peak)
            {
                peak = value;
            }
        }

        return peak;
    }

    private void Reconcile()
    {
        _appliedRevision = Volatile.Read(ref _revision);
        int deviceGeneration = Volatile.Read(ref _deviceGeneration);
        bool deviceChanged = _appliedDeviceGeneration >= 0 && deviceGeneration != _appliedDeviceGeneration;
        _appliedDeviceGeneration = deviceGeneration;

        // Default output device changed while streaming: close render and active captures so both
        // reopen immediately against the new endpoint and mix format.
        if (deviceChanged && _render is not null)
        {
            lock (_active)
            {
                foreach (var track in _active.Values)
                {
                    track.Capture.Dispose();
                }

                _active.Clear();
            }

            CloseRender();
        }

        // The tap before anything else, so a toggle is applied on this pass rather than waiting for
        // a change to the carried set that may never come.
        int tapWanted = Volatile.Read(ref _tapWanted);
        if (tapWanted != _tapApplied)
        {
            _tapApplied = tapWanted;
            if (_render is not null)
            {
                OpenMasterTap();
            }
            else
            {
                _tapFailure = tapWanted == 0 ? "已关闭" : null;
            }
        }

        var desired = _desired;

        if (_render is null)
        {
            if (desired.Length == 0)
            {
                _status = "音频通路待机（没有需要处理的轨道）";
                return;
            }

            _render = RenderStream.Open(RenderBufferMs, out string? failure);
            if (_render is null)
            {
                _status = "输出设备打不开：" + failure;
                return;
            }

            var format = _render.Format;
            lock (ProcessGate)
            {
                // Capture and render share one format by construction: the device's.
                _mix.SetFormat(DspFormat.Create(format.SampleRate, format.Channels, BlockFrames));
                if (_sampleRate != format.SampleRate)
                {
                    _sampleRate = format.SampleRate;
                    UpdateSlewCoefficients(_sampleRate);
                }
                _mix.SetTrackBuffer(BlockFrames);
                _mix.Replan();
            }

            int samples = BlockFrames * format.Channels;
            if (_scratch.Length < samples)
            {
                _scratch = new float[samples];
                _output = new float[samples];
            }

            _periodMs = _render.BufferFrames * 1000.0 / Math.Max(1, format.SampleRate);
            _lastWriteTicks = 0;

            // The tap is opened with the device because it can only describe a format the device
            // has just given us, and it is closed with the device for the same reason.
            OpenMasterTap();
        }

        // Drop streams for applications that are no longer asked for.
        lock (_active)
        {
            var stale = _active.Keys.Where(key => !desired.Any(d => d.Key == key)).ToList();
            foreach (var key in stale)
            {
                _active[key].Capture.Dispose();
                _active.Remove(key);
            }
        }

        // An open that is no longer wanted will come back and be discarded on arrival; forgetting it
        // here only means the status line stops counting it.
        lock (_opening)
        {
            _opening.RemoveWhere(key => !desired.Any(d => d.Key == key));
        }

        foreach (var request in desired)
        {
            var track = _mix.FindTrack(request.Key);
            if (track is null)
            {
                continue;
            }

            lock (_active)
            {
                if (_active.TryGetValue(request.Key, out var existing))
                {
                    existing.Muted = request.Muted;
                    existing.Volume = request.Volume;
                    existing.SessionVolume = request.SessionVolume;
                    continue;
                }
            }

            if (_refused.TryGetValue(request.Key, out uint refusedPid) && refusedPid == request.ProcessId)
            {
                continue;
            }

            lock (_opening)
            {
                if (!_opening.Add(request.Key))
                {
                    // Already being opened; a second request would open a second stream.
                    continue;
                }
            }

            // A process loopback is opened with a format this host chooses, so it is asked for
            // float whatever container the card consumes. The application's audio is float inside
            // the mixer regardless, and an integer format on a loopback is a request a driver may
            // refuse; the card's own container is honoured once, at the render end.
            WasapiFormat captureFormat = request.DeviceId is null
                ? WasapiFormat.CreateFloat(_render.Format.SampleRate, _render.Format.Channels)
                : _render.Format.Copy();

            _openQueue.Enqueue(new PendingOpen(
                request.Key, request.ProcessId, request.Muted, request.Volume, request.SessionVolume,
                captureFormat, deviceGeneration, request.DeviceId));
            _openSignal.Set();
        }

        NoteStatus();
    }

    /// <summary>
    /// Opens the master tap at the format the device just gave us.
    /// </summary>
    private void OpenMasterTap()
    {
        CloseMasterTap();

        if (Volatile.Read(ref _tapWanted) == 0)
        {
            _tapFailure = "已关闭";
            return;
        }

        var format = _mix.Format;
        var tap = MasterTapWriter.TryOpen(out var reason, format.SampleRate, format.Channels, BlockFrames);
        _tap = tap;
        _tapFailure = tap is null ? reason : null;
    }

    private void CloseMasterTap()
    {
        _tap?.Dispose();
        _tap = null;
    }

    /// <summary>
    /// Rewrites the running status line.
    /// </summary>
    /// <remarks>
    /// Called where the carried set changes, not per block: the line is diagnostic text, and
    /// building a string inside <see cref="RenderBlock"/> would put an allocation on the audio
    /// thread for something nobody reads at that rate. It used to be written only by
    /// <see cref="Reconcile"/>, which meant the count froze at the moment the captures were asked
    /// for — before any of them had arrived — and the line read "承载 0 条轨道" for as long as the
    /// engine ran, while it was in fact carrying one.
    /// </remarks>
    private void NoteStatus()
    {
        if (_render is null)
        {
            return;
        }

        _status = $"音频通路运行中 · {_mix.Format.SampleRate} Hz / {_mix.Format.Channels} ch · "
            + $"承载 {ActiveCount()} 条轨道 · 缓冲 {_render.BufferFrames} 帧"
            + $" · 输出 {DescribeContainer(_render.Format)}"
            + (PendingOpens > 0 ? $" · 打开中 {PendingOpens}" : string.Empty);
    }

    /// <summary>
    /// Names the container the device is being written in.
    /// </summary>
    /// <remarks>
    /// Said out loud because it is the one number a user cannot hear and sometimes needs to see:
    /// a card running 16-bit integer is the difference between "WEN converts" and "WEN refused",
    /// and it is the first thing to check when the output has a noise floor it did not have before.
    /// </remarks>
    private static string DescribeContainer(WasapiFormat format)
    {
        if (format.Encoding == SampleEncoding.Float32)
        {
            return "32 位浮点";
        }

        string text = $"{format.ContainerBits} 位整数（已转换";
        if (SampleCodec.NeedsDither(format.Encoding))
        {
            text += "，已抖动";
        }

        return text + "）";
    }

    // ------------------------------------------------------------------
    // Capture opening, off the audio thread
    // ------------------------------------------------------------------

    private void OpenLoop()
    {
        while (!_stop)
        {
            if (!_openQueue.TryDequeue(out var request))
            {
                _openSignal.WaitOne(100);
                continue;
            }

            CaptureStream? capture = null;
            string? failure = null;

            try
            {
                // The only difference between the two kinds of capture is what is opened: a process
                // loopback watches one application, an endpoint capture takes a device. Everything
                // after this — the ring, the drain, the block — is the same code.
                capture = request.DeviceId is null
                    ? ProcessCaptureStream.Open(request.ProcessId, request.Format, out failure)
                    : EndpointCaptureStream.Open(request.DeviceId, request.Format, out failure);
            }
            catch (Exception ex)
            {
                failure = ex.GetType().Name + ": " + ex.Message;
            }
            finally
            {
                request.Format.Free();
            }

            _opened.Enqueue(new OpenedCapture(
                request.Key, request.ProcessId, request.Muted, request.Volume, request.SessionVolume,
                capture, failure, request.DeviceGeneration, request.DeviceId));
            _wake.Set();
        }

        DrainQueueDiscarding();
    }

    private void DrainOpened()
    {
        while (_opened.TryDequeue(out var result))
        {
            lock (_opening)
            {
                _opening.Remove(result.Key);
            }

            if (result.Capture is null)
            {
                _refused[result.Key] = result.ProcessId;
                _status = $"采集打不开（{result.Key}）：{result.Failure}";

                // The control plane lowered this application's volume before asking; it has to be
                // told, or the application would stay inaudible with nothing carrying it.
                TrackRefused?.Invoke(result.Key, result.Failure ?? "unknown");
                continue;
            }

            if (result.DeviceGeneration != _appliedDeviceGeneration)
            {
                result.Capture.Dispose();
                continue;
            }

            var track = _mix.FindTrack(result.Key);
            if (track is null || !Wanted(result.Key))
            {
                result.Capture.Dispose();
                continue;
            }

            _refused.Remove(result.Key);

            lock (_active)
            {
                if (_active.TryGetValue(result.Key, out var raced))
                {
                    // A stream arrived for a key that is already carried. Keep the one in use and
                    // drop the newcomer: two captures of the same process would double the audio.
                    raced.SessionVolume = result.SessionVolume;
                    result.Capture.Dispose();
                    continue;
                }

                _active[result.Key] = new ActiveTrack(result.Capture, track, result.Muted)
                {
                    Volume = result.Volume,
                    SessionVolume = result.SessionVolume,
                };
            }

            _idle = false;

            // The carried set just grew, so the count the diagnostics line shows has to be
            // rewritten here: the next Reconcile may never come.
            NoteStatus();
        }
    }

    private bool Wanted(string key)
    {
        var desired = _desired;
        for (int i = 0; i < desired.Length; i++)
        {
            if (string.Equals(desired[i].Key, key, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private void DrainQueueDiscarding()
    {
        while (_openQueue.TryDequeue(out var pending))
        {
            pending.Format.Free();
        }

        while (_opened.TryDequeue(out var opened))
        {
            opened.Capture?.Dispose();
        }

        lock (_opening)
        {
            _opening.Clear();
        }
    }

    /// <summary>
    /// Records that one track's own processing threw, and takes that track out of the mix.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the narrow counterpart of <see cref="Fail"/>. An exception raised inside a track's
    /// own capture or summing is evidence about that track, not about the output device, so tearing
    /// the device down for it spends every other application's audio to report a problem the user
    /// can only fix by touching one application.
    /// </para>
    /// <para>
    /// A throwing plugin does not reach here: <see cref="Dsp.DspEngine"/> takes a faulting stage out
    /// of its chain and clears the block, so what is left for this method is the capture read and
    /// the summing that follows it.
    /// </para>
    /// </remarks>
    private void Contain(string key, ActiveTrack track, Exception ex)
    {
        if (track.Fault is not null)
        {
            return;
        }

        track.Fault = ex.GetType().Name + ": " + ex.Message;
        track.FaultRetryAtTicks = Environment.TickCount64 + FaultRetryMilliseconds;
        _status = $"轨道异常（{key}）：{track.Fault}";
        TrackFaulted?.Invoke(key, track.Fault);
    }

    /// <summary>
    /// Gives a faulted track another chance once its cooldown has passed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A cooldown rather than a "the chain changed" trigger, because the faults that reach
    /// <see cref="Contain"/> are the ones a chain edit cannot fix — a capture that failed to read
    /// and a sum that overran. Waiting for the user to swap a plugin would leave that track silent
    /// for the rest of the session with no way back.
    /// </para>
    /// <para>
    /// A retry costs one block of one track and nothing else: if the cause is still there the
    /// track faults again and waits again, so a permanent fault settles into one attempt per
    /// second rather than a throw per block.
    /// </para>
    /// </remarks>
    private void TryRevive(string key, ActiveTrack track)
    {
        if (track.Fault is null || Environment.TickCount64 < track.FaultRetryAtTicks)
        {
            return;
        }

        track.Fault = null;
        track.FaultRetryAtTicks = 0;
        TrackFaulted?.Invoke(key, null);
    }

    private void Fail(Exception ex)
    {
        _status = "音频通路异常：" + ex.GetType().Name + ": " + ex.Message;

        // A failed block must not leave the engine idle for the rest of the session: the next pass
        // rebuilds the streams from the same desired set, so one bad block costs a short silence
        // and not the audio path.
        CloseStreams();
        _appliedRevision = -1;

        // A wait rather than a sleep: half a second of a frozen render thread also freezes every
        // application this engine carries, and a configure arriving during it may be the very thing
        // that fixes the problem. Waking on the signal means the pause ends when it is told to.
        _wake.Wait(500);
    }

    private void CloseRender()
    {
        _render?.Dispose();
        _render = null;

        // A tap whose device has gone away must say so, not hold the last block and call it live.
        CloseMasterTap();
        if (Volatile.Read(ref _tapWanted) != 0)
        {
            _tapFailure = "输出设备没有打开";
        }

        _idle = false;
        _lastWriteTicks = 0;
    }

    private void CloseStreams()
    {
        lock (_active)
        {
            foreach (var track in _active.Values)
            {
                track.Capture.Dispose();
            }

            _active.Clear();
        }

        DrainQueueDiscarding();
        CloseRender();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stop = true;
        _wake.Set();
        _openSignal.Set();

        bool threadJoined = !_thread.IsAlive || _thread.Join(2000);
        bool openerJoined = !_opener.IsAlive || _opener.Join(2000);

        if (threadJoined && openerJoined)
        {
            CloseStreams();
            _wake.Dispose();
            _openSignal.Dispose();
        }
    }

    private readonly record struct PendingOpen(
        string Key,
        uint ProcessId,
        bool Muted,
        float Volume,
        float SessionVolume,
        WasapiFormat Format,
        int DeviceGeneration,
        string? DeviceId = null);

    private readonly record struct OpenedCapture(
        string Key,
        uint ProcessId,
        bool Muted,
        float Volume,
        float SessionVolume,
        CaptureStream? Capture,
        string? Failure,
        int DeviceGeneration,
        string? DeviceId = null);

    private sealed class ActiveTrack(CaptureStream capture, DspTrack track, bool muted)
    {
        public CaptureStream Capture { get; } = capture;

        public DspTrack Track { get; } = track;

        public bool Muted { get; set; } = muted;

        /// <summary>The level the user asked for this application, 0..1.</summary>
        public float Volume { get; set; } = 1f;

        /// <summary>
        /// The volume the application's own session held when the control plane last looked, 0..1.
        /// </summary>
        /// <remarks>
        /// This is the divisor that makes the restore exact. It is normally WEN's own pin
        /// (1e-4); it differs only when the application wrote its own level, which is exactly the
        /// case a constant multiplier got wrong.
        /// </remarks>
        public float SessionVolume { get; set; } = SessionCeiling;

        /// <summary>
        /// The level the application asked for with its own volume control, 0..1.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A carried application's session is pinned, so its own slider would otherwise be a
        /// number the graph cancels: the gesture would change nothing and, worse, the block the
        /// write lands in would be divided by a divisor that does not match the scale the capture
        /// already carries. Adopting the level instead makes the slider mean what it says — the
        /// application reaches the output at this level times WEN's fader — and the pin is put
        /// back underneath it, so nothing double plays.
        /// </para>
        /// </remarks>
        public float ExternalLevel { get; set; } = 1f;

        /// <summary>
        /// Until when this track stands down while a pin write is in flight, on
        /// <see cref="Environment.TickCount64"/>'s clock; 0 when it does not.
        /// </summary>
        /// <remarks>
        /// The frames between an application taking its level back and the pin write landing carry
        /// a scale the divisor cannot name yet — no one gain undoes them. Rather than emit a block
        /// that is a hole or a capped burst, the track is silent for that instant, and the
        /// application's own untouched copy — at the level just adopted — carries the moment. The
        /// expiry is the safety net for a pin write that never lands: the track comes back on its
        /// own instead of staying silent behind a failed write.
        /// </remarks>
        public long SuppressUntilTicks { get; set; }

        /// <summary>
        /// The gain this track's last sample left at, so the next block's gain can arrive there
        /// rather than step there.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The restore gain is decided by three numbers that change on three different clocks —
        /// the fader on the UI thread, the adopted level and the divisor on the session callback
        /// thread, the capture's own scale on the device's. No two of them move together, so the
        /// gain this path asks for can step between blocks, and a step applied to a non-silent
        /// block is a click. This field is where the path slews instead: each sample moves the
        /// applied gain toward the asked-for one, so any step becomes a short ramp.
        /// </para>
        /// <para>
        /// It starts at zero, so a track that has just begun carrying fades its first block in
        /// rather than arriving at full gain mid-stream.
        /// </para>
        /// </remarks>
        public float GainNow { get; set; }

        /// <summary>
        /// The session level this track's handoff started from, or 0 when no handoff window is open.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A handoff is a cross-fade between two copies of the same audio: the application's own
        /// copy, which is the session volume, and the processed copy. Keeping their sum constant
        /// needs one thing — the processed copy must be scaled by exactly <c>1 − level ÷ this</c>,
        /// because that is the complement of the application's copy. Doing it this way also means
        /// the window is computed from the same divisor the restore is, so a stale divisor moves
        /// both together and cancels instead of showing up as a dip.
        /// </para>
        /// <para>
        /// Written by the thread arming the handoff, read on the audio thread, cleared by the
        /// audio thread once the window has closed.
        /// </para>
        /// </remarks>
        public float HandoffFrom { get; set; }

        /// <summary>
        /// When an open handoff window gives up and goes to unity, on
        /// <see cref="Environment.TickCount64"/>'s clock.
        /// </summary>
        /// <remarks>
        /// The backstop for a ramp that never reaches the pin — a session that closed, a write
        /// that failed. Without it the window would sit part-open and leave the track quietly
        /// attenuated for as long as it carried.
        /// </remarks>
        public long HandoffUntilTicks { get; set; }

        /// <summary>
        /// When the last fade closed of its own accord, on <see cref="Environment.TickCount64"/>'s
        /// clock — zero if none has.
        /// </summary>
        /// <remarks>
        /// A fade closes on the frames reaching the pin, so a track that has just closed one is a
        /// track whose capture is already up to date. The resume that arrives with the pin's echo
        /// has to know that, or it will drain frames that are not there and leave twenty
        /// milliseconds of silence where the fade had just finished cleanly.
        /// </remarks>
        public long HandoffEndedTicks { get; set; }

        /// <summary>
        /// The capture's own level, smoothed: a peak follower with an instant attack and a slow
        /// release, in the units the samples carry.
        /// </summary>
        /// <remarks>
        /// <para>
        /// This is the only measurement in the path that comes from the audio itself rather than
        /// from the control plane, and it is what makes a handoff independent of how far behind
        /// the capture is. The session volume reaches this process in milliseconds; the frames
        /// carrying it can arrive tens or hundreds of milliseconds later, depending on what the
        /// application buffers. Any gain computed from the control-plane number during that gap is
        /// wrong by exactly the gap — which is a burst when the number leads the frames.
        /// </para>
        /// <para>
        /// The envelope does not have that problem: it is measured on the frames being processed,
        /// so it is always the truth about them, late or not. See <see cref="HandoffPeak"/>.
        /// </para>
        /// </remarks>
        public float Envelope { get; set; }

        /// <summary>
        /// <see cref="Envelope"/> at the moment the open handoff started — the scale the frames
        /// still carried when the application stopped supplying the level.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A ratio against this is the session scale the frames actually carry:
        /// <c>from × envelope ÷ peak</c>. That is what the processed copy divides by during the
        /// handoff, instead of the control-plane session volume.
        /// </para>
        /// <para>
        /// It is taken from the envelope and not from one block's peak because the stand-down that
        /// precedes a handoff lasts a quarter of a second: the envelope has been watching the
        /// application's own copy at this scale for that whole time, so it is already an average
        /// of the music rather than one instant of it.
        /// </para>
        /// </remarks>
        public float HandoffPeak { get; set; }

        /// <summary>
        /// Why this track is being skipped, or null when it is taking part.
        /// </summary>
        /// <remarks>
        /// Written and read only on the audio thread; the UI learns about it through
        /// <see cref="TrackFaulted"/> rather than by reading this.
        /// </remarks>
        public string? Fault { get; set; }

        /// <summary>
        /// When this track may be tried again, on <see cref="Environment.TickCount64"/>'s clock.
        /// </summary>
        /// <remarks>
        /// A tick rather than a timestamp so the comparison needs no clock and cannot be moved by
        /// the wall clock being adjusted under it.
        /// </remarks>
        public long FaultRetryAtTicks { get; set; }
    }
}
