namespace WenAudioBus.Core.Dsp;

/// <summary>
/// The five DSP runtime states defined by the product constitution's V2 amendment.
/// </summary>
/// <remarks>
/// <para>
/// <b>These five states, and no others.</b> The amendment (§11.1) fixes the set as closed:
/// <c>Disabled</c>, <c>Ready</c>, <c>Active</c>, <c>Tail</c>, <c>Standby</c>. A fault is
/// therefore deliberately <b>not</b> a state here — it is a condition of the chain, carried
/// by <c>DspEngine.FaultCount</c>, so that the lifecycle stays within the ratified set.
/// </para>
/// <para>
/// The amendment (§11.2) also forbids conflating any two of them, so each one carries an
/// explicit "what it is not" note below.
/// </para>
/// </remarks>
internal enum DspState
{
    /// <summary>
    /// No valid plugin processing demand exists. Nothing is built: no audio thread, no
    /// buffers, no processing loop.
    /// </summary>
    /// <remarks>Not <see cref="Standby"/>: Disabled means "no plugin needs anything", Standby means "plugins exist but there is no task right now".</remarks>
    Disabled,

    /// <summary>
    /// Enabled plugins exist and the chain is built, but there is no real-time processing
    /// task at this moment. The chain is ready and waiting for input.
    /// </summary>
    /// <remarks>Not <see cref="Standby"/>: Ready has a built chain waiting for input, Standby keeps state and rebuilds on demand.</remarks>
    Ready,

    /// <summary>
    /// Valid audio input is present and real-time processing is running.
    /// </summary>
    Active,

    /// <summary>
    /// Input has stopped, but plugins still have reverb, delay, release or lookahead work
    /// to finish. The chain keeps running for the tail only.
    /// </summary>
    /// <remarks>Not <see cref="Active"/>: during Tail the input has already stopped.</remarks>
    Tail,

    /// <summary>
    /// No real-time task right now. Necessary plugin state is retained and the engine waits
    /// to be restarted by fresh input.
    /// </summary>
    /// <remarks>This is the power-saving state. It is reached only once the plugins themselves report that their tails have finished.</remarks>
    Standby,
}
