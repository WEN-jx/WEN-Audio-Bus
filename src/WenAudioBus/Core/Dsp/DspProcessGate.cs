namespace WenAudioBus.Core.Dsp;

/// <summary>
/// The one gate between an audio block and a structural edit of the graph.
/// </summary>
/// <remarks>
/// <para>
/// A mixing graph is edited on the UI thread and read on the audio thread. Swapping the stage
/// array is atomic on its own, but removing a stage also disposes it, and a stage must not be
/// disposed while a block is inside it. So the two sides share this gate: the audio thread holds
/// it for one block, and only the few control-plane operations that swap or retire a stage take
/// it.
/// </para>
/// <para>
/// One gate for the whole graph, not one per chain: a track's engine is composed from its chain
/// <i>and</i> the master bus, and a per-chain gate would let an edit of the master chain race a
/// block that is in a track. The hold time is one block, so the cost of the coarser lock is a
/// short wait on an edit path that a person triggers by hand.
/// </para>
/// <para>
/// It is never held while a plugin is being loaded or a child process is being started: those
/// are the slow operations, and they happen before the swap.
/// </para>
/// </remarks>
internal static class DspProcessGate
{
    public static readonly object Gate = new();
}
