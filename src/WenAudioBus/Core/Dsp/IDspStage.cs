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
    /// <summary>The format handed to <see cref="Prepare"/>, defaulted until then.</summary>
    protected DspFormat Format { get; private set; } = DspFormat.Default;

    /// <summary>Channels in the format this stage was prepared with.</summary>
    protected int Channels => Format.Channels;

    public abstract string Name { get; }

    public virtual bool Enabled => true;

    public virtual int LatencySamples => 0;

    public virtual bool LatencyIsKnown => true;

    public virtual int TailRemainingBlocks => 0;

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
