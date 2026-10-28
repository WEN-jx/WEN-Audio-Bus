namespace WenAudioBus.Core.Dsp.Routing;

/// <summary>
/// The numbered bus space: one buffer per bus, summed into, and every bus other than the master
/// folded into the master at the end of a block.
/// </summary>
/// <remarks>
/// <para>
/// <b>What a bus is.</b> A summing point, not a processor. A bus has no plugin chain, and that is
/// what keeps routing out of the latency plan: a chain on a bus would add its latency to every
/// track that reaches it, which would make the compensation depend on the routing rather than on
/// the plugins. Giving a bus its own chain is a separate piece of work with that consequence
/// attached, and it is not in this stage.
/// </para>
/// <para>
/// <b>Buffers are allocated on the control plane only.</b> <see cref="Ensure"/> is called when a bus
/// is first routed to — a track's output set, a send added — which is a control-plane operation
/// under <see cref="DspProcessGate"/>. The audio path reads a buffer that already exists and never
/// allocates. A bus that was routed to without <see cref="Ensure"/> having run is a control-plane
/// bug, so it is not silently swallowed: the write is counted in <see cref="UnroutedWrites"/> and
/// named by <see cref="RoutingProblems"/>. Turning audio into nothing is exactly the failure the
/// product is not allowed to have quietly.
/// </para>
/// <para>
/// <b>Every bus but the master is folded into the master.</b> A bus that did not eventually reach
/// the device would be a send that appears to work and is inaudible, which is a worse failure than
/// a send that is refused. The fold happens in <see cref="FoldIntoMaster"/>, after every track has
/// been processed and before the master chain runs.
/// </para>
/// </remarks>
internal sealed class BusSpace
{
    /// <summary>
    /// How many buses the space holds, master included.
    /// </summary>
    /// <remarks>
    /// Sixteen is a stated ceiling rather than a discovered one, and it is deliberately small: a
    /// product that offers unbounded buses offers unbounded memory on the audio path. A mixer with
    /// more than sixteen destinations is not a mixer, it is a patchbay, and that is a different
    /// product.
    /// </remarks>
    public const int MaxBuses = 16;

    private readonly float[]?[] _buses = new float[MaxBuses][];
    private readonly bool[] _live = new bool[MaxBuses];

    private int _maxFrames;
    private int _channels;
    private int _unrouted;

    public BusSpace(DspFormat format)
    {
        SetFormat(format);
    }

    /// <summary>
    /// Changes the format, reallocating every bus that has been routed to.
    /// </summary>
    /// <remarks>
    /// Control plane only, like <see cref="Ensure"/>: a format change comes from the device, and the
    /// host applies it under the gate.
    /// </remarks>
    public void SetFormat(DspFormat format)
    {
        _maxFrames = format.MaxBlockFrames;
        _channels = format.Channels;

        int samples = _maxFrames * _channels;
        for (int i = 0; i < MaxBuses; i++)
        {
            if (_live[i])
            {
                _buses[i] = new float[samples];
            }
        }

        // The master is always live: it is the sum the device is fed, and it exists whether or not
        // anything has been routed anywhere.
        _live[BusId.MasterNumber] = true;
        _buses[BusId.MasterNumber] = new float[samples];
    }

    /// <summary>The master bus buffer. Never null once constructed.</summary>
    public float[] Master => _buses[BusId.MasterNumber]!;

    /// <summary>
    /// How many bus buffers are allocated.
    /// </summary>
    /// <remarks>
    /// The count of buffers that exist, not the span of numbers they occupy: routing one track to
    /// bus 3 costs one buffer, not four. This is the figure the memory accounting reports, and a
    /// span would have made a single high-numbered bus look like four buffers' worth of memory.
    /// </remarks>
    public int LiveCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < MaxBuses; i++)
            {
                if (_buses[i] is not null)
                {
                    count++;
                }
            }

            return count;
        }
    }

    /// <summary>
    /// Writes the audio path made to a bus that was never allocated. Non-zero means a control-plane
    /// bug, and <see cref="RoutingProblems"/> says which bus.
    /// </summary>
    public int UnroutedWrites => Volatile.Read(ref _unrouted);

    /// <summary>The bus a write was lost to, or null when nothing was lost.</summary>
    public string? RoutingProblems
    {
        get
        {
            int lost = UnroutedWrites;
            if (lost == 0)
            {
                return null;
            }

            var missing = new List<string>();
            for (int i = 0; i < MaxBuses; i++)
            {
                if (_live[i])
                {
                    continue;
                }

                // A bus that is not allocated but has a send or an output pointing at it is the one
                // that lost audio. Counting is enough to know it happened; naming it is what makes
                // it fixable.
                if (_referenced[i])
                {
                    missing.Add(new BusId(i).ToString());
                }
            }

            return missing.Count == 0
                ? $"{lost} block(s) were written to a bus that does not exist"
                : $"{lost} block(s) were written to {string.Join(", ", missing)}, which has no buffer";
        }
    }

    /// <summary>Buses a track or a send currently points at, whether or not they exist yet.</summary>
    private readonly bool[] _referenced = new bool[MaxBuses];

    /// <summary>
    /// Makes sure the bus has a buffer, allocating one if it does not. Control plane only.
    /// </summary>
    public float[] Ensure(BusId bus)
    {
        int number = bus.Number;
        if (number < 0 || number >= MaxBuses)
        {
            throw new ArgumentOutOfRangeException(nameof(bus), bus.Number, $"buses run 0..{MaxBuses - 1}");
        }

        _referenced[number] = true;

        if (!_live[number] || _buses[number] is null)
        {
            _buses[number] = new float[_maxFrames * _channels];
            _live[number] = true;
        }

        return _buses[number]!;
    }

    /// <summary>Stops counting a bus as referenced. Called when the last send to it is removed.</summary>
    public void Unreference(BusId bus)
    {
        int number = bus.Number;
        if (number >= 0 && number < MaxBuses)
        {
            _referenced[number] = false;
        }
    }

    /// <summary>The bus's buffer, or null when it has never been routed to.</summary>
    public float[]? At(BusId bus)
    {
        int number = bus.Number;
        return number < 0 || number >= MaxBuses ? null : _buses[number];
    }

    /// <summary>Whether the bus has a buffer.</summary>
    public bool IsLive(BusId bus) => At(bus) is not null;

    /// <summary>Clears every live bus for the coming block.</summary>
    public void Clear(int frames)
    {
        int samples = frames * _channels;
        for (int i = 0; i < MaxBuses; i++)
        {
            var bus = _buses[i];
            if (bus is not null)
            {
                Array.Clear(bus, 0, samples);
            }
        }
    }

    /// <summary>
    /// Adds a block into a bus. The audio path.
    /// </summary>
    /// <returns>False when the bus has no buffer, in which case the write is counted.</returns>
    public bool MixInto(BusId bus, float[] source, int samples)
    {
        var target = At(bus);
        if (target is null)
        {
            Interlocked.Increment(ref _unrouted);
            return false;
        }

        for (int i = 0; i < samples; i++)
        {
            target[i] += source[i];
        }

        return true;
    }

    /// <summary>
    /// Adds a block into a bus at a level. The audio path.
    /// </summary>
    /// <remarks>
    /// The level is folded into the same pass rather than scaling into a second buffer: a send is a
    /// copy, and a copy that needed its own scratch would put a buffer on the audio path for every
    /// send the user adds.
    /// </remarks>
    /// <returns>False when the bus has no buffer, in which case the write is counted.</returns>
    public bool MixIntoScaled(BusId bus, float[] source, int samples, float level)
    {
        var target = At(bus);
        if (target is null)
        {
            Interlocked.Increment(ref _unrouted);
            return false;
        }

        for (int i = 0; i < samples; i++)
        {
            target[i] += source[i] * level;
        }

        return true;
    }

    /// <summary>
    /// Folds every bus other than the master into the master.
    /// </summary>
    /// <remarks>
    /// Called once per block, after all tracks and sends and before the master chain: a bus is a
    /// way station, and a way station that did not reach the device would be a send that silently
    /// does nothing.
    /// </remarks>
    public void FoldIntoMaster(int samples)
    {
        var master = Master;
        for (int i = BusId.MasterNumber + 1; i < MaxBuses; i++)
        {
            var bus = _buses[i];
            if (bus is null)
            {
                continue;
            }

            for (int s = 0; s < samples; s++)
            {
                master[s] += bus[s];
            }
        }
    }

    /// <summary>A compact rendering of the space for the log and the UI.</summary>
    public string Describe()
    {
        var parts = new List<string>();
        for (int i = 0; i < MaxBuses; i++)
        {
            if (_buses[i] is null)
            {
                continue;
            }

            parts.Add(new BusId(i).ToString());
        }

        return string.Join(", ", parts);
    }

    /// <summary>The highest bus number anything points at, whether or not it has a buffer.</summary>
    public int HighestReferenced
    {
        get
        {
            for (int i = MaxBuses - 1; i >= 0; i--)
            {
                if (_live[i] || _referenced[i])
                {
                    return i;
                }
            }

            return BusId.MasterNumber;
        }
    }
}
