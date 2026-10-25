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
    float Volume);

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
/// <b>Why the applications' own volume is pushed to almost zero.</b> Capture is taken after the
/// session's volume, mute and per-channel volume — measured on this machine — so the only way to
/// stop the untouched original from arriving twice is to leave the session at a level no one can
/// hear (1e-4, -80 dB) and restore the level exactly inside the graph
/// (<see cref="MakeupGain"/>). The control plane does that write; this class only relies on it.
/// </para>
/// <para>
/// <b>What it deliberately does not do.</b> It does not choose a device, does not change the
/// device's format, does not use exclusive mode, and does not resample: capture and render both
/// use the device's own mix format, so a mismatch cannot arise silently. If the device's format
/// is not 32-bit float, the engine refuses to start and the product stays a control surface.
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
    /// makes <see cref="MakeupGain"/> a clean inverse.
    /// </remarks>
    public const float SessionCeiling = 0.0001f;

    /// <summary>The gain that restores the captured signal to its original level: 1 / 1e-4.</summary>
    public const float MakeupGain = 1f / SessionCeiling;

    /// <summary>Frames per graph block. The graph's own ceiling is 1024.</summary>
    public const int BlockFrames = 1024;

    /// <summary>How much room the output stream asks the device for.</summary>
    public const int RenderBufferMs = 40;

    private readonly MixGraph _mix;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _wake = new(false);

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
    private long _blocks;
    private long _capturedFrames;
    private int _tracksWithSignal;
    private volatile float _busPeak;
    private int _writeFailures;
    private volatile bool _stop;
    private bool _disposed;

    private string _status = "音频通路未启动";

    public AudioEngine(MixGraph mix)
    {
        _mix = mix ?? throw new ArgumentNullException(nameof(mix));

        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "WEN audio",
        };
    }

    /// <summary>Raised on the audio thread when one application's capture could not be opened.</summary>
    /// <remarks>
    /// The control plane has already lowered that application's session volume by the time this
    /// fires, so the handler must put it back — leaving it there would silence an application for
    /// no reason. The handler marshals to the UI thread itself.
    /// </remarks>
    public event Action<string, string>? TrackRefused;

    /// <summary>True while the audio thread is alive.</summary>
    public bool IsRunning => _thread.IsAlive;

    /// <summary>Frames the device's buffer holds, or zero when no stream is open.</summary>
    public uint BufferFrames => _render?.BufferFrames ?? 0;

    /// <summary>A one-line description for diagnostics.</summary>
    public string Status => _status;

    /// <summary>Blocks written to the device since the process started.</summary>
    public long Blocks => Interlocked.Read(ref _blocks);

    /// <summary>Frames the captures have delivered since the path opened.</summary>
    public long CapturedFrames => Interlocked.Read(ref _capturedFrames);

    /// <summary>Carried tracks whose capture has carried a non-zero sample.</summary>
    public int TracksWithSignal => Volatile.Read(ref _tracksWithSignal);

    /// <summary>Peak of the most recent block on the mix bus, in linear amplitude.</summary>
    public float BusPeak => _busPeak;

    /// <summary>Applications currently captured, for the UI to mark a strip as carried.</summary>
    public bool IsCarrying(string key)
    {
        lock (_active)
        {
            return _active.ContainsKey(key);
        }
    }

    /// <summary>Starts the thread. Idempotent.</summary>
    public void Start()
    {
        if (_thread.IsAlive || _disposed)
        {
            return;
        }

        _thread.Start();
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

    private void Run()
    {
        while (!_stop)
        {
            try
            {
                if (Volatile.Read(ref _revision) != _appliedRevision
                    || Volatile.Read(ref _deviceGeneration) != _appliedDeviceGeneration)
                {
                    Reconcile();
                }

                if (_render is null || _active.Count == 0)
                {
                    _wake.Wait(200);
                    _wake.Reset();
                    continue;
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

        CloseStreams();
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

            lock (_active)
            {
                foreach (var track in _active.Values)
                {
                    // Always read: a muted track's capture has to be drained, or the audio it holds
                    // now would be heard when it is unmuted.
                    track.Capture.Read(_scratch, frames);

                    if (track.Muted)
                    {
                        continue;
                    }

                    Makeup(_scratch, samples, track);

                    int index = track.Track.Index;
                    if (index >= 0 && index < _mix.TrackCount
                        && ReferenceEquals(_mix.Tracks[index], track.Track))
                    {
                        _mix.ProcessTrack(index, _scratch, frames);
                    }
                }
            }

            _mix.EndBlock(frames);
            Array.Copy(_mix.Bus, _output, samples);

            // Live evidence for the diagnostics line: how much the captures have delivered, how
            // many of them ever carried a non-zero sample, and what left the master bus. A silent
            // output with captured frames growing means the chain is what is silent, and the three
            // numbers say that without guessing.
            long captured = 0;
            int heard = 0;
            foreach (var track in _active.Values)
            {
                captured += track.Capture.FramesCaptured;
                if (track.Capture.HeardAudio)
                {
                    heard++;
                }
            }

            Interlocked.Exchange(ref _capturedFrames, captured);
            Volatile.Write(ref _tracksWithSignal, heard);
            _busPeak = Peak(_mix.Bus, samples);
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
        return true;
    }

    /// <summary>
    /// Restores a carried application's level inside the graph.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Capture is taken after the session's own volume, so what arrives is the application's audio
    /// multiplied by whatever the session holds at that instant. The steady state is WEN's pin
    /// (1e-4), which is why the multiplier is about 10000. The pin is not the only value the
    /// session ever holds, though: an application that moves its own volume slider writes its own
    /// number, and for the block that arrives during that moment the capture already carries the
    /// move. The guard below catches exactly that block instead of amplifying it by another 80 dB.
    /// </para>
    /// <para>
    /// The multiplier is smoothed per block, and the first block after a capture starts at its
    /// target, so the level is right immediately rather than fading in.
    /// </para>
    /// </remarks>
    private static void Makeup(float[] buffer, int samples, ActiveTrack track)
    {
        float wanted = Math.Clamp(track.Volume, 0f, 1f);
        float target = wanted * MakeupGain;

        track.Makeup = track.Makeup < 0f
            ? target
            : track.Makeup + (target - track.Makeup) * 0.35f;

        float gain = track.Makeup;

        // The multiplier assumes the application's own session volume is sitting on WEN's pin.
        // When the application moves its own volume slider, the block that arrives during that
        // moment is already at the new level, and multiplying it again would turn a gesture into a
        // clipped burst — the crackle. The block itself carries the evidence: a pinned block peaks
        // around 1e-4, a released one is thousands of times larger. A block that would come out far
        // past full scale is passed through untouched, which is exactly the level the application
        // asked for; the next block is back on the pin and the multiplier applies again. This is a
        // guard on one block, not a limiter on the signal, and it needs no reading from Windows on
        // the audio thread.
        float peak = 0f;
        for (int i = 0; i < samples; i++)
        {
            float value = Math.Abs(buffer[i]);
            if (value > peak)
            {
                peak = value;
            }
        }

        if (peak * gain > 4f)
        {
            return;
        }

        if (Math.Abs(gain - 1f) < 1e-4f)
        {
            return;
        }

        for (int i = 0; i < samples; i++)
        {
            buffer[i] *= gain;
        }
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
        _appliedDeviceGeneration = Volatile.Read(ref _deviceGeneration);

        var desired = _desired;

        if (desired.Length == 0)
        {
            CloseStreams();
            _status = "音频通路待机（没有需要处理的轨道）";
            return;
        }

        if (_render is null)
        {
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
                _mix.SetTrackBuffer(BlockFrames);
                _mix.Replan();
            }

            int samples = BlockFrames * format.Channels;
            if (_scratch.Length < samples)
            {
                _scratch = new float[samples];
                _output = new float[samples];
            }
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

        int opened = 0;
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
                    continue;
                }
            }

            if (_refused.TryGetValue(request.Key, out uint refusedPid) && refusedPid == request.ProcessId)
            {
                continue;
            }

            var capture = ProcessCaptureStream.Open(request.ProcessId, _render.Format, out string? failure);
            if (capture is null)
            {
                _refused[request.Key] = request.ProcessId;
                _status = $"采集打不开（{request.Key}）：{failure}";

                // The control plane lowered this application's volume before asking; it has to be
                // told, or the application would stay inaudible with nothing carrying it.
                TrackRefused?.Invoke(request.Key, failure ?? "unknown");
                continue;
            }

            _refused.Remove(request.Key);

            lock (_active)
            {
                _active[request.Key] = new ActiveTrack(capture, track, request.Muted)
                {
                    Volume = request.Volume,
                };
            }

            opened++;
        }

        _status = $"音频通路运行中 · {_mix.Format.SampleRate} Hz / {_mix.Format.Channels} ch · "
            + $"承载 {_active.Count} 条轨道 · 缓冲 {_render.BufferFrames} 帧"
            + (opened > 0 ? $" · 新开 {opened}" : string.Empty);
    }

    private void Fail(Exception ex)
    {
        _status = "音频通路异常：" + ex.GetType().Name + ": " + ex.Message;

        // A failed block must not leave the engine idle for the rest of the session: the next pass
        // rebuilds the streams from the same desired set, so one bad block costs a short silence
        // and not the audio path.
        CloseStreams();
        _appliedRevision = -1;
        Thread.Sleep(500);
    }

    private void CloseRender()
    {
        _render?.Dispose();
        _render = null;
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

        if (_thread.IsAlive)
        {
            _thread.Join(2000);
        }

        CloseStreams();
        _wake.Dispose();
    }

    private sealed class ActiveTrack(ProcessCaptureStream capture, DspTrack track, bool muted)
    {
        public ProcessCaptureStream Capture { get; } = capture;

        public DspTrack Track { get; } = track;

        public bool Muted { get; set; } = muted;

        /// <summary>The level the user asked for this application, 0..1.</summary>
        public float Volume { get; set; } = 1f;

        /// <summary>The multiplier currently applied; negative until the first block.</summary>
        public float Makeup { get; set; } = -1f;
    }
}
