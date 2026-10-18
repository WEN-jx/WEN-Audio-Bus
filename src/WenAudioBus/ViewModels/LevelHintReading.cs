namespace WenAudioBus.ViewModels;

/// <summary>
/// The output balance verdict, as plain data the rack can show.
/// </summary>
/// <remarks>
/// <para>
/// Deliberately <b>not</b> the advisor's own record. The rack's view models must not reach into
/// Core Audio at all — they edit a mix graph, and a graph is not a COM object — which is why the
/// measurement is taken by the mixer, the one view model that legitimately owns session discovery,
/// and only the conclusion crosses into the rack. This type is that conclusion, and it carries no
/// peak, no session and no handle: there is nothing here the rack could act on even if it wanted to.
/// </para>
/// <para>
/// It mirrors how the rack already receives its tracks — as plain tuples — rather than as the
/// discovery objects they were built from.
/// </para>
/// </remarks>
/// <param name="Suggest">True when the user should be offered the output compressor.</param>
/// <param name="Reason">A sentence explaining the conclusion, ready to show.</param>
internal readonly record struct LevelHintReading(bool Suggest, string Reason);
