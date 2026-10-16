namespace WenAudioBus.Core.Dsp;

/// <summary>
/// How much each track must be delayed so that all of them line up with the slowest.
/// </summary>
/// <remarks>
/// <para>
/// The rule is the one §13.1.3 and the V2-0 prototype's E-L series both point at: compensate to
/// the slowest track. Nothing can be made to arrive <i>earlier</i> than it already does — a delay
/// cannot be negative — so the only achievable common time is the latest one, and every other
/// track is held back to it.
/// </para>
/// <para>
/// The plan is per track and applied <b>once per track</b>, after the whole serial chain. §13.1.2
/// has the host sum a chain's stages, and compensating each stage separately would give the same
/// total while multiplying the buffers, which §13.1.10 forbids doing without cause.
/// </para>
/// <para>
/// A track's own latency is subtracted from the target, not added to it, so a plan never makes
/// the fastest track slower than the slowest one — the system's absolute delay after compensation
/// is exactly the slowest track's, and no more.
/// </para>
/// </remarks>
internal sealed class LatencyPlan
{
    private readonly int[] _compensation;

    private LatencyPlan(int targetFrames, int[] compensation, bool allTracksKnown)
    {
        TargetFrames = targetFrames;
        _compensation = compensation;
        AllTracksKnown = allTracksKnown;
    }

    /// <summary>The common latency every track ends up with: the slowest track's own.</summary>
    public int TargetFrames { get; }

    /// <summary>
    /// Whether every track's latency was a real figure. When false the alignment is best-effort
    /// and §13.1.9 requires the product to say so rather than claim full compensation.
    /// </summary>
    public bool AllTracksKnown { get; }

    /// <summary>How many tracks the plan covers.</summary>
    public int Count => _compensation.Length;

    /// <summary>The largest single compensation in the plan, for buffer sizing.</summary>
    public int MaxCompensationFrames
    {
        get
        {
            int max = 0;
            foreach (var value in _compensation)
            {
                if (value > max)
                {
                    max = value;
                }
            }

            return max;
        }
    }

    /// <summary>The compensation frames for one track, in track order.</summary>
    public int CompensationFor(int trackIndex) =>
        trackIndex >= 0 && trackIndex < _compensation.Length ? _compensation[trackIndex] : 0;

    /// <summary>The whole compensation array, in track order.</summary>
    public IReadOnlyList<int> CompensationFrames => _compensation;

    /// <summary>Whether any track actually needs delaying.</summary>
    public bool IsNoOp => MaxCompensationFrames == 0;

    /// <summary>
    /// Builds a plan from the tracks' own latencies.
    /// </summary>
    /// <param name="trackLatencies">Each track's own latency in frames, after its whole chain.</param>
    /// <param name="trackKnown">
    /// Optional per-track reliability. Omitted means every figure is taken at face value; a track
    /// marked unknown still gets a compensation, but the plan records that it is best-effort.
    /// </param>
    public static LatencyPlan For(IReadOnlyList<int> trackLatencies, IReadOnlyList<bool>? trackKnown = null)
    {
        ArgumentNullException.ThrowIfNull(trackLatencies);

        var compensation = new int[trackLatencies.Count];
        int target = 0;
        bool allKnown = true;

        for (int i = 0; i < trackLatencies.Count; i++)
        {
            int own = Math.Max(0, trackLatencies[i]);
            if (own > target)
            {
                target = own;
            }

            if (trackKnown is not null && (i >= trackKnown.Count || !trackKnown[i]))
            {
                allKnown = false;
            }
        }

        for (int i = 0; i < trackLatencies.Count; i++)
        {
            compensation[i] = target - Math.Max(0, trackLatencies[i]);
        }

        return new LatencyPlan(target, compensation, allKnown);
    }

    /// <summary>A compact rendering for the log: the target and every track's compensation.</summary>
    public string Describe() =>
        $"target={TargetFrames} frames, compensation=[{string.Join(", ", _compensation)}]"
        + (AllTracksKnown ? string.Empty : ", best-effort (a track's latency is unknown)");
}
