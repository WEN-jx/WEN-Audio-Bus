namespace WenAudioBus.Core.Dsp;

/// <summary>
/// The host's accounting of the six latency classes, and the two claims the amendment asks for.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this is not one number.</b> §13.1.7 says delay compensation solves relative alignment
/// between tracks and does <i>not</i> mean the system has no absolute output delay. Those are two
/// separate claims, so they are two separate answers here: <see cref="RelativeAlignmentIsKnown"/>
/// covers the per-track classes and <see cref="IsFullyKnown"/> covers the system figure.
/// </para>
/// <para>
/// <b>Why an unaccounted class is not a known zero.</b> The default state of every class is
/// <see cref="LatencySource.Unknown"/>. Nothing in the host is allowed to imply a figure it has
/// not been given: §13.2 forbids assuming zero for a plugin that does not report, and the same
/// reasoning applies to a device the host has not measured. A class therefore only becomes known
/// when something actually accounts for it — including by deliberately recording a measured zero.
/// </para>
/// <para>
/// <b>Why only two classes matter for alignment.</b> Classes 3 to 6 are properties of the whole
/// system, not of a track: they delay every track equally, so they can never misalign one against
/// another. Treating them as blocking for compensation would refuse to align a chain that is
/// perfectly alignable, which is the opposite of useful.
/// </para>
/// <para>
/// This is a control-plane object. It is written when the chain changes and read when the UI or
/// the log asks, never from the audio thread.
/// </para>
/// </remarks>
internal sealed class LatencyBudget
{
    /// <summary>How many classes there are. Fixed by §13.1.6.</summary>
    public const int ClassCount = 6;

    /// <summary>The classes that differ between tracks and therefore decide relative alignment.</summary>
    private static readonly LatencyClass[] PerTrackClasses =
    {
        LatencyClass.PluginProcessing,
        LatencyClass.TrackBuffer,
    };

    private readonly int[] _frames = new int[ClassCount];
    private readonly bool[] _known = new bool[ClassCount];
    private readonly LatencySource[] _sources = new LatencySource[ClassCount];

    public LatencyBudget() => Clear();

    /// <summary>Every class back to zero frames and unknown. The honest starting point.</summary>
    public void Clear()
    {
        for (int i = 0; i < ClassCount; i++)
        {
            _frames[i] = 0;
            _known[i] = false;
            _sources[i] = LatencySource.Unknown;
        }
    }

    /// <summary>Records a class's figure outright, replacing whatever was there.</summary>
    public void Set(LatencyClass latencyClass, int frames, LatencySource source = LatencySource.Reported)
    {
        int index = (int)latencyClass;
        _frames[index] = Math.Max(0, frames);
        _sources[index] = source;
        _known[index] = source != LatencySource.Unknown;
    }

    /// <summary>
    /// Adds to a class's figure, for a class fed by more than one contributor — several plugins in
    /// a chain, for instance.
    /// </summary>
    /// <remarks>
    /// The class's source is kept at its most conservative value: one unknown contributor makes
    /// the whole class unknown, and a manual override anywhere is recorded as an override rather
    /// than being averaged away into "reported".
    /// </remarks>
    public void Add(LatencyClass latencyClass, int frames, LatencySource source = LatencySource.Reported)
    {
        int index = (int)latencyClass;
        _frames[index] += Math.Max(0, frames);

        if (source == LatencySource.Unknown)
        {
            _known[index] = false;
            _sources[index] = LatencySource.Unknown;
            return;
        }

        if (!_known[index])
        {
            _known[index] = true;
            _sources[index] = source;
            return;
        }

        if (source == LatencySource.ManualOverride)
        {
            _sources[index] = LatencySource.ManualOverride;
        }
    }

    /// <summary>Marks a class as not accounted for, keeping any partial figure already recorded.</summary>
    public void MarkUnknown(LatencyClass latencyClass)
    {
        int index = (int)latencyClass;
        _known[index] = false;
        _sources[index] = LatencySource.Unknown;
    }

    /// <summary>The class's figure in frames. Zero when nothing accounted for it.</summary>
    public int Frames(LatencyClass latencyClass) => _frames[(int)latencyClass];

    /// <summary>Whether anything has accounted for the class.</summary>
    public bool IsKnown(LatencyClass latencyClass) => _known[(int)latencyClass];

    /// <summary>Where the class's figure came from.</summary>
    public LatencySource SourceOf(LatencyClass latencyClass) => _sources[(int)latencyClass];

    /// <summary>The sum of all six classes: the system's input-to-output delay in frames.</summary>
    /// <remarks>
    /// Reported as §13.1.8 asks, and deliberately not used to decide compensation — that is
    /// <see cref="RelativeAlignmentIsKnown"/>'s job, because a large system delay is not a
    /// misalignment.
    /// </remarks>
    public int TotalFrames
    {
        get
        {
            int total = 0;
            for (int i = 0; i < ClassCount; i++)
            {
                total += _frames[i];
            }

            return total;
        }
    }

    /// <summary>The system's input-to-output delay in milliseconds at the given rate.</summary>
    public double TotalMilliseconds(int sampleRate) =>
        LatencyConverter.FramesToMilliseconds(TotalFrames, sampleRate);

    /// <summary>Whether all six classes have been accounted for.</summary>
    public bool IsFullyKnown
    {
        get
        {
            for (int i = 0; i < ClassCount; i++)
            {
                if (!_known[i])
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// Whether the classes that decide whether the tracks line up are all accounted for.
    /// </summary>
    /// <remarks>
    /// Only classes 1 and 2 are per-track, so only they can make one track arrive at a different
    /// time from another. This is the flag compensation depends on.
    /// </remarks>
    public bool RelativeAlignmentIsKnown
    {
        get
        {
            foreach (var latencyClass in PerTrackClasses)
            {
                if (!_known[(int)latencyClass])
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// Whether the host must tell the user that compensation is limited (§13.1.9).
    /// </summary>
    /// <remarks>
    /// Deliberately the negation of <see cref="RelativeAlignmentIsKnown"/> rather than of
    /// <see cref="IsFullyKnown"/>: an unmeasured output device makes the system figure incomplete,
    /// but it does not stop the tracks from being aligned with each other, and claiming otherwise
    /// would be as untrue as claiming full compensation.
    /// </remarks>
    public bool CompensationIsLimited => !RelativeAlignmentIsKnown;

    /// <summary>The classes nothing has accounted for, in class order.</summary>
    public IReadOnlyList<LatencyClass> UnknownClasses
    {
        get
        {
            var unknown = new List<LatencyClass>();
            for (int i = 0; i < ClassCount; i++)
            {
                if (!_known[i])
                {
                    unknown.Add((LatencyClass)i);
                }
            }

            return unknown;
        }
    }

    /// <summary>Copies another budget's figures, so a re-evaluation can start from the last one.</summary>
    public void CopyFrom(LatencyBudget other)
    {
        ArgumentNullException.ThrowIfNull(other);
        Array.Copy(other._frames, _frames, ClassCount);
        Array.Copy(other._known, _known, ClassCount);
        Array.Copy(other._sources, _sources, ClassCount);
    }

    /// <summary>
    /// A compact one-line rendering for the log and the diagnostics panel, naming every class so
    /// an unaccounted one is visible rather than merely absent.
    /// </summary>
    public string Describe()
    {
        var parts = new List<string>(ClassCount + 1);
        for (int i = 0; i < ClassCount; i++)
        {
            var latencyClass = (LatencyClass)i;
            parts.Add(_known[i]
                ? $"{NameOf(latencyClass)}={_frames[i]}"
                : $"{NameOf(latencyClass)}=unknown");
        }

        parts.Add($"total={TotalFrames}");
        return string.Join(", ", parts);
    }

    /// <summary>The short, stable name of a class, used in logs and the UI.</summary>
    public static string NameOf(LatencyClass latencyClass) => latencyClass switch
    {
        LatencyClass.PluginProcessing => "plugin",
        LatencyClass.TrackBuffer => "track",
        LatencyClass.SampleRateConversion => "src",
        LatencyClass.AppCapture => "capture",
        LatencyClass.MasterBusBuffer => "master",
        LatencyClass.OutputDevice => "device",
        _ => "unknown",
    };
}
