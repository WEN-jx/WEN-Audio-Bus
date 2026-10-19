using WenAudioBus.Core.Dsp;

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

/// <summary>
/// When the balance hint is worth offering.
/// </summary>
/// <remarks>
/// <para>
/// The hint proposes turning compression on. The measurement behind it describes what the
/// applications are producing, and that does not change when WEN compresses its own output — so once
/// a compressor mode has been chosen, the same verdict would be reached again on every refresh and
/// the strip would keep coming back to ask for something the user has already answered.
/// </para>
/// <para>
/// The rule is therefore one line: offer it only while the output compressor is off. It lives here,
/// away from both the meter and the panel, so it can be stated once and checked directly.
/// </para>
/// </remarks>
internal static class LevelHintPolicy
{
    /// <param name="advisorSuggests">The measurement's verdict.</param>
    /// <param name="mode">The output compressor setting the user has chosen.</param>
    public static bool ShouldOffer(bool advisorSuggests, OutputCompressorMode mode) =>
        advisorSuggests && mode == OutputCompressorMode.Off;
}
