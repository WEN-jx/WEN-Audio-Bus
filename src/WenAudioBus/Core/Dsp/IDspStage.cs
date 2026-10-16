namespace WenAudioBus.Core.Dsp;

/// <summary>
/// One processing stage in the V2 chain.
/// </summary>
/// <remarks>
/// <para>
/// Stages process <b>in place</b> over a window of an interleaved float buffer. In-place
/// processing is what lets the engine run without allocating on the audio thread: no
/// scratch buffer, no copy, no garbage. The cost is that a stage cannot look at its input
/// after it has written its output.
/// </para>
/// <para>
/// A stage must never throw as a way of reporting an ordinary condition. Throwing is
/// reserved for genuine defects: the engine treats any exception as a fault, isolates the
/// offending stage and silences that one block. A stage that can fail in a recoverable way
/// reports it through its own state instead.
/// </para>
/// </remarks>
internal interface IDspStage : IDisposable
{
    /// <summary>Short, stable name used in diagnostics and the UI.</summary>
    string Name { get; }

    /// <summary>
    /// Whether the stage takes part in processing. A stage that is inserted but not enabled
    /// exists and may be configured, but the audio does not pass through it and its runtime
    /// resources may be released.
    /// </summary>
    /// <remarks>
    /// This is the distinction the amendment (§10.1.6, §10.3) requires: <b>Bypass</b> keeps a
    /// live instance with its state and resources; <b>disable</b> does not. The two must never
    /// be implemented as the same thing, because their answers to "may the runtime resources be
    /// released?" are opposite.
    /// </remarks>
    bool Enabled { get; }

    /// <summary>
    /// Called once when the chain is configured, and again whenever the format changes or the
    /// stage is re-enabled. This is the only place a stage may allocate.
    /// </summary>
    void Prepare(DspFormat format);

    /// <summary>
    /// Processes <paramref name="frames"/> frames starting at <paramref name="offset"/> floats
    /// into <paramref name="buffer"/>. Must not allocate and must not throw for ordinary
    /// conditions.
    /// </summary>
    void Process(float[] buffer, int offset, int frames);

    /// <summary>
    /// Frees the stage's runtime buffers without destroying the stage, so it can be prepared
    /// again later. Called when the engine enters <see cref="DspState.Disabled"/>.
    /// </summary>
    /// <remarks>
    /// The amendment (§10.2) requires that no buffers survive in the Disabled state, and
    /// (§10.3) that disabling may release runtime resources. This is that release.
    /// </remarks>
    void Release();

    /// <summary>
    /// The stage's own contribution to the chain's latency, in frames. The engine sums these;
    /// V2-4 uses the sum for delay compensation. Zero for a stage that does not delay.
    /// </summary>
    int LatencySamples { get; }

    /// <summary>
    /// Whether <see cref="LatencySamples"/> is a real report rather than a placeholder.
    /// </summary>
    /// <remarks>
    /// The amendment (§13.2) forbids silently assuming zero latency for a plugin that does not
    /// report it. A stage that cannot report its latency says so here, and the engine surfaces
    /// that as "compensation is limited" instead of pretending the chain is aligned.
    /// </remarks>
    bool LatencyIsKnown { get; }

    /// <summary>
    /// How many more blocks the stage will keep ringing after its input goes silent.
    /// The engine refuses to leave <see cref="DspState.Tail"/> until every stage reports zero.
    /// </summary>
    /// <remarks>
    /// The amendment (§11.3.7) makes the plugin's own tail report — not the moment the input
    /// happened to go quiet — the thing that decides when processing may stop.
    /// </remarks>
    int TailRemainingBlocks { get; }

    /// <summary>
    /// How many blocks of tail the stage declared when it was prepared, or zero when it has none.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Deliberately separate from <see cref="TailRemainingBlocks"/>, because the two answer
    /// different questions. The remaining count says <i>is the tail finished?</i>; the declared
    /// count says <i>is there a tail at all?</i>.
    /// </para>
    /// <para>
    /// The engine needs the second question answered when it decides whether to enter
    /// <see cref="DspState.Tail"/>, and it must not be misled by a counter that has already run
    /// down. A stage is processed on every block while its input is still playing, so a remaining
    /// counter that is simply decremented per block reaches zero during the music — and a
    /// reverb whose tail is decided by that counter would have its ring-out cut off the moment
    /// the music stopped. That is exactly the release §11.3.7 forbids.
    /// </para>
    /// </remarks>
    int TailBlocksDeclared { get; }

    /// <summary>
    /// Tells the stage that its input has stopped and its tail is starting now.
    /// </summary>
    /// <remarks>
    /// The engine calls this once, at the moment it enters <see cref="DspState.Tail"/>, so that a
    /// stage which counts its tail down per produced block starts from a full count rather than
    /// from whatever was left after the music. Without it, "tail finished" would be decided by how
    /// long the passage happened to be.
    /// </remarks>
    void BeginTail();

    /// <summary>How many buffers this stage owns, for the engine's live-resource accounting.</summary>
    int BufferCount { get; }

    /// <summary>
    /// Clears internal state (filter memories, delay lines) <b>without</b> freeing buffers, so
    /// the stage can be reused immediately. Called on fault recovery.
    /// </summary>
    void Reset();
}

/// <summary>
/// Convenience base so a stage only overrides what it actually needs.
/// </summary>
internal abstract class DspStage : IDspStage
{
    private double? _latencyOverrideMs;

    /// <summary>The format handed to <see cref="Prepare"/>, defaulted until then.</summary>
    protected DspFormat Format { get; private set; } = DspFormat.Default;

    /// <summary>Channels in the format this stage was prepared with.</summary>
    protected int Channels => Format.Channels;

    public abstract string Name { get; }

    public virtual bool Enabled => true;

    /// <summary>
    /// What the stage itself reports as its latency, before any host correction.
    /// </summary>
    /// <remarks>
    /// This is the member a concrete stage overrides. <see cref="LatencySamples"/> is deliberately
    /// not virtual, so that no stage can step around the host's correction by overriding the
    /// property the engine actually reads.
    /// </remarks>
    protected virtual int ReportedLatencySamples => 0;

    /// <summary>
    /// Whether the stage's own report is a real figure. True by default, because a stage that does
    /// not delay anything knows that perfectly well; a stage that delays and cannot say by how much
    /// overrides this to false, which is the §13.2 case.
    /// </summary>
    protected virtual bool ReportedLatencyIsKnown => true;

    /// <summary>
    /// The host's manual correction, in milliseconds, for a plugin whose own report is wrong or
    /// missing (F-5).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Milliseconds rather than frames, on purpose. The correction is a duration the user measured,
    /// and a duration survives a sample-rate change. Held in frames it would have to be rescaled by
    /// hand at every rate change, and forgetting to would silently misalign the chain — which is
    /// exactly the failure the prototype's E-L05 exists to catch.
    /// </para>
    /// <para>
    /// A non-finite or non-positive value clears the override rather than being stored, so there is
    /// no way to record "overridden with nothing" and have it read as a known zero.
    /// </para>
    /// </remarks>
    public double? LatencyOverrideMs
    {
        get => _latencyOverrideMs;
        set => _latencyOverrideMs = value is { } ms && double.IsFinite(ms) && ms > 0.0 ? ms : null;
    }

    /// <summary>Whether the host has overridden the stage's own report.</summary>
    public bool HasLatencyOverride => _latencyOverrideMs is not null;

    /// <inheritdoc />
    /// <remarks>
    /// Not virtual, deliberately. A stage that could override this could quietly ignore the host's
    /// correction, and the resulting misalignment would be invisible in the code. Concrete stages
    /// override <see cref="ReportedLatencySamples"/> instead, and the correction is applied here,
    /// once, for all of them.
    /// </remarks>
    public int LatencySamples => _latencyOverrideMs is { } ms
        ? LatencyConverter.MillisecondsToFrames(ms, Format.SampleRate)
        : ReportedLatencySamples;

    /// <inheritdoc />
    public bool LatencyIsKnown => _latencyOverrideMs is not null || ReportedLatencyIsKnown;

    /// <summary>
    /// Where the current figure came from: the plugin's own report, the user's correction, or
    /// nobody at all. The UI must not present a correction as a measurement.
    /// </summary>
    public LatencySource LatencySource => _latencyOverrideMs is not null
        ? LatencySource.ManualOverride
        : ReportedLatencyIsKnown ? LatencySource.Reported : LatencySource.Unknown;

    public virtual int TailRemainingBlocks => 0;

    /// <summary>
    /// Defaults to the remaining count, which is right for a stage whose tail only ever runs down.
    /// A stage that is processed while its input is still playing must override this with the
    /// value it declared, or its tail will appear to expire during the music.
    /// </summary>
    public virtual int TailBlocksDeclared => TailRemainingBlocks;

    public virtual void BeginTail()
    {
    }

    public virtual int BufferCount => 0;

    public virtual void Prepare(DspFormat format) => Format = format;

    public abstract void Process(float[] buffer, int offset, int frames);

    public virtual void Release()
    {
    }

    public virtual void Reset()
    {
    }

    public virtual void Dispose()
    {
    }
}
