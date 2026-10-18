using WenAudioBus.Core.Dsp.Stages;

namespace WenAudioBus.Core.Dsp;

/// <summary>
/// The whole processing topology: a set of tracks, their sum, and the master bus chain applied to
/// that sum.
/// </summary>
/// <remarks>
/// <para>
/// <b>The order is the design.</b> §F-D-03 and §13.1.4 both turn on one thing: the master chain is
/// applied <i>after</i> the tracks are summed, not to each track before summing. The two are only
/// distinguishable with a non-linear master stage — for a linear one, <c>Σ f(xᵢ) = f(Σ xᵢ)</c> and
/// the order is invisible — which is why the acceptance test for it uses a squaring stage and
/// checks the result against the sum-then-master figure rather than merely checking that something
/// came out. The ordering here is not a convention the code follows; it is the shape of
/// <see cref="BeginBlock"/>, <see cref="ProcessTrack"/> and <see cref="EndBlock"/>, which cannot be
/// called in any other order that would still compile.
/// </para>
/// <para>
/// <b>One scratch buffer, not one per track.</b> Each track is processed into the same scratch and
/// added to the bus, so the mix's own working memory is two buffers regardless of how many tracks
/// there are. A mixer that allocated per track would grow its footprint linearly with the track
/// count for no reason — §13.1.10's prohibition on growing buffers without cause applies to the
/// summing stage just as much as to the compensation.
/// </para>
/// <para>
/// <b>Alignment is planned over every track, not just the audible ones.</b> Muting a track must not
/// retime the others, so the target is the slowest track in the mix whether or not it is currently
/// heard. Otherwise reaching for the mute button would shift the whole mix by the muted track's
/// latency, which is a change nobody asked for and nobody would connect to the button they pressed.
/// </para>
/// <para>
/// <b>Threading.</b> The three per-block calls — <see cref="BeginBlock"/>,
/// <see cref="ProcessTrack"/> and <see cref="EndBlock"/> — are the audio path: they allocate
/// nothing, take no lock and do no I/O. Everything else is control plane and must be applied at a
/// block boundary by the host, not concurrently with the audio path. There is deliberately no lock
/// shared between the two: a lock on the audio path is what §14.1 forbids, and a lock only on the
/// control path would suggest a safety that is not there.
/// </para>
/// </remarks>
internal sealed class MixGraph : IDisposable
{
    /// <summary>
    /// The track ceiling. Chosen to match the acceptance figure the product is measured against,
    /// and to be a number the host can state in a message rather than discover by failing.
    /// </summary>
    public const int DefaultMaxTracks = 64;

    /// <summary>
    /// The point at which the host starts warning. Below the ceiling on purpose: a warning that
    /// only appears once the limit has already been hit is not a warning.
    /// </summary>
    public const int DefaultWarningTracks = 48;

    private readonly List<DspTrack> _tracks = new();
    private readonly PluginChain _masterChain = new();
    private readonly DspEngine _masterEngine = new();

    /// <summary>
    /// The built-in output compressor. It is not part of <see cref="_masterChain"/>: it belongs to
    /// the product, not to the user's plugin rack, and it must survive the rack being bypassed or
    /// emptied. See <see cref="OutputCompressorEnabled"/>.
    /// </summary>
    private readonly CompressorStage _outputCompressor = new();

    private OutputCompressorMode _outputMode = OutputCompressorMode.Off;

    private DspFormat _format;
    private float[] _bus;
    private float[] _scratch;
    private int _maxFrames;
    private int _blockFrames;
    private bool _blockOpen;
    private bool _masterBypassed;

    /// <summary>The master fader position, 1 = 100%. Applied after the master chain.</summary>
    private float _masterGain = 1f;
    private int _trackBufferFrames;
    private bool _trackBufferKnown;
    private bool _disposed;

    public MixGraph(
        DspFormat format,
        int maxTracks = DefaultMaxTracks,
        int warningTracks = DefaultWarningTracks)
    {
        _format = format;
        MaxTracks = maxTracks > 0 ? maxTracks : DefaultMaxTracks;
        WarningTracks = warningTracks > 0 ? Math.Min(warningTracks, MaxTracks) : DefaultWarningTracks;

        _maxFrames = format.MaxBlockFrames;
        _bus = new float[_maxFrames * format.Channels];
        _scratch = new float[_maxFrames * format.Channels];

        _masterChain.SetFormat(format);
        _masterChain.ApplyTo(_masterEngine);

        // The output compressor is driven directly by EndBlock rather than through an engine, so it
        // is prepared here and at every format change instead of by a chain.
        _outputCompressor.Prepare(format);
    }

    /// <summary>The format every track and the master bus are configured for.</summary>
    public DspFormat Format => _format;

    /// <summary>The most tracks the mix will hold.</summary>
    public int MaxTracks { get; }

    /// <summary>The track count at which the host starts warning.</summary>
    public int WarningTracks { get; }

    /// <summary>The tracks, in the order they were added.</summary>
    public IReadOnlyList<DspTrack> Tracks => _tracks;

    /// <summary>How many tracks there are.</summary>
    public int TrackCount => _tracks.Count;

    /// <summary>Whether the mix is large enough that the host should warn the user.</summary>
    public bool ResourceWarning => _tracks.Count >= WarningTracks;

    /// <summary>Why the warning is showing, or null when it is not.</summary>
    public string? ResourceWarningReason => ResourceWarning
        ? $"{_tracks.Count} of at most {MaxTracks} tracks are in use"
        : null;

    /// <summary>The master bus chain. It runs after the sum, never per track.</summary>
    public PluginChain MasterChain => _masterChain;

    /// <summary>The master bus engine.</summary>
    public DspEngine MasterEngine => _masterEngine;

    /// <summary>Whether the master chain is bypassed. Bypass keeps the chain built (§10.3).</summary>
    public bool MasterBypassed
    {
        get => _masterBypassed;
        set
        {
            _masterBypassed = value;
            _masterEngine.SetBypass(value);
        }
    }

    /// <summary>
    /// The master fader, 0–200% (0..<see cref="GainStage.MaxGain"/>), default 100%.
    /// </summary>
    /// <remarks>
    /// Applied to the summed bus <b>after</b> the master chain, so it is a final output trim rather
    /// than a drive into the plugins. It is independent of <see cref="MasterBypassed"/>: switching
    /// the master's plugins off must not move the machine's output level. No latency, so it never
    /// affects <see cref="AlignmentTargetFrames"/>. Sanitised like every other gain in the product:
    /// non-finite or negative collapse to silence, above 200% clamps to 200%.
    /// </remarks>
    public float MasterGain
    {
        get => _masterGain;
        set => _masterGain = GainStage.Sanitize(value);
    }

    /// <summary>The built-in output compressor, whether or not it is currently engaged.</summary>
    public CompressorStage OutputCompressor => _outputCompressor;

    /// <summary>
    /// Which compressor is looking after the output: none, WEN's built-in one, or a plugin the user
    /// placed on the master chain.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The built-in compressor is kept apart from <see cref="MasterChain"/> on purpose: it belongs to
    /// the product, not to the user's rack, so it must survive the rack being bypassed or emptied.
    /// The mode is what makes the two mutually exclusive — see <see cref="Dsp.OutputCompressorMode"/>
    /// for why that is one value rather than two switches.
    /// </para>
    /// <para>
    /// Like <see cref="MasterGain"/>, the built-in compressor is independent of
    /// <see cref="MasterBypassed"/>: reaching for the rack's bypass must not silently disarm the
    /// product's own safety net.
    /// </para>
    /// </remarks>
    public OutputCompressorMode OutputMode
    {
        get => _outputMode;
        set => _outputMode = Enum.IsDefined(value) ? value : OutputCompressorMode.Off;
    }

    /// <summary>True when the built-in compressor is the one processing the output.</summary>
    public bool OutputCompressorEnabled => _outputMode == OutputCompressorMode.Native;

    /// <summary>The summed bus. Valid once <see cref="EndBlock"/> has run for the current block.</summary>
    public float[] Bus => _bus;

    /// <summary>Frames the last block honoured, after clamping to the format's maximum.</summary>
    public int LastOutputFrames { get; private set; }

    /// <summary>Whether any track is soloed. Solo is a property of the mix, not of a track.</summary>
    public bool AnySoloed
    {
        get
        {
            foreach (var track in _tracks)
            {
                if (track.IsSoloed)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// The slowest track's own latency: the time every track is aligned to.
    /// </summary>
    /// <remarks>
    /// Computed over every track, muted or not. See the class remarks for why.
    /// </remarks>
    public int AlignmentTargetFrames
    {
        get
        {
            int target = 0;
            foreach (var track in _tracks)
            {
                int own = track.ChainLatencyFrames;
                if (own > target)
                {
                    target = own;
                }
            }

            return target;
        }
    }

    /// <summary>The master chain's own latency, which comes after the alignment.</summary>
    public int MasterLatencyFrames => _masterChain.PluginLatencyFrames;

    /// <summary>
    /// The system's plugin-path latency: the aligned tracks plus the master chain.
    /// </summary>
    /// <remarks>
    /// A sum, not a maximum, and that is the point: the master bus is downstream of the alignment,
    /// so its latency adds to every track's rather than competing with them.
    /// </remarks>
    public int TotalLatencyFrames => AlignmentTargetFrames + MasterLatencyFrames;

    /// <summary>Whether every latency the mix depends on is a real figure (§13.2).</summary>
    public bool AllLatencyKnown
    {
        get
        {
            foreach (var track in _tracks)
            {
                if (!track.LatencyIsKnown)
                {
                    return false;
                }
            }

            return _masterChain.AllPluginLatencyKnown;
        }
    }

    /// <summary>
    /// The largest compensation the engine can apply without the delay line being able to replay
    /// pre-silence audio after a long gap.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A delay line only advances while its engine is processing, and the engine stops once the
    /// input has been quiet for its confirmation window. The window is what flushes the line: by the
    /// time the engine sleeps, everything the line held has been rotated through. A compensation
    /// longer than the window is therefore still holding pre-silence audio when the engine sleeps,
    /// and that audio is what comes out when the track starts again.
    /// </para>
    /// <para>
    /// The bound is reported rather than silently enforced. Clamping would misalign the track, which
    /// is worse than a limitation the host can state: an alignment that is wrong in a way the
    /// product claims is right is exactly what §13.1.9 forbids.
    /// </para>
    /// </remarks>
    public int CompensationCeilingFrames =>
        (int)Math.Round(DspEngine.DefaultQuietConfirmMs * _format.SampleRate / 1000.0);

    /// <summary>Whether every track's compensation is within <see cref="CompensationCeilingFrames"/>.</summary>
    public bool AlignmentIsExact
    {
        get
        {
            int ceiling = CompensationCeilingFrames;
            foreach (var track in _tracks)
            {
                if (track.CompensationFrames > ceiling)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>Why the alignment is not exact, or null when it is.</summary>
    public string? AlignmentLimitationReason
    {
        get
        {
            int ceiling = CompensationCeilingFrames;
            foreach (var track in _tracks)
            {
                if (track.CompensationFrames > ceiling)
                {
                    return $"'{track.Name}' needs {track.CompensationFrames} frames of compensation, "
                        + $"beyond the {ceiling}-frame confirmation window";
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Buffers the mix holds: the bus, the one per-block scratch, and whatever the tracks' and the
    /// master's engines hold.
    /// </summary>
    /// <remarks>
    /// Independent of the block size and linear only in the plugins, never in the block. This is the
    /// figure that answers "is the memory bounded?" without running for an hour to find out.
    /// </remarks>
    public int LiveBufferCount
    {
        get
        {
            int count = 2;
            foreach (var track in _tracks)
            {
                count += track.Engine.LiveBufferCount;
            }

            return count + _masterEngine.LiveBufferCount;
        }
    }

    // ------------------------------------------------------------------
    // Track management
    // ------------------------------------------------------------------

    /// <summary>Adds a track, or throws when the mix is full.</summary>
    /// <remarks>
    /// Throwing is right here: a caller that adds a track and does not check is asking for a track,
    /// and silently returning without one would leave the mix one track short of what the host
    /// believes it has.
    /// </remarks>
    public DspTrack AddTrack(string name) =>
        TryAddTrack(name, out var track, out var reason)
            ? track!
            : throw new InvalidOperationException(reason ?? "the mix is full");

    /// <summary>Adds a track, reporting why not rather than throwing.</summary>
    public bool TryAddTrack(string name, out DspTrack? track, out string? reason)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        track = null;
        reason = null;

        if (_tracks.Count >= MaxTracks)
        {
            reason = $"the mix already holds its maximum of {MaxTracks} tracks";
            return false;
        }

        var added = new DspTrack(_tracks.Count, name);
        added.SetFormat(_format);
        _tracks.Add(added);
        track = added;

        // A new track is early until it is told to wait, and the tracks already in the mix may now
        // be early relative to it. Re-planning here is what keeps "add a track" from retiming the
        // mix; the call is a no-op for every track whose figure did not move.
        Replan();
        return true;
    }

    /// <summary>Removes a track by name, disposing it.</summary>
    public bool RemoveTrack(string name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        for (int i = 0; i < _tracks.Count; i++)
        {
            if (!string.Equals(_tracks[i].Name, name, StringComparison.Ordinal))
            {
                continue;
            }

            var removed = _tracks[i];
            _tracks.RemoveAt(i);
            for (int j = i; j < _tracks.Count; j++)
            {
                _tracks[j].Index = j;
            }

            removed.Dispose();
            Replan();
            return true;
        }

        return false;
    }

    /// <summary>The track with the given name, or null.</summary>
    public DspTrack? FindTrack(string name)
    {
        foreach (var track in _tracks)
        {
            if (string.Equals(track.Name, name, StringComparison.Ordinal))
            {
                return track;
            }
        }

        return null;
    }

    /// <summary>Records the track buffer's contribution, which is latency class 2.</summary>
    public void SetTrackBuffer(int frames, bool known = true)
    {
        _trackBufferFrames = Math.Max(0, frames);
        _trackBufferKnown = known;
    }

    /// <summary>
    /// Recomputes every track's compensation from the slowest track, and re-attaches the master.
    /// </summary>
    /// <remarks>
    /// Call this after anything that could have changed a latency: a plugin added to a track, a
    /// plugin added to the master, a rate change, a plugin that reported a different figure. It is
    /// the mix-level half of §13.1.5's "re-evaluate latency"; the chain-level half lives in
    /// <see cref="PluginChain"/>.
    /// </remarks>
    public void Replan()
    {
        int target = AlignmentTargetFrames;
        foreach (var track in _tracks)
        {
            track.SetCompensation(target - track.ChainLatencyFrames);
        }

        _masterChain.RefreshEngine(_masterEngine);
    }

    /// <summary>Changes the format, rebuilding the mix's own buffers and every track's configuration.</summary>
    public void SetFormat(DspFormat format)
    {
        _format = format;
        _maxFrames = format.MaxBlockFrames;
        _bus = new float[_maxFrames * format.Channels];
        _scratch = new float[_maxFrames * format.Channels];

        foreach (var track in _tracks)
        {
            track.SetFormat(format);
        }

        _masterChain.SetFormat(format);
        _outputCompressor.Prepare(format);

        // The target may have moved with the rate, so the plan is recomputed and the master
        // re-attached as part of the same edit.
        Replan();
    }

    // ------------------------------------------------------------------
    // The per-block path
    // ------------------------------------------------------------------

    /// <summary>
    /// Opens a block: the bus is cleared and the frame count is fixed for the block.
    /// </summary>
    /// <remarks>
    /// The three per-block calls are separate rather than one method taking a list of inputs,
    /// because the tracks' inputs do not all arrive at the same moment in the real product: each is
    /// a different application's capture. Splitting them is what lets a track that has nothing to
    /// contribute simply not be handed a block.
    /// </remarks>
    public void BeginBlock(int frames)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (frames > _maxFrames)
        {
            frames = _maxFrames;
        }

        if (frames < 0)
        {
            frames = 0;
        }

        _blockFrames = frames;
        LastOutputFrames = frames;
        _blockOpen = true;

        if (frames > 0)
        {
            Array.Clear(_bus, 0, frames * _format.Channels);
        }
    }

    /// <summary>
    /// Processes one track's block and adds it to the bus.
    /// </summary>
    /// <returns>
    /// True when the track took part, false when mute or solo kept it out of the sum. The caller
    /// gets the answer rather than having to re-derive it, because a track that was expected to be
    /// heard and was not is a difference worth being able to assert.
    /// </returns>
    public bool ProcessTrack(int index, float[] input, int frames)
    {
        ArgumentNullException.ThrowIfNull(input);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (index < 0 || index >= _tracks.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, "no such track");
        }

        var track = _tracks[index];
        if (!track.Participates(AnySoloed))
        {
            return false;
        }

        if (!_blockOpen)
        {
            throw new InvalidOperationException("a block has to be opened before a track is processed");
        }

        if (frames > _maxFrames)
        {
            frames = _maxFrames;
        }

        if (frames <= 0)
        {
            return true;
        }

        int samples = frames * _format.Channels;
        if (input.Length < samples)
        {
            throw new ArgumentException(
                $"the track input holds {input.Length} sample(s), {samples} needed", nameof(input));
        }

        // One scratch for every track: the mix's own memory does not grow with the track count.
        Array.Copy(input, 0, _scratch, 0, samples);
        track.ProcessInto(_scratch, frames);

        var bus = _bus;
        for (int i = 0; i < samples; i++)
        {
            bus[i] += _scratch[i];
        }

        return true;
    }

    /// <summary>Applies the master chain, the fader and the output compressor to the summed bus.</summary>
    public void EndBlock(int frames)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (frames > _maxFrames)
        {
            frames = _maxFrames;
        }

        if (frames > 0)
        {
            if (!_masterBypassed)
            {
                // After the sum, never before it. This one line is the ordering §F-D-03 requires.
                _masterEngine.ProcessInto(_bus, frames);
            }

            // The master fader trims the finished bus, whether or not the master chain is bypassed.
            float gain = _masterGain;
            if (gain != 1f)
            {
                int samples = frames * _format.Channels;
                var bus = _bus;
                for (int i = 0; i < samples; i++)
                {
                    bus[i] *= gain;
                }
            }

            // The output compressor is the last thing before the device, so nothing after it can
            // clip. It runs after the fader on purpose: a boost dialled in on the fader is then
            // caught here rather than reaching the device unmanaged.
            if (OutputCompressorEnabled)
            {
                _outputCompressor.Process(_bus, 0, frames);
            }
        }

        _blockOpen = false;
    }

    /// <summary>Clears every track's and the master's internal state, keeping the configuration.</summary>
    public void Reset()
    {
        foreach (var track in _tracks)
        {
            track.Reset();
        }

        _masterEngine.ResetChain();
        _outputCompressor.Reset();
    }

    /// <summary>
    /// Fills in the six latency classes for the whole mix.
    /// </summary>
    /// <remarks>
    /// Class 1 is the aligned tracks plus the master chain, class 2 is the track buffer the host
    /// declared, and the rest are the caller's. The mix is the only object that can state class 1:
    /// it is a property of the alignment, which is a property of the whole set of tracks.
    /// </remarks>
    public LatencyBudget BuildBudget(
        int sampleRateConversionFrames = 0,
        int appCaptureFrames = 0,
        int masterBufferFrames = 0,
        int outputDeviceFrames = 0,
        bool systemClassesKnown = true,
        LatencyBudget? into = null)
    {
        var budget = into ?? new LatencyBudget();

        var pluginSource = !AllLatencyKnown
            ? LatencySource.Unknown
            : _masterChain.PluginLatencySource == LatencySource.ManualOverride
                ? LatencySource.ManualOverride
                : LatencySource.Reported;

        budget.Set(LatencyClass.PluginProcessing, TotalLatencyFrames, pluginSource);
        budget.Set(
            LatencyClass.TrackBuffer,
            _trackBufferFrames,
            _trackBufferKnown ? LatencySource.Reported : LatencySource.Unknown);

        var systemSource = systemClassesKnown ? LatencySource.Reported : LatencySource.Unknown;
        budget.Set(LatencyClass.SampleRateConversion, sampleRateConversionFrames, systemSource);
        budget.Set(LatencyClass.AppCapture, appCaptureFrames, systemSource);
        budget.Set(LatencyClass.MasterBusBuffer, masterBufferFrames, systemSource);
        budget.Set(LatencyClass.OutputDevice, outputDeviceFrames, systemSource);

        return budget;
    }

    /// <summary>A compact rendering of the topology for the log and the UI.</summary>
    public string Describe()
    {
        var parts = new List<string>(_tracks.Count + 1);
        foreach (var track in _tracks)
        {
            parts.Add(track.Describe());
        }

        parts.Add($"master: {MasterLatencyFrames} frame(s), "
            + (_masterBypassed ? "bypassed" : "active"));

        return string.Join(" | ", parts)
            + $" || target={AlignmentTargetFrames}, total={TotalLatencyFrames}";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        foreach (var track in _tracks)
        {
            track.Dispose();
        }

        _tracks.Clear();
        _masterEngine.Dispose();
        _masterChain.Dispose();
        _disposed = true;
    }
}
